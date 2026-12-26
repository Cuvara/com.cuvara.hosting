#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cuvara.Hosting.Json;

namespace Cuvara.Hosting
{
    /// <summary>Shared transport, authorization, replay and error handling for generated operations.</summary>
    public partial class HostingApiClient
    {
        private readonly IHostingHttpTransport _transport;
        private readonly Uri _baseUrl;
        private readonly Func<CancellationToken, Task<string?>>? _tokenProvider;
        private readonly TimeSpan _timeout;
        private readonly int _maxRetries;
        private readonly Func<string> _idempotencyKeyFactory;
        private readonly string _userAgent;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        public HostingApiClient(HostingClientOptions options, IHostingHttpTransport transport)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            Uri baseUrl = HostingClientOptions.ValidateBaseUrl(options.BaseUrl);
            _baseUrl = new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
            HostingClientOptions.ValidateTimeout(options.Timeout, nameof(options.Timeout));
            if (options.MaxRetries < 0) throw new ArgumentOutOfRangeException(nameof(options.MaxRetries));
            HostingHttpRequest.ValidateHeader("User-Agent", options.UserAgent);
            _tokenProvider = options.TokenProvider;
            _timeout = options.Timeout;
            _maxRetries = options.MaxRetries;
            _idempotencyKeyFactory = options.IdempotencyKeyFactory ?? HostingClientOptions.CreateIdempotencyKey;
            _userAgent = options.UserAgent;
            _delay = options.Delay ?? throw new ArgumentException("A delay delegate is required.", nameof(options));
        }

