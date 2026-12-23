#nullable enable

using System.IO;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Stores the token as a generic password in the login keychain of the current macOS user,
    /// through <c>/usr/bin/security</c>.
    /// </summary>
    /// <remarks>
    /// The service is <c>Cuvara.Hosting</c> and the account is the store account. The token is
    /// never passed on a command line: <see cref="Set"/> runs <c>security -i</c> and writes the
    /// <c>add-generic-password</c> command to its standard input, then reads the item back to
    /// confirm it. Tokens are limited to printable ASCII without <c>"</c> and <c>\</c>, so the
    /// interactive command needs no escaping. Helper input and output never enter an exception
    /// or a log.
    /// </remarks>
    public sealed class MacKeychainTokenStore : ITokenStore
    {
        /// <summary>
        /// The keychain service name of every item this store writes.
        /// </summary>
        public const string ServiceName = "Cuvara.Hosting";

        private const string Backend = "macOS Keychain";
        private const string SecurityPath = "/usr/bin/security";
        private const string Label = "Cuvara Hosting";

        // errSecItemNotFound, as the security tool reports it in its exit code.
        private const int ItemNotFoundExitCode = 44;

        /// <summary>
        /// Gets whether the <c>security</c> tool exists on this machine.
        /// </summary>
        public static bool IsAvailable => File.Exists(SecurityPath);

        /// <inheritdoc />
        public string BackendName => Backend;

        /// <inheritdoc />
        public bool TryGet(string account, out string? token)
        {
            TokenStoreGuard.Account(account);
            TokenStoreGuard.HelperAccount(account, Backend);
            token = null;

            SecretProcessResult result = SecretProcess.Run(
                SecurityPath,
                "find-generic-password -s " + ServiceName + " -a " + account + " -w",
                null,
                TokenStoreGuard.Read,
                Backend);

            if (result.ExitCode == ItemNotFoundExitCode)
            {
                return false;
            }

            if (result.ExitCode != 0)
            {
                throw new TokenStoreException(
                    TokenStoreGuard.Read, Backend, "the security tool exited with code " + result.ExitCode);
            }

            string value = TokenStoreGuard.TrimTrailingLineBreak(result.StandardOutput);
            if (value.Length == 0)
            {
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
            TokenStoreGuard.HelperAccount(account, Backend);
            TokenStoreGuard.QuotedHelperToken(token, Backend);

            // security -i reads commands from standard input; the token never reaches argv.
            // Its exit code in interactive mode is not a reliable result, so the read-back
            // below decides success.
            string script = "add-generic-password -U -s " + ServiceName
                + " -a \"" + account + "\""
                + " -l \"" + Label + "\""
                + " -w \"" + token + "\"\n";
            SecretProcess.Run(SecurityPath, "-i", script, TokenStoreGuard.Write, Backend);

            if (!TryGet(account, out string? stored) || !string.Equals(stored, token, System.StringComparison.Ordinal))
            {
                throw new TokenStoreException(
                    TokenStoreGuard.Write, Backend, "the keychain did not confirm the stored token");
            }
        }

        /// <inheritdoc />
        public bool Delete(string account)
        {
            TokenStoreGuard.Account(account);
            TokenStoreGuard.HelperAccount(account, Backend);

            SecretProcessResult result = SecretProcess.Run(
                SecurityPath,
                "delete-generic-password -s " + ServiceName + " -a " + account,
                null,
                TokenStoreGuard.Remove,
                Backend);

            if (result.ExitCode == 0)
            {
                return true;
            }

            if (result.ExitCode == ItemNotFoundExitCode)
            {
                return false;
            }

            throw new TokenStoreException(
                TokenStoreGuard.Remove, Backend, "the security tool exited with code " + result.ExitCode);
        }
    }
}
