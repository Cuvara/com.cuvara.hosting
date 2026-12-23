#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cuvara.Hosting.Models;
using UnityEditor;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// The Editor-side view of one hosting API: the generated <see cref="HostingClient"/> wired to a token
    /// store, the selected tenant and stack, and thin wrappers for status, repository, build, release,
    /// rollback and operation polling.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a plain C# object. It is not a ScriptableObject and has no serialized fields. The token is
    /// read from the <see cref="ITokenStore"/> once and cached for the session in a private, non-serialized
    /// field; it goes only into the Authorization header and is never logged. The cache is dropped by
    /// <see cref="InvalidateToken"/>, by <see cref="SetToken"/> and <see cref="DeleteToken"/>, and when the
    /// API answers 401. Only the tenant and stack ids are persisted, in <see cref="EditorPrefs"/> (per
    /// machine and user, never under the project). API errors surface as <see cref="HostingApiException"/>
    /// unchanged.
    /// </para>
    /// <para>
    /// Construct the session on the Unity main thread: the constructor captures the main thread's
    /// <see cref="SynchronizationContext"/> and throws <see cref="InvalidOperationException"/> when there is
    /// none. The client resumes retries and operation polls on the thread pool, so a token read that starts
    /// off that context is posted to it; token stores such as <see cref="EditorPrefsTokenStore"/> work on
    /// the main thread only. Call the public members from the main thread too: the selection lives in
    /// <see cref="EditorPrefs"/>. Never block the main thread on a task of this session (for example with
    /// <c>Task.Wait</c>); a posted token read would then never run.
    /// </para>
    /// </remarks>
    public sealed class HostingSession
    {
        /// <summary>Default prefix of the EditorPrefs selection keys.</summary>
        public const string DefaultSelectionKeyPrefix = "Cuvara.Hosting.Selection.";

        private const int MaxStackPages = 20;

        private readonly ITokenStore _tokenStore;
        private readonly string _account;
        private readonly string _tenantKey;
        private readonly string _stackKey;
        private readonly OperationPoller _poller = new OperationPoller();
        private readonly SynchronizationContext _mainContext;
        private readonly int _mainThreadId;
        private readonly object _tokenLock = new object();

        // The cached token: never serialized, never logged, never part of ToString.
        [NonSerialized] private string? _cachedToken;
        [NonSerialized] private int _tokenGeneration;

        /// <param name="baseUrl">The API base URL; HTTPS, or HTTP on loopback.</param>
        /// <param name="tokenStore">Where the API token is read from.</param>
        /// <param name="transport">The HTTP transport; defaults to <see cref="UnityWebRequestHostingTransport"/>.</param>
        /// <param name="selectionKeyPrefix">
        /// Prefix of the EditorPrefs keys; the keys are <c>&lt;prefix&gt;&lt;account&gt;.TenantId</c> and
        /// <c>&lt;prefix&gt;&lt;account&gt;.StackId</c>. Override it in tests only.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// The calling thread has no <see cref="SynchronizationContext"/>; the session is not built on the
        /// Unity main thread.
        /// </exception>
        public HostingSession(Uri baseUrl, ITokenStore tokenStore, IHostingHttpTransport? transport = null,
            string? selectionKeyPrefix = null)
        {
            if (baseUrl == null) throw new ArgumentNullException(nameof(baseUrl));
            _tokenStore = tokenStore ?? throw new ArgumentNullException(nameof(tokenStore));
            _mainContext = SynchronizationContext.Current ?? throw new InvalidOperationException(
                "HostingSession must be constructed on the Unity main thread (no SynchronizationContext).");
            _mainThreadId = Environment.CurrentManagedThreadId;
            var options = new HostingClientOptions(baseUrl);
            BaseUrl = baseUrl;
            _account = TokenStores.AccountFor(baseUrl);
            options.TokenProvider = ReadTokenAsync;
            IHostingHttpTransport inner = transport ?? new UnityWebRequestHostingTransport();
            Client = new HostingClient(options, new UnauthorizedInvalidatingTransport(inner, InvalidateToken));
            string prefix = string.IsNullOrEmpty(selectionKeyPrefix) ? DefaultSelectionKeyPrefix : selectionKeyPrefix!;
            _tenantKey = prefix + _account + ".TenantId";
            _stackKey = prefix + _account + ".StackId";
        }

        public Uri BaseUrl { get; }

        /// <summary>The generated client. Its requests carry the stored token.</summary>
        public HostingClient Client { get; }

        /// <summary>True when the token store holds a token for this API. Reads the cached token when there is one.</summary>
        public bool HasToken
        {
            get
            {
                try { return ReadTokenOnMainContext() != null; }
                catch (Exception) { return false; }
            }
        }

        /// <summary>Stores <paramref name="token"/> for this API and drops the cached token.</summary>
        /// <exception cref="ArgumentException"><paramref name="token"/> is null or empty.</exception>
        /// <exception cref="TokenStoreException">The token store failed.</exception>
        public void SetToken(string token)
        {
            if (string.IsNullOrEmpty(token)) throw new ArgumentException("A token is required.", nameof(token));
            try
            {
                _tokenStore.Set(_account, token);
            }
            finally
            {
                InvalidateToken();
            }
        }

        /// <summary>Removes the stored token for this API and drops the cached token.</summary>
        /// <returns><see langword="true"/> when a token was stored and is now removed.</returns>
        /// <exception cref="TokenStoreException">The token store failed.</exception>
        public bool DeleteToken()
        {
            try
            {
                return _tokenStore.Delete(_account);
            }
            finally
            {
                InvalidateToken();
            }
        }

        /// <summary>
        /// Drops the cached token, so the next request reads the token store again. Call it after the token
        /// was changed in the store without this session. Safe from any thread.
        /// </summary>
        public void InvalidateToken()
        {
            lock (_tokenLock)
            {
                _cachedToken = null;
                _tokenGeneration++;
            }
        }

        /// <summary>The selected tenant id, or null. Setting a different tenant clears the stack selection.</summary>
        public string? SelectedTenantId
        {
            get => ReadSelection(_tenantKey);
            set
            {
                string? normalized = Normalize(value);
                if (!string.Equals(normalized, ReadSelection(_tenantKey), StringComparison.Ordinal))
                    WriteSelection(_stackKey, null);
                WriteSelection(_tenantKey, normalized);
            }
        }

        /// <summary>The selected stack id, or null.</summary>
        public string? SelectedStackId
        {
            get => ReadSelection(_stackKey);
            set => WriteSelection(_stackKey, Normalize(value));
        }

        /// <summary>Removes the persisted tenant and stack ids.</summary>
        public void ClearSelection()
        {
            WriteSelection(_tenantKey, null);
            WriteSelection(_stackKey, null);
        }

        /// <summary>
        /// Takes a snapshot of the selected tenant, its stacks, the selected stack's health and deployed
        /// game logic, and the repository connection. A member stays null where nothing is selected.
        /// </summary>
        public async Task<HostingStatus> RefreshStatusAsync(CancellationToken ct = default)
        {
            string? tenantId = SelectedTenantId;
            string? stackId = SelectedStackId;
            if (tenantId == null)
                return new HostingStatus(null, null, null, null, null, DateTimeOffset.UtcNow);

            Tenant tenant = await Client.GetTenantAsync(tenantId, null, ct);
            var stacks = new List<Stack>();
            string? cursor = null;
            for (int page = 0; page < MaxStackPages; page++)
            {
                StackPage stackPage = await Client.ListStacksAsync(tenantId, cursor, null, null, ct);
                stacks.AddRange(stackPage.Items);
                cursor = stackPage.NextCursor;
                if (string.IsNullOrEmpty(cursor)) break;
            }

            Stack? selected = null;
            StackHealth? health = null;
            if (stackId != null)
            {
                for (int i = 0; i < stacks.Count; i++)
                {
                    if (string.Equals(stacks[i].Id, stackId, StringComparison.Ordinal))
                    {
                        selected = stacks[i];
                        break;
                    }
                }
                if (selected != null) health = await Client.GetStackHealthAsync(tenantId, stackId, null, ct);
            }

            RepositoryConnection? repository = await TryGetRepositoryConnectionAsync(tenantId, ct);
            return new HostingStatus(tenant, stacks, selected, health, repository, DateTimeOffset.UtcNow);
        }

        public Task<TenantPage> ListTenantsAsync(string? cursor = null, CancellationToken ct = default) =>
            Client.ListTenantsAsync(cursor, null, null, ct);

        /// <summary>Lists one page of the selected tenant's stacks.</summary>
        public Task<StackPage> ListStacksAsync(string? cursor = null, CancellationToken ct = default) =>
            Client.ListStacksAsync(RequireTenant(), cursor, null, null, ct);

        /// <summary>Gets a stack of the selected tenant; the selected stack when <paramref name="stackId"/> is null.</summary>
        public Task<Stack> GetStackAsync(string? stackId = null, CancellationToken ct = default) =>
            Client.GetStackAsync(RequireTenant(), stackId ?? RequireStack(), null, ct);

        /// <summary>Gets the selected tenant's repository connection. Throws <see cref="HostingApiException"/> (404) when there is none.</summary>
        public Task<RepositoryConnection> GetRepositoryConnectionAsync(CancellationToken ct = default) =>
            Client.GetRepositoryConnectionAsync(RequireTenant(), null, ct);

        /// <param name="repository">The repository full name, for example <c>owner/name</c>.</param>
        /// <param name="installationId">The GitHub App installation id.</param>
        public Task<RepositoryConnection> ConnectRepositoryAsync(string repository, long installationId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(repository)) throw new ArgumentException("A repository is required.", nameof(repository));
            var body = new ConnectRepositoryRequest { Repository = repository, InstallationId = installationId };
            return Client.ConnectRepositoryAsync(RequireTenant(), body, null, ct);
        }

        public Task DisconnectRepositoryAsync(CancellationToken ct = default) =>
            Client.DisconnectRepositoryAsync(RequireTenant(), null, ct);

        public Task<BuildPage> ListBuildsAsync(string? cursor = null, CancellationToken ct = default) =>
            Client.ListBuildsAsync(RequireTenant(), cursor, null, null, ct);

        public Task<Build> GetBuildAsync(string buildId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(buildId)) throw new ArgumentException("A build id is required.", nameof(buildId));
            return Client.GetBuildAsync(RequireTenant(), buildId, null, ct);
        }

        /// <summary>
        /// Starts a build. A 40 or 64 digit hexadecimal value is sent as <c>commit_sha</c>; anything else as
        /// <c>ref</c> (a branch or tag name). The client adds an Idempotency-Key.
        /// </summary>
        public Task<CreateBuildResponse> CreateBuildAsync(string commitShaOrRef, string? engineVersion = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(commitShaOrRef))
                throw new ArgumentException("A commit SHA or ref is required.", nameof(commitShaOrRef));
            var body = new CreateBuildRequest();
            if (IsCommitSha(commitShaOrRef)) body.CommitSha = commitShaOrRef;
            else body.Ref = commitShaOrRef;
            if (!string.IsNullOrEmpty(engineVersion)) body.EngineVersion = engineVersion;
            body.Validate();
            return Client.CreateBuildAsync(RequireTenant(), body, null, ct);
        }

        public Task<CancelBuildResponse> CancelBuildAsync(string buildId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(buildId)) throw new ArgumentException("A build id is required.", nameof(buildId));
            return Client.CancelBuildAsync(RequireTenant(), buildId, null, ct);
        }

        /// <summary>Lists one page of the selected stack's releases and rollbacks.</summary>
        public Task<ReleasePage> ListReleasesAsync(string? cursor = null, CancellationToken ct = default) =>
            Client.ListReleasesAsync(RequireTenant(), RequireStack(), cursor, null, null, ct);

        /// <summary>Deploys a build onto the selected stack.</summary>
        public Task<CreateReleaseResponse> CreateReleaseAsync(string buildId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(buildId)) throw new ArgumentException("A build id is required.", nameof(buildId));
            var body = new CreateReleaseRequest { BuildId = buildId };
            return Client.CreateReleaseAsync(RequireTenant(), RequireStack(), body, null, ct);
        }

        /// <summary>
        /// Rolls the selected stack back. With a null <paramref name="targetBuildId"/> the API returns to the
        /// build of the previous successful release.
        /// </summary>
        public Task<RollbackReleaseResponse> RollbackReleaseAsync(string? targetBuildId = null,
            CancellationToken ct = default)
        {
            RollbackRequest? body = null;
            if (!string.IsNullOrEmpty(targetBuildId)) body = new RollbackRequest { BuildId = targetBuildId };
            return Client.RollbackReleaseAsync(RequireTenant(), RequireStack(), body, null, ct);
        }

        /// <summary>
        /// Polls an operation until it succeeds or fails. Throws <see cref="TimeoutException"/> when
        /// <paramref name="timeout"/> passes first and <see cref="OperationCanceledException"/> on cancellation.
        /// </summary>
        public Task<Operation> WaitForOperationAsync(string operationId, TimeSpan pollInterval, TimeSpan timeout,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(operationId)) throw new ArgumentException("An operation id is required.", nameof(operationId));
            return _poller.WaitForCompletionAsync<Operation>(
                async token => (await Client.GetOperationAsync(operationId, null, token)).Body,
                IsTerminal, pollInterval, timeout, ct);
        }

        public override string ToString() => "HostingSession { BaseUrl=" + BaseUrl.AbsoluteUri + ", Token=<redacted> }";

        private static bool IsTerminal(Operation operation)
        {
            OperationStatusKind kind = operation.Status.Kind;
            return kind == OperationStatusKind.Succeeded || kind == OperationStatusKind.Failed;
        }

        private async Task<RepositoryConnection?> TryGetRepositoryConnectionAsync(string tenantId, CancellationToken ct)
        {
            try
            {
                return await Client.GetRepositoryConnectionAsync(tenantId, null, ct);
            }
            catch (HostingApiException error) when (error.StatusCode == 404)
            {
                return null;
            }
        }

        // The client's token provider. It runs on whatever thread the client resumed on: after a retry
        // delay or a poll interval that is the thread pool. The store is read on the main context only.
        // An exception from the store becomes HostingTokenProviderException in the client, which drops it.
        private Task<string?> ReadTokenAsync(CancellationToken ct)
        {
            lock (_tokenLock)
            {
                if (_cachedToken != null) return Task.FromResult<string?>(_cachedToken);
            }
            if (IsOnMainContext()) return Task.FromResult(ReadTokenOnMainContext());
            if (ct.IsCancellationRequested) return Task.FromCanceled<string?>(ct);

            var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _mainContext.Post(_ =>
            {
                if (ct.IsCancellationRequested)
                {
                    completion.TrySetCanceled(ct);
                    return;
                }
                try
                {
                    completion.TrySetResult(ReadTokenOnMainContext());
                }
                catch (Exception)
                {
                    // The store's own exception is not kept: its text must never reach a caller or a log.
                    completion.TrySetException(new InvalidOperationException("The token store failed."));
                }
            }, null);
            return completion.Task;
        }

        private bool IsOnMainContext() =>
            Environment.CurrentManagedThreadId == _mainThreadId || SynchronizationContext.Current == _mainContext;

        // Main context only. Returns the cached token, or reads the store and caches a found token. A read
        // that overlaps InvalidateToken does not cache its result.
        private string? ReadTokenOnMainContext()
        {
            int generation;
            lock (_tokenLock)
            {
                if (_cachedToken != null) return _cachedToken;
                generation = _tokenGeneration;
            }
            string? token = _tokenStore.TryGet(_account, out string? value) && !string.IsNullOrEmpty(value) ? value : null;
            if (token != null)
            {
                lock (_tokenLock)
                {
                    if (generation == _tokenGeneration) _cachedToken = token;
                }
            }
            return token;
        }

        private string RequireTenant() =>
            SelectedTenantId ?? throw new InvalidOperationException("No tenant is selected.");

        private string RequireStack() =>
            SelectedStackId ?? throw new InvalidOperationException("No stack is selected.");

        private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

        private static string? ReadSelection(string key)
        {
            string value = EditorPrefs.GetString(key, string.Empty);
            return value.Length == 0 ? null : value;
        }

        private static void WriteSelection(string key, string? value)
        {
            if (value == null) EditorPrefs.DeleteKey(key);
            else EditorPrefs.SetString(key, value);
        }

        // Drops the cached token when the API rejects it, so the next request reads the store again.
        private sealed class UnauthorizedInvalidatingTransport : IHostingHttpTransport
        {
            private readonly IHostingHttpTransport _inner;
            private readonly Action _invalidate;

            public UnauthorizedInvalidatingTransport(IHostingHttpTransport inner, Action invalidate)
            {
                _inner = inner;
                _invalidate = invalidate;
            }

            public async Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
            {
                HostingHttpResponse response = await _inner.SendAsync(request, ct).ConfigureAwait(false);
                if (response.StatusCode == 401) _invalidate();
                return response;
            }

            public override string ToString() => _inner.ToString();
        }

        private static bool IsCommitSha(string value)
        {
            if (value.Length != 40 && value.Length != 64) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }
    }
}
