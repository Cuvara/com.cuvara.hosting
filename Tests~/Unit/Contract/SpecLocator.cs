#nullable enable
using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Cuvara.Hosting.UnitTests.Contract
{
    /// <summary>Finds api/openapi.yaml by walking up from the test assembly, then from this source file.</summary>
    internal static class SpecLocator
    {
        public static string OpenApiPath([CallerFilePath] string sourceFile = "")
        {
            string? found = Walk(AppContext.BaseDirectory);
            if (found == null && sourceFile.Length > 0) found = Walk(Path.GetDirectoryName(sourceFile));
            if (found == null) throw new FileNotFoundException("api/openapi.yaml was not found above " + AppContext.BaseDirectory);
            return found;
        }

        private static string? Walk(string? start)
        {
            string? directory = start;
            while (!string.IsNullOrEmpty(directory))
            {
                string candidate = Path.Combine(directory, "api", "openapi.yaml");
                if (File.Exists(candidate)) return candidate;
                directory = Path.GetDirectoryName(directory);
            }

            return null;
        }
    }
}
