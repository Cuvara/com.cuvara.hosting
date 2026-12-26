#nullable enable

using System;
using System.Text;
using Cuvara.Hosting;
using Cuvara.Hosting.Json;
using Cuvara.Hosting.Models;

/// <summary>One generated-model round trip under NativeAOT: read a fixed Tenant and Operation, write them back, re-read the key fields.</summary>
internal static class GeneratedSmoke
{
    private const string TenantJson = "{\"id\":\"acme\",\"display_name\":\"Acme Games \\u2603\",\"created_at\":\"2026-12-08T07:00:00Z\"}";

    private const string OperationJson =
        "{\"id\":\"op_05\",\"tenant_id\":\"acme\",\"kind\":\"build\",\"status\":\"queued\",\"stack_id\":null,\"build_id\":\"bld_01\"," +
        "\"release_id\":null,\"created_at\":\"2026-12-08T08:00:00Z\",\"updated_at\":\"2026-12-08T08:00:00Z\",\"error\":null}";

    public static string? Run()
    {
        Tenant tenant = Tenant.FromJson(Encoding.UTF8.GetBytes(TenantJson));
        if (tenant.Id != "acme" || tenant.DisplayName != "Acme Games \u2603") return "tenant read";
        Tenant tenantAgain = Tenant.FromJson(tenant.ToJson());
        if (tenantAgain.Id != tenant.Id || tenantAgain.DisplayName != tenant.DisplayName || tenantAgain.CreatedAt != tenant.CreatedAt)
            return "tenant round trip";

        Operation operation = Operation.FromJson(Encoding.UTF8.GetBytes(OperationJson));
        if (operation.Kind.Kind != OperationKindKind.Build || operation.Status.Kind != OperationStatusKind.Queued ||
            operation.StackId != null || operation.BuildId != "bld_01") return "operation read";
        Operation operationAgain = Operation.FromJson(operation.ToJson());
        if (operationAgain.Id != "op_05" || operationAgain.Status.Value != "queued" || operationAgain.BuildId != "bld_01")
            return "operation round trip";

        byte[] viaName = GeneratedModels.RoundTrip("Tenant", Encoding.UTF8.GetBytes(TenantJson));
        if (Tenant.FromJson(viaName).Id != "acme") return "named round trip";

        try
        {
            CreateBuildRequest.FromJson(Encoding.UTF8.GetBytes("{}"));
            return "oneOf violation accepted";
        }
        catch (JsonException)
        {
        }

        if (ContractInfo.OperationCount != 53 || ContractInfo.OperationIds.Length != 53) return "contract info";
        return null;
    }
}