        public async Task<HostingHttpResponse> SendAsync(string method, string relativePath,
            byte[]? jsonBody = null, RequestOptions? options = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("An HTTP method is required.", nameof(method));
            method = method.ToUpperInvariant();
            Uri url = BuildUrl(relativePath);
            int maxRetries = options?.MaxRetries ?? _maxRetries;
            if (maxRetries < 0) throw new ArgumentOutOfRangeException(nameof(options));
            TimeSpan timeout = options?.Timeout ?? _timeout;
            HostingClientOptions.ValidateTimeout(timeout, nameof(options));
            string? key = options?.IdempotencyKey;
            bool keyRequired = method == "POST" || method == "PUT" || method == "DELETE";
            if (key == null && keyRequired) key = _idempotencyKeyFactory();
            if (key != null)
            {
                if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("An idempotency key cannot be empty.", nameof(options));
                HostingHttpRequest.ValidateHeader("Idempotency-Key", key);
            }
            else if (keyRequired)
                throw new InvalidOperationException("The idempotency key factory returned no key.");
            bool replayable = method == "GET" || method == "HEAD" || method == "PUT" || method == "DELETE" ||
                ((method == "POST" || method == "PATCH") && key != null);
            // A caller may reuse or mutate its body array after starting the logical request.
            byte[]? body = jsonBody == null ? null : (byte[])jsonBody.Clone();
            var tokens = new List<string>();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout != Timeout.InfiniteTimeSpan) lifetime.CancelAfter(timeout);
            CancellationToken requestToken = lifetime.Token;
            try
            {
                for (int retry = 0; ; retry++)
                {
                    requestToken.ThrowIfCancellationRequested();
                    var headers = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("Accept", "application/json"),
                        new KeyValuePair<string, string>("User-Agent", _userAgent)
                    };
                    if (key != null) headers.Add(new KeyValuePair<string, string>("Idempotency-Key", key));
                    if (_tokenProvider != null)
                    {
                        string? token;
                        try
                        {
                            token = await TaskCancellation.AwaitAsync(_tokenProvider(requestToken), requestToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) { throw new HostingTokenProviderException(); }
                        if (!string.IsNullOrEmpty(token))
                        {
                            HostingHttpRequest.ValidateHeader("Authorization", token!);
                            tokens.Add(token!);
                            headers.Add(new KeyValuePair<string, string>("Authorization", "Bearer " + token));
                        }
                    }
                    // Content-Type describes a body; bodiless requests must carry no content at all.
                    var request = new HostingHttpRequest(method, url, headers, body, body == null ? null : "application/json");
                    HostingHttpResponse response;
                    try
                    {
                        response = await TaskCancellation.AwaitAsync(_transport.SendAsync(request, requestToken), requestToken).ConfigureAwait(false);
                    }
                    catch (Exception error) when (IsTransportFailure(error))
                    {
                        if (!replayable || retry >= maxRetries) throw new HostingTransportException();
                        await TaskCancellation.AwaitAsync(_delay(Backoff(retry), requestToken), requestToken).ConfigureAwait(false);
                        continue;
                    }
                    if (response.StatusCode >= 200 && response.StatusCode <= 299) return response;
                    if (replayable && retry < maxRetries && ShouldRetry(response, out TimeSpan? retryAfter))
                    {
                        await TaskCancellation.AwaitAsync(_delay(retryAfter ?? Backoff(retry), requestToken), requestToken).ConfigureAwait(false);
                        continue;
                    }
                    throw CreateApiException(response, tokens);
                }
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException("The hosting request was canceled.", ct);
                if (lifetime.IsCancellationRequested) throw new TimeoutException("The hosting request timed out.");
                throw new OperationCanceledException("The hosting request was canceled.");
            }
        }

        private Uri BuildUrl(string relativePath)
        {
            if (relativePath == null) throw new ArgumentNullException(nameof(relativePath));
            if (relativePath.StartsWith("//", StringComparison.Ordinal) || relativePath.IndexOf('\\') >= 0 ||
                Uri.TryCreate(relativePath.TrimStart('/'), UriKind.Absolute, out _))
                throw new ArgumentException("The path must be relative to BaseUrl and cannot contain a fragment.", nameof(relativePath));
            if (!Uri.TryCreate(_baseUrl, relativePath.TrimStart('/'), out Uri? url) || url == null ||
                !_baseUrl.IsBaseOf(url) || url.Fragment.Length != 0)
                throw new ArgumentException("The path must be relative to BaseUrl and cannot contain a fragment.", nameof(relativePath));
            return url;
        }

        private static bool ShouldRetry(HostingHttpResponse response, out TimeSpan? retryAfter)
        {
            retryAfter = ParseRetryAfter(response);
            if (response.StatusCode == 409) return retryAfter.HasValue;
            return (response.StatusCode == 429 && retryAfter.HasValue) || response.StatusCode == 502 ||
                response.StatusCode == 503 || response.StatusCode == 504;
        }

        private static bool IsTransportFailure(Exception error) => error is HostingTransportException ||
            error is HttpRequestException || error is IOException;

        private static TimeSpan? ParseRetryAfter(HostingHttpResponse response)
        {
            if (!response.TryGetHeader("Retry-After", out string? value) || value == null) return null;
            value = value.Trim();
            if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
            {
                if (seconds < 0) return null;
                return TimeSpan.FromSeconds(Math.Min(30L, seconds));
            }
            // RFC 9110 HTTP-date in IMF-fixdate form only; looser parsing would turn "1.5" into a date.
            if (DateTimeOffset.TryParseExact(value, "r", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset date))
                return TimeSpan.FromSeconds(Math.Max(0, Math.Min(30, (date - DateTimeOffset.UtcNow).TotalSeconds)));
            return null;
        }

        private static TimeSpan Backoff(int retry)
        {
            var jitter = new byte[1];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(jitter);
            return TimeSpan.FromMilliseconds(Math.Min(30000,
                250 * Math.Pow(2, Math.Min(retry, 7)) * (0.5 + jitter[0] / 510.0)));
        }

        private static HostingApiException CreateApiException(HostingHttpResponse response, List<string> tokens)
        {
            string? Redact(string? value)
            {
                if (value == null) return null;
                // Longest first prevents a shorter, earlier credential masking only part of a later one.
                foreach (string token in tokens) value = value.Replace(token, "[redacted]");
                return value;
            }
            tokens.Sort((left, right) => right.Length.CompareTo(left.Length));
            byte[] body = response.Body;
            ProblemDetails? problem = null;
            response.TryGetHeader("Content-Type", out string? contentType);
            string mediaType = (contentType ?? string.Empty).Split(';')[0].Trim();
            bool isJson = mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Equals("application/problem+json", StringComparison.OrdinalIgnoreCase) ||
                mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
            if (isJson)
            {
                try { problem = ProblemDetails.Parse(body).Redact(Redact); }
                catch (JsonException) { }
                catch (FormatException) { }
                catch (OverflowException) { }
                catch (InvalidOperationException) { }
            }
            response.TryGetHeader("X-Request-Id", out string? requestId);
            string? excerpt = problem == null ? Redact(Encoding.UTF8.GetString(body)) : null;
            return new HostingApiException(response.StatusCode, problem, Redact(requestId), excerpt);
        }

        public override string ToString() => "HostingApiClient { Credentials=<redacted> }";
    }
}
