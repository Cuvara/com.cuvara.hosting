#nullable enable

using System;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Reports that a token store backend could not complete an operation.
    /// </summary>
    /// <remarks>
    /// The message names only the operation, the backend and a fixed reason. It never contains
    /// the token, helper process output or helper process input.
    /// </remarks>
    public sealed class TokenStoreException : Exception
    {
        internal TokenStoreException(string operation, string backend, string reason)
            : base(FormatMessage(operation, backend, reason))
        {
            Operation = operation;
            Backend = backend;
        }

        internal TokenStoreException(string operation, string backend, string reason, Exception innerException)
            : base(FormatMessage(operation, backend, reason), innerException)
        {
            Operation = operation;
            Backend = backend;
        }

        /// <summary>
        /// Gets the failed operation, for example <c>read</c>, <c>write</c> or <c>delete</c>.
        /// </summary>
        public string Operation { get; }

        /// <summary>
        /// Gets the non-secret name of the backend that failed.
        /// </summary>
        public string Backend { get; }

        private static string FormatMessage(string operation, string backend, string reason)
        {
            return "Token store operation '" + operation + "' failed on backend '" + backend + "': " + reason + ".";
        }
    }
}
