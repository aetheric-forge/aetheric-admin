using System.Text.Json;
using AethericForge.Runtime.Institutions.Campus.Participation;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using static AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle.IdentityState;

namespace WorldForge.GrantManagement;

public sealed record GrantRow(string Id, string Participant, string Role, string Scope, string Reason,
    string Issuer, string Source, DateTime Effective, DateTime? End, string? Revoker, string? RevocationReason);
public sealed record DeskView(Dictionary<string,string> Participants, Dictionary<string,string> Worlds,
    GrantRow[] History, bool JournalAvailable);

public sealed class GrantDesk(IMongoDatabase database, string? journal, TimeProvider clock)
{
    private readonly WorldGrantStore store = new(database, clock);
    private readonly IMongoCollection<BsonDocument> worlds = database.GetCollection<BsonDocument>("worlds");
    private readonly IMongoCollection<BsonDocument> grants = database.GetCollection<BsonDocument>("worldGrants");

    private async Task<Dictionary<string,string>> Participants(CancellationToken ct)
    {
        if (journal is null || !Path.IsPathFullyQualified(journal)) throw new InvalidDataException();
        var entries = (await Journal.ReadAsync(journal, ct)).Entries;
        var register = ParticipationRegister.Replay(entries);
        return entries.Select(e => e.Change).OfType<Admit>()
            .Select(a => register.FindParticipant(a.Id))
            .OfType<Participant>()
            .Where(p => p.Institution == "world-forge" && p.State == Active &&
                p.Classification is PrincipalKind.Human or PrincipalKind.Agentic &&
                register.FindPrincipal(p.PrincipalId) is { State: Active } principal &&
                principal.Kind == p.Classification)
            .OrderBy(p => p.DisplayName)
            .ToDictionary(p => p.Id.ToString("N"), p => $"{p.DisplayName} · {p.Classification}");
    }

    public async Task<DeskView> ReadAsync(CancellationToken ct)
    {
        Dictionary<string,string>? people;
        try { people = await Participants(ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { people = null; }
        var names = await worlds.Find(FilterDefinition<BsonDocument>.Empty)
            .Sort(Builders<BsonDocument>.Sort.Ascending("Name")).Project(Builders<BsonDocument>.Projection.Include("Name")).ToListAsync(ct);
        var history = await grants.Find(FilterDefinition<BsonDocument>.Empty)
            .Sort(Builders<BsonDocument>.Sort.Descending("EffectiveAt")).ToListAsync(ct);
        return new(people ?? [], names.ToDictionary(w => w["_id"].AsString, w => w["Name"].AsString),
            history.Select(g =>
            {
                var rev = g.GetValue("Revoked", BsonNull.Value) as BsonDocument;
                return new GrantRow(g["_id"].AsString, g["Participant"].AsString, g["Role"].AsString,
                    g["Scope"].AsString, g["Reason"].AsString, g["Issuer"].AsString, g["Source"].AsString,
                    new DateTime(g["EffectiveAt"].AsInt64, DateTimeKind.Utc),
                    rev == null ? null : new DateTime(rev["At"].AsInt64, DateTimeKind.Utc),
                    rev?["Issuer"].AsString, rev?["Reason"].AsString);
            }).ToArray(), people != null);
    }

    public async Task<bool> GrantAsync(ExternalIdentity actor, Guid id, Guid participant, WorldRole role,
        string scope, string reason, CancellationToken ct)
    {
        if (scope != "*" && !WorldGrant.ValidWorld(scope)) throw new ArgumentException();
        var grant = new WorldGrant(id, participant, role, scope == "*" ? null : scope,
            CheckReason(reason), "admin", clock.GetUtcNow());
        grant.Validate();
        if (grant.World != null && !await worlds.Find(new BsonDocument("_id", scope)).AnyAsync(ct))
            throw new InvalidOperationException();
        if (!(await Participants(ct)).ContainsKey(participant.ToString("N"))) throw new InvalidOperationException();
        var match = new BsonDocument { ["Participant"] = participant.ToString("N"), ["Role"] = role.ToString(),
            ["Scope"] = scope, ["Revoked"] = BsonNull.Value };
        if (await grants.Find(match).AnyAsync(ct)) return false;
        // The shared store uses assignment IDs for retry safety. Distinct concurrent
        // forms also need a uniqueness constraint for live Admin assignments.
        var keys = Builders<BsonDocument>.IndexKeys.Ascending("Participant").Ascending("Role")
            .Ascending("Scope").Ascending("Source");
        await grants.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(keys,
            new CreateIndexOptions<BsonDocument> { Unique = true, PartialFilterExpression =
                new BsonDocument { ["Source"] = "admin", ["Revoked"] = BsonNull.Value } }), cancellationToken: ct);
        try { return await store.RecordAsync(grant, Issuer(actor), ct); }
        catch (InvalidOperationException) when (!ct.IsCancellationRequested)
        {
            if (await grants.Find(match).AnyAsync(ct)) return false;
            throw;
        }
    }

    public Task<bool> RevokeAsync(ExternalIdentity actor, Guid id, string reason, CancellationToken ct) =>
        store.RevokeAsync(id, Issuer(actor), CheckReason(reason), ct);

    private static string CheckReason(string reason) =>
        reason.Trim().Length is > 0 and <= 500 ? reason.Trim() : throw new ArgumentException();

    private static string Issuer(ExternalIdentity actor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor.Issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor.Subject);
        return "oidc:" + JsonSerializer.Serialize(new[] { actor.Issuer, actor.Subject });
    }
}
