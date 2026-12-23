#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Cuvara.Hosting
{
    public sealed class HttpClientHostingTransport : IHostingHttpTransport, IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly bool _ownsClient;

        public HttpClientHostingTransport(HttpClient? httpClient = null)
        {
            _ownsClient = httpClient == null;
            _httpClient = httpClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            if (_ownsClient) _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        }

        public async Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            ct.ThrowIfCancellationRequested();
            using HttpRequestMessage message = CreateMessage(request);
            try
            {
                using HttpResponseMessage response = await _httpClient.SendAsync(
                    message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var headers = new List<KeyValuePair<string, string>>();
                foreach (var header in response.Headers)
                    headers.Add(new KeyValuePair<string, string>(header.Key, string.Join(", ", header.Value)));
                byte[] responseBody = Array.Empty<byte>();
                if (response.Content != null)
                {
                    foreach (var header in response.Content.Headers)
                        headers.Add(new KeyValuePair<string, string>(header.Key, string.Join(", ", header.Value)));
                    using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer, 81920, ct).ConfigureAwait(false);
                    responseBody = buffer.ToArray();
                }
                ct.ThrowIfCancellationRequested();
                return new HostingHttpResponse((int)response.StatusCode, headers, responseBody);
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException("The hosting HTTP request was canceled.", ct);
                // Cancellation without the caller token is the injected HttpClient's own Timeout:
                // a network failure the client may replay, not a caller cancellation.
                throw new HostingTransportException();
            }
            catch (Exception error) when (error is HttpRequestException || error is IOException)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException("The hosting HTTP request was canceled.", ct);
                throw new HostingTransportException();
            }
            catch (ObjectDisposedException)
            {
                throw new ObjectDisposedException(nameof(HttpClientHostingTransport));
            }
            catch (InvalidOperationException)
            {
                // Deterministic: replaying cannot succeed. The original message may echo request data.
                throw new InvalidOperationException("The hosting HTTP request could not be sent.");
            }
            catch (ArgumentException)
            {
                throw new ArgumentException("The hosting HTTP request is invalid.", nameof(request));
            }
        }

        /// <summary>
        /// Builds the request message. Content exists only when the request has a body, so bodiless
        /// requests (GET, HEAD, and DELETE or POST without a body) carry no Content-Type or empty content;
        /// Mono's HttpWebRequest stack rejects GET and HEAD with content.
        /// </summary>
        private static HttpRequestMessage CreateMessage(HostingHttpRequest request)
        {
            var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
            try
            {
                byte[]? body = request.Body;
                if (body != null) message.Content = new ByteArrayContent(body);
                foreach (var header in request.Headers)
                {
                    if (message.Headers.TryAddWithoutValidation(header.Key, header.Value)) continue;
                    if (message.Content == null || !message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value))
                        throw new ArgumentException("A hosting HTTP request header is invalid or requires a body.", nameof(request));
                }
                if (message.Content != null && request.ContentType != null)
                {
                    message.Content.Headers.Remove("Content-Type");
                    if (!message.Content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType))
                        throw new ArgumentException("The hosting HTTP request content type is invalid.", nameof(request));
                }
                return message;
            }
            catch
            {
                message.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (_ownsClient) _httpClient.Dispose();
        }
    }
}
