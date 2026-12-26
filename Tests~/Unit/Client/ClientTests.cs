#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cuvara.Hosting;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Client
{
    public sealed class ClientTests
    {
        [Fact]
        public async Task TokenOnlyAppearsInAuthorizationHeader()
        {
            const string token = "sentinel-token-never-log-this";
            var fake = new FakeTransport(new HostingHttpResponse(200));
            var options = NewOptions(fake, token);
            var client = new HostingApiClient(options, fake);

            await client.SendAsync("GET", "v1/health");

            Assert.Equal("Bearer " + token, fake.Requests[0].Header("Authorization"));
            Assert.DoesNotContain(token, options.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(token, fake.Requests[0].ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(token, client.ToString(), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("POST")]
        [InlineData("PUT")]
        [InlineData("DELETE")]
        public async Task PostPutAndDeleteGetStableIdempotencyKey(string method)
        {
            var fake = new FakeTransport(new HostingHttpResponse(503), new HostingHttpResponse(200));
            var options = NewOptions(fake, null);
            options.Delay = (_, _) => Task.CompletedTask;
            var client = new HostingApiClient(options, fake);

            await client.SendAsync(method, "v1/items");

            Assert.Equal(2, fake.Requests.Count);
            var first = fake.Requests[0].Header("Idempotency-Key");
            Assert.False(string.IsNullOrEmpty(first));
            Assert.Equal(first, fake.Requests[1].Header("Idempotency-Key"));
        }

        [Fact]
        public async Task GetHasNoIdempotencyKeyAndPatchWithoutKeyDoesNotRetry()
        {
            var getTransport = new FakeTransport(new HostingHttpResponse(503), new HostingHttpResponse(200));
            var getOptions = NewOptions(getTransport, null);
            getOptions.Delay = (_, _) => Task.CompletedTask;
            await new HostingApiClient(getOptions, getTransport).SendAsync("GET", "v1/items");
            Assert.Null(getTransport.Requests[0].Header("Idempotency-Key"));
            Assert.Equal(2, getTransport.Requests.Count);

            var patchTransport = new FakeTransport(new HostingHttpResponse(503));
            var patchOptions = NewOptions(patchTransport, null);
            patchOptions.Delay = (_, _) => Task.CompletedTask;
            await Assert.ThrowsAsync<HostingApiException>(() =>
                new HostingApiClient(patchOptions, patchTransport).SendAsync("PATCH", "v1/items"));
            Assert.Single(patchTransport.Requests);
        }

        [Fact]
        public async Task PutWithoutCallerKeySendsOneGeneratedKeyOnEveryRetry()
        {
            var fake = new FakeTransport(new HostingHttpResponse(503), new HostingHttpResponse(503), new HostingHttpResponse(200));
            var options = NewOptions(fake, null);
            options.Delay = (_, _) => Task.CompletedTask;
            int keys = 0;
            options.IdempotencyKeyFactory = () => "put-key-" + ++keys;

            await new HostingApiClient(options, fake).SendAsync("PUT", "v1/items");

            Assert.Equal(3, fake.Requests.Count);
            Assert.Equal(1, keys);
            Assert.All(fake.Requests, request => Assert.Equal("put-key-1", request.Header("Idempotency-Key")));
        }

        [Fact]
        public async Task PutFailsWhenTheKeyFactoryReturnsNoKey()
        {
            var fake = new FakeTransport(new HostingHttpResponse(200));
            var options = NewOptions(fake, null);
            options.IdempotencyKeyFactory = () => null!;

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new HostingApiClient(options, fake).SendAsync("PUT", "v1/items"));
            Assert.Empty(fake.Requests);
        }

        [Theory]
        [InlineData("PUT")]
        [InlineData("PATCH")]
        public async Task CallerIdempotencyKeyIsUsed(string method)
        {
            var fake = new FakeTransport(new HostingHttpResponse(200));
            var options = NewOptions(fake, null);
            options.IdempotencyKeyFactory = () => throw new InvalidOperationException("The factory must not run when the caller gives a key.");
            await new HostingApiClient(options, fake).SendAsync(method, "v1/items", null,
                new RequestOptions { IdempotencyKey = "caller-key" });
            Assert.Equal("caller-key", fake.Requests[0].Header("Idempotency-Key"));
        }

        [Fact]
        public async Task RetryAfterControlsConflictRetryAndFourHundredNeverRetries()
        {
            var conflict = new FakeTransport(
                new HostingHttpResponse(409, new[] { new KeyValuePair<string, string>("Retry-After", "0") }),
                new HostingHttpResponse(200));
            var conflictOptions = NewOptions(conflict, null);
            conflictOptions.Delay = (_, _) => Task.CompletedTask;
            await new HostingApiClient(conflictOptions, conflict).SendAsync("GET", "v1/items");
            Assert.Equal(2, conflict.Requests.Count);

            var noHeader = new FakeTransport(new HostingHttpResponse(409));
            var noHeaderOptions = NewOptions(noHeader, null);
            await Assert.ThrowsAsync<HostingApiException>(() =>
                new HostingApiClient(noHeaderOptions, noHeader).SendAsync("GET", "v1/items"));
            Assert.Single(noHeader.Requests);

            var badRequest = new FakeTransport(new HostingHttpResponse(400));
            var badOptions = NewOptions(badRequest, null);
            await Assert.ThrowsAsync<HostingApiException>(() =>
                new HostingApiClient(badOptions, badRequest).SendAsync("GET", "v1/items"));
            Assert.Single(badRequest.Requests);
        }

        [Fact]
        public async Task ProblemDetailsAndNonJsonBodyAreMapped()
        {
            const string json = "{\"type\":\"https://example.test/problem\",\"title\":\"Nope\",\"status\":422,\"detail\":\"Bad value\",\"instance\":\"/x\",\"trace\":{\"id\":7}}";
            var problemTransport = new FakeTransport(new HostingHttpResponse(422,
                new[] { new KeyValuePair<string, string>("Content-Type", "application/problem+json"),
                        new KeyValuePair<string, string>("X-Request-Id", "request-42") },
                System.Text.Encoding.UTF8.GetBytes(json)));
            var problemOptions = NewOptions(problemTransport, null);
            var exception = await Assert.ThrowsAsync<HostingApiException>(() =>
                new HostingApiClient(problemOptions, problemTransport).SendAsync("GET", "v1/items"));
            Assert.Equal(422, exception.StatusCode);
            Assert.Equal("Nope", exception.Problem!.Title);
            Assert.Equal(422, exception.Problem.Status);
            Assert.Equal("Bad value", exception.Problem.Detail);
            Assert.Equal("request-42", exception.RequestId);
            Assert.Contains("trace", exception.Problem.Extensions.Keys);
            Assert.DoesNotContain(json, exception.Message, StringComparison.Ordinal);

            string body = new string('x', 700);
            var bodyTransport = new FakeTransport(new HostingHttpResponse(500,
                new[] { new KeyValuePair<string, string>("Content-Type", "text/plain") },
                System.Text.Encoding.UTF8.GetBytes(body)));
            var bodyOptions = NewOptions(bodyTransport, null);
            var bodyException = await Assert.ThrowsAsync<HostingApiException>(() =>
                new HostingApiClient(bodyOptions, bodyTransport).SendAsync("GET", "v1/items"));
            Assert.Null(bodyException.Problem);
            Assert.Equal(512, bodyException.ResponseBodyExcerpt!.Length);
            Assert.DoesNotContain(body, bodyException.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task PollerCompletesTimesOutAndCancels()
        {
            int calls = 0;
            var poller = new OperationPoller((_, _) => Task.CompletedTask);
            var result = await poller.WaitForCompletionAsync(
                _ => Task.FromResult(++calls), value => value >= 3, TimeSpan.Zero, TimeSpan.FromSeconds(1));
            Assert.Equal(3, result);

            var timeoutPoller = new OperationPoller((_, ct) => Task.Delay(TimeSpan.FromMilliseconds(2), ct));
            await Assert.ThrowsAsync<TimeoutException>(() => timeoutPoller.WaitForCompletionAsync(
                _ => Task.FromResult(1), _ => false, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(10)));

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poller.WaitForCompletionAsync(
                _ => Task.FromResult(1), _ => false, TimeSpan.Zero, TimeSpan.FromSeconds(1), cancellation.Token));
        }

        private static HostingClientOptions NewOptions(FakeTransport fake, string? token)
        {
            var options = new HostingClientOptions(new Uri("https://hosting.example.test/"))
            {
                TokenProvider = token == null ? null : _ => Task.FromResult<string?>(token),
                MaxRetries = 2
            };
            return options;
        }

        private sealed class FakeTransport : IHostingHttpTransport
        {
            private readonly Queue<HostingHttpResponse> _responses;
            public FakeTransport(params HostingHttpResponse[] responses) => _responses = new Queue<HostingHttpResponse>(responses);
            public List<HostingHttpRequest> Requests { get; } = new List<HostingHttpRequest>();
            public Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Requests.Add(request);
                return Task.FromResult(_responses.Count == 0 ? new HostingHttpResponse(500) : _responses.Dequeue());
            }
        }
    }

    internal static class RequestTestExtensions
    {
        public static string? Header(this HostingHttpRequest request, string name)
        {
            return request.Headers.FirstOrDefault(header =>
                string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        }
    }
}
