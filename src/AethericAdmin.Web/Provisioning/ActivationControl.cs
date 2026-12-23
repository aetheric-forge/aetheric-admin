using System.Text.Json;

namespace AethericAdmin.Web.Provisioning;

public sealed record Intent(Guid Change, bool Enabled, Guid Request, string Revision, DateTimeOffset Changed);
public sealed record Observation(Guid Change, string State, DateTimeOffset Seen);
public sealed record ActivationStatus(Intent? Desired, string Observed, string Reconciliation);

public sealed class ActivationControl(IConfiguration configuration, InstitutionDeploymentResultStore history)
{
    private readonly Lock gate = new();
    private readonly string? desired = configuration["Activation:DesiredDirectory"];
    private readonly string? observed = configuration["Activation:ObservedDirectory"];
    public bool Configured => Directory.Exists(desired) && Directory.Exists(observed);
    private static string Slot(string directory, string module) => module switch
    {
        "world-forge" or "external-relations" => Path.Combine(directory, module + ".json"),
        _ => throw new ArgumentException("Unsupported activation slot.")
    };
    private static T? Read<T>(string directory, string module) where T : class =>
        File.Exists(Slot(directory, module)) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(Slot(directory, module)))
            ?? throw new InvalidDataException() : null;

    public ActivationStatus Status(string id = "world-forge")
    {
        if (!Configured) return new(null, "Unknown", "Unconfigured");
        try
        {
            var intent = Read<Intent>(desired!, id);
            var report = Read<Observation>(observed!, id);
            var fresh = report != null && (DateTimeOffset.UtcNow - report.Seen).TotalSeconds is >= -5 and < 120;
            var state = fresh && report!.State is "Running" or "Stopped" or "Failed" ? report.State : "Unknown";
            return new(intent, state, intent is null ? "No intent recorded" :
                report?.Change != intent.Change || !fresh ?
                    DateTimeOffset.UtcNow - intent.Changed > TimeSpan.FromMinutes(2) ? "Host confirmation overdue" : "Pending" :
                state == (intent.Enabled ? "Running" : "Stopped") ? "Confirmed" : "Reconciliation failed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { return new(null, "Unknown", "State unavailable"); }
    }

    public void Set(bool enabled, string id = "world-forge")
    {
        lock (gate)
        {
            if (!Configured) throw new InvalidOperationException();
            var module = PinnedInstitutions.Find(id) ?? throw new InvalidOperationException();
            var latest = history.List().FirstOrDefault(a => a.Institution == module.Id);
            if (enabled && (latest?.Succeeded != true || latest.Revision != module.Revision))
                throw new InvalidOperationException();
            var request = enabled ? latest!.RequestId : Guid.Empty;
            var current = Status(id);
            if (current.Desired?.Enabled == enabled && current.Desired.Request == request &&
                current.Reconciliation is "Pending" or "Confirmed") return;
            InstitutionDeploymentResultStore.Write(Slot(desired!, id),
                new Intent(Guid.NewGuid(), enabled, request, module.Revision, DateTimeOffset.UtcNow));
        }
    }
}
