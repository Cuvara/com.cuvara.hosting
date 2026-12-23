#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Client
{
    public sealed class RetryAndRedactionTests
    {
        private const string Token = "sentinel-credential-123456";

        [Fact]
        public async Task RetryBudgetAndTokenRefreshArePerLogicalRequest()
        {
            int acquisitions = 0, keys = 0, delays = 0;
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(503)));
            var options = Options();
            options.TokenProvider = _ => Task.FromResult<string?>(Token + ++acquisitions);
            options.IdempotencyKeyFactory = () => "key-" + ++keys;
            options.Delay = (_, _) => { delays++; return Task.CompletedTask; };
            var client = new HostingApiClient(options, transport);

            var failure = await Assert.ThrowsAsync<HostingApiException>(() => client.SendAsync("POST", "items"));

            Assert.Equal(3, transport.Requests.Count);
            Assert.Equal(3, acquisitions);
            Assert.Equal(2, delays);
            Assert.Equal(1, keys);
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal("key-1", transport.Requests[i].Header("Idempotency-Key"));
                Assert.Equal("Bearer " + Token + (i + 1), transport.Requests[i].Header("Authorization"));
            }
            Assert.DoesNotContain(Token, failure.ToString(), StringComparison.Ordinal);
            Assert.Null(failure.InnerException);
        }

        [Fact]
        public async Task DefaultKeysAreDistinctForSeparateCalls()
        {
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(200)));
            var client = new HostingApiClient(Options(), transport);
            await client.SendAsync("POST", "items");
            await client.SendAsync("POST", "items");
            string first = transport.Requests[0].Header("Idempotency-Key")!;
            string second = transport.Requests[1].Header("Idempotency-Key")!;
            Assert.Matches("^[a-f0-9]{32}$", first);
            Assert.Matches("^[a-f0-9]{32}$", second);
            Assert.NotEqual(first, second);
        }

        [Theory]
        [InlineData("GET", true)]
        [InlineData("HEAD", true)]
        [InlineData("PUT", true)]
        [InlineData("DELETE", true)]
        [InlineData("POST", true)]
        [InlineData("PATCH", false)]
        public async Task TransportFailuresOnlyReplayIdempotentRequests(string method, bool retries)
        {
            int attempts = 0;
            var transport = new StubTransport((_, _) => ++attempts == 1
                ? Task.FromException<HostingHttpResponse>(new HostingTransportException(Token))
                : Task.FromResult(new HostingHttpResponse(204)));
            var client = new HostingApiClient(Options(), transport);
            if (retries)
            {
                Assert.Equal(204, (await client.SendAsync(method, "items")).StatusCode);
                Assert.Equal(2, attempts);
            }
            else
            {
                var error = await Assert.ThrowsAsync<HostingTransportException>(() => client.SendAsync(method, "items"));
                Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
                Assert.Equal(1, attempts);
            }
        }

        [Fact]
        public async Task PatchWithCallerKeyReplaysAndRetainsBody()
        {
            byte[] original = Encoding.UTF8.GetBytes("{}");
            int attempts = 0;
            var transport = new StubTransport((request, _) =>
            {
                Assert.Equal("{}", Encoding.UTF8.GetString(request.Body!));
                Assert.Equal("patch-key", request.Header("Idempotency-Key"));
                return Task.FromResult(new HostingHttpResponse(++attempts == 1 ? 503 : 200));
            });
            await new HostingApiClient(Options(), transport).SendAsync("PATCH", "items", original,
                new RequestOptions { IdempotencyKey = "patch-key" });
            Assert.Equal(2, attempts);
        }

        [Theory]
        [InlineData(400)]
        [InlineData(401)]
        [InlineData(403)]
        [InlineData(404)]
        [InlineData(408)]
        [InlineData(409)]
        [InlineData(422)]
        [InlineData(500)]
        public async Task OtherFailuresDoNotReplay(int status)
        {
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(status)));
            await Assert.ThrowsAsync<HostingApiException>(() => new HostingApiClient(Options(), transport).SendAsync("GET", "items"));
            Assert.Single(transport.Requests);
        }

        [Theory]
        [InlineData(502)]
        [InlineData(503)]
        [InlineData(504)]
        public async Task RetryableServerErrorsRespectRequestBudget(int status)
        {
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(status)));
            await Assert.ThrowsAsync<HostingApiException>(() => new HostingApiClient(Options(), transport).SendAsync(
                "GET", "items", options: new RequestOptions { MaxRetries = 1 }));
            Assert.Equal(2, transport.Requests.Count);
        }

        [Theory]
        [InlineData(409)]
        [InlineData(429)]
        [InlineData(503)]
        public async Task RetryAfterSecondsAreCapped(int status)
        {
            TimeSpan? delay = null;
            int attempts = 0;
            var transport = new StubTransport((_, _) => Task.FromResult(++attempts == 1
                ? Response(status, "Retry-After", "3600") : new HostingHttpResponse(200)));
            var options = Options();
            options.Delay = (duration, _) => { delay = duration; return Task.CompletedTask; };
            await new HostingApiClient(options, transport).SendAsync("GET", "items");
            Assert.Equal(TimeSpan.FromSeconds(30), delay);
            Assert.Equal(2, attempts);
        }

        [Fact]
        public async Task RetryAfterHttpDateIsAccepted()
        {
            int attempts = 0;
            var transport = new StubTransport((_, _) => Task.FromResult(++attempts == 1
                ? Response(409, "Retry-After", DateTimeOffset.UtcNow.AddMinutes(5).ToString("r"))
                : new HostingHttpResponse(200)));
            var options = Options();
            options.Delay = (duration, _) => { Assert.Equal(TimeSpan.FromSeconds(30), duration); return Task.CompletedTask; };
            await new HostingApiClient(options, transport).SendAsync("GET", "items");
            Assert.Equal(2, attempts);
        }

        [Theory]
        [InlineData("invalid")]
        [InlineData("-1")]
        [InlineData("1.5")]
        [InlineData("2026-12-22")]
        [InlineData("2026-12-22T10:00:00Z")]
        public async Task InvalidRetryAfterDoesNotReplayConflict(string value)
        {
            var transport = new StubTransport((_, _) => Task.FromResult(Response(409, "Retry-After", value)));
            await Assert.ThrowsAsync<HostingApiException>(() => new HostingApiClient(Options(), transport).SendAsync("GET", "items"));
            Assert.Single(transport.Requests);
        }

        [Fact]
        public async Task ReflectedCredentialIsRedactedFromProblemAndNonJsonErrors()
        {
            string problem = "{\"title\":\"Bad " + Token + "\",\"detail\":\"" + Token + "\",\"extra\":\"" + Token + "\"}";
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(400,
                new[] { new KeyValuePair<string, string>("Content-Type", "application/json"),
                    new KeyValuePair<string, string>("X-Request-Id", Token) }, Encoding.UTF8.GetBytes(problem))));
            var error = await Assert.ThrowsAsync<HostingApiException>(() => new HostingApiClient(Options(), transport).SendAsync("GET", "items"));
            Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(Token, error.Problem!.Title!, StringComparison.Ordinal);
            Assert.DoesNotContain(Token, error.Problem.Extensions["extra"], StringComparison.Ordinal);
            Assert.DoesNotContain(Token, error.RequestId!, StringComparison.Ordinal);

            var nonJson = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(500,
                body: Encoding.UTF8.GetBytes("server echoed " + Token))));
            var nonJsonError = await Assert.ThrowsAsync<HostingApiException>(() => new HostingApiClient(Options(), nonJson).SendAsync("GET", "items"));
            Assert.DoesNotContain(Token, nonJsonError.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(Token, nonJsonError.ResponseBodyExcerpt!, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ProviderAndTransportExceptionDetailsAreNotRetained()
        {
            var transport = new StubTransport((_, _) => Task.FromException<HostingHttpResponse>(new HttpRequestException(Token)));
            var error = await Assert.ThrowsAsync<HostingTransportException>(() => new HostingApiClient(Options(), transport).SendAsync("GET", "items"));
            Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
            Assert.Null(error.InnerException);

            var options = Options();
            options.TokenProvider = _ => Task.FromException<string?>(new InvalidOperationException(Token));
            int providerSends = transport.Requests.Count;
            var providerError = await Assert.ThrowsAsync<HostingTokenProviderException>(() => new HostingApiClient(options, transport).SendAsync("GET", "items"));
            Assert.Equal(providerSends, transport.Requests.Count);
            Assert.Contains("access token", providerError.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Token, providerError.ToString(), StringComparison.Ordinal);
            Assert.Null(providerError.InnerException);
        }

        [Fact]
        public async Task MalformedProblemFallsBackToExcerpt()
        {
            var transport = new StubTransport((_, _) => Task.FromResult(new HostingHttpResponse(400,
                new[] { new KeyValuePair<string, string>("Content-Type", "application/problem+json") },
                Encoding.UTF8.GetBytes("{malformed " + Token))));
            var error = await Assert.ThrowsAsync<HostingApiException>(() => new HostingApiClient(Options(), transport).SendAsync("GET", "items"));
            Assert.Null(error.Problem);
            Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(Token, error.ResponseBodyExcerpt!, StringComparison.Ordinal);
        }

        [Fact]
        public void ResponseBodyExcerptNeverSplitsSurrogatePair()
        {
            string body = new string('a', 511) + "\U0001F600" + "tail";
            var error = new HostingApiException(500, responseBodyExcerpt: body);
            Assert.Equal(new string('a', 511), error.ResponseBodyExcerpt);

            var plain = new HostingApiException(500, responseBodyExcerpt: new string('b', 600));
            Assert.Equal(512, plain.ResponseBodyExcerpt!.Length);
        }

        [Fact]
        public void UnknownProblemFieldsPreserveNumbersAndContainers()
        {
            const string large = "12345678901234567890123456789012345678901234567890";
            var problem = ProblemDetails.Parse(Encoding.UTF8.GetBytes(
                "{\"title\":null,\"unknown\":[{\"value\":" + large + "},true,false,null,\"escaped\\ntext\"],\"status\":400}"));
            Assert.Null(problem.Title);
            Assert.Equal(400, problem.Status);
            Assert.Equal("[{\"value\":" + large + "},true,false,null,\"escaped\\ntext\"]", problem.Extensions["unknown"]);
        }

        private static HostingClientOptions Options() => new HostingClientOptions(new Uri("https://hosting.example.test/api/"))
        {
            TokenProvider = _ => Task.FromResult<string?>(Token),
            Delay = (_, _) => Task.CompletedTask
        };

        private static HostingHttpResponse Response(int status, string name, string value) =>
            new HostingHttpResponse(status, new[] { new KeyValuePair<string, string>(name, value) });
    }

    internal sealed class StubTransport : IHostingHttpTransport
    {
        private readonly Func<HostingHttpRequest, CancellationToken, Task<HostingHttpResponse>> _send;
        public StubTransport(Func<HostingHttpRequest, CancellationToken, Task<HostingHttpResponse>> send) => _send = send;
        public List<HostingHttpRequest> Requests { get; } = new List<HostingHttpRequest>();
        public Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return _send(request, ct);
        }
    }
}
