#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Client
{
    public sealed class TimeoutAndTransportTests
    {
        [Fact]
        public async Task PollerTimesOutWhenDelegateIgnoresCancellation()
        {
            var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<TimeoutException>(() => new OperationPoller().WaitForCompletionAsync(
                _ => pending.Task, _ => false, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(20), guard.Token));
        }

        [Fact]
        public async Task PollerCancelsWhileDelayIsPending()
        {
            using var cancellation = new CancellationTokenSource();
            var poller = new OperationPoller((_, ct) =>
            {
                cancellation.Cancel();
                return Task.Delay(Timeout.InfiniteTimeSpan, ct);
            });
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poller.WaitForCompletionAsync(
                _ => Task.FromResult(1), _ => false, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }

        [Fact]
        public async Task HttpRequestTimeoutCoversTokenAcquisition()
        {
            var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var options = new HostingClientOptions(new Uri("https://example.test/"))
            {
                TokenProvider = _ => pending.Task,
                Timeout = TimeSpan.FromMilliseconds(20)
            };
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(200)));
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<TimeoutException>(() => new HostingApiClient(options, transport).SendAsync("GET", "items", ct: guard.Token));
            Assert.Empty(transport.Requests);
        }

        [Fact]
        public async Task HttpRequestCancellationCoversTransportThatIgnoresToken()
        {
            using var cancellation = new CancellationTokenSource();
            var pending = new TaskCompletionSource<HostingHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var transport = new StubTransport((_, _) => { cancellation.Cancel(); return pending.Task; });
            var client = new HostingApiClient(new HostingClientOptions(new Uri("https://example.test/")), transport);
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync("GET", "items", ct: cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Single(transport.Requests);
        }

        [Theory]
        [InlineData("http://example.test/")]
        [InlineData("ftp://localhost/")]
        [InlineData("https://user:password@example.test/")]
        [InlineData("https://example.test/?token=x")]
        [InlineData("https://example.test/#fragment")]
        public void UnsafeBaseUrlsAreRejected(string url)
        {
            Assert.Throws<ArgumentException>(() => new HostingClientOptions(new Uri(url)));
        }

        [Theory]
        [InlineData("http://localhost:1234/")]
        [InlineData("http://127.0.0.1:1234/")]
        [InlineData("http://[::1]:1234/")]
        [InlineData("https://example.test/api/")]
        public void HttpsAndLoopbackBaseUrlsAreAccepted(string url)
        {
            Assert.Equal(new Uri(url), new HostingClientOptions(new Uri(url)).BaseUrl);
        }

        [Theory]
        [InlineData("https://other.example.test/items")]
        [InlineData("//other.example.test/items")]
        [InlineData("../items")]
        [InlineData("items#fragment")]
        public async Task PathsCannotEscapeBaseUrl(string path)
        {
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(200)));
            var client = new HostingApiClient(new HostingClientOptions(new Uri("https://example.test/api/")), transport);
            await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync("GET", path));
            Assert.Empty(transport.Requests);
        }

        [Fact]
        public async Task HttpClientTransportPreservesContentAndResponseHeaders()
        {
            var handler = new StubHandler((message, _) =>
            {
                Assert.Equal(HttpMethod.Post, message.Method);
                Assert.Equal("application/json", message.Content!.Headers.ContentType!.MediaType);
                Assert.Equal("Bearer sentinel-http-token", message.Headers.Authorization!.ToString());
                var response = new HttpResponseMessage(HttpStatusCode.Accepted)
                {
                    Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json")
                };
                response.Headers.Add("X-Request-Id", "request-http");
                return Task.FromResult(response);
            });
            using var httpClient = new HttpClient(handler);
            using var transport = new HttpClientHostingTransport(httpClient);
            var request = new HostingHttpRequest("POST", new Uri("https://example.test/items"),
                new[] { new KeyValuePair<string, string>("Authorization", "Bearer sentinel-http-token") },
                Encoding.UTF8.GetBytes("{}"), "application/json");
            var result = await transport.SendAsync(request, CancellationToken.None);
            Assert.Equal(202, result.StatusCode);
            Assert.Equal("request-http", result.Headers["x-request-id"]);
            Assert.StartsWith("application/json", result.Headers["content-type"], StringComparison.Ordinal);
            Assert.Equal("{\"ok\":true}", Encoding.UTF8.GetString(result.Body));
        }

        [Theory]
        [InlineData("GET")]
        [InlineData("HEAD")]
        [InlineData("DELETE")]
        [InlineData("POST")]
        public async Task ClientBodilessRequestReachesHandlerWithoutContent(string method)
        {
            var seen = new List<HttpRequestMessage>();
            var handler = new StubHandler((message, _) =>
            {
                seen.Add(message);
                Assert.Null(message.Content);
                Assert.Equal("Bearer " + ClientToken, message.Headers.Authorization!.ToString());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            using var httpClient = new HttpClient(handler);
            using var transport = new HttpClientHostingTransport(httpClient);
            await new HostingApiClient(ClientOptions(), transport).SendAsync(method, "items");
            Assert.Single(seen);
            Assert.Equal(method, seen[0].Method.Method);
        }

        [Fact]
        public async Task ClientPostWithBodyKeepsJsonContentType()
        {
            string? mediaType = null;
            string? payload = null;
            var handler = new StubHandler(async (message, _) =>
            {
                mediaType = message.Content!.Headers.ContentType!.MediaType;
                payload = await message.Content.ReadAsStringAsync();
                return new HttpResponseMessage(HttpStatusCode.Created);
            });
            using var httpClient = new HttpClient(handler);
            using var transport = new HttpClientHostingTransport(httpClient);
            await new HostingApiClient(ClientOptions(), transport).SendAsync("POST", "items", Encoding.UTF8.GetBytes("{\"a\":1}"));
            Assert.Equal("application/json", mediaType);
            Assert.Equal("{\"a\":1}", payload);
        }

        [Fact]
        public async Task TransportSendsNoContentTypeWithoutBody()
        {
            var handler = new StubHandler((message, _) =>
            {
                Assert.Null(message.Content);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            using var httpClient = new HttpClient(handler);
            using var transport = new HttpClientHostingTransport(httpClient);
            var request = new HostingHttpRequest("GET", new Uri("https://example.test/items"),
                Array.Empty<KeyValuePair<string, string>>(), null, "application/json");
            var result = await transport.SendAsync(request, CancellationToken.None);
            Assert.Equal(200, result.StatusCode);
        }

        [Fact]
        public async Task ContentHeaderWithoutBodyIsRejectedWithoutReplay()
        {
            int sends = 0;
            var handler = new StubHandler((_, _) =>
            {
                sends++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            using var httpClient = new HttpClient(handler);
            using var transport = new HttpClientHostingTransport(httpClient);
            var request = new HostingHttpRequest("GET", new Uri("https://example.test/items"),
                new[] { new KeyValuePair<string, string>("Content-Language", "en") });
            await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(request, CancellationToken.None));
            Assert.Equal(0, sends);
        }

        [Fact]
        public async Task DeterministicHandlerErrorIsNotReplayedAndHidesDetails()
        {
            int sends = 0;
            var handler = new StubHandler((_, _) =>
            {
                sends++;
                return Task.FromException<HttpResponseMessage>(new InvalidOperationException("Bearer " + ClientToken));
            });
            using var httpClient = new HttpClient(handler);
            using var transport = new HttpClientHostingTransport(httpClient);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new HostingApiClient(ClientOptions(), transport).SendAsync("GET", "items"));
            Assert.Equal(1, sends);
            Assert.DoesNotContain(ClientToken, error.ToString(), StringComparison.Ordinal);
            Assert.Null(error.InnerException);
        }

        [Fact]
        public async Task InjectedHttpClientTimeoutIsReplayableTransportFailure()
        {
            int sends = 0;
            var handler = new StubHandler(async (_, ct) =>
            {
                sends++;
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(50) };
            using var transport = new HttpClientHostingTransport(httpClient);
            var error = await Assert.ThrowsAsync<HostingTransportException>(() =>
                new HostingApiClient(ClientOptions(), transport).SendAsync("GET", "items"));
            Assert.Equal(3, sends);
            Assert.Null(error.InnerException);
        }

        private const string ClientToken = "sentinel-transport-client-token";

        private static HostingClientOptions ClientOptions() => new HostingClientOptions(new Uri("https://example.test/api/"))
        {
            TokenProvider = _ => Task.FromResult<string?>(ClientToken),
            Delay = (_, _) => Task.CompletedTask,
            Timeout = TimeSpan.FromSeconds(30)
        };

        [Fact]
        public async Task InjectedHttpClientRemainsUsableAfterTransportDisposal()
        {
            var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
            using var httpClient = new HttpClient(handler);
            var transport = new HttpClientHostingTransport(httpClient);
            transport.Dispose();
            using var result = await httpClient.GetAsync("https://example.test/");
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        }

        [Fact]
        public async Task HttpClientNetworkFailureDoesNotExposeOriginalMessage()
        {
            const string token = "sentinel-handler-token";
            using var httpClient = new HttpClient(new StubHandler((_, _) =>
                Task.FromException<HttpResponseMessage>(new HttpRequestException("Authorization: Bearer " + token))));
            using var transport = new HttpClientHostingTransport(httpClient);
            var request = new HostingHttpRequest("GET", new Uri("https://example.test/"),
                new[] { new KeyValuePair<string, string>("Authorization", "Bearer " + token) });
            var error = await Assert.ThrowsAsync<HostingTransportException>(() => transport.SendAsync(request, CancellationToken.None));
            Assert.DoesNotContain(token, error.ToString(), StringComparison.Ordinal);
            Assert.Null(error.InnerException);
        }

        [Fact]
        public async Task HttpClientCancellationHasNoCredentialMessage()
        {
            const string token = "sentinel-cancellation-token";
            using var cancellation = new CancellationTokenSource();
            using var httpClient = new HttpClient(new StubHandler((_, _) =>
            {
                cancellation.Cancel();
                return Task.FromException<HttpResponseMessage>(new OperationCanceledException(token));
            }));
            using var transport = new HttpClientHostingTransport(httpClient);
            var request = new HostingHttpRequest("GET", new Uri("https://example.test/"),
                Array.Empty<KeyValuePair<string, string>>());
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.SendAsync(request, cancellation.Token));
            Assert.DoesNotContain(token, error.ToString(), StringComparison.Ordinal);
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }

        [Fact]
        public void RequestAndResponseDefensivelyCopyBuffersAndHeaders()
        {
            byte[] body = { 1, 2, 3 };
            var headers = new[] { new KeyValuePair<string, string>("X-Example", "original") };
            var request = new HostingHttpRequest("POST", new Uri("https://example.test/"), headers, body);
            var response = new HostingHttpResponse(200, headers, body);
            body[0] = 42;
            headers[0] = new KeyValuePair<string, string>("X-Example", "changed");
            request.Body![0] = 99;
            response.Body[0] = 99;
            Assert.Equal((byte)1, request.Body![0]);
            Assert.Equal((byte)1, response.Body[0]);
            Assert.Equal("original", request.Header("X-Example"));
            Assert.Equal("original", response.Headers["x-example"]);
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
            public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => _send = send;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                _send(request, cancellationToken);
        }
    }
}
