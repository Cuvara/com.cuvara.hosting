#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cuvara.Hosting;
using Cuvara.Hosting.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Cuvara.Hosting.Tests.Editor
{
    /// <summary>
    /// EditMode tests of the Cuvara Hosting window. The window runs on the test seams
    /// (<c>TokenStoreFactory</c>, <c>TransportFactory</c>, <c>ConfirmHandler</c>), so no OS keychain, no network
    /// and no modal dialog is touched. The API base URL is a loopback address with an unused port, so the
    /// selection keys of a real mock are never changed.
    /// </summary>
    public sealed class HostingWindowTests
    {
        // A token with no run of hexadecimal digits, so the substring scan has no false positive in GUIDs.
        private const string Sentinel = "hpt_tok_TESTSENTINEL_Zq7xK2mV9wRb";
        private const string SentinelLastFour = "9wRb";
        private const string SeedToken = "hpt_tok_SEEDTOKEN_Lm4pQ8sT1vXd";
        private const string BaseUrlText = "http://127.0.0.1:59871/";
        private const int MaxFrames = 300;
        private const int ForbiddenRunLength = 5;

        private static readonly string[] NamedElements =
        {
            "cuvara-hosting-content",
            "cuvara-hosting-busy",
            "cuvara-hosting-busy-label",
            "cuvara-hosting-busy-stop",
            "cuvara-hosting-error",
            "cuvara-hosting-info",
            "cuvara-hosting-token-field",
            "cuvara-hosting-token-save",
            "cuvara-hosting-token-clear",
            "cuvara-hosting-token-status",
            "cuvara-hosting-token-hint",
            "cuvara-hosting-tenant",
            "cuvara-hosting-tenant-status",
            "cuvara-hosting-stack",
            "cuvara-hosting-stack-status",
            "cuvara-hosting-stack-health",
            "cuvara-hosting-deployed",
            "cuvara-hosting-refresh",
            "cuvara-hosting-repo-name",
            "cuvara-hosting-repo-installation",
            "cuvara-hosting-repo-connect",
            "cuvara-hosting-repo-disconnect",
            "cuvara-hosting-repo-status",
            "cuvara-hosting-build-ref",
            "cuvara-hosting-build-start",
            "cuvara-hosting-builds",
            "cuvara-hosting-release-selected",
            "cuvara-hosting-release-create",
            "cuvara-hosting-rollback",
            "cuvara-hosting-releases",
            "cuvara-hosting-profile-path",
            "cuvara-hosting-profile-browse",
            "cuvara-hosting-profile-keyref",
            "cuvara-hosting-profile-write",
            "cuvara-hosting-profile-result",
            "cuvara-hosting-base-url",
            "cuvara-hosting-base-url-hint",
            "cuvara-hosting-section-token",
            "cuvara-hosting-section-tenant",
            "cuvara-hosting-section-stack",
            "cuvara-hosting-section-repo",
            "cuvara-hosting-section-build",
            "cuvara-hosting-section-release",
            "cuvara-hosting-section-profile",
            "cuvara-hosting-section-advanced",
        };

        private string _account = string.Empty;
        private bool _hadBaseUrlPref;
        private string _savedBaseUrlPref = string.Empty;
        private RecordingTokenStore _store = null!;
        private RecordingTransport _transport = null!;
        private HostingWindow? _window;

        [SetUp]
        public void SetUp()
        {
            if (EditorWindow.HasOpenInstances<HostingWindow>())
            {
                EditorWindow.GetWindow<HostingWindow>().Close();
            }

            _account = TokenStores.AccountFor(new Uri(BaseUrlText));
            _hadBaseUrlPref = EditorPrefs.HasKey(HostingWindow.BaseUrlPrefKey);
            _savedBaseUrlPref = EditorPrefs.GetString(HostingWindow.BaseUrlPrefKey, string.Empty);
            EditorPrefs.SetString(HostingWindow.BaseUrlPrefKey, BaseUrlText);
            DeleteSelectionKeys();

            _store = new RecordingTokenStore();
            _transport = new RecordingTransport();
            HostingWindow.TokenStoreFactory = () => _store;
            HostingWindow.TransportFactory = () => _transport;
            HostingWindow.ConfirmHandler = null;
        }

        [TearDown]
        public void TearDown()
        {
            if (_window != null)
            {
                _window.Close();
                _window = null;
            }

            HostingWindow.TokenStoreFactory = null;
            HostingWindow.TransportFactory = null;
            HostingWindow.ConfirmHandler = null;

            if (_hadBaseUrlPref) EditorPrefs.SetString(HostingWindow.BaseUrlPrefKey, _savedBaseUrlPref);
            else EditorPrefs.DeleteKey(HostingWindow.BaseUrlPrefKey);
            DeleteSelectionKeys();
        }

        // ---------------------------------------------------------------- open and bind

        [UnityTest]
        public IEnumerator Open_LoadsTheUxmlAndBindsTheNamedElements()
        {
            _window = HostingWindow.OpenWindow();
            int frames = 0;
            while (!IsBound(_window) && frames++ < MaxFrames) yield return null;
            if (!IsBound(_window)) _window.CreateGUI();

            VisualElement root = _window.rootVisualElement;
            Assert.AreEqual("Cuvara Hosting", _window.titleContent.text);
            foreach (string name in NamedElements)
            {
                Assert.IsNotNull(root.Q(name), "UXML element " + name + " is missing");
            }

            // The elements are bound to their types and to the window state.
            TextField tokenField = Find<TextField>(root, "cuvara-hosting-token-field");
            Assert.IsTrue(tokenField.isPasswordField, "The token field must be a password field.");
            Assert.AreEqual(BaseUrlText, Find<TextField>(root, "cuvara-hosting-base-url").value);
            Assert.AreEqual(HostingWindow.DefaultProfilePath, Find<TextField>(root, "cuvara-hosting-profile-path").value);
            Assert.IsFalse(Find<Foldout>(root, "cuvara-hosting-section-advanced").value, "Advanced starts collapsed.");
            Assert.IsNotNull(Find<DropdownField>(root, "cuvara-hosting-tenant"));
            Assert.IsNotNull(Find<DropdownField>(root, "cuvara-hosting-stack"));
            Assert.IsNotNull(Find<LongField>(root, "cuvara-hosting-repo-installation"));
            Assert.Greater(root.styleSheets.count, 0, "The USS file was not added to the window.");

            // A session was built for the override URL and the buttons follow the state: no token, no tenant.
            Assert.IsNotNull(_window.Session);
            Assert.AreEqual(new Uri(BaseUrlText), _window.Session!.BaseUrl);
            Assert.AreEqual("No token", Find<Label>(root, "cuvara-hosting-token-status").text);
            Assert.IsTrue(Find<Button>(root, "cuvara-hosting-token-save").enabledSelf);
            Assert.IsFalse(Find<Button>(root, "cuvara-hosting-token-clear").enabledSelf);
            Assert.IsFalse(Find<Button>(root, "cuvara-hosting-repo-connect").enabledSelf);
            Assert.IsFalse(Find<Button>(root, "cuvara-hosting-build-start").enabledSelf);
            Assert.IsFalse(Find<Button>(root, "cuvara-hosting-release-create").enabledSelf);
            Assert.IsFalse(Find<Button>(root, "cuvara-hosting-rollback").enabledSelf);
            Assert.IsFalse(Find<Button>(root, "cuvara-hosting-profile-write").enabledSelf);
        }

        [UnityTest]
        public IEnumerator Open_WithoutAToken_MakesNoNetworkCall()
        {
            _window = HostingWindow.OpenWindow();
            int frames = 0;
            while (!IsBound(_window) && frames++ < MaxFrames) yield return null;
            if (!IsBound(_window)) _window.CreateGUI();

            // Give a stray refresh time to start and finish.
            for (int i = 0; i < 10; i++) yield return null;

            Assert.IsFalse(_window.IsBusy);
            Assert.AreEqual(0, _transport.RequestCount, "Opening the window without a token must not call the API.");
            Assert.AreEqual(0, _store.SetCount);
        }

        // ---------------------------------------------------------------- save

        [UnityTest]
        public IEnumerator Save_StoresTheTokenThroughTheTokenStore_AndShowsOnlyTheLastFourCharacters()
        {
            _window = HostingWindow.OpenWindow();
            int frames = 0;
            while (!IsBound(_window) && frames++ < MaxFrames) yield return null;
            if (!IsBound(_window)) _window.CreateGUI();

            VisualElement root = _window.rootVisualElement;
            TextField tokenField = Find<TextField>(root, "cuvara-hosting-token-field");
            tokenField.value = Sentinel;
            Click(Find<Button>(root, "cuvara-hosting-token-save"));

            frames = 0;
            while (_window.IsBusy && frames++ < MaxFrames) yield return null;
            Assert.IsFalse(_window.IsBusy, "The refresh after Save did not finish.");

            Assert.AreEqual(1, _store.SetCount);
            Assert.IsTrue(_store.TryGet(_account, out string? stored));
            Assert.AreEqual(Sentinel, stored);
            Assert.AreEqual(string.Empty, tokenField.value, "The password field must be cleared by Save.");

            string status = Find<Label>(root, "cuvara-hosting-token-status").text;
            StringAssert.Contains(SentinelLastFour, status);
            AssertNoTokenText(status, "token status");
            Assert.IsTrue(Find<Button>(root, "cuvara-hosting-token-clear").enabledSelf, "Clear is enabled once a token is set.");
            Assert.GreaterOrEqual(_transport.RequestCount, 1, "Save starts a tenant refresh.");
        }

        [UnityTest]
        public IEnumerator Save_NeverPutsTheTokenInASerializedFieldOfTheWindow()
        {
            _window = HostingWindow.OpenWindow();
            int frames = 0;
            while (!IsBound(_window) && frames++ < MaxFrames) yield return null;
            if (!IsBound(_window)) _window.CreateGUI();

            VisualElement root = _window.rootVisualElement;
            Find<TextField>(root, "cuvara-hosting-token-field").value = Sentinel;
            Click(Find<Button>(root, "cuvara-hosting-token-save"));

            frames = 0;
            while (_window.IsBusy && frames++ < MaxFrames) yield return null;
            Assert.IsFalse(_window.IsBusy, "The refresh after Save did not finish.");
            Assert.IsTrue(_store.TryGet(_account, out string? stored), "Save did not reach the token store.");
            Assert.AreEqual(Sentinel, stored);

            // 1. Every serialized property of the window, with arrays, nested data and managed references.
            var serialized = new SerializedObject(_window);
            SerializedProperty property = serialized.GetIterator();
            int visited = 0;
            bool enterChildren = true;
            while (property.Next(enterChildren))
            {
                visited++;
                enterChildren = property.propertyType != SerializedPropertyType.String;
                if (property.propertyType == SerializedPropertyType.String)
                {
                    AssertNoTokenText(property.stringValue, "serialized property " + property.propertyPath);
                }
            }
            Assert.Greater(visited, 0, "The serialized object has no property; the scan proved nothing.");

            // 2. The Editor's own JSON of the window.
            AssertNoTokenText(EditorJsonUtility.ToJson(_window, true), "EditorJsonUtility.ToJson");

            // 3. Every instance field of the window class, any visibility.
            int fieldsScanned = 0;
            for (Type? type = _window.GetType(); type != null && type != typeof(EditorWindow); type = type.BaseType)
            {
                FieldInfo[] fields = type.GetFields(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                foreach (FieldInfo field in fields)
                {
                    fieldsScanned++;
                    AssertFieldValueHasNoToken(field.GetValue(_window), type.Name + "." + field.Name);
                }
            }
            Assert.Greater(fieldsScanned, 0, "No instance field was scanned.");

            // 4. Every text of the visible tree, including the password field.
            foreach (Label label in root.Query<Label>().ToList())
            {
                AssertNoTokenText(label.text, "label " + label.name);
            }
            foreach (TextField textField in root.Query<TextField>().ToList())
            {
                AssertNoTokenText(textField.value, "text field " + textField.name);
            }
        }

        [UnityTest]
        public IEnumerator Save_WithAnEmptyField_StoresNothingAndCallsNothing()
        {
            _window = HostingWindow.OpenWindow();
            int frames = 0;
            while (!IsBound(_window) && frames++ < MaxFrames) yield return null;
            if (!IsBound(_window)) _window.CreateGUI();

            VisualElement root = _window.rootVisualElement;
            Click(Find<Button>(root, "cuvara-hosting-token-save"));
            for (int i = 0; i < 5; i++) yield return null;

            Assert.AreEqual(0, _store.SetCount);
            Assert.IsFalse(_store.TryGet(_account, out _));
            Assert.AreEqual(0, _transport.RequestCount);
            Assert.AreEqual("No token", Find<Label>(root, "cuvara-hosting-token-status").text);
            Assert.IsFalse(string.IsNullOrEmpty(Find<Label>(root, "cuvara-hosting-error").text), "The window must tell the user to paste a token.");
        }

        // ---------------------------------------------------------------- clear

        [UnityTest]
        public IEnumerator Clear_AfterConfirm_RemovesTheTokenFromTheTokenStore()
        {
            _store.Set(_account, SeedToken);
            _store.ResetCounters();
            var dialogs = new List<string>();
            HostingWindow.ConfirmHandler = (title, message) =>
            {
                dialogs.Add(title + "|" + message);
                return true;
            };

            _window = HostingWindow.OpenWindow();
            int frames = 0;
            while (!IsBound(_window) && frames++ < MaxFrames) yield return null;
            if (!IsBound(_window)) _window.CreateGUI();

            // A stored token starts a refresh; the content is disabled while it runs, so wait for it.
            frames = 0;
            while (_window.IsBusy && frames++ < MaxFrames) yield return null;
            Assert.IsFalse(_window.IsBusy, "The refresh on open did not finish.");

            VisualElement root = _window.rootVisualElement;
            Button clear = Find<Button>(root, "cuvara-hosting-token-clear");
            Assert.IsTrue(clear.enabledSelf, "Clear must be enabled when a token is stored.");
            StringAssert.StartsWith("Token set", Find<Label>(root, "cuvara-hosting-token-status").text);

            Click(clear);

            Assert.AreEqual(1, dialogs.Count, "Clear asks for one confirmation.");
            StringAssert.Contains("Clear", dialogs[0]);
            StringAssert.DoesNotContain(SeedToken, dialogs[0]);
            Assert.IsFalse(_store.TryGet(_account, out _), "The token must be gone from the token store.");
            Assert.AreEqual(1, _store.DeleteCount);
            Assert.AreEqual("No token", Find<Label>(root, "cuvara-hosting-token-status").text);
            Assert.IsFalse(clear.enabledSelf);
            Assert.IsFalse(_window.Session!.HasToken);
        }

        [UnityTest]
        public IEnumerator Clear_WhenTheConfirmIsDeclined_KeepsTheToken()
        {
            _store.Set(_account, SeedToken);
            _store.ResetCounters();
            int asked = 0;
            HostingWindow.ConfirmHandler = (title, message) =>
            {
                asked++;
                return false;
            };

            _window = HostingWindow.OpenWindow();
            int frames = 0;
            while (!IsBound(_window) && frames++ < MaxFrames) yield return null;
            if (!IsBound(_window)) _window.CreateGUI();

            frames = 0;
            while (_window.IsBusy && frames++ < MaxFrames) yield return null;
            Assert.IsFalse(_window.IsBusy, "The refresh on open did not finish.");

            VisualElement root = _window.rootVisualElement;
            Click(Find<Button>(root, "cuvara-hosting-token-clear"));

            Assert.AreEqual(1, asked);
            Assert.AreEqual(0, _store.DeleteCount);
            Assert.IsTrue(_store.TryGet(_account, out string? stored));
            Assert.AreEqual(SeedToken, stored);
            Assert.IsTrue(_window.Session!.HasToken);
        }

        // ---------------------------------------------------------------- helpers

        private static bool IsBound(HostingWindow window) =>
            window.rootVisualElement.Q("cuvara-hosting-token-field") != null;

        private static T Find<T>(VisualElement root, string name) where T : VisualElement
        {
            T? element = root.Q<T>(name);
            Assert.IsNotNull(element, "UXML element " + name + " (" + typeof(T).Name + ") is missing");
            return element!;
        }

        // Dispatches a click to the button like a keyboard submit does. If the event is not routed to the
        // button's handlers, the registered click delegate is invoked by reflection.
        private static void Click(Button button)
        {
            bool fired = false;
            Action mark = () => fired = true;
            button.clicked += mark;
            try
            {
                using (NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = button;
                    button.SendEvent(submit);
                }
                if (!fired) InvokeClickDelegate(button);
            }
            finally
            {
                button.clicked -= mark;
            }
        }

        private static void InvokeClickDelegate(Button button)
        {
            Clickable? clickable = button.clickable;
            Assert.IsNotNull(clickable, "The button has no Clickable manipulator.");
            FieldInfo[] fields = typeof(Clickable).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (FieldInfo field in fields)
            {
                if (field.FieldType != typeof(Action)) continue;
                if (field.Name.IndexOf("clicked", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (field.GetValue(clickable) is Action action)
                {
                    action();
                    return;
                }
            }
            Assert.Fail("The click could not be dispatched to the button " + button.name + ".");
        }

        private void DeleteSelectionKeys()
        {
            EditorPrefs.DeleteKey(HostingSession.DefaultSelectionKeyPrefix + _account + ".TenantId");
            EditorPrefs.DeleteKey(HostingSession.DefaultSelectionKeyPrefix + _account + ".StackId");
        }

        // Fails when the text holds the token or any run of five or more of its characters.
        private static void AssertNoTokenText(string? text, string where)
        {
            if (string.IsNullOrEmpty(text)) return;
            StringAssert.DoesNotContain(Sentinel, text, where + " holds the token");
            for (int start = 0; start + ForbiddenRunLength <= Sentinel.Length; start++)
            {
                string run = Sentinel.Substring(start, ForbiddenRunLength);
                if (text!.IndexOf(run, StringComparison.Ordinal) >= 0)
                {
                    Assert.Fail(where + " holds a part of the token (\"" + run + "\" at " + start + ").");
                }
            }
        }

        private static void AssertFieldValueHasNoToken(object? value, string where)
        {
            if (value == null) return;
            if (value is string text)
            {
                AssertNoTokenText(text, where);
                return;
            }
            if (value is System.Collections.IDictionary dictionary)
            {
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                {
                    if (entry.Key is string key) AssertNoTokenText(key, where + " key");
                    if (entry.Value is string item) AssertNoTokenText(item, where + " value");
                }
                return;
            }
            if (value is IEnumerable items)
            {
                foreach (object? item in items)
                {
                    if (item is string itemText) AssertNoTokenText(itemText, where + " item");
                }
            }
        }

        // ---------------------------------------------------------------- fakes

        private sealed class RecordingTokenStore : ITokenStore
        {
            private readonly Dictionary<string, string> _tokens = new Dictionary<string, string>(StringComparer.Ordinal);

            public string BackendName => "test memory";

            public int SetCount { get; private set; }

            public int DeleteCount { get; private set; }

            public void ResetCounters()
            {
                SetCount = 0;
                DeleteCount = 0;
            }

            public bool TryGet(string account, out string? token)
            {
                bool found = _tokens.TryGetValue(account, out string? value);
                token = found ? value : null;
                return found;
            }

            public void Set(string account, string token)
            {
                SetCount++;
                _tokens[account] = token;
            }

            public bool Delete(string account)
            {
                DeleteCount++;
                return _tokens.Remove(account);
            }
        }

        // Answers every request with an empty page, so a refresh ends without a tenant.
        private sealed class RecordingTransport : IHostingHttpTransport
        {
            private int _requestCount;

            public int RequestCount => Volatile.Read(ref _requestCount);

            public Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
            {
                Interlocked.Increment(ref _requestCount);
                var headers = new[] { new KeyValuePair<string, string>("Content-Type", "application/json") };
                byte[] body = Encoding.UTF8.GetBytes("{\"items\":[],\"next_cursor\":null}");
                return Task.FromResult(new HostingHttpResponse(200, headers, body));
            }
        }
    }
}
