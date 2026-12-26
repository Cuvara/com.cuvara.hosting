#nullable enable
using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Cuvara.Hosting
{
    public sealed class HostingClientOptions
    {
        /// <summary>SDK version. Must equal the version in package.json (checked by a unit test).</summary>
        public const string SdkVersion = "0.2.0";

        /// <summary>Default User-Agent value, built from <see cref="SdkVersion"/>.</summary>
        public const string DefaultUserAgent = "Cuvara.Hosting/" + SdkVersion;

        private Uri _baseUrl;

        public HostingClientOptions(Uri baseUrl)
        {
            _baseUrl = ValidateBaseUrl(baseUrl);
        }

        public Uri BaseUrl
        {
            get => _baseUrl;
            set => _baseUrl = ValidateBaseUrl(value);
        }

        [field: NonSerialized]
        public Func<CancellationToken, Task<string?>>? TokenProvider { get; set; }
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(100);
        public int MaxRetries { get; set; } = 2;
        public Func<string>? IdempotencyKeyFactory { get; set; }
        public string UserAgent { get; set; } = DefaultUserAgent;
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        public override string ToString() => "HostingClientOptions { BaseUrl=" + _baseUrl.AbsoluteUri +
            ", TokenProvider=" + (TokenProvider == null ? "<none>" : "<set>") + " }";

        internal static Uri ValidateBaseUrl(Uri value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (!value.IsAbsoluteUri ||
                !(value.Scheme == Uri.UriSchemeHttps || (value.Scheme == Uri.UriSchemeHttp && value.IsLoopback)) ||
                value.UserInfo.Length != 0 || value.Query.Length != 0 || value.Fragment.Length != 0)
                throw new ArgumentException("BaseUrl must be absolute HTTPS (HTTP is allowed for loopback), without credentials, query or fragment.", nameof(value));
            return value;
        }

        internal static void ValidateTimeout(TimeSpan value, string parameterName)
        {
            if (value != System.Threading.Timeout.InfiniteTimeSpan &&
                (value <= TimeSpan.Zero || value.TotalMilliseconds > int.MaxValue))
                throw new ArgumentOutOfRangeException(parameterName, "Timeout must be positive and at most Int32.MaxValue milliseconds, or infinite.");
        }

        internal static string CreateIdempotencyKey()
        {
            var bytes = new byte[16];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            var result = new char[32];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                result[i * 2] = hex[bytes[i] >> 4];
                result[i * 2 + 1] = hex[bytes[i] & 15];
            }
            return new string(result);
        }
    }

    public sealed class RequestOptions
    {
        public string? IdempotencyKey { get; set; }
        public int? MaxRetries { get; set; }
        public TimeSpan? Timeout { get; set; }
        public override string ToString() => "RequestOptions { Values=<redacted> }";
    }
}
