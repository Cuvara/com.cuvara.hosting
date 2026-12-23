#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cuvara.Hosting.Models;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Contract
{
    /// <summary>The generated HostingClient against a fake transport: wire shape of requests and typed results.</summary>
    public sealed class HostingClientContractTests
    {
        private static readonly KeyValuePair<string, string> JsonContentType =
            new KeyValuePair<string, string>("Content-Type", "application/json");

        private static HostingClient NewClient(FakeTransport transport)
        {
            var options = new HostingClientOptions(new Uri("https://hosting.example.test" + ContractInfo.ServerPath))
            {
                MaxRetries = 0,
                Delay = (_, _) => Task.CompletedTask,
            };
            return new HostingClient(options, transport);
        }

        private static HostingHttpResponse Json(int status, string json, params KeyValuePair<string, string>[] extraHeaders)
        {
            var headers = new List<KeyValuePair<string, string>> { JsonContentType };
            headers.AddRange(extraHeaders);
            return new HostingHttpResponse(status, headers, Encoding.UTF8.GetBytes(json));
        }

        [Fact]
        public async Task PostSendsCallerIdempotencyKeyAndBodyAndParsesTypedResponse()
        {
            var transport = new FakeTransport(_ => Json(201, ExampleSource.Json("Tenant"),
                new KeyValuePair<string, string>("Location", "/v0/tenants/acme")));
            HostingClient client = NewClient(transport);

            CreateTenantResponse response = await client.CreateTenantAsync(
                new CreateTenantRequest { Id = "acme", DisplayName = "Acme Games" },
                new RequestOptions { IdempotencyKey = "key-123" });

            HostingHttpRequest request = Assert.Single(transport.Requests);
            Assert.Equal("POST", request.Method);
            Assert.Equal("https://hosting.example.test/v0/tenants", request.Url.AbsoluteUri);
            Assert.Equal("key-123", request.Header("Idempotency-Key"));
            Assert.Null(SemanticJson.Diff(ExampleSource.Utf8("CreateTenantRequest"), request.Body!));
            Assert.Equal(201, response.StatusCode);
            Assert.Equal("/v0/tenants/acme", response.Location);
            Assert.Equal("acme", response.Body.Id);
            Assert.Equal("Acme Games", response.Body.DisplayName);
        }

        [Fact]
        public async Task PostWithoutCallerKeyGetsAGeneratedIdempotencyKey()
        {
            var transport = new FakeTransport(_ => Json(202, ExampleSource.Json("Operation")));
            HostingClient client = NewClient(transport);

            CreateBuildResponse response = await client.CreateBuildAsync("acme", new CreateBuildRequest { Ref = "main" });

            HostingHttpRequest request = Assert.Single(transport.Requests);
            Assert.False(string.IsNullOrEmpty(request.Header("Idempotency-Key")));
            Assert.Equal(202, response.StatusCode);
            Assert.Equal(OperationKindKind.Build, response.Body.Kind.Kind);
            Assert.Equal("bld_01", response.Body.BuildId);
        }

        [Fact]
        public async Task DeleteSendsIdempotencyKeyAndEscapesThePathParameter()
        {
            var transport = new FakeTransport(_ => new HostingHttpResponse(204));
            HostingClient client = NewClient(transport);

            await client.RevokeApiTokenAsync("tok/1 x");

            HostingHttpRequest request = Assert.Single(transport.Requests);
            Assert.Equal("DELETE", request.Method);
            Assert.False(string.IsNullOrEmpty(request.Header("Idempotency-Key")));
            Assert.EndsWith("/api-tokens/tok%2F1%20x", request.Url.AbsoluteUri, StringComparison.Ordinal);
        }

        [Fact]
        public async Task GetSendsNoIdempotencyKey()
        {
            var transport = new FakeTransport(_ => Json(200, ExampleSource.Json("Tenant")));
            HostingClient client = NewClient(transport);

            Tenant tenant = await client.GetTenantAsync("acme");

            HostingHttpRequest request = Assert.Single(transport.Requests);
            Assert.Equal("GET", request.Method);
            Assert.Null(request.Header("Idempotency-Key"));
            Assert.Null(request.Body);
            Assert.Equal("acme", tenant.Id);
        }

        [Fact]
        public async Task PathAndQueryParametersAreEscapedAndSerialised()
        {
            var transport = new FakeTransport(_ => Json(200, ExampleSource.Json("UsageResponse")));
            HostingClient client = NewClient(transport);

            UsageResponse usage = await client.ListUsageAsync("acme/x y?#", "2026-12-01", "2026-12-02", "a&b=c");

            HostingHttpRequest request = Assert.Single(transport.Requests);
            Assert.Equal(
                "https://hosting.example.test/v0/tenants/acme%2Fx%20y%3F%23/usage?from=2026-12-01&to=2026-12-02&metric=a%26b%3Dc",
                request.Url.AbsoluteUri);
            Assert.Equal("acme", usage.TenantId);
            Assert.Equal(2, usage.Records.Count);
        }

        [Fact]
        public async Task OptionalQueryParametersAreOmittedWhenNull()
        {
            var transport = new FakeTransport(_ => Json(200, ExampleSource.Json("HostPage")));
            HostingClient client = NewClient(transport);

            HostPage page = await client.ListHostsAsync();
            await client.ListHostsAsync("next page", 25);

            Assert.Equal(2, transport.Requests.Count);
            Assert.Equal("https://hosting.example.test/v0/hosts", transport.Requests[0].Url.AbsoluteUri);
            Assert.Equal("https://hosting.example.test/v0/hosts?cursor=next%20page&limit=25", transport.Requests[1].Url.AbsoluteUri);
            Assert.Single(page.Items);
            Assert.Null(page.NextCursor);
        }

        [Fact]
        public async Task ProblemJsonNotFoundSurfacesAsHostingApiException()
        {
            const string problem = "{\"type\":\"urn:hosting-platform:problem:not-found\",\"title\":\"Not found\",\"status\":404,\"detail\":\"No such host.\",\"instance\":\"/v0/hosts/ghost\"}";
            var transport = new FakeTransport(_ => new HostingHttpResponse(404,
                new[] { new KeyValuePair<string, string>("Content-Type", "application/problem+json") },
                Encoding.UTF8.GetBytes(problem)));
            HostingClient client = NewClient(transport);

            HostingApiException exception = await Assert.ThrowsAsync<HostingApiException>(() => client.GetHostAsync("ghost"));

            Assert.Equal(404, exception.StatusCode);
            Assert.NotNull(exception.Problem);
            Assert.Equal("urn:hosting-platform:problem:not-found", exception.Problem!.Type);
            Assert.Equal("Not found", exception.Problem.Title);
            Assert.Equal(404, exception.Problem.Status);
            Assert.Single(transport.Requests);
        }

        // exportUsage declares two response media types: application/json (UsageExportResponse) and text/csv.
        private const string UsageCsv = "tenant_id,day,metric,value\r\nacme,2026-12-01,ccu_minutes,30\r\n";

        [Fact]
        public async Task MultiMediaResponseWithJsonContentTypeFillsTheJsonBody()
        {
            var transport = new FakeTransport(_ => new HostingHttpResponse(200,
                new[] { new KeyValuePair<string, string>("Content-Type", "Application/JSON; charset=utf-8") },
                ExampleSource.Utf8("UsageExportResponse")));
            HostingClient client = NewClient(transport);

            ExportUsageResponse response = await client.ExportUsageAsync("2026-12-01", "2026-12-02");

            Assert.Equal(200, response.StatusCode);
            Assert.Equal("application/json", response.ContentType);
            Assert.NotNull(response.Json);
            Assert.NotEmpty(response.Json!.Records);
            Assert.Null(response.Csv);
        }

        [Fact]
        public async Task MultiMediaResponseWithCsvContentTypeFillsTheCsvBody()
        {
            var transport = new FakeTransport(_ => new HostingHttpResponse(200,
                new[] { new KeyValuePair<string, string>("Content-Type", "text/csv; charset=utf-8") },
                Encoding.UTF8.GetBytes(UsageCsv)));
            HostingClient client = NewClient(transport);

            ExportUsageResponse response = await client.ExportUsageAsync("2026-12-01", "2026-12-02", new ExportUsageFormat("csv"));

            Assert.Equal("text/csv", response.ContentType);
            Assert.Equal(UsageCsv, response.Csv);
            Assert.Null(response.Json);
            Assert.EndsWith("format=csv", Assert.Single(transport.Requests).Url.Query, StringComparison.Ordinal);
        }

        [Fact]
        public async Task MultiMediaResponseWithoutContentTypeIsReadAsTheFirstDeclaredMediaTypeJson()
        {
            var transport = new FakeTransport(_ => new HostingHttpResponse(200,
                new KeyValuePair<string, string>[0],
                ExampleSource.Utf8("UsageExportResponse")));
            HostingClient client = NewClient(transport);

            ExportUsageResponse response = await client.ExportUsageAsync("2026-12-01", "2026-12-02");

            Assert.Null(response.ContentType);
            Assert.NotNull(response.Json);
            Assert.Null(response.Csv);
        }

        [Fact]
        public async Task MultiMediaResponseWithUndeclaredContentTypeThrows()
        {
            var transport = new FakeTransport(_ => new HostingHttpResponse(200,
                new[] { new KeyValuePair<string, string>("Content-Type", "application/xml") },
                Encoding.UTF8.GetBytes("<usage/>")));
            HostingClient client = NewClient(transport);

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => client.ExportUsageAsync("2026-12-01", "2026-12-02"));

            Assert.Contains("not declared by the contract", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task RequiredArgumentsAreChecked()
        {
            var transport = new FakeTransport(_ => new HostingHttpResponse(204));
            HostingClient client = NewClient(transport);

            await Assert.ThrowsAsync<ArgumentNullException>(() => client.GetHostAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.CreateTenantAsync(null!));
            Assert.Empty(transport.Requests);
        }

        private sealed class FakeTransport : IHostingHttpTransport
        {
            private readonly Func<HostingHttpRequest, HostingHttpResponse> _respond;

            public FakeTransport(Func<HostingHttpRequest, HostingHttpResponse> respond)
            {
                _respond = respond;
            }

            public List<HostingHttpRequest> Requests { get; } = new List<HostingHttpRequest>();

            public Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Requests.Add(request);
                return Task.FromResult(_respond(request));
            }
        }
    }

    internal static class ContractRequestExtensions
    {
        public static string? Header(this HostingHttpRequest request, string name)
        {
            foreach (KeyValuePair<string, string> header in request.Headers)
            {
                if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)) return header.Value;
            }

            return null;
        }
    }
}
