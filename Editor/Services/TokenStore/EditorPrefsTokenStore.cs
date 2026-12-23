#nullable enable

using System;
using UnityEditor;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Fallback token store in <see cref="EditorPrefs"/>, used when no OS keychain is available.
    /// </summary>
    /// <remarks>
    /// EditorPrefs belong to the current user on the current machine and are never stored under
    /// the project: the Windows registry (<c>HKCU\Software\Unity Technologies\Unity Editor 5.x</c>),
    /// a macOS preferences plist in <c>~/Library/Preferences</c>, or <c>~/.local/share/unity3d</c>
    /// on Linux. The value is stored as plain text there, so the OS keychain backends are
    /// preferred. The key is <c>&lt;prefix&gt;&lt;account&gt;</c>, by default
    /// <c>Cuvara.Hosting.Token.&lt;account&gt;</c>.
    /// </remarks>
    public sealed class EditorPrefsTokenStore : ITokenStore
    {
        /// <summary>
        /// The default EditorPrefs key prefix.
        /// </summary>
        public const string DefaultKeyPrefix = "Cuvara.Hosting.Token.";

        private const string Backend = "EditorPrefs";

        private readonly string _keyPrefix;

        /// <summary>
        /// Creates a store that uses <see cref="DefaultKeyPrefix"/>.
        /// </summary>
        public EditorPrefsTokenStore()
            : this(DefaultKeyPrefix)
        {
        }

        /// <summary>
        /// Creates a store with its own key prefix, for example an isolated prefix in tests.
        /// </summary>
        /// <param name="keyPrefix">Non-empty EditorPrefs key prefix.</param>
        public EditorPrefsTokenStore(string keyPrefix)
        {
            if (string.IsNullOrEmpty(keyPrefix))
            {
                throw new ArgumentException("The key prefix must not be null or empty.", nameof(keyPrefix));
            }

            _keyPrefix = keyPrefix;
        }

        /// <inheritdoc />
        public string BackendName => Backend;

        /// <inheritdoc />
        public bool TryGet(string account, out string? token)
        {
            TokenStoreGuard.Account(account);
            string key = _keyPrefix + account;
            if (!EditorPrefs.HasKey(key))
            {
                token = null;
                return false;
            }

            string value = EditorPrefs.GetString(key, string.Empty);
            if (value.Length == 0)
            {
                token = null;
                return false;
            }

            token = value;
            return true;
        }

        /// <inheritdoc />
        public void Set(string account, string token)
        {
            TokenStoreGuard.Account(account);
            TokenStoreGuard.Token(token);
            EditorPrefs.SetString(_keyPrefix + account, token);
        }

        /// <inheritdoc />
        public bool Delete(string account)
        {
            TokenStoreGuard.Account(account);
            string key = _keyPrefix + account;
            if (!EditorPrefs.HasKey(key))
            {
                return false;
            }

            EditorPrefs.DeleteKey(key);
            return true;
        }
    }
}
