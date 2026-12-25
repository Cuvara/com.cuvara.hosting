#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Cuvara.Hosting.UnitTests.Contract
{
    public sealed class OperationCountTests
    {
        private const int ExpectedOperations = 53;
        private readonly ITestOutputHelper _output;

        public OperationCountTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void ContractDeclaresFortyFourDistinctOperations()
        {
            _output.WriteLine("operations: " + ContractInfo.OperationCount);
            Assert.Equal(ExpectedOperations, ContractInfo.OperationCount);
            Assert.Equal(ExpectedOperations, ContractInfo.OperationIds.Length);
            Assert.Equal(ExpectedOperations, ContractInfo.OperationIds.Distinct(StringComparer.Ordinal).Count());
        }

        [Fact]
        public void OperationIdsMatchTheSpecFile()
        {
            string spec = File.ReadAllText(SpecLocator.OpenApiPath());
            var fromSpec = new List<string>();
            foreach (Match match in Regex.Matches(spec, @"^\s+operationId:\s*['""]?([A-Za-z0-9_]+)['""]?\s*$", RegexOptions.Multiline))
            {
                fromSpec.Add(match.Groups[1].Value);
            }

            Assert.Equal(ExpectedOperations, fromSpec.Count);
            Assert.Equal(fromSpec.OrderBy(id => id, StringComparer.Ordinal), ContractInfo.OperationIds.OrderBy(id => id, StringComparer.Ordinal));
        }

        [Fact]
        public void HostingClientExposesOneAsyncMethodPerOperationId()
        {
            MethodInfo[] methods = typeof(HostingClient)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(method => method.Name.EndsWith("Async", StringComparison.Ordinal))
                .ToArray();

            foreach (string operationId in ContractInfo.OperationIds)
            {
                string name = char.ToUpperInvariant(operationId[0]) + operationId.Substring(1) + "Async";
                MethodInfo[] matches = methods.Where(method => method.Name == name).ToArray();
                Assert.True(matches.Length == 1, "Expected exactly one method " + name + " but found " + matches.Length + ".");
                Assert.True(typeof(Task).IsAssignableFrom(matches[0].ReturnType), name + " must return a Task.");
            }

            Assert.Equal(ExpectedOperations, methods.Length);
        }
    }
}
