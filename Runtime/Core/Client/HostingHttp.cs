#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace Cuvara.Hosting
{
    public interface IHostingHttpTransport
    {
        Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct);
    }

    /// <summary>An immutable HTTP request. Diagnostic output excludes headers, URL and body.</summary>
    public sealed class HostingHttpRequest
    {
        private readonly byte[]? _body;

        public HostingHttpRequest(string method, Uri url,
            IReadOnlyList<KeyValuePair<string, string>> headers, byte[]? body = null,
            string? contentType = null)
        {
            if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("An HTTP method is required.", nameof(method));
            for (int i = 0; i < method.Length; i++)
            {
                if (!IsTokenCharacter(method[i])) throw new ArgumentException("The HTTP method is invalid.", nameof(method));
            }
            Method = method.ToUpperInvariant();
            Url = url ?? throw new ArgumentNullException(nameof(url));
            if (!url.IsAbsoluteUri) throw new ArgumentException("The request URL must be absolute.", nameof(url));
            if (headers == null) throw new ArgumentNullException(nameof(headers));
            var copy = new KeyValuePair<string, string>[headers.Count];
            for (int i = 0; i < headers.Count; i++)
            {
                ValidateHeader(headers[i].Key, headers[i].Value);
                copy[i] = headers[i];
            }
            if (contentType != null) ValidateHeader("Content-Type", contentType);
            Headers = Array.AsReadOnly(copy);
            _body = body == null ? null : (byte[])body.Clone();
            ContentType = contentType;
        }

        public string Method { get; }
        public Uri Url { get; }
        public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }
        public byte[]? Body => _body == null ? null : (byte[])_body.Clone();
        public string? ContentType { get; }
        public override string ToString() => "HostingHttpRequest { Method=" + Method + ", Contents=<redacted> }";

        internal static void ValidateHeader(string name, string value)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("An HTTP header name is required.");
            for (int i = 0; i < name.Length; i++)
            {
                if (!IsTokenCharacter(name[i])) throw new ArgumentException("An HTTP header name is invalid.");
            }
            if (value == null) throw new ArgumentNullException(nameof(value));
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < ' ' || value[i] == '\u007f')
                    throw new ArgumentException("An HTTP header value contains a control character.");
            }
        }

        private static bool IsTokenCharacter(char value) =>
            (value >= 'a' && value <= 'z') || (value >= 'A' && value <= 'Z') ||
            (value >= '0' && value <= '9') || "!#$%&'*+-.^_`|~".IndexOf(value) >= 0;
    }

    /// <summary>Immutable response data with case-insensitive, merged response and content headers.</summary>
    public sealed class HostingHttpResponse
    {
        private readonly byte[] _body;

        public HostingHttpResponse(int statusCode,
            IEnumerable<KeyValuePair<string, string>>? headers = null, byte[]? body = null)
        {
            if (statusCode < 100 || statusCode > 599) throw new ArgumentOutOfRangeException(nameof(statusCode));
            StatusCode = statusCode;
            var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers != null)
            {
                foreach (var header in headers)
                {
                    if (copy.TryGetValue(header.Key, out string? previous))
                        copy[header.Key] = previous + ", " + header.Value;
                    else
                        copy.Add(header.Key, header.Value);
                }
            }
            Headers = new ReadOnlyDictionary<string, string>(copy);
            _body = body == null ? Array.Empty<byte>() : (byte[])body.Clone();
        }

        public int StatusCode { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public byte[] Body => (byte[])_body.Clone();
        public bool TryGetHeader(string name, out string? value) => Headers.TryGetValue(name, out value);
        public string? GetHeader(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
        public override string ToString() => "HostingHttpResponse { StatusCode=" + StatusCode + ", Contents=<redacted> }";
    }

    /// <summary>The token provider failed. Not replayed; the provider's own error is discarded.</summary>
    public sealed class HostingTokenProviderException : Exception
    {
        public HostingTokenProviderException() : base("The hosting access token could not be acquired.") { }
    }

    public sealed class HostingTransportException : Exception
    {
        public HostingTransportException() : base("The hosting HTTP transport failed.") { }
        // Transport-supplied diagnostic text can contain credentials. Do not retain it or an inner exception.
        public HostingTransportException(string message) : this() { }
        public HostingTransportException(string message, Exception innerException) : this() { }
    }
}
