#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Cuvara.Hosting.Json;
using Cuvara.Hosting.Models;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Contract
{
    /// <summary>
    /// Generated-model behaviour that the plain example round trip does not cover: the required-only
    /// oneOf rule, free-form JSON values, enums with an Unknown fallback, and absent versus explicit null.
    /// The contract has no tagged union (oneOf without discriminator and with distinct shapes), so
    /// CreateBuildRequest is the only exactly-one rule under test here; the union path is compiled and
    /// run by sdk/codegen/test/union.test.mjs against a synthetic fixture.
    /// </summary>
    public sealed class ModelBehaviorTests
    {
        private static byte[] Utf8(string json) => Encoding.UTF8.GetBytes(json);

        // --- CreateBuildRequest: oneOf [commit_sha] | [ref] -------------------------------------------

        [Theory]
        [InlineData("{}")]
        [InlineData("{\"engine_version\":\"1.4.0\"}")]
        public void CreateBuildRequestWithNeitherBranchFailsToRead(string json)
        {
            Assert.Throws<JsonException>(() => { _ = CreateBuildRequest.FromJson(Utf8(json)); });
        }

        [Fact]
        public void CreateBuildRequestWithBothBranchesFailsToRead()
        {
            Assert.Throws<JsonException>(() => { _ = CreateBuildRequest.FromJson(Utf8("{\"commit_sha\":\"abc\",\"ref\":\"main\"}")); });
        }

        [Fact]
        public void CreateBuildRequestWithExactlyOneBranchReadsAndWrites()
        {
            CreateBuildRequest byCommit = CreateBuildRequest.FromJson(Utf8("{\"commit_sha\":\"abc\"}"));
            Assert.Equal("abc", byCommit.CommitSha);
            Assert.False(byCommit.IsRefSet);

            CreateBuildRequest byRef = CreateBuildRequest.FromJson(Utf8("{\"ref\":\"main\",\"engine_version\":\"1.4.0\"}"));
            Assert.Equal("main", byRef.Ref);
            Assert.False(byRef.IsCommitShaSet);
            Assert.Null(SemanticJson.Diff(Utf8("{\"ref\":\"main\",\"engine_version\":\"1.4.0\"}"), byRef.ToJson()));
        }

        [Fact]
        public void CreateBuildRequestValidationRunsBeforeWrite()
        {
            var neither = new CreateBuildRequest();
            Assert.Throws<InvalidOperationException>(() => neither.Validate());
            Assert.Throws<InvalidOperationException>(() => { _ = neither.ToJson(); });

            var both = new CreateBuildRequest { CommitSha = "abc", Ref = "main" };
            Assert.Throws<InvalidOperationException>(() => both.Validate());
            Assert.Throws<InvalidOperationException>(() => { _ = both.ToJson(); });
        }

        // --- AuditEvent.details: free-form JsonValue ---------------------------------------------------

        [Fact]
        public void AuditEventDetailsRoundTripNestedObjectsArraysAndScalars()
        {
            AuditEventPage page = AuditEventPage.FromJson(ExampleSource.Utf8("AuditEventPage"));
            AuditEvent auditEvent = page.Items[0];
            auditEvent.Details.Clear();
            auditEvent.Details["text"] = JsonValue.FromString("quote \" and \u2603");
            auditEvent.Details["count"] = JsonValue.FromNumber("1.50");
            auditEvent.Details["flag"] = JsonValue.True;
            auditEvent.Details["nothing"] = JsonValue.Null;
            auditEvent.Details["nested"] = JsonValue.FromJson(Utf8("{\"a\":{\"b\":[1,\"two\",null,{\"c\":false}]},\"empty\":{}}"));
            auditEvent.Details["list"] = JsonValue.FromJson(Utf8("[[],[1,2],{\"k\":\"v\"}]"));

            byte[] written = page.ToJson();
            AuditEvent reread = AuditEventPage.FromJson(written).Items[0];

            Assert.Equal(6, reread.Details.Count);
            Assert.Equal("quote \" and \u2603", reread.Details["text"].StringValue);
            Assert.Equal("1.50", reread.Details["count"].NumberText);
            Assert.Equal(JsonKind.Boolean, reread.Details["flag"].Kind);
            Assert.True(reread.Details["flag"].BooleanValue);
            Assert.Equal(JsonKind.Null, reread.Details["nothing"].Kind);

            JsonValue nested = reread.Details["nested"];
            Assert.Equal(JsonKind.Object, nested.Kind);
            Assert.True(nested.TryGetMember("a", out JsonValue a));
            Assert.True(a.TryGetMember("b", out JsonValue b));
            Assert.Equal(JsonKind.Array, b.Kind);
            Assert.Equal(4, b.Items!.Count);
            Assert.Equal("1", b.Items[0].NumberText);
            Assert.Equal("two", b.Items[1].StringValue);
            Assert.Equal(JsonKind.Null, b.Items[2].Kind);
            Assert.True(b.Items[3].TryGetMember("c", out JsonValue c));
            Assert.False(c.BooleanValue);
            Assert.True(nested.TryGetMember("empty", out JsonValue empty));
            Assert.Equal(JsonKind.Object, empty.Kind);
            Assert.Empty(empty.Members!);

            JsonValue list = reread.Details["list"];
            Assert.Equal(3, list.Items!.Count);
            Assert.Equal(JsonKind.Array, list.Items[0].Kind);
            Assert.Equal(2, list.Items[1].Items!.Count);
            Assert.True(list.Items[2].TryGetMember("k", out JsonValue k));
            Assert.Equal("v", k.StringValue);

            Assert.Null(SemanticJson.Diff(written, AuditEventPage.FromJson(written).ToJson()));
        }

        [Fact]
        public void JsonValueRejectsMalformedInput()
        {
            Assert.Throws<JsonException>(() => { _ = JsonValue.FromJson(Utf8("{\"a\":")); });
            Assert.Throws<JsonException>(() => { _ = JsonValue.FromJson(Utf8("[1,2")); });
        }

        // --- enums with an Unknown fallback ----------------------------------------------------------

        [Fact]
        public void UnknownEnumTextRoundTripsAndReportsUnknown()
        {
            byte[] input = Utf8("\"hibernating\"");
            HostState roundTripped = HostState.Read(NewReader(input));
            var roundTripWriter = new JsonWriter();
            roundTripped.Write(roundTripWriter);
            Assert.Equal(input, roundTripWriter.ToArray());

            HostState parsed = HostState.Read(NewReader(input));
            Assert.Equal(HostStateKind.Unknown, parsed.Kind);
            Assert.False(parsed.IsKnown);
            Assert.Equal("hibernating", parsed.Value);
            Assert.NotEqual(HostState.Active, parsed);
        }

        [Fact]
        public void UnknownEnumInsideAModelRoundTripsUnchanged()
        {
            string json = ExampleSource.Json("Host").Replace("\"state\":\"active\"", "\"state\":\"hibernating\"");
            Assert.Contains("hibernating", json, StringComparison.Ordinal);

            Host host = Host.FromJson(Utf8(json));

            Assert.Equal(HostStateKind.Unknown, host.State.Kind);
            Assert.Equal("hibernating", host.State.Value);
            Assert.Null(SemanticJson.Diff(Utf8(json), host.ToJson()));
        }

        [Fact]
        public void KnownEnumTextMapsToItsKind()
        {
            HostState active = HostState.Read(NewReader(Utf8("\"active\"")));
            Assert.Equal(HostStateKind.Active, active.Kind);
            Assert.True(active.IsKnown);
            Assert.Equal(HostState.Active, active);
        }

        [Fact]
        public void EnumRejectsNonStringTokens()
        {
            Assert.Throws<JsonException>(() => { _ = HostState.Read(NewReader(Utf8("7"))); });
        }

        // --- absent versus explicit null ---------------------------------------------------------------

        private const string TokenBase = "\"name\":\"ci\",\"tenant_ids\":[\"acme\"],\"scopes\":[\"operate\"]";

        [Fact]
        public void AbsentOptionalPropertyStaysAbsent()
        {
            byte[] input = Utf8("{" + TokenBase + "}");
            IssueApiTokenRequest request = IssueApiTokenRequest.FromJson(input);

            Assert.False(request.IsExpiresAtSet);
            Assert.Null(request.ExpiresAt);
            byte[] output = request.ToJson();
            Assert.Null(SemanticJson.Diff(input, output));
            Assert.DoesNotContain("expires_at", Encoding.UTF8.GetString(output), StringComparison.Ordinal);
        }

        [Fact]
        public void ExplicitNullOptionalPropertyStaysNull()
        {
            byte[] input = Utf8("{" + TokenBase + ",\"expires_at\":null}");
            IssueApiTokenRequest request = IssueApiTokenRequest.FromJson(input);

            Assert.True(request.IsExpiresAtSet);
            Assert.Null(request.ExpiresAt);
            byte[] output = request.ToJson();
            Assert.Null(SemanticJson.Diff(input, output));
            Assert.Contains("\"expires_at\":null", Encoding.UTF8.GetString(output), StringComparison.Ordinal);
        }

        [Fact]
        public void AbsentAndExplicitNullSerialiseDifferently()
        {
            IssueApiTokenRequest absent = IssueApiTokenRequest.FromJson(Utf8("{" + TokenBase + "}"));
            IssueApiTokenRequest explicitNull = IssueApiTokenRequest.FromJson(Utf8("{" + TokenBase + ",\"expires_at\":null}"));

            Assert.NotNull(SemanticJson.Diff(absent.ToJson(), explicitNull.ToJson()));
        }

        [Fact]
        public void SettingAndClearingAnOptionalPropertyTogglesPresence()
        {
            IssueApiTokenRequest request = IssueApiTokenRequest.FromJson(Utf8("{" + TokenBase + "}"));

            request.ExpiresAt = null;
            Assert.True(request.IsExpiresAtSet);
            Assert.Contains("\"expires_at\":null", Encoding.UTF8.GetString(request.ToJson()), StringComparison.Ordinal);

            request.ExpiresAt = "2027-01-01T00:00:00Z";
            Assert.Contains("\"expires_at\":\"2027-01-01T00:00:00Z\"", Encoding.UTF8.GetString(request.ToJson()), StringComparison.Ordinal);

            request.ClearExpiresAt();
            Assert.False(request.IsExpiresAtSet);
            Assert.DoesNotContain("expires_at", Encoding.UTF8.GetString(request.ToJson()), StringComparison.Ordinal);
        }

        [Fact]
        public void MissingRequiredPropertyFailsLoudly()
        {
            JsonException exception = Assert.Throws<JsonException>(() => { _ = IssueApiTokenRequest.FromJson(Utf8("{\"name\":\"ci\",\"scopes\":[]}")); });
            Assert.Contains("tenant_ids", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void UnknownMembersAreSkippedOnRead()
        {
            IssueApiTokenRequest request = IssueApiTokenRequest.FromJson(
                Utf8("{\"future\":{\"deep\":[1,2,{\"x\":null}]}," + TokenBase + "}"));
            Assert.Equal("ci", request.Name);
        }

        private static JsonReader NewReader(byte[] utf8)
        {
            var reader = new JsonReader(utf8);
            Assert.True(reader.Read());
            return reader;
        }
    }
}
