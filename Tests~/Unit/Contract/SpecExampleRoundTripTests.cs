#nullable enable
using System.Collections.Generic;
using System.Text;
using Cuvara.Hosting.UnitTests.Generated;
using Xunit;
using Xunit.Abstractions;

namespace Cuvara.Hosting.UnitTests.Contract
{
    /// <summary>Every example of api/openapi.yaml that belongs to a component schema is read into its generated model and written back.</summary>
    public sealed class SpecExampleRoundTripTests
    {
        private readonly ITestOutputHelper _output;

        public SpecExampleRoundTripTests(ITestOutputHelper output)
        {
            _output = output;
        }

        public static IEnumerable<object[]> Cases()
        {
            foreach (var example in SpecExamples.All)
            {
                yield return new object[] { example.Schema, example.Source, example.Json };
            }
        }

        [Fact]
        public void SpecExamplesAreNotEmpty()
        {
            _output.WriteLine("spec examples tested: " + SpecExamples.All.Length);
            Assert.True(SpecExamples.All.Length > 0);
        }

        [Fact]
        public void EveryExampleSchemaHasAGeneratedModel()
        {
            var known = new HashSet<string>(GeneratedModels.SchemaNames);
            foreach (var example in SpecExamples.All)
            {
                Assert.True(known.Contains(example.Schema), "No generated model for schema " + example.Schema + " (" + example.Source + ").");
            }
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void ExampleRoundTripsThroughItsModel(string schema, string source, string json)
        {
            byte[] input = Encoding.UTF8.GetBytes(json);

            byte[] output = GeneratedModels.RoundTrip(schema, input);

            string? difference = SemanticJson.Diff(input, output);
            Assert.True(difference == null, schema + " at " + source + ": " + difference);
        }
    }
}
