using Aetheric.Provisioning.Engine;
using AethericForge.Runtime.Abstractions.Interfaces.Post;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Consumers;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Primitives;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Services;

namespace AethericAdmin.Web.Provisioning;

/// <summary>
/// An institution an operator can deploy as-is: an exact reviewed Git revision plus the root
/// systems its bindings provision. Only those systems' credentials leave the encrypted store.
/// </summary>
public sealed record PinnedInstitution(
    string Id,
    string Name,
    string Repository,
    string Revision,
    string DefinitionPath,
    string BindingsPath,
    IReadOnlyList<string> RequiredSystems,
    string Version = "1.0.0");

public static class PinnedInstitutions
{
    // Must match aetheric-web's institution-modules.json pin: the web shell only accepts a
    // consumer artifact whose deployment identity matches the module it loaded.
    private const string RelationsRepo = "https://github.com/aetheric-forge/external-relations";
    private const string FederationRevision = "90ed4a13caef40655d9b2dca0892ed2644ab9642";
    public static IReadOnlyList<PinnedInstitution> All { get; } =
    [
        new("library", "Library", "https://github.com/aetheric-forge/library",
            "566b816ecfd884b4a502e2de254610d6bd149925",
            "institution/library.yaml", "institution/library.bindings.yaml", ["mongo"]),
        new("federation-faculty", "Federation", RelationsRepo, FederationRevision,
            "institution/federation.yaml", "institution/federation.bindings.yaml", []),
        new("external-relations", "External Relations", RelationsRepo,
            "8f3a3d997b0d98a3fdec316876cf01ba3b60d7c3",
            "institution/discovery.yaml", "institution/external-relations.bindings.yaml", ["mongo"], "0.3.0"),
        new("world-forge", "World Forge", "https://github.com/aetheric-forge/world-forge",
            "e9551dcf89de2432d314b4f8026e9e136669c461",
            "institution/world-forge.yaml", "institution/world-forge.bindings.yaml", ["mongo"], "0.1.0"),
    ];

    public static PinnedInstitution? Find(string id) => All.FirstOrDefault(x => x.Id == id);
}

/// <summary>Publishes an institution/deploy request for a pinned institution.</summary>
public sealed class PinnedInstitutionDeployment(IRootCredentialStore credentialStore, IPostService postService, InstitutionDeploymentResultStore? history = null,
    IConfiguration? configuration = null, InstitutionCatalogLookup? catalog = null)
{
    public sealed class MissingOwnerException(string message) : Exception(message);

    public sealed class MissingCredentialException(string system)
        : Exception($"No root credential is stored for '{system}'. Add it through infrastructure bootstrap first.");

    public async Task<Guid> SubmitAsync(PinnedInstitution institution, CancellationToken ct)
    {
        InstitutionParentIdentity? parent = null;
        var owner = institution.Id switch
        {
            "federation-faculty" => "Campus",
            "external-relations" => "Federation",
            _ => null
        };
        if (owner != null)
        {
            var id = configuration?[$"Activation:{owner}DeploymentId"];
            if (string.IsNullOrWhiteSpace(id))
            {
                if (catalog is null) throw new MissingOwnerException("Operations catalog lookup is unavailable.");
                id = await catalog.ResolveAsync(postService, owner, configuration?["Activation:CampusDeploymentId"], ct);
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[0-9a-f]{64}\z"))
                throw new MissingOwnerException($"Invalid Activation__{owner}DeploymentId. Correct it or remove it for automatic catalog lookup.");
            // Operations resolves repository and revision from this catalog key.
            parent = new("", "", new Dictionary<string, string>(), id);
        }
        var credentials = new Dictionary<string, BootstrapRootCredentialPayload>(StringComparer.Ordinal);
        foreach (var system in institution.RequiredSystems)
        {
            var credential = await credentialStore.TryReadAsync(system, ct)
                ?? throw new MissingCredentialException(system);
            credentials[system] = ToPayload(credential);
        }

        var request = new InstitutionDeploymentRequested(
            Guid.NewGuid(),
            institution.Repository,
            institution.Revision,
            institution.DefinitionPath,
            institution.BindingsPath,
            credentials,
            Parent: parent,
            DateTimeOffset.UtcNow);

        history?.Begin(institution, request.RequestId, request.RequestedAtUtc);
        try { await postService.PublishAsync(InstitutionDeploymentPost.RequestReference(), request, ct: ct); }
        catch { history?.Unconfirmed(request.RequestId); throw; }
        return request.RequestId;
    }

    private static BootstrapRootCredentialPayload ToPayload(RootCredential credential) => new(
        Host: credential.Host,
        Port: credential.Port,
        Username: credential.Username,
        Password: credential.Password,
        AuthDatabase: credential.Mongo?.AuthDatabase,
        Database: credential.Postgres?.Database,
        Scheme: credential.RabbitMq?.Scheme ?? credential.Keycloak?.Scheme ?? credential.S3?.Scheme,
        BasePath: credential.RabbitMq?.BasePath ?? credential.Keycloak?.BasePath,
        Realm: credential.Keycloak?.Realm);
}

public sealed class InstitutionDeploymentResultConsumer(InstitutionDeploymentResultStore store)
    : MessageConsumerBase<InstitutionDeploymentCompleted>
{
    public override IPostContract Contract => InstitutionDeploymentPost.ResultReference().Contract;

    public override Task ConsumeAsync(
        InstitutionDeploymentCompleted message,
        IPostContext context,
        CancellationToken ct = default)
    {
        store.Record(message);
        return Task.CompletedTask;
    }
}
