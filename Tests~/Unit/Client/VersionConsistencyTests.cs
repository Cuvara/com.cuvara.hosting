#nullable enable
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Client
{
    /// <summary>Keeps the SDK version constant and the default User-Agent in step with package.json.</summary>
    public sealed class VersionConsistencyTests
    {
        [Fact]
        public void SdkVersionEqualsPackageJsonVersion()
        {
            Assert.Equal(HostingClientOptions.SdkVersion, PackageVersion());
        }

        [Fact]
        public void DefaultUserAgentCarriesPackageJsonVersion()
        {
            var options = new HostingClientOptions(new Uri("https://hosting.example.test/"));
            Assert.Equal("Cuvara.Hosting/" + PackageVersion(), options.UserAgent);
        }

        private static string PackageVersion([CallerFilePath] string sourceFile = "")
        {
            string? path = Walk(AppContext.BaseDirectory);
            if (path == null && sourceFile.Length > 0) path = Walk(Path.GetDirectoryName(sourceFile));
            if (path == null) throw new FileNotFoundException("package.json of com.cuvara.hosting was not found above " + AppContext.BaseDirectory);

            using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
            {
                string? version = document.RootElement.GetProperty("version").GetString();
                Assert.False(string.IsNullOrEmpty(version), "package.json has no version.");
                return version!;
            }
        }

        private static string? Walk(string? start)
        {
            string? directory = start;
            while (!string.IsNullOrEmpty(directory))
            {
                string candidate = Path.Combine(directory, "package.json");
                if (File.Exists(candidate) && IsHostingPackage(candidate)) return candidate;
                directory = Path.GetDirectoryName(directory);
            }

            return null;
        }

        private static bool IsHostingPackage(string path)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
                {
                    return document.RootElement.TryGetProperty("name", out JsonElement name) &&
                           name.GetString() == "com.cuvara.hosting";
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}
