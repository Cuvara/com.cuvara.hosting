#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cuvara.Hosting;
using Cuvara.Hosting.Editor;
using Cuvara.Hosting.Models;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace Cuvara.Hosting.Tests.Editor
{
    /// <summary>
    /// EditMode tests of <see cref="HostingSession"/> with a fake transport and an in-memory token store.
    /// In the <c>[Test]</c> cases the fake transport completes synchronously on the main thread, so
    /// <c>GetAwaiter().GetResult()</c> cannot deadlock. The <c>[UnityTest]</c> cases complete responses on
    /// the thread pool and yield frames until the task is done, so a token read posted to the main thread
    /// can run.
    /// </summary>
    public sealed class HostingSessionTests
    {
        private const string Sentinel = "tok_SENTINEL_9f2c71d0b3e84a";
        private const string TenantJson = "{\"id\":\"ten_1\",\"display_name\":\"Tenant One\",\"created_at\":\"2026-01-01T00:00:00Z\"}";
        private const string EmptyStackPageJson = "{\"items\":[],\"next_cursor\":null}";
        private const string TenantPageJson = "{\"items\":[],\"next_cursor\":null}";
        private const string OtherToken = "tok_OTHER_5b81e0c9a4d27f";
        private const double TaskTimeoutSeconds = 20;

        private static readonly Uri BaseUrl = new Uri("https://hosting.example.test/api/v1");

        private string _prefix = string.Empty;
        private string _account = string.Empty;
        private FakeTransport _transport = null!;
        private InMemoryTokenStore _tokens = null!;
        private HostingSession _session = null!;

        [SetUp]
        public void SetUp()
        {
            _prefix = "Cuvara.Hosting.Tests." + Guid.NewGuid().ToString("N") + ".";
            _account = TokenStores.AccountFor(BaseUrl);
            _transport = new FakeTransport();
            _tokens = new InMemoryTokenStore();
            _tokens.Set(_account, Sentinel);
            _session = new HostingSession(BaseUrl, _tokens, _transport, _prefix);
        }

        [TearDown]
        public void TearDown()
        {
            EditorPrefs.DeleteKey(TenantKey());
            EditorPrefs.DeleteKey(StackKey());
        }

        [Test]
        public void Request_CarriesStoredTokenOnlyInAuthorizationHeader()
        {
            _transport.Enqueue(200, "{\"items\":[" + TenantJson + "],\"next_cursor\":null}");

            TenantPage page = Wait(_session.ListTenantsAsync());

            Assert.AreEqual(1, page.Items.Count);
            Assert.AreEqual(1, _transport.Requests.Count);
            RecordedRequest request = _transport.Requests[0];
            Assert.AreEqual("GET", request.Method);
            Assert.AreEqual("Bearer " + Sentinel, request.Header("Authorization"));
            AssertTokenAbsentExceptAuthorization(request);
        }

        [Test]
        public void NoStoredToken_SendsNoAuthorizationHeader()
        {
            _tokens.Delete(_account);
            _transport.Enqueue(200, "{\"items\":[],\"next_cursor\":null}");

            Wait(_session.ListTenantsAsync());

            Assert.IsFalse(_session.HasToken);
            Assert.IsNull(_transport.Requests[0].Header("Authorization"));
        }

        [Test]
        public void CreateBuild_SendsPostWithIdempotencyKeyAndNoTokenInUrlOrBody()
        {
            _session.SelectedTenantId = "ten_1";
            _transport.Enqueue(202, OperationJson("op_1", "build", "queued"));

            CreateBuildResponse response = Wait(_session.CreateBuildAsync("main"));

            Assert.AreEqual("op_1", response.Body.Id);
            RecordedRequest request = _transport.Requests[0];
            Assert.AreEqual("POST", request.Method);
            StringAssert.EndsWith("/tenants/ten_1/builds", request.Url);
            Assert.IsFalse(string.IsNullOrWhiteSpace(request.Header("Idempotency-Key")));
            Assert.AreEqual("Bearer " + Sentinel, request.Header("Authorization"));
            StringAssert.Contains("\"ref\":\"main\"", request.Body);
            StringAssert.DoesNotContain("commit_sha", request.Body);
            AssertTokenAbsentExceptAuthorization(request);
        }

        [Test]
        public void CreateBuild_SendsCommitShaForAHexadecimalCommit()
        {
            _session.SelectedTenantId = "ten_1";
            _transport.Enqueue(202, OperationJson("op_1", "build", "queued"));
            string sha = new string('a', 40);

            Wait(_session.CreateBuildAsync(sha));

            StringAssert.Contains("\"commit_sha\":\"" + sha + "\"", _transport.Requests[0].Body);
            StringAssert.DoesNotContain("\"ref\"", _transport.Requests[0].Body);
        }

        [Test]
        public void CreateBuild_WithoutSelectedTenant_ThrowsBeforeAnyRequest()
        {
            Assert.Throws<InvalidOperationException>(() => _session.CreateBuildAsync("main"));
            Assert.AreEqual(0, _transport.Requests.Count);
        }

        [Test]
        public void Selection_PersistsIdsOnly()
        {
            _session.SelectedTenantId = "ten_1";
            _session.SelectedStackId = "stk_1";

            Assert.AreEqual("ten_1", EditorPrefs.GetString(TenantKey(), string.Empty));
            Assert.AreEqual("stk_1", EditorPrefs.GetString(StackKey(), string.Empty));
            var other = new HostingSession(BaseUrl, _tokens, _transport, _prefix);
            Assert.AreEqual("ten_1", other.SelectedTenantId);
            Assert.AreEqual("stk_1", other.SelectedStackId);
            StringAssert.DoesNotContain(Sentinel, EditorPrefs.GetString(TenantKey(), string.Empty));
            StringAssert.DoesNotContain(Sentinel, EditorPrefs.GetString(StackKey(), string.Empty));
        }

        [Test]
        public void Selection_ChangingTenantClearsStack_AndClearSelectionDeletesKeys()
        {
            _session.SelectedTenantId = "ten_1";
            _session.SelectedStackId = "stk_1";

            _session.SelectedTenantId = "ten_1";
            Assert.AreEqual("stk_1", _session.SelectedStackId);

            _session.SelectedTenantId = "ten_2";
            Assert.IsNull(_session.SelectedStackId);
            Assert.IsFalse(EditorPrefs.HasKey(StackKey()));

            _session.ClearSelection();
            Assert.IsNull(_session.SelectedTenantId);
            Assert.IsFalse(EditorPrefs.HasKey(TenantKey()));
        }

        [Test]
        public void NotFoundProblem_SurfacesAsHostingApiException()
        {
            _session.SelectedTenantId = "ten_missing";
            _transport.Enqueue(404,
                "{\"type\":\"about:blank\",\"title\":\"Not Found\",\"status\":404,\"detail\":\"tenant does not exist\"}",
                "application/problem+json");

            var error = Assert.Throws<HostingApiException>(() => Wait(_session.GetBuildAsync("bld_1")));

            Assert.AreEqual(404, error!.StatusCode);
            Assert.IsNotNull(error.Problem);
            Assert.AreEqual("Not Found", error.Problem!.Title);
            StringAssert.DoesNotContain(Sentinel, error.Message);
        }

        [Test]
        public void WaitForOperation_ReturnsOnTerminalState()
        {
            _transport.Enqueue(200, OperationJson("op_1", "build", "queued"));
            _transport.Enqueue(200, OperationJson("op_1", "build", "running"));
            _transport.Enqueue(200, OperationJson("op_1", "build", "succeeded"));
            _transport.Enqueue(200, OperationJson("op_1", "build", "failed"));

            Operation operation = Wait(_session.WaitForOperationAsync("op_1", TimeSpan.Zero, TimeSpan.FromSeconds(30)));

            Assert.AreEqual(OperationStatusKind.Succeeded, operation.Status.Kind);
            Assert.AreEqual(3, _transport.Requests.Count);
            StringAssert.EndsWith("/operations/op_1", _transport.Requests[2].Url);
        }

        [Test]
        public void RefreshStatus_WithoutSelection_ReturnsEmptySnapshotWithoutRequests()
        {
            HostingStatus status = Wait(_session.RefreshStatusAsync());

            Assert.IsNull(status.Tenant);
            Assert.IsNull(status.SelectedStack);
            Assert.IsNull(status.StackHealth);
            Assert.IsNull(status.DeployedGameLogic);
            Assert.IsNull(status.Repository);
            Assert.AreEqual(0, status.Stacks.Count);
            Assert.AreEqual(0, _transport.Requests.Count);
        }

        [Test]
        public void RefreshStatus_WithTenantOnly_ReadsTenantStacksAndTreatsMissingRepositoryAsNull()
        {
            _session.SelectedTenantId = "ten_1";
            _transport.Enqueue(200, TenantJson);
            _transport.Enqueue(200, EmptyStackPageJson);
            _transport.Enqueue(404, "{\"title\":\"Not Found\",\"status\":404}", "application/problem+json");

            HostingStatus status = Wait(_session.RefreshStatusAsync());

            Assert.AreEqual("ten_1", status.Tenant!.Id);
            Assert.AreEqual(0, status.Stacks.Count);
            Assert.IsNull(status.SelectedStack);
            Assert.IsNull(status.Repository);
            Assert.AreEqual(3, _transport.Requests.Count);
        }

        [Test]
        public void ToString_RedactsToken()
        {
            StringAssert.DoesNotContain(Sentinel, _session.ToString());
            StringAssert.DoesNotContain(Sentinel, _session.Client.ToString() ?? string.Empty);
            Assert.IsTrue(_session.HasToken);
        }

        [Test]
        public void Token_IsReadOnceAndCachedForTheSession()
        {
            var store = new CountingTokenStore();
            store.Set(_account, Sentinel);
            var session = new HostingSession(BaseUrl, store, _transport, _prefix);
            _transport.Enqueue(200, TenantPageJson);
            _transport.Enqueue(200, TenantPageJson);

            Wait(session.ListTenantsAsync());
            Wait(session.ListTenantsAsync());

            Assert.AreEqual(1, store.Reads);
            Assert.AreEqual("Bearer " + Sentinel, _transport.Requests[1].Header("Authorization"));
        }

        [Test]
        public void Unauthorized_DropsTheCachedToken()
        {
            var store = new CountingTokenStore();
            store.Set(_account, Sentinel);
            var session = new HostingSession(BaseUrl, store, _transport, _prefix);
            _transport.Enqueue(401, "{\"title\":\"Unauthorized\",\"status\":401}", "application/problem+json");
            _transport.Enqueue(200, TenantPageJson);

            var error = Assert.Throws<HostingApiException>(() => Wait(session.ListTenantsAsync()));
            Assert.AreEqual(401, error!.StatusCode);
            store.Set(_account, OtherToken);
            Wait(session.ListTenantsAsync());

            Assert.AreEqual(2, store.Reads);
            Assert.AreEqual("Bearer " + OtherToken, _transport.Requests[1].Header("Authorization"));
        }

        [Test]
        public void SetTokenAndDeleteToken_UpdateTheStoreAndDropTheCachedToken()
        {
            _transport.Enqueue(200, TenantPageJson);
            _transport.Enqueue(200, TenantPageJson);
            _transport.Enqueue(200, TenantPageJson);

            Wait(_session.ListTenantsAsync());
            _session.SetToken(OtherToken);
            Wait(_session.ListTenantsAsync());
            Assert.IsTrue(_session.DeleteToken());
            Wait(_session.ListTenantsAsync());

            Assert.AreEqual("Bearer " + Sentinel, _transport.Requests[0].Header("Authorization"));
            Assert.AreEqual("Bearer " + OtherToken, _transport.Requests[1].Header("Authorization"));
            Assert.IsNull(_transport.Requests[2].Header("Authorization"));
            Assert.IsFalse(_session.HasToken);
            Assert.IsFalse(_tokens.TryGet(_account, out _));
        }

        [Test]
        public void InvalidateToken_MakesTheNextRequestReadTheStoreAgain()
        {
            var store = new CountingTokenStore();
            store.Set(_account, Sentinel);
            var session = new HostingSession(BaseUrl, store, _transport, _prefix);
            _transport.Enqueue(200, TenantPageJson);
            _transport.Enqueue(200, TenantPageJson);

            Wait(session.ListTenantsAsync());
            store.Set(_account, OtherToken);
            session.InvalidateToken();
            Wait(session.ListTenantsAsync());

            Assert.AreEqual(2, store.Reads);
            Assert.AreEqual("Bearer " + OtherToken, _transport.Requests[1].Header("Authorization"));
        }

        [UnityTest]
        public IEnumerator TokenRead_StartedOnTheThreadPool_RunsOnTheMainThread()
        {
            var store = new MainThreadTokenStore();
            store.Set(_account, Sentinel);
            var session = new HostingSession(BaseUrl, store, _transport, _prefix);
            _transport.CompleteOnThreadPool = true;
            _transport.Enqueue(200, TenantPageJson);

            Task<TenantPage> task = Task.Run(() => session.ListTenantsAsync());
            DateTime deadline = DateTime.UtcNow.AddSeconds(TaskTimeoutSeconds);
            while (!IsDone(task, deadline)) yield return null;

            task.GetAwaiter().GetResult();
            Assert.AreEqual(0, store.OffMainThreadReads);
            Assert.AreEqual(1, store.Reads);
            Assert.AreEqual("Bearer " + Sentinel, _transport.Requests[0].Header("Authorization"));
        }

        [UnityTest]
        public IEnumerator Retry_After503_OnTheThreadPool_UsesTheCachedToken()
        {
            var store = new MainThreadTokenStore();
            store.Set(_account, Sentinel);
            var session = new HostingSession(BaseUrl, store, _transport, _prefix);
            _transport.CompleteOnThreadPool = true;
            _transport.Enqueue(503, "{\"title\":\"Service Unavailable\",\"status\":503}", "application/problem+json");
            _transport.Enqueue(200, TenantPageJson);

            Task<TenantPage> task = session.ListTenantsAsync();
            DateTime deadline = DateTime.UtcNow.AddSeconds(TaskTimeoutSeconds);
            while (!IsDone(task, deadline)) yield return null;

            task.GetAwaiter().GetResult();
            Assert.AreEqual(2, _transport.Requests.Count);
            Assert.AreEqual(0, store.OffMainThreadReads);
            Assert.AreEqual(1, store.Reads);
            Assert.AreEqual("Bearer " + Sentinel, _transport.Requests[1].Header("Authorization"));
        }

        [UnityTest]
        public IEnumerator Retry_After503_WithAnInvalidatedToken_ReadsTheStoreOnTheMainThread()
        {
            var store = new MainThreadTokenStore();
            store.Set(_account, Sentinel);
            var session = new HostingSession(BaseUrl, store, _transport, _prefix);
            _transport.CompleteOnThreadPool = true;
            _transport.OnSend = count => { if (count == 1) session.InvalidateToken(); };
            _transport.Enqueue(503, "{\"title\":\"Service Unavailable\",\"status\":503}", "application/problem+json");
            _transport.Enqueue(200, TenantPageJson);

            Task<TenantPage> task = session.ListTenantsAsync();
            DateTime deadline = DateTime.UtcNow.AddSeconds(TaskTimeoutSeconds);
            while (!IsDone(task, deadline)) yield return null;

            task.GetAwaiter().GetResult();
            Assert.AreEqual(2, _transport.Requests.Count);
            Assert.AreEqual(0, store.OffMainThreadReads);
            Assert.AreEqual(2, store.Reads);
            Assert.AreEqual("Bearer " + Sentinel, _transport.Requests[1].Header("Authorization"));
        }

        [UnityTest]
        public IEnumerator WaitForOperation_WithAPollInterval_ReadsTheTokenOnTheMainThread()
        {
            var store = new MainThreadTokenStore();
            store.Set(_account, Sentinel);
            var session = new HostingSession(BaseUrl, store, _transport, _prefix);
            _transport.CompleteOnThreadPool = true;
            _transport.Enqueue(200, OperationJson("op_1", "build", "queued"));
            _transport.Enqueue(200, OperationJson("op_1", "build", "running"));
            _transport.Enqueue(200, OperationJson("op_1", "build", "succeeded"));

            Task<Operation> task = session.WaitForOperationAsync("op_1", TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(15));
            DateTime deadline = DateTime.UtcNow.AddSeconds(TaskTimeoutSeconds);
            while (!IsDone(task, deadline)) yield return null;

            Operation operation = task.GetAwaiter().GetResult();
            Assert.AreEqual(OperationStatusKind.Succeeded, operation.Status.Kind);
            Assert.AreEqual(3, _transport.Requests.Count);
            Assert.AreEqual(0, store.OffMainThreadReads);
            Assert.AreEqual(1, store.Reads);
            Assert.AreEqual("Bearer " + Sentinel, _transport.Requests[2].Header("Authorization"));
        }

        private static string OperationJson(string id, string kind, string status) =>
            "{\"id\":\"" + id + "\",\"tenant_id\":\"ten_1\",\"kind\":\"" + kind + "\",\"status\":\"" + status + "\"," +
            "\"stack_id\":null,\"build_id\":\"bld_1\",\"release_id\":null," +
            "\"created_at\":\"2026-01-01T00:00:00Z\",\"updated_at\":\"2026-01-01T00:00:00Z\",\"error\":null}";

        private string TenantKey() => _prefix + _account + ".TenantId";

        private string StackKey() => _prefix + _account + ".StackId";

        private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

        private static bool IsDone(Task task, DateTime deadline)
        {
            if (task.IsCompleted) return true;
            if (DateTime.UtcNow > deadline) Assert.Fail("The session task did not complete in time.");
            return false;
        }

        private static void Wait(Task task) => task.GetAwaiter().GetResult();

        private static void AssertTokenAbsentExceptAuthorization(RecordedRequest request)
        {
            StringAssert.DoesNotContain(Sentinel, request.Url);
            StringAssert.DoesNotContain(Sentinel, request.Body);
            foreach (KeyValuePair<string, string> header in request.Headers)
            {
                if (string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase)) continue;
                StringAssert.DoesNotContain(Sentinel, header.Value, "header " + header.Key);
            }
        }

        private sealed class RecordedRequest
        {
            public RecordedRequest(HostingHttpRequest request)
            {
                Method = request.Method;
                Url = request.Url.AbsoluteUri;
                Headers = new List<KeyValuePair<string, string>>(request.Headers);
                byte[]? body = request.Body;
                Body = body == null ? string.Empty : Encoding.UTF8.GetString(body);
            }

            public string Method { get; }
            public string Url { get; }
            public List<KeyValuePair<string, string>> Headers { get; }
            public string Body { get; }

            public string? Header(string name)
            {
                foreach (KeyValuePair<string, string> header in Headers)
                {
                    if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)) return header.Value;
                }
                return null;
            }
        }

        // Thread-safe: in the thread-pool mode a retry or a poll calls SendAsync from a pool thread.
        private sealed class FakeTransport : IHostingHttpTransport
        {
            private readonly object _gate = new object();
            private readonly Queue<HostingHttpResponse> _responses = new Queue<HostingHttpResponse>();
            private readonly List<RecordedRequest> _requests = new List<RecordedRequest>();

            /// <summary>When true, every response completes later on the thread pool, like a real network.</summary>
            public bool CompleteOnThreadPool { get; set; }

            /// <summary>Called after a request is recorded, with the number of requests so far.</summary>
            public Action<int>? OnSend { get; set; }

            public List<RecordedRequest> Requests
            {
                get { lock (_gate) return new List<RecordedRequest>(_requests); }
            }

            public void Enqueue(int status, string body, string contentType = "application/json")
            {
                var headers = new[] { new KeyValuePair<string, string>("Content-Type", contentType) };
                lock (_gate) _responses.Enqueue(new HostingHttpResponse(status, headers, Encoding.UTF8.GetBytes(body)));
            }

            public Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
            {
                HostingHttpResponse response;
                int count;
                lock (_gate)
                {
                    _requests.Add(new RecordedRequest(request));
                    count = _requests.Count;
                    if (_responses.Count == 0) throw new InvalidOperationException("The fake transport has no queued response.");
                    response = _responses.Dequeue();
                }
                OnSend?.Invoke(count);
                if (!CompleteOnThreadPool) return Task.FromResult(response);
                return Task.Run(async () =>
                {
                    await Task.Delay(5).ConfigureAwait(false);
                    return response;
                });
            }
        }

        // Fails like EditorPrefs off the main thread: counts the call and throws.
        private sealed class MainThreadTokenStore : ITokenStore
        {
            private readonly int _mainThreadId = Environment.CurrentManagedThreadId;
            private readonly InMemoryTokenStore _inner = new InMemoryTokenStore();
            private int _reads;
            private int _offMainThreadReads;

            public string BackendName => "main-thread memory";

            public int Reads => Volatile.Read(ref _reads);

            public int OffMainThreadReads => Volatile.Read(ref _offMainThreadReads);

            public bool TryGet(string account, out string? token)
            {
                if (Environment.CurrentManagedThreadId != _mainThreadId)
                {
                    Interlocked.Increment(ref _offMainThreadReads);
                    throw new InvalidOperationException("The token store was called off the main thread.");
                }
                Interlocked.Increment(ref _reads);
                return _inner.TryGet(account, out token);
            }

            public void Set(string account, string token) => _inner.Set(account, token);

            public bool Delete(string account) => _inner.Delete(account);
        }

        private sealed class CountingTokenStore : ITokenStore
        {
            private readonly InMemoryTokenStore _inner = new InMemoryTokenStore();

            public string BackendName => "counting memory";

            public int Reads { get; private set; }

            public bool TryGet(string account, out string? token)
            {
                Reads++;
                return _inner.TryGet(account, out token);
            }

            public void Set(string account, string token) => _inner.Set(account, token);

            public bool Delete(string account) => _inner.Delete(account);
        }

        private sealed class InMemoryTokenStore : ITokenStore
        {
            private readonly Dictionary<string, string> _tokens = new Dictionary<string, string>(StringComparer.Ordinal);

            public string BackendName => "memory";

            public bool TryGet(string account, out string? token)
            {
                bool found = _tokens.TryGetValue(account, out string? value);
                token = found ? value : null;
                return found;
            }

            public void Set(string account, string token) => _tokens[account] = token;

            public bool Delete(string account) => _tokens.Remove(account);
        }
    }
}
