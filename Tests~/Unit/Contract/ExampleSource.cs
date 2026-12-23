#nullable enable
using System;
using System.Text;
using Cuvara.Hosting.UnitTests.Generated;

namespace Cuvara.Hosting.UnitTests.Contract
{
    /// <summary>Looks up spec examples by component schema name.</summary>
    internal static class ExampleSource
    {
        public static string Json(string schema)
        {
            foreach (var example in SpecExamples.All)
            {
                if (string.Equals(example.Schema, schema, StringComparison.Ordinal)) return example.Json;
            }

            throw new InvalidOperationException("The spec has no example for schema " + schema + ".");
        }

        public static byte[] Utf8(string schema) => Encoding.UTF8.GetBytes(Json(schema));
    }
}
