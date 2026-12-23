using System.Text.Json;

namespace AethericAdmin.Web.Provisioning;

public sealed record Attempt(Guid RequestId, string Institution, string Revision, DateTimeOffset Requested,
    bool? Succeeded = null, DateTimeOffset? Completed = null, bool Unconfirmed = false, string? FailureCode = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string State => Succeeded switch
    {
        true => "Succeeded", false => "Failed", null when Unconfirmed => "Delivery unknown", _ => "Pending"
    };
    [System.Text.Json.Serialization.JsonIgnore]
    public bool InFlight => Succeeded is null && !Unconfirmed && DateTimeOffset.UtcNow - Requested < TimeSpan.FromMinutes(15);
}

// Single active Admin host. Persist before publishing so even immediate replies can be correlated.
// Never serialize the outbound message or free-form provider diagnostics.
public sealed class InstitutionDeploymentResultStore(string directory)
{
    private readonly Lock gate = new();
    private string FileFor(Guid id) => Path.Combine(directory, $"{id:N}.json");

    internal static void Write<T>(string path, T value)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public Attempt[] List()
    {
        lock (gate)
        {
            Directory.CreateDirectory(directory);
            return Directory.EnumerateFiles(directory, "*.json").Select(Read)
                .OrderByDescending(a => a.Requested).ToArray();
        }
    }

    private static Attempt Read(string path) =>
        JsonSerializer.Deserialize<Attempt>(File.ReadAllBytes(path)) ?? throw new InvalidDataException();

    public void Begin(PinnedInstitution institution, Guid request, DateTimeOffset requested)
    {
        lock (gate)
        {
            if (List().Any(a => a.Institution == institution.Id && a.InFlight))
                throw new InvalidOperationException("Provisioning already pending.");
            Write(FileFor(request), new Attempt(request, institution.Id, institution.Revision, requested));
        }
    }

    private void Update(Guid id, Func<Attempt, Attempt> update)
    {
        lock (gate)
        {
            var path = FileFor(id);
            if (!File.Exists(path)) return;
            var attempt = Read(path);
            if (attempt.Succeeded is null) Write(path, update(attempt));
        }
    }

    public void Unconfirmed(Guid id) => Update(id, a => a with { Unconfirmed = true });
    // Worker versions may send a bare code, a review message or a step outcome.
    // Never retain arbitrary provider text, source paths or error targets.
    private static string? SafeFailure(IReadOnlyList<string>? issues)
    {
        foreach (var issue in issues ?? [])
        {
            var code = issue?.Split(':', 2)[0];
            if (code is "source.rate_limited" or "source.network" or "source.timeout" or "source.not_found"
                or "source.http" or "source.response" or "source.commit_mismatch" or "review.source_missing"
                or "parent.catalog_unavailable" or "parent.environment_mismatch" or "parent.owner_mismatch"
                or "deployment.connection_changed" or "deployment.superseded" or "consumer.delivery_failed"
                or "consumer.module_delivery_unconfigured" or "consumer.target_identity_mismatch"
                or "consumer.target_unconfigured" or "consumer.scoped_credentials_missing")
                return code;
            if (issue == "owned:knowledge: Failed (operation.failed)") return "knowledge.operation_failed";
        }
        return null;
    }

    public void Record(InstitutionDeploymentCompleted result) => Update(result.RequestId,
        a => a with { Succeeded = result.Succeeded, Completed = result.CompletedAtUtc, Unconfirmed = false,
            FailureCode = result.Succeeded ? null : SafeFailure(result.Issues) });
}
