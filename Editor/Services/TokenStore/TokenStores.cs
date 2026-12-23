#nullable enable

using System;
using UnityEngine;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Creates the token store for the current Editor and builds store accounts.
    /// </summary>
    public static class TokenStores
    {
        /// <summary>
        /// Creates the OS keychain store of the current Editor platform when it is available,
        /// otherwise the <see cref="EditorPrefsTokenStore"/> fallback.
        /// </summary>
        /// <remarks>
        /// Windows uses Credential Manager, macOS the login keychain through <c>security</c>, and
        /// Linux the Secret Service through <c>secret-tool</c> when it is on <c>PATH</c>. Logs one
        /// line that names the selected backend; the line never contains a token.
        /// </remarks>
        public static ITokenStore CreateDefault()
        {
            ITokenStore store = Select(Application.platform);
            Debug.Log("[Cuvara.Hosting] API token store backend: " + store.BackendName + ".");
            return store;
        }

        /// <summary>
        /// Returns the store account for an API base URL: the lowercased host and the port,
        /// with the default port of the scheme made explicit, for example
        /// <c>api.example.com:443</c>.
        /// </summary>
        /// <param name="baseUrl">Absolute API base URL.</param>
        /// <exception cref="ArgumentNullException"><paramref name="baseUrl"/> is null.</exception>
        /// <exception cref="ArgumentException">
        /// <paramref name="baseUrl"/> is relative, has no host, or has no known port.
        /// </exception>
        public static string AccountFor(Uri baseUrl)
        {
            if (baseUrl is null)
            {
                throw new ArgumentNullException(nameof(baseUrl));
            }

            if (!baseUrl.IsAbsoluteUri)
            {
                throw new ArgumentException("The base URL must be absolute.", nameof(baseUrl));
            }

            string host = baseUrl.Host;
            if (host.Length == 0)
            {
                throw new ArgumentException("The base URL must have a host.", nameof(baseUrl));
            }

            int port = baseUrl.Port;
            if (port < 0)
            {
                throw new ArgumentException("The base URL must have an explicit or a default port.", nameof(baseUrl));
            }

            return host.ToLowerInvariant() + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static ITokenStore Select(RuntimePlatform platform)
        {
            switch (platform)
            {
                case RuntimePlatform.WindowsEditor when WindowsCredentialTokenStore.IsSupported:
                    return new WindowsCredentialTokenStore();
                case RuntimePlatform.OSXEditor when MacKeychainTokenStore.IsAvailable:
                    return new MacKeychainTokenStore();
                case RuntimePlatform.LinuxEditor when LinuxSecretToolTokenStore.IsAvailable:
                    return new LinuxSecretToolTokenStore();
                default:
                    return new EditorPrefsTokenStore();
            }
        }
    }
}
