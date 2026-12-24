using System.Security.Claims;
using System.Text.Json;

namespace AethericAdmin.Web.Workflow;

internal static class RealmRoles
{
    public static string[] Read(ClaimsIdentity identity)
    {
        var claims = identity.FindAll("realm_access").ToArray();
        if (claims.Length != 1 || claims[0].ValueType != "JSON") return [];
        try
        {
            using var document = JsonDocument.Parse(claims[0].Value);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("roles", out var roles) || roles.ValueKind != JsonValueKind.Array)
                return [];

            var result = new List<string>();
            foreach (var role in roles.EnumerateArray())
            {
                if (role.ValueKind != JsonValueKind.String) return [];
                result.Add(role.GetString()!);
            }
            return result.ToArray();
        }
        catch (JsonException) { return []; }
    }
}
