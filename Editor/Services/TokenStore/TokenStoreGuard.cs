#nullable enable

using System;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Argument validation shared by the token store backends. No message echoes the token.
    /// </summary>
    internal static class TokenStoreGuard
    {
        internal const string Read = "read";
        internal const string Write = "write";
        internal const string Remove = "delete";

        internal static void Account(string? account)
        {
            if (string.IsNullOrEmpty(account))
            {
                throw new ArgumentException("The account must not be null or empty.", "account");
            }
        }

        internal static void Token(string? token)
        {
            if (string.IsNullOrEmpty(token))
            {
                throw new ArgumentException("The token must not be null or empty.", "token");
            }
        }

        /// <summary>
        /// Restricts an account that is passed to an out-of-process helper to the characters of
        /// a URL authority (<c>host:port</c>, including bracketed IPv6 literals), so it needs no
        /// quoting on a command line or in an interactive helper script.
        /// </summary>
        internal static void HelperAccount(string account, string backend)
        {
            for (int i = 0; i < account.Length; i++)
            {
                char c = account[i];
                bool allowed = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '.' || c == '-' || c == '_' || c == ':' || c == '[' || c == ']';
                if (!allowed)
                {
                    throw new ArgumentException(
                        "The account contains a character that the " + backend + " helper cannot pass safely. " +
                        "Use a host:port value.",
                        "account");
                }
            }
        }

        /// <summary>
        /// Rejects control characters in a token that is passed to an out-of-process helper.
        /// </summary>
        internal static void HelperToken(string token, string backend)
        {
            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                if (c < ' ' || c == '\u007f')
                {
                    throw new ArgumentException(
                        "The token contains a control character that the " + backend + " helper cannot store.",
                        "token");
                }
            }
        }

        /// <summary>
        /// Restricts a token that is written inside a double-quoted argument of an interactive
        /// helper script to printable ASCII without a double quote or a backslash.
        /// </summary>
        internal static void QuotedHelperToken(string token, string backend)
        {
            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                if (c < ' ' || c > '~' || c == '"' || c == '\\')
                {
                    throw new ArgumentException(
                        "The token contains a character that the " + backend + " helper cannot store. " +
                        "Only printable ASCII without '\"' and '\\' is supported.",
                        "token");
                }
            }
        }

        /// <summary>
        /// Removes one trailing line break that a helper prints after a secret.
        /// </summary>
        internal static string TrimTrailingLineBreak(string value)
        {
            if (value.EndsWith("\r\n", StringComparison.Ordinal))
            {
                return value.Substring(0, value.Length - 2);
            }

            if (value.EndsWith("\n", StringComparison.Ordinal))
            {
                return value.Substring(0, value.Length - 1);
            }

            return value;
        }
    }
}
