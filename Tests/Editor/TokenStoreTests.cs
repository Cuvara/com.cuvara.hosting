#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Cuvara.Hosting.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Cuvara.Hosting.Tests.Editor
{
    /// <summary>
    /// EditMode tests of the token stores. Assertion messages never contain a token, so a
    /// failing test does not write the sentinel into test results.
    /// </summary>
    public sealed class TokenStoreTests
    {
        private const string KeychainTestsVariable = "CUVARA_HOSTING_KEYCHAIN_TESTS";

        private readonly List<(ITokenStore Store, string Account)> _cleanup = new List<(ITokenStore Store, string Account)>();
        private string _prefix = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _prefix = "Cuvara.Hosting.Tests." + Guid.NewGuid().ToString("N") + ".";
            _cleanup.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            foreach ((ITokenStore store, string account) in _cleanup)
            {
                try
                {
                    store.Delete(account);
                }
                catch (TokenStoreException)
                {
                    // Best effort: a backend failure must not hide the test result.
                }
            }

            _cleanup.Clear();
        }

        [Test]
        public void EditorPrefsFallback_RoundTrip()
        {
            var store = new EditorPrefsTokenStore(_prefix);
            string account = NewAccount(store);
            string first = NewSentinel();
            string second = NewSentinel();

            Assert.That(store.BackendName, Is.EqualTo("EditorPrefs"));
            Assert.That(store.TryGet(account, out string? missing), Is.False, "no token before Set");
            Assert.That(missing, Is.Null);

            store.Set(account, first);
            Assert.That(store.TryGet(account, out string? read), Is.True, "token after Set");
            Assert.That(string.Equals(read, first, StringComparison.Ordinal), Is.True, "read equals the stored token");

            store.Set(account, second);
            Assert.That(store.TryGet(account, out string? overwritten), Is.True, "token after overwrite");
            Assert.That(string.Equals(overwritten, second, StringComparison.Ordinal), Is.True, "overwrite replaces the token");

            Assert.That(store.Delete(account), Is.True, "Delete removes the token");
            Assert.That(store.TryGet(account, out string? deleted), Is.False, "no token after Delete");
            Assert.That(deleted, Is.Null);
            Assert.That(store.Delete(account), Is.False, "second Delete finds nothing");
        }

        [Test]
        public void EditorPrefsFallback_IsolatedPrefixDoesNotSeeOtherPrefix()
        {
            var store = new EditorPrefsTokenStore(_prefix);
            var other = new EditorPrefsTokenStore(_prefix + "other.");
            string account = NewAccount(store);
            _cleanup.Add((other, account));

            store.Set(account, NewSentinel());

            Assert.That(other.TryGet(account, out _), Is.False, "a different prefix is a different key");
        }

        [Test]
        public void EditorPrefsFallback_RejectsEmptyPrefix()
        {
            Assert.Throws<ArgumentException>(() => new EditorPrefsTokenStore(string.Empty));
            Assert.Throws<ArgumentException>(() => new EditorPrefsTokenStore(null!));
        }

        [Test]
        public void InvalidArguments_AreRejectedWithoutEchoingTheToken()
        {
            string sentinel = NewSentinel();
            foreach (ITokenStore store in StoresUnderTest())
            {
                string name = store.BackendName;
                AssertNoEcho(Assert.Throws<ArgumentException>(() => store.Set(string.Empty, sentinel)), sentinel, name);
                AssertNoEcho(Assert.Throws<ArgumentException>(() => store.Set(null!, sentinel)), sentinel, name);
                Assert.Throws<ArgumentException>(() => store.Set("api.example.com:443", string.Empty), name);
                Assert.Throws<ArgumentException>(() => store.Set("api.example.com:443", null!), name);
                Assert.Throws<ArgumentException>(() => store.TryGet(string.Empty, out _), name);
                Assert.Throws<ArgumentException>(() => store.TryGet(null!, out _), name);
                Assert.Throws<ArgumentException>(() => store.Delete(string.Empty), name);
                Assert.Throws<ArgumentException>(() => store.Delete(null!), name);
            }
        }

        [Test]
        public void HelperBackends_RejectUnsafeValuesWithoutEchoingTheToken()
        {
            string sentinel = NewSentinel();
            var mac = new MacKeychainTokenStore();
            var linux = new LinuxSecretToolTokenStore();

            // Validation runs before any helper process starts, so this is safe on every OS.
            AssertNoEcho(Assert.Throws<ArgumentException>(() => mac.Set("bad\"account", sentinel)), sentinel, "mac account");
            AssertNoEcho(Assert.Throws<ArgumentException>(() => mac.Set("bad account", sentinel)), sentinel, "mac space");
            AssertNoEcho(Assert.Throws<ArgumentException>(() => mac.Set("api.example.com:443", sentinel + "\"")), sentinel, "mac quote");
            AssertNoEcho(Assert.Throws<ArgumentException>(() => mac.Set("api.example.com:443", sentinel + "\n")), sentinel, "mac newline");
            AssertNoEcho(Assert.Throws<ArgumentException>(() => linux.Set("bad\naccount", sentinel)), sentinel, "linux account");
            AssertNoEcho(Assert.Throws<ArgumentException>(() => linux.Set("api.example.com:443", sentinel + "\n")), sentinel, "linux newline");
            Assert.Throws<ArgumentException>(() => mac.TryGet("bad'account", out _));
            Assert.Throws<ArgumentException>(() => linux.Delete("bad;account"));
        }

        [TestCase("https://API.Example.com/v1/", "api.example.com:443")]
        [TestCase("https://api.example.com", "api.example.com:443")]
        [TestCase("http://api.example.com/", "api.example.com:80")]
        [TestCase("HTTPS://Api.Example.COM:8443/base", "api.example.com:8443")]
        [TestCase("http://localhost:8080", "localhost:8080")]
        [TestCase("https://127.0.0.1:9443/", "127.0.0.1:9443")]
        public void AccountFor_NormalizesAuthority(string url, string expected)
        {
            Assert.That(TokenStores.AccountFor(new Uri(url)), Is.EqualTo(expected));
        }

        [Test]
        public void AccountFor_RejectsNullAndRelativeUrls()
        {
            Assert.Throws<ArgumentNullException>(() => TokenStores.AccountFor(null!));
            Assert.Throws<ArgumentException>(() => TokenStores.AccountFor(new Uri("/v1", UriKind.Relative)));
        }

        [Test]
        public void CreateDefault_ReturnsANamedBackend()
        {
            ITokenStore store = TokenStores.CreateDefault();
            Assert.That(store, Is.Not.Null);
            Assert.That(string.IsNullOrEmpty(store.BackendName), Is.False);
        }

        [Test]
        public void TokenNeverAppearsInUnityLog()
        {
            string sentinel = NewSentinel();
            var messages = new List<string>();
            void Capture(string condition, string stackTrace, LogType type)
            {
                lock (messages)
                {
                    messages.Add(condition);
                    messages.Add(stackTrace);
                }
            }

            Application.logMessageReceivedThreaded += Capture;
            try
            {
                TokenStores.CreateDefault();
                foreach (ITokenStore store in StoresUnderTest())
                {
                    string account = NewAccount(store);
                    store.Set(account, sentinel);
                    Assert.That(store.TryGet(account, out string? read), Is.True, store.BackendName);
                    Assert.That(string.Equals(read, sentinel, StringComparison.Ordinal), Is.True, store.BackendName);
                    Assert.That(store.Delete(account), Is.True, store.BackendName);
                    Assert.That(store.TryGet(account, out _), Is.False, store.BackendName);
                    Assert.Throws<ArgumentException>(() => store.Set(string.Empty, sentinel));
                }
            }
            finally
            {
                Application.logMessageReceivedThreaded -= Capture;
            }

            lock (messages)
            {
                foreach (string message in messages)
                {
                    Assert.That(message.Contains(sentinel), Is.False, "a log message contains the token");
                }
            }
        }

        [Test]
        public void TokenNeverAppearsInProjectFiles()
        {
            // File times can be coarse: start the window a little early.
            DateTime start = DateTime.UtcNow.AddSeconds(-2);
            string sentinel = NewSentinel();

            foreach (ITokenStore store in StoresUnderTest())
            {
                string account = NewAccount(store);
                store.Set(account, sentinel);
                Assert.That(store.TryGet(account, out _), Is.True, store.BackendName);
            }

            AssetDatabase.SaveAssets();

            string projectRoot = Path.GetDirectoryName(Application.dataPath)!;
            byte[] utf8 = Encoding.UTF8.GetBytes(sentinel);
            byte[] utf16 = Encoding.Unicode.GetBytes(sentinel);
            var offenders = new List<string>();
            int scanned = 0;

            foreach (string folder in new[] { "Assets", "ProjectSettings", "UserSettings", "Library", "Logs" })
            {
                var directory = new DirectoryInfo(Path.Combine(projectRoot, folder));
                if (!directory.Exists)
                {
                    continue;
                }

                foreach (FileInfo file in EnumerateFilesSafely(directory))
                {
                    if (file.LastWriteTimeUtc < start || file.Length > 16L * 1024 * 1024)
                    {
                        continue;
                    }

                    byte[]? content = ReadShared(file);
                    if (content is null)
                    {
                        continue;
                    }

                    scanned++;
                    if (IndexOf(content, utf8) >= 0 || IndexOf(content, utf16) >= 0)
                    {
                        offenders.Add(file.FullName.Substring(projectRoot.Length));
                    }
                }
            }

            Assert.That(offenders, Is.Empty, "project files that contain the token (" + scanned + " scanned)");
        }

        [Test]
        public void OsKeychain_RoundTrip()
        {
            ITokenStore? store = KeychainStoreOrNull();
            if (store is null)
            {
                Assert.Ignore(
                    "No OS keychain backend is enabled for tests here. Windows runs this test; on macOS or Linux set "
                    + KeychainTestsVariable + "=1 with an unlocked keychain or a running Secret Service.");
                return;
            }

            string account = NewAccount(store);
            string first = NewSentinel();
            string second = NewSentinel();

            Assert.That(store.TryGet(account, out _), Is.False, "no token before Set");
            store.Set(account, first);
            Assert.That(store.TryGet(account, out string? read), Is.True, "token after Set");
            Assert.That(string.Equals(read, first, StringComparison.Ordinal), Is.True, "read equals the stored token");
            store.Set(account, second);
            Assert.That(store.TryGet(account, out string? overwritten), Is.True, "token after overwrite");
            Assert.That(string.Equals(overwritten, second, StringComparison.Ordinal), Is.True, "overwrite replaces the token");
            Assert.That(store.Delete(account), Is.True, "Delete removes the token");
            Assert.That(store.TryGet(account, out _), Is.False, "no token after Delete");
            Assert.That(store.Delete(account), Is.False, "second Delete finds nothing");
        }

        private IEnumerable<ITokenStore> StoresUnderTest()
        {
            yield return new EditorPrefsTokenStore(_prefix);
            ITokenStore? keychain = KeychainStoreOrNull();
            if (keychain is not null)
            {
                yield return keychain;
            }
        }

        /// <summary>
        /// Windows Credential Manager needs no prompt or daemon, so it runs by default. The macOS
        /// keychain can prompt and the Secret Service needs a session bus, so those run only on
        /// request.
        /// </summary>
        private static ITokenStore? KeychainStoreOrNull()
        {
            bool requested = Environment.GetEnvironmentVariable(KeychainTestsVariable) == "1";
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsEditor when WindowsCredentialTokenStore.IsSupported:
                    return new WindowsCredentialTokenStore();
                case RuntimePlatform.OSXEditor when requested && MacKeychainTokenStore.IsAvailable:
                    return new MacKeychainTokenStore();
                case RuntimePlatform.LinuxEditor when requested && LinuxSecretToolTokenStore.IsAvailable:
                    return new LinuxSecretToolTokenStore();
                default:
                    return null;
            }
        }

        private string NewAccount(ITokenStore store)
        {
            string account = "test-" + Guid.NewGuid().ToString("N") + ".cuvara.invalid:443";
            _cleanup.Add((store, account));
            return account;
        }

        private static string NewSentinel()
        {
            return "cvh_sentinel_" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        }

        private static void AssertNoEcho(ArgumentException? exception, string sentinel, string context)
        {
            Assert.That(exception, Is.Not.Null, context);
            Assert.That(exception!.Message.Contains(sentinel), Is.False, "the exception message echoes the token: " + context);
            Assert.That(exception.ToString().Contains(sentinel), Is.False, "the exception text echoes the token: " + context);
        }

        private static IEnumerable<FileInfo> EnumerateFilesSafely(DirectoryInfo root)
        {
            var pending = new Stack<DirectoryInfo>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                DirectoryInfo directory = pending.Pop();
                FileInfo[] files;
                DirectoryInfo[] children;
                try
                {
                    files = directory.GetFiles();
                    children = directory.GetDirectories();
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (FileInfo file in files)
                {
                    yield return file;
                }

                foreach (DirectoryInfo child in children)
                {
                    pending.Push(child);
                }
            }
        }

        private static byte[]? ReadShared(FileInfo file)
        {
            try
            {
                using var stream = new FileStream(
                    file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            int last = haystack.Length - needle.Length;
            for (int i = 0; i <= last; i++)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j])
                {
                    j++;
                }

                if (j == needle.Length)
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
