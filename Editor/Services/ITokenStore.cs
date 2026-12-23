#nullable enable

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Stores the hosting API token for the current user on the current machine.
    /// </summary>
    /// <remarks>
    /// The <c>account</c> argument is a non-secret key: the normalized API base URL authority,
    /// for example <c>api.example.com:443</c>.
    /// The token is never written to any project file, asset, SerializedProperty, log or
    /// exception message.
    /// Implementations throw <see cref="System.ArgumentException"/> for a null or empty account
    /// or token, without echoing the token.
    /// </remarks>
    public interface ITokenStore
    {
        /// <summary>
        /// Gets a short, non-secret name of the storage backend, for example the OS keychain or
        /// the EditorPrefs fallback.
        /// </summary>
        string BackendName { get; }

        /// <summary>
        /// Reads the token stored for <paramref name="account"/>.
        /// </summary>
        /// <param name="account">Non-secret key, for example <c>api.example.com:443</c>.</param>
        /// <param name="token">The stored token, or <see langword="null"/> when none is stored.</param>
        /// <returns><see langword="true"/> when a token is stored for the account.</returns>
        /// <exception cref="System.ArgumentException"><paramref name="account"/> is null or empty.</exception>
        bool TryGet(string account, out string? token);

        /// <summary>
        /// Stores or replaces the token for <paramref name="account"/>.
        /// </summary>
        /// <param name="account">Non-secret key, for example <c>api.example.com:443</c>.</param>
        /// <param name="token">The secret token. It is never logged or echoed.</param>
        /// <exception cref="System.ArgumentException">
        /// <paramref name="account"/> or <paramref name="token"/> is null or empty.
        /// </exception>
        void Set(string account, string token);

        /// <summary>
        /// Removes the token stored for <paramref name="account"/>.
        /// </summary>
        /// <param name="account">Non-secret key, for example <c>api.example.com:443</c>.</param>
        /// <returns><see langword="true"/> when a token was stored and is now removed.</returns>
        /// <exception cref="System.ArgumentException"><paramref name="account"/> is null or empty.</exception>
        bool Delete(string account);
    }
}
