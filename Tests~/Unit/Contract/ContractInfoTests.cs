#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace Cuvara.Hosting.UnitTests.Contract
{
    public sealed class ContractInfoTests
    {
        private readonly ITestOutputHelper _output;

        public ContractInfoTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void OpenApiSha256MatchesTheSpecFile()
        {
            byte[] bytes = File.ReadAllBytes(SpecLocator.OpenApiPath());
            string expected = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            _output.WriteLine("openapi.yaml sha256: " + expected);
            Assert.Equal(ContractInfo.OpenApiSha256, expected);
        }

        [Fact]
        public void ContractVersionMatchesInfoVersion()
        {
            string[] lines = File.ReadAllLines(SpecLocator.OpenApiPath());
            int info = Array.FindIndex(lines, line => line.TrimEnd() == "info:");
            Assert.True(info >= 0, "info: block not found in api/openapi.yaml.");

            string? version = null;
            for (int i = info + 1; i < lines.Length && lines[i].Length > 0 && char.IsWhiteSpace(lines[i][0]); i++)
            {
                Match match = Regex.Match(lines[i], @"^\s+version:\s*['""]?([^'""\s#]+)['""]?\s*(#.*)?$");
                if (match.Success)
                {
                    version = match.Groups[1].Value;
                    break;
                }
            }

            Assert.NotNull(version);
            Assert.Equal(ContractInfo.ContractVersion, version);
        }

        [Fact]
        public void ServerPathIsDeclared()
        {
            Assert.Equal("/v0", ContractInfo.ServerPath);
        }
    }
}
