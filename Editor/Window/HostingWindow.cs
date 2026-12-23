#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Cuvara.Hosting.Models;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using HostBuild = Cuvara.Hosting.Models.Build;
using HostRelease = Cuvara.Hosting.Models.Release;
using HostStack = Cuvara.Hosting.Models.Stack;
using HostTenant = Cuvara.Hosting.Models.Tenant;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// The "Cuvara Hosting" Editor window: API token, tenant and stack status, repository connection,
    /// builds, releases, rollback and the connection profile writer, on top of <see cref="HostingSession"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The window keeps no serialized state. Every field is private and not serialized; the token is never
    /// kept in any field: <see cref="OnSaveTokenClicked"/> hands the typed value to the token store and clears
    /// the password field in the same call, before any await. Only the last four characters of a long token
    /// are kept (<c>_tokenSuffix</c>, <see cref="NonSerializedAttribute"/>) for the status line.
    /// </para>
    /// <para>
    /// Every call to the API is an async method started from a click, on the Unity main thread. The window
    /// never blocks on a task. A per-window <see cref="CancellationTokenSource"/> is cancelled in
    /// <c>OnDisable</c> and <c>OnDestroy</c>. Operations that return an operation id are awaited with
    /// <see cref="HostingSession.WaitForOperationAsync"/>. The UI is in <c>HostingWindow.uxml</c> and
    /// <c>HostingWindow.uss</c>; this file holds the lifecycle, the token, the tenant and stack pickers and
    /// the rendering. The actions are in <c>HostingWindow.Actions.cs</c>.
    /// </para>
    /// </remarks>
    public sealed partial class HostingWindow : EditorWindow
    {
        /// <summary>The EditorPrefs key of the base URL override. A URL is not a secret.</summary>
        internal const string BaseUrlPrefKey = "Cuvara.Hosting.BaseUrl";

        /// <summary>The base URL used when the override is empty.</summary>
        internal const string DefaultBaseUrl = "https://api.cuvara.com/";

        /// <summary>The default asset path of the connection profile.</summary>
        internal const string DefaultProfilePath = "Assets/CuvaraHosting/ConnectionProfile.asset";

        private const string WindowTitle = "Cuvara Hosting";
        private const string PackageUiFolder = "Packages/com.cuvara.hosting/Editor/Window/UI/";
        private const string UxmlFile = "HostingWindow.uxml";
        private const string UssFile = "HostingWindow.uss";
        private const int MaxPages = 5;
        private const int MaxRows = 20;
        private const int MinTokenLengthForSuffix = 12;
        private const int TokenSuffixLength = 4;

        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(10);

        /// <summary>Test seam: the token store the next window uses. Null means <see cref="TokenStores.CreateDefault"/>.</summary>
        internal static Func<ITokenStore>? TokenStoreFactory;

        /// <summary>Test seam: the HTTP transport the next session uses. Null means <see cref="UnityWebRequestHostingTransport"/>.</summary>
        internal static Func<IHostingHttpTransport>? TransportFactory;

        /// <summary>Test seam: answers a confirm dialog (title, message) without a modal. Null shows the Editor dialog.</summary>
        internal static Func<string, string, bool>? ConfirmHandler;

        [NonSerialized] private CancellationTokenSource? _lifetime;
        [NonSerialized] private CancellationTokenSource? _operationSource;
        [NonSerialized] private bool _busy;
        [NonSerialized] private bool _populating;
        [NonSerialized] private ITokenStore? _tokenStore;
        [NonSerialized] private HostingSession? _session;
        [NonSerialized] private Ui? _ui;

        // The last four characters of the token saved in this Editor session; null when unknown or too short.
        [NonSerialized] private string? _tokenSuffix;

        [NonSerialized] private readonly Dictionary<string, string> _tenantIdsByLabel = new Dictionary<string, string>(StringComparer.Ordinal);
        [NonSerialized] private readonly Dictionary<string, string> _stackIdsByLabel = new Dictionary<string, string>(StringComparer.Ordinal);
        [NonSerialized] private HostingStatus? _status;
        [NonSerialized] private RepositoryConnection? _repository;
        [NonSerialized] private List<HostBuild> _builds = new List<HostBuild>();
        [NonSerialized] private List<HostRelease> _releases = new List<HostRelease>();
        [NonSerialized] private string? _selectedBuildId;

        /// <summary>The session of the window; null when the base URL is not valid.</summary>
        internal HostingSession? Session => _session;

        /// <summary>True while an API operation started by a click is running.</summary>
        internal bool IsBusy => _busy;

        [MenuItem("Window/Cuvara/Hosting")]
        private static void Open()
        {
            OpenWindow();
        }

        internal static HostingWindow OpenWindow()
        {
            HostingWindow window = GetWindow<HostingWindow>(false, WindowTitle, true);
            window.minSize = new Vector2(420f, 480f);
            return window;
        }

        private void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle);
            if (_lifetime == null || _lifetime.IsCancellationRequested)
            {
                _lifetime = new CancellationTokenSource();
                _operationSource = null;
                _busy = false;
            }
        }

        private void OnDisable()
        {
            Shutdown();
        }

        private void OnDestroy()
        {
            Shutdown();
        }

        private void Shutdown()
        {
            try
            {
                _lifetime?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            _ui = null;
        }

        /// <summary>Builds the window from the UXML. Calling it again rebuilds the window.</summary>
        public void CreateGUI()
        {
            if (_lifetime == null || _lifetime.IsCancellationRequested)
            {
                _lifetime = new CancellationTokenSource();
                _operationSource = null;
                _busy = false;
            }

            VisualElement root = rootVisualElement;
            root.Clear();
            _ui = null;

            VisualTreeAsset? tree = LoadWindowAsset<VisualTreeAsset>(UxmlFile);
            if (tree == null)
            {
                root.Add(new Label("Cuvara Hosting: " + UxmlFile + " was not found next to the window script."));
                return;
            }
            StyleSheet? sheet = LoadWindowAsset<StyleSheet>(UssFile);
            tree.CloneTree(root);
            if (sheet != null) root.styleSheets.Add(sheet);

            Ui ui = new Ui(root);
            _ui = ui;
            BindUi(ui);
            RebuildSession();
            RenderAll();
            if (_session != null && _session.HasToken) StartRefresh();
        }

        private T? LoadWindowAsset<T>(string fileName) where T : UnityEngine.Object
        {
            T? asset = AssetDatabase.LoadAssetAtPath<T>(PackageUiFolder + fileName);
            if (asset != null) return asset;

            MonoScript? script = MonoScript.FromScriptableObject(this);
            string scriptPath = script != null ? AssetDatabase.GetAssetPath(script) : string.Empty;
            if (string.IsNullOrEmpty(scriptPath)) return null;
            string? folder = Path.GetDirectoryName(scriptPath);
            if (string.IsNullOrEmpty(folder)) return null;
            return AssetDatabase.LoadAssetAtPath<T>(folder!.Replace('\\', '/') + "/UI/" + fileName);
        }

        // ---------------------------------------------------------------- binding

        private void BindUi(Ui ui)
        {
            SetDisplay(ui.Busy, false);
            SetDisplay(ui.Error, false);
            SetDisplay(ui.Info, false);
            ui.Error.enableRichText = false;
            ui.Info.enableRichText = false;

            ui.TokenField.isPasswordField = true;
            ui.TokenField.maskChar = '*';
            ui.TokenSave.clicked += OnSaveTokenClicked;
            ui.TokenClear.clicked += OnClearTokenClicked;
            ui.BusyStop.clicked += OnStopWaitingClicked;
            ui.Refresh.clicked += OnRefreshClicked;
            ui.Tenant.RegisterValueChangedCallback(evt => OnTenantPicked(evt.newValue));
            ui.Stack.RegisterValueChangedCallback(evt => OnStackPicked(evt.newValue));
            ui.RepoConnect.clicked += OnConnectRepositoryClicked;
            ui.RepoDisconnect.clicked += OnDisconnectRepositoryClicked;
            ui.BuildStart.clicked += OnStartBuildClicked;
            ui.ReleaseCreate.clicked += OnCreateReleaseClicked;
            ui.Rollback.clicked += OnRollbackClicked;
            ui.ProfileBrowse.clicked += OnBrowseProfileClicked;
            ui.ProfileWrite.clicked += OnWriteProfileClicked;

            ui.ProfilePath.value = DefaultProfilePath;
            ui.BaseUrl.isDelayed = true;
            ui.BaseUrl.SetValueWithoutNotify(ReadStoredBaseUrl());
            ui.BaseUrl.RegisterValueChangedCallback(evt => OnBaseUrlChanged(evt.newValue));
            ui.BaseUrlHint.text = "An empty field uses " + DefaultBaseUrl + " The token is stored per API host and port, so the mock needs its own token.";
        }

        private static string ReadStoredBaseUrl()
        {
            string stored = EditorPrefs.GetString(BaseUrlPrefKey, string.Empty);
            return string.IsNullOrWhiteSpace(stored) ? DefaultBaseUrl : stored.Trim();
        }

        // ---------------------------------------------------------------- session

        private void RebuildSession()
        {
            CancelRunningOperation();
            _session = null;
            _tokenSuffix = null;
            Ui? ui = _ui;
            string text = ui != null ? ui.BaseUrl.value : ReadStoredBaseUrl();
            if (string.IsNullOrWhiteSpace(text)) text = DefaultBaseUrl;

            if (!TryParseBaseUrl(text, out Uri? baseUrl, out string? problem) || baseUrl == null)
            {
                ShowMessage(problem ?? "The API base URL is not valid.");
                return;
            }

            try
            {
                if (_tokenStore == null) _tokenStore = TokenStoreFactory?.Invoke() ?? TokenStores.CreateDefault();
                IHostingHttpTransport? transport = TransportFactory?.Invoke();
                _session = new HostingSession(baseUrl, _tokenStore, transport);
            }
            catch (Exception exception)
            {
                _session = null;
                ShowError(exception);
            }
        }

        internal static bool TryParseBaseUrl(string text, out Uri? baseUrl, out string? problem)
        {
            baseUrl = null;
            problem = null;
            if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri? parsed) || parsed == null)
            {
                problem = "The API base URL is not a valid absolute URL.";
                return false;
            }

            // A base URL without a trailing slash would drop its last path segment when a request path is added.
            string normalized = parsed.AbsoluteUri;
            if (!normalized.EndsWith("/", StringComparison.Ordinal)) normalized += "/";
            try
            {
                Uri candidate = new Uri(normalized);
                _ = new HostingClientOptions(candidate);
                baseUrl = candidate;
                return true;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is UriFormatException)
            {
                problem = "The API base URL must be HTTPS (HTTP is allowed on loopback only) and have no credentials, query or fragment.";
                return false;
            }
        }

        private void OnBaseUrlChanged(string? text)
        {
            Ui? ui = _ui;
            if (ui == null) return;
            string value = (text ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                EditorPrefs.DeleteKey(BaseUrlPrefKey);
                ui.BaseUrl.SetValueWithoutNotify(DefaultBaseUrl);
                value = DefaultBaseUrl;
            }
            else
            {
                if (!TryParseBaseUrl(value, out _, out string? problem))
                {
                    ShowMessage(problem ?? "The API base URL is not valid.");
                    return;
                }
                EditorPrefs.SetString(BaseUrlPrefKey, value);
            }

            ClearMessages();
            RebuildSession();
            ClearData();
            RenderAll();
            if (_session != null && _session.HasToken) StartRefresh();
        }

        // ---------------------------------------------------------------- token

        private void OnSaveTokenClicked()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            string typed = ui.TokenField.value ?? string.Empty;
            HostingSession? session = _session;
            bool saved = false;
            try
            {
                string token = typed.Trim();
                if (session == null)
                {
                    ShowMessage("The API base URL is not valid. Fix it under Advanced first.");
                    return;
                }
                if (token.Length == 0)
                {
                    ShowMessage("Paste an API token first.");
                    return;
                }
                session.SetToken(token);
                _tokenSuffix = token.Length >= MinTokenLengthForSuffix
                    ? token.Substring(token.Length - TokenSuffixLength)
                    : null;
                saved = true;
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
            finally
            {
                // The token leaves the window here, on every path, before anything is awaited.
                typed = string.Empty;
                ui.TokenField.value = string.Empty;
            }

            if (!saved || session == null) return;
            ClearMessages();
            RenderToken();
            UpdateButtonStates();
            StartRefresh();
        }

        private void OnClearTokenClicked()
        {
            HostingSession? session = _session;
            if (_ui == null || session == null) return;
            if (!Confirm("Clear API token", "Remove the stored API token for " + session.BaseUrl.Host + "?"))
            {
                return;
            }

            try
            {
                session.DeleteToken();
            }
            catch (Exception exception)
            {
                ShowError(exception);
                return;
            }

            _tokenSuffix = null;
            CancelRunningOperation();
            ClearMessages();
            ClearData();
            RenderAll();
        }

        private void RenderToken()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            HostingSession? session = _session;
            bool hasToken = session != null && session.HasToken;
            if (!hasToken)
            {
                ui.TokenStatus.text = "No token";
            }
            else if (_tokenSuffix != null)
            {
                ui.TokenStatus.text = "Token set (…" + _tokenSuffix + ")";
            }
            else
            {
                ui.TokenStatus.text = "Token set";
            }

            string backend = _tokenStore != null ? _tokenStore.BackendName : "unknown";
            ui.TokenHint.text = session != null
                ? "Stored in: " + backend + " for " + session.BaseUrl.Authority + ". The token is never written to the project."
                : string.Empty;
        }

        // ---------------------------------------------------------------- pickers

        private void OnTenantPicked(string? label)
        {
            HostingSession? session = _session;
            if (_populating || _ui == null || session == null || label == null) return;
            if (!_tenantIdsByLabel.TryGetValue(label, out string? tenantId)) return;

            session.SelectedTenantId = tenantId;
            ClearTenantData();
            RenderAll();
            StartRun("Loading tenant", LoadTenantDataAsync);
        }

        private void OnStackPicked(string? label)
        {
            HostingSession? session = _session;
            if (_populating || _ui == null || session == null || label == null) return;
            if (!_stackIdsByLabel.TryGetValue(label, out string? stackId)) return;

            session.SelectedStackId = stackId;
            _releases = new List<HostRelease>();
            RenderAll();
            StartRun("Loading stack", LoadTenantDataAsync);
        }

        private void PopulateDropdown(DropdownField dropdown, Dictionary<string, string> idsByLabel,
            List<KeyValuePair<string, string>> items, string? selectedId)
        {
            _populating = true;
            try
            {
                idsByLabel.Clear();
                var choices = new List<string>(items.Count);
                int selectedIndex = -1;
                for (int i = 0; i < items.Count; i++)
                {
                    string label = items[i].Value;
                    idsByLabel[label] = items[i].Key;
                    choices.Add(label);
                    if (selectedId != null && string.Equals(items[i].Key, selectedId, StringComparison.Ordinal))
                        selectedIndex = i;
                }
                dropdown.choices = choices;
                if (selectedIndex >= 0) dropdown.index = selectedIndex;
                else dropdown.SetValueWithoutNotify(string.Empty);
            }
            finally
            {
                _populating = false;
            }
        }

        // ---------------------------------------------------------------- rendering

        private void RenderAll()
        {
            RenderToken();
            RenderTenants();
            RenderStatus();
            RenderRepository();
            RenderBuilds();
            RenderReleases();
            UpdateButtonStates();
        }

        private void RenderTenants()
        {
            // The tenant list is filled by ApplyTenants; this only keeps the status line in step.
            Ui? ui = _ui;
            if (ui == null) return;
            HostTenant? tenant = _status?.Tenant;
            if (tenant == null)
            {
                ui.TenantStatus.text = _session != null && _session.HasToken
                    ? "No tenant selected"
                    : "Save an API token to load your tenants.";
                return;
            }
            int stackCount = _status != null ? _status.Stacks.Count : 0;
            ui.TenantStatus.text = tenant.DisplayName + " (" + tenant.Id + ") - created " + tenant.CreatedAt
                + " - " + stackCount + (stackCount == 1 ? " stack" : " stacks");
        }

        private void ApplyTenants(HostingSession session, List<HostTenant> tenants)
        {
            Ui? ui = _ui;
            if (ui == null) return;

            string? selected = session.SelectedTenantId;
            bool found = false;
            for (int i = 0; i < tenants.Count && !found; i++)
                found = string.Equals(tenants[i].Id, selected, StringComparison.Ordinal);
            if (!found)
            {
                selected = tenants.Count == 1 ? tenants[0].Id : null;
                session.SelectedTenantId = selected;
            }

            var items = new List<KeyValuePair<string, string>>(tenants.Count);
            for (int i = 0; i < tenants.Count; i++)
                items.Add(new KeyValuePair<string, string>(tenants[i].Id, tenants[i].DisplayName + " (" + tenants[i].Id + ")"));
            PopulateDropdown(ui.Tenant, _tenantIdsByLabel, items, selected);
        }

        private void RenderStatus()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            HostingStatus? status = _status;
            var stackItems = new List<KeyValuePair<string, string>>();
            string? selectedStackId = _session?.SelectedStackId;
            if (status != null)
            {
                for (int i = 0; i < status.Stacks.Count; i++)
                {
                    HostStack stack = status.Stacks[i];
                    stackItems.Add(new KeyValuePair<string, string>(stack.Id, stack.DisplayName + " (" + stack.Id + ")"));
                }
            }
            PopulateDropdown(ui.Stack, _stackIdsByLabel, stackItems, status?.SelectedStack != null ? selectedStackId : null);
            RenderTenants();

            HostStack? selected = status?.SelectedStack;
            if (selected == null)
            {
                ui.StackStatus.text = status != null && status.Stacks.Count == 0
                    ? "This tenant has no stacks yet."
                    : "No stack selected";
                ui.StackHealth.text = string.Empty;
                ui.Deployed.text = string.Empty;
                return;
            }

            ui.StackStatus.text = "Stack " + selected.DisplayName + " - type " + selected.Type.Value
                + " - status " + selected.Status.Value;

            StackHealth? health = status!.StackHealth;
            if (health != null)
            {
                var text = new StringBuilder("Health: ").Append(health.Status.Value);
                if (health.Services != null)
                {
                    text.Append(" (gateway ").Append(health.Services.Gateway.Value)
                        .Append(", nakama ").Append(health.Services.NakamaHttp.Value)
                        .Append(", game udp ").Append(health.Services.GameUdp.Value).Append(')');
                }
                if (!string.IsNullOrEmpty(health.CheckedAt)) text.Append(" - checked ").Append(health.CheckedAt);
                ui.StackHealth.text = text.ToString();
            }
            else
            {
                ui.StackHealth.text = "Health: " + selected.Health.Value;
            }

            DeployedGameLogic? deployed = status.DeployedGameLogic;
            ui.Deployed.text = deployed == null
                ? "Deployed game logic: none"
                : "Deployed game logic: build " + deployed.BuildId + " - SGL " + deployed.SglVersion
                    + " - commit " + ShortCommit(deployed.RepositoryCommit)
                    + " - engine " + deployed.EngineVersion + " - released " + deployed.ReleasedAt;
        }

        private void RenderRepository()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            RepositoryConnection? repository = _repository;
            if (repository == null)
            {
                ui.RepoStatus.text = _status?.Tenant != null ? "Not connected" : "Select a tenant to see its repository.";
                return;
            }
            ui.RepoStatus.text = "Connected: " + repository.Repository + " - installation " + repository.InstallationId
                + " - " + repository.Status.Value + " - game logic " + repository.SglPath + " - content " + repository.ContentPath;
            if (string.IsNullOrWhiteSpace(ui.RepoName.value)) ui.RepoName.SetValueWithoutNotify(repository.Repository);
            if (ui.RepoInstallation.value == 0L) ui.RepoInstallation.SetValueWithoutNotify(repository.InstallationId);
        }

        private void RenderBuilds()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            VisualElement container = ui.Builds;
            container.Clear();
            List<HostBuild> builds = _builds;
            for (int i = 0; i < builds.Count && i < MaxRows; i++)
            {
                HostBuild build = builds[i];
                var row = new VisualElement { userData = build.Id };
                row.AddToClassList("cuvara-hosting-row");
                if (string.Equals(build.Id, _selectedBuildId, StringComparison.Ordinal))
                    row.AddToClassList("cuvara-hosting-row--selected");

                row.Add(Cell(build.Id, false));
                row.Add(Cell(BuildLabel(build), true));
                row.Add(Chip(build.Status.Value));

                string buildId = build.Id;
                if (IsActive(build.Status))
                {
                    var cancel = new Button(() => OnCancelBuildClicked(buildId)) { text = "Cancel" };
                    cancel.AddToClassList("cuvara-hosting-row-button");
                    row.Add(cancel);
                }
                row.RegisterCallback<ClickEvent>(_ => SelectBuild(buildId));
                container.Add(row);
            }
            if (builds.Count == 0) container.Add(EmptyRow("No builds yet."));
            RenderSelectedBuild();
        }

        private void SelectBuild(string buildId)
        {
            Ui? ui = _ui;
            if (ui == null) return;
            _selectedBuildId = buildId;
            foreach (VisualElement row in ui.Builds.Children())
            {
                bool selected = row.userData is string id && string.Equals(id, buildId, StringComparison.Ordinal);
                row.EnableInClassList("cuvara-hosting-row--selected", selected);
            }
            RenderSelectedBuild();
            UpdateButtonStates();
        }

        private void RenderSelectedBuild()
        {
            Ui? ui = _ui;
            if (ui == null) return;
            HostBuild? build = FindBuild(_selectedBuildId);
            if (build == null)
            {
                ui.ReleaseSelected.text = "Select a succeeded build above to release it.";
                return;
            }
            ui.ReleaseSelected.text = build.Status.Kind == BuildStatusKind.Succeeded
                ? "Selected build: " + DescribeBuild(build.Id)
                : "Selected build " + build.Id + " is " + build.Status.Value + ". Only a succeeded build can be released.";
        }

        private void RenderReleases()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            VisualElement container = ui.Releases;
            container.Clear();
            string? currentBuildId = _status?.DeployedGameLogic?.BuildId;
            List<HostRelease> releases = SortedReleases();
            for (int i = 0; i < releases.Count && i < MaxRows; i++)
            {
                HostRelease release = releases[i];
                var row = new VisualElement { userData = release.Id };
                row.AddToClassList("cuvara-hosting-row");
                row.Add(Cell(release.Id, false));
                row.Add(Chip(release.Kind.Value));
                row.Add(Cell("build " + release.BuildId, true));
                row.Add(Chip(release.Status.Value));

                if (release.Status.Kind == ReleaseStatusKind.Succeeded
                    && !string.Equals(release.BuildId, currentBuildId, StringComparison.Ordinal))
                {
                    string targetBuildId = release.BuildId;
                    var rollbackTo = new Button(() => PromptRollback(targetBuildId)) { text = "Rollback to" };
                    rollbackTo.AddToClassList("cuvara-hosting-row-button");
                    row.Add(rollbackTo);
                }
                container.Add(row);
            }
            if (releases.Count == 0)
            {
                container.Add(EmptyRow(_session?.SelectedStackId == null ? "Select a stack to see its releases." : "No releases yet."));
            }
        }

        private void UpdateButtonStates()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            HostingSession? session = _session;
            bool hasSession = session != null;
            bool hasToken = hasSession && session!.HasToken;
            bool hasTenant = hasToken && session!.SelectedTenantId != null;
            bool hasStack = hasTenant && session!.SelectedStackId != null;
            HostBuild? selected = FindBuild(_selectedBuildId);

            ui.TokenSave.SetEnabled(hasSession);
            ui.TokenClear.SetEnabled(hasToken);
            ui.Refresh.SetEnabled(hasToken);
            ui.RepoConnect.SetEnabled(hasTenant);
            ui.RepoDisconnect.SetEnabled(hasTenant && _repository != null);
            ui.BuildStart.SetEnabled(hasTenant);
            ui.ReleaseCreate.SetEnabled(hasStack && selected != null && selected.Status.Kind == BuildStatusKind.Succeeded);
            ui.Rollback.SetEnabled(hasStack);
            ui.ProfileWrite.SetEnabled(hasStack);
        }

        private void ClearData()
        {
            _status = null;
            _repository = null;
            _builds = new List<HostBuild>();
            _releases = new List<HostRelease>();
            _selectedBuildId = null;
            Ui? ui = _ui;
            if (ui == null) return;
            PopulateDropdown(ui.Tenant, _tenantIdsByLabel, new List<KeyValuePair<string, string>>(), null);
            PopulateDropdown(ui.Stack, _stackIdsByLabel, new List<KeyValuePair<string, string>>(), null);
        }

        // Clears everything below the tenant picker, for example after another tenant was picked.
        private void ClearTenantData()
        {
            _status = null;
            _repository = null;
            _builds = new List<HostBuild>();
            _releases = new List<HostRelease>();
            _selectedBuildId = null;
            Ui? ui = _ui;
            if (ui == null) return;
            PopulateDropdown(ui.Stack, _stackIdsByLabel, new List<KeyValuePair<string, string>>(), null);
        }

        // ---------------------------------------------------------------- view helpers

        private static void SetDisplay(VisualElement element, bool visible)
        {
            element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static Label Cell(string text, bool grow)
        {
            var label = new Label(text) { enableRichText = false, tooltip = text };
            label.AddToClassList("cuvara-hosting-cell");
            if (grow) label.AddToClassList("cuvara-hosting-cell--grow");
            return label;
        }

        private static Label Chip(string text)
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList("cuvara-hosting-chip");
            switch (text)
            {
                case "succeeded":
                case "active":
                case "healthy":
                case "ok":
                    label.AddToClassList("cuvara-hosting-chip--ok");
                    break;
                case "failed":
                case "canceled":
                case "unhealthy":
                case "access_lost":
                case "degraded":
                    label.AddToClassList("cuvara-hosting-chip--bad");
                    break;
                case "queued":
                case "running":
                    label.AddToClassList("cuvara-hosting-chip--active");
                    break;
            }
            return label;
        }

        private static VisualElement EmptyRow(string text)
        {
            var row = new VisualElement();
            row.AddToClassList("cuvara-hosting-row");
            row.AddToClassList("cuvara-hosting-row--empty");
            row.Add(Cell(text, true));
            return row;
        }

        private static bool IsActive(BuildStatus status) =>
            status.Kind == BuildStatusKind.Queued || status.Kind == BuildStatusKind.Running;

        private static string ShortCommit(string? commit) =>
            string.IsNullOrEmpty(commit) ? "-" : commit!.Length > 12 ? commit.Substring(0, 12) : commit;

        private static string BuildLabel(HostBuild build)
        {
            string name = !string.IsNullOrEmpty(build.RepositoryRef) ? build.RepositoryRef! : string.Empty;
            string commit = ShortCommit(build.RepositoryCommit);
            return name.Length == 0 ? commit : name + " @ " + commit;
        }

        private HostBuild? FindBuild(string? buildId)
        {
            if (buildId == null) return null;
            for (int i = 0; i < _builds.Count; i++)
            {
                if (string.Equals(_builds[i].Id, buildId, StringComparison.Ordinal)) return _builds[i];
            }
            return null;
        }

        private string DescribeBuild(string buildId)
        {
            HostBuild? build = FindBuild(buildId);
            return build == null ? "build " + buildId : "build " + buildId + " (" + BuildLabel(build) + ")";
        }

        // Newest first. The timestamps are RFC 3339 UTC text, which sorts correctly as ordinal text.
        private List<HostRelease> SortedReleases()
        {
            var sorted = new List<HostRelease>(_releases);
            sorted.Sort((left, right) => string.CompareOrdinal(right.CreatedAt, left.CreatedAt));
            return sorted;
        }

        /// <summary>The nested view references, resolved once from the UXML. A missing element throws at open time.</summary>
        private sealed class Ui
        {
            public Ui(VisualElement root)
            {
                Content = Require<VisualElement>(root, "cuvara-hosting-content");
                Busy = Require<VisualElement>(root, "cuvara-hosting-busy");
                BusyLabel = Require<Label>(root, "cuvara-hosting-busy-label");
                BusyStop = Require<Button>(root, "cuvara-hosting-busy-stop");
                Error = Require<Label>(root, "cuvara-hosting-error");
                Info = Require<Label>(root, "cuvara-hosting-info");
                TokenField = Require<TextField>(root, "cuvara-hosting-token-field");
                TokenSave = Require<Button>(root, "cuvara-hosting-token-save");
                TokenClear = Require<Button>(root, "cuvara-hosting-token-clear");
                TokenStatus = Require<Label>(root, "cuvara-hosting-token-status");
                TokenHint = Require<Label>(root, "cuvara-hosting-token-hint");
                Tenant = Require<DropdownField>(root, "cuvara-hosting-tenant");
                TenantStatus = Require<Label>(root, "cuvara-hosting-tenant-status");
                Stack = Require<DropdownField>(root, "cuvara-hosting-stack");
                StackStatus = Require<Label>(root, "cuvara-hosting-stack-status");
                StackHealth = Require<Label>(root, "cuvara-hosting-stack-health");
                Deployed = Require<Label>(root, "cuvara-hosting-deployed");
                Refresh = Require<Button>(root, "cuvara-hosting-refresh");
                RepoName = Require<TextField>(root, "cuvara-hosting-repo-name");
                RepoInstallation = Require<LongField>(root, "cuvara-hosting-repo-installation");
                RepoConnect = Require<Button>(root, "cuvara-hosting-repo-connect");
                RepoDisconnect = Require<Button>(root, "cuvara-hosting-repo-disconnect");
                RepoStatus = Require<Label>(root, "cuvara-hosting-repo-status");
                BuildRef = Require<TextField>(root, "cuvara-hosting-build-ref");
                BuildStart = Require<Button>(root, "cuvara-hosting-build-start");
                Builds = Require<VisualElement>(root, "cuvara-hosting-builds");
                ReleaseSelected = Require<Label>(root, "cuvara-hosting-release-selected");
                ReleaseCreate = Require<Button>(root, "cuvara-hosting-release-create");
                Rollback = Require<Button>(root, "cuvara-hosting-rollback");
                Releases = Require<VisualElement>(root, "cuvara-hosting-releases");
                ProfilePath = Require<TextField>(root, "cuvara-hosting-profile-path");
                ProfileBrowse = Require<Button>(root, "cuvara-hosting-profile-browse");
                ProfileKeyRef = Require<TextField>(root, "cuvara-hosting-profile-keyref");
                ProfileWrite = Require<Button>(root, "cuvara-hosting-profile-write");
                ProfileResult = Require<Label>(root, "cuvara-hosting-profile-result");
                BaseUrl = Require<TextField>(root, "cuvara-hosting-base-url");
                BaseUrlHint = Require<Label>(root, "cuvara-hosting-base-url-hint");
            }

            public VisualElement Content { get; }
            public VisualElement Busy { get; }
            public Label BusyLabel { get; }
            public Button BusyStop { get; }
            public Label Error { get; }
            public Label Info { get; }
            public TextField TokenField { get; }
            public Button TokenSave { get; }
            public Button TokenClear { get; }
            public Label TokenStatus { get; }
            public Label TokenHint { get; }
            public DropdownField Tenant { get; }
            public Label TenantStatus { get; }
            public DropdownField Stack { get; }
            public Label StackStatus { get; }
            public Label StackHealth { get; }
            public Label Deployed { get; }
            public Button Refresh { get; }
            public TextField RepoName { get; }
            public LongField RepoInstallation { get; }
            public Button RepoConnect { get; }
            public Button RepoDisconnect { get; }
            public Label RepoStatus { get; }
            public TextField BuildRef { get; }
            public Button BuildStart { get; }
            public VisualElement Builds { get; }
            public Label ReleaseSelected { get; }
            public Button ReleaseCreate { get; }
            public Button Rollback { get; }
            public VisualElement Releases { get; }
            public TextField ProfilePath { get; }
            public Button ProfileBrowse { get; }
            public TextField ProfileKeyRef { get; }
            public Button ProfileWrite { get; }
            public Label ProfileResult { get; }
            public TextField BaseUrl { get; }
            public Label BaseUrlHint { get; }

            private static T Require<T>(VisualElement root, string name) where T : VisualElement
            {
                T? element = root.Q<T>(name);
                if (element == null)
                    throw new InvalidOperationException("HostingWindow.uxml has no " + typeof(T).Name + " named '" + name + "'.");
                return element;
            }
        }
    }
}
