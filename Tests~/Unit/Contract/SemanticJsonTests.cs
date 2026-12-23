#nullable enable
using System.Linq;
using System.Text;
using Cuvara.Hosting.UnitTests.Generated;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Contract
{
    /// <summary>The comparison behind the example round-trip tests: top-level scalars and null, numbers, key order.</summary>
    public sealed class SemanticJsonTests
    {
        private static byte[] Utf8(string json) => Encoding.UTF8.GetBytes(json);

        [Theory]
        [InlineData("null", "null")]
        [InlineData("true", "true")]
        [InlineData("\"page_02\"", "\"page_02\"")]
        [InlineData("20000", "20000")]
        [InlineData("16", "16.0")]
        [InlineData("{\"a\":1,\"b\":[1,2]}", "{\"b\":[1,2],\"a\":1}")]
        public void EqualDocumentsHaveNoDifference(string left, string right)
        {
            Assert.Null(SemanticJson.Diff(Utf8(left), Utf8(right)));
        }

        [Theory]
        [InlineData("null", "\"null\"")]
        [InlineData("null", "0")]
        [InlineData("true", "false")]
        [InlineData("\"a\"", "\"b\"")]
        [InlineData("1", "2")]
        [InlineData("[1,2]", "[2,1]")]
        [InlineData("{\"a\":1}", "{\"a\":1,\"b\":2}")]
        [InlineData("{\"a\":1}", "{\"a\":null}")]
        public void DifferentDocumentsAreReported(string left, string right)
        {
            Assert.NotNull(SemanticJson.Diff(Utf8(left), Utf8(right)));
        }

        [Fact]
        public void AliasSchemaExamplesAreRoundTripped()
        {
            string[] aliases = { "HostId", "Port", "NextCursor" };
            foreach (string alias in aliases)
            {
                Assert.True(SpecExamples.All.Any(e => e.Schema == alias), "no example for alias schema " + alias);
            }

            Assert.Contains(SpecExamples.All, e => e.Schema == "NextCursor" && e.Json == "null");
        }
    }
}
