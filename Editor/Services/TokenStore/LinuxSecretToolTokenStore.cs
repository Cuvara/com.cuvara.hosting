#nullable enable

using System;
using System.IO;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Stores the token in the Secret Service of the current Linux user (libsecret, for example
    /// GNOME Keyring or KWallet) through the <c>secret-tool</c> command.
    /// </summary>
    /// <remarks>
    /// The item attributes are <c>service=Cuvara.Hosting</c> and <c>account=&lt;account&gt;</c>.
    /// The token goes to <c>secret-tool store</c> on standard input, never on the command line.
    /// The store is available only when <c>secret-tool</c> is on <c>PATH</c>; the probe runs
    /// once per domain. A running Secret Service is still needed: without one, operations fail
    /// with <see cref="TokenStoreException"/>. Helper input and output never enter an exception
    /// or a log.
    /// </remarks>
    public sealed class LinuxSecretToolTokenStore : ITokenStore
    {
        /// <summary>
        /// The <c>service</c> attribute of every item this store writes.
        /// </summary>
        public const string ServiceName = "Cuvara.Hosting";

        private const string Backend = "Linux Secret Service (secret-tool)";
        private const string ToolName = "secret-tool";

        private static readonly Lazy<string?> ToolPath = new Lazy<string?>(FindTool);

        /// <summary>
        /// Gets whether <c>secret-tool</c> is on <c>PATH</c>.
        /// </summary>
        public static bool IsAvailable => ToolPath.Value is not null;

        /// <inheritdoc />
        public string BackendName => Backend;

        /// <inheritdoc />
        public bool TryGet(string account, out string? token)
        {
            TokenStoreGuard.Account(account);
            TokenStoreGuard.HelperAccount(account, Backend);
            token = null;

            SecretProcessResult result = SecretProcess.Run(
                RequireTool(TokenStoreGuard.Read),
                "lookup service " + ServiceName + " account " + account,
                null,
                TokenStoreGuard.Read,
                Backend);

            if (result.ExitCode != 0)
            {
                // secret-tool exits with 1 and no message when nothing matches; a message
                // means a real failure, for example no running Secret Service.
                if (result.HasErrorOutput)
                {
                    throw new TokenStoreException(
                        TokenStoreGuard.Read, Backend, "secret-tool exited with code " + result.ExitCode);
                }

                return false;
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
            TokenStoreGuard.HelperToken(token, Backend);

            SecretProcessResult result = SecretProcess.Run(
                RequireTool(TokenStoreGuard.Write),
                "store \"--label=Cuvara Hosting\" service " + ServiceName + " account " + account,
                token,
                TokenStoreGuard.Write,
                Backend);

            if (result.ExitCode != 0)
            {
                throw new TokenStoreException(
                    TokenStoreGuard.Write, Backend, "secret-tool exited with code " + result.ExitCode);
            }
        }

        /// <inheritdoc />
        public bool Delete(string account)
        {
            TokenStoreGuard.Account(account);
            TokenStoreGuard.HelperAccount(account, Backend);

            // secret-tool clear reports success whether or not an item matched.
            if (!TryGet(account, out _))
            {
                return false;
            }

            SecretProcessResult result = SecretProcess.Run(
                RequireTool(TokenStoreGuard.Remove),
                "clear service " + ServiceName + " account " + account,
                null,
                TokenStoreGuard.Remove,
                Backend);

            if (result.ExitCode != 0)
            {
                throw new TokenStoreException(
                    TokenStoreGuard.Remove, Backend, "secret-tool exited with code " + result.ExitCode);
            }

            return true;
        }

        private static string RequireTool(string operation)
        {
            string? path = ToolPath.Value;
            if (path is null)
            {
                throw new TokenStoreException(operation, Backend, "secret-tool is not on PATH");
            }

            return path;
        }

        private static string? FindTool()
        {
            string? pathVariable = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathVariable))
            {
                return null;
            }

            foreach (string directory in pathVariable.Split(Path.PathSeparator))
            {
                if (directory.Length == 0)
                {
                    continue;
                }

                try
                {
                    string candidate = Path.Combine(directory, ToolName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // A PATH entry with invalid characters: skip it.
                }
            }

            return null;
        }
    }
}
