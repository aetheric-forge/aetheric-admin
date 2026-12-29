using System.Text.Json;
using Aetheric.Provisioning.Engine;
using AethericAdmin.Web.Provisioning;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Consumers;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Primitives;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Services;
using Xunit;
using Worker = Aetheric.Provisioning.Worker;

namespace AethericAdmin.Tests;

public sealed class PinnedInstitutionDeploymentTests
{
    private static InstitutionDeployment Entry(string id, string repository, string? parent = null, string environment = "production")
    {
        var source = new SourceProvenance(repository, new string('0', 40), "institution.yaml", "hash");
        var key = InstitutionDeploymentAttempt.Identity(repository, id, environment);
        var attempt = new InstitutionDeploymentAttempt(key, Guid.NewGuid(), id, id, "", "1", environment,
            parent is null ? null : new DeploymentParent("owner", "rev", parent, System.Collections.Immutable.ImmutableDictionary<string, string>.Empty),
            source, source, "plan", InstitutionDeploymentStatus.Succeeded, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            System.Collections.Immutable.ImmutableDictionary<string, ProvisionedResource>.Empty, [], []);
        return new(key, attempt, attempt);
    }

    private static readonly InstitutionDeployment Campus = Entry("campus", "https://forms.aetheric-forge.internal/campus");

    [Theory]
    [InlineData("federation-faculty")]
    [InlineData("external-relations")]
    public async Task Resolves_provisioned_parent_from_live_catalog_before_deploying(string id)
    {
        var module = PinnedInstitutions.Find(id)!;
        var federation = Entry("federation-faculty", module.Repository, Campus.DeploymentId);
        var lookup = new InstitutionCatalogLookup();
        var post = new RecordingPostService(lookup, [Campus, federation, Entry("campus", "test", environment: "test")]);
        var credentials = new FakeCredentialStore();
        credentials.Set("mongo", new("host", 27017, "test", "secret"));
        await new PinnedInstitutionDeployment(credentials, post, catalog: lookup).SubmitAsync(module, default);
        Assert.Equal(2, post.Published.Count);
        Assert.Equal(Worker.InstitutionCatalogPost.RequestReference().Address, post.Published[0].Reference.Address);
        Assert.Equal(Worker.InstitutionCatalogPost.ResultReference().Contract, lookup.Contract);
        var request = Assert.IsType<InstitutionDeploymentRequested>(post.Published[1].Message);
        Assert.Equal(id == "external-relations" ? federation.DeploymentId : Campus.DeploymentId, request.Parent!.DeploymentId);
    }

    [Fact]
    public async Task Missing_ambiguous_and_unrelated_owners_never_publish_a_deployment()
    {
        var module = PinnedInstitutions.Find("external-relations")!;
        foreach (var records in new InstitutionDeployment[][] {
            [], [Campus with { Provisioned = null }], [Campus, Entry("campus", "other")],
            [Campus, Entry("federation-faculty", module.Repository, "wrong")],
            [Campus, Entry("federation-faculty", "wrong", Campus.DeploymentId)] })
        {
            var lookup = new InstitutionCatalogLookup();
            var post = new RecordingPostService(lookup, records);
            var deploy = new PinnedInstitutionDeployment(new FakeCredentialStore(), post, catalog: lookup);
            await Assert.ThrowsAsync<PinnedInstitutionDeployment.MissingOwnerException>(() => deploy.SubmitAsync(module, default));
            Assert.IsType<InstitutionCatalogRequested>(Assert.Single(post.Published).Message);
        }
    }

    private static PinnedInstitution Library => PinnedInstitutions.Find("library")!;

    [Theory]
    [InlineData("external-relations", "Federation", 1)]
    [InlineData("federation-faculty", "Campus", 0)]
    public async Task Federation_deployments_require_a_catalog_owner(string id, string owner, int systems)
    {
        var module = PinnedInstitutions.Find(id)!;
        var post = new RecordingPostService();
        var store = new FakeCredentialStore();
        store.Set("mongo", new("test.invalid", 27017, "test", "fixture"));
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        var deploy = new PinnedInstitutionDeployment(store, post, configuration: config);
        await Assert.ThrowsAsync<PinnedInstitutionDeployment.MissingOwnerException>(() => deploy.SubmitAsync(module, default));
        Assert.Empty(post.Published);
        config[$"Activation:{owner}DeploymentId"] = new string('a', 64);
        await deploy.SubmitAsync(module, default);
        var payload = JsonSerializer.Serialize(Assert.Single(post.Published).Message);
        var request = JsonSerializer.Deserialize<Worker.InstitutionDeploymentRequested>(payload)!;
        Assert.Equal(new string('a', 64), request.Parent!.DeploymentId);
        Assert.Equal(systems, request.RootCredentials.Count);
        Assert.Equal("https://github.com/aetheric-forge/external-relations", request.Repository);
        Assert.Equal(module.Revision, request.Revision);
        Assert.Empty(request.Parent.ResourceLocations);
    }

    [Fact]
    public async Task Missing_credential_fails_before_publishing_anything()
    {
        var post = new RecordingPostService();
        var deployment = new PinnedInstitutionDeployment(new FakeCredentialStore(), post);

        var ex = await Assert.ThrowsAsync<PinnedInstitutionDeployment.MissingCredentialException>(
            () => deployment.SubmitAsync(Library, default));

        Assert.Contains("mongo", ex.Message);
        Assert.Empty(post.Published);
    }

    [Fact]
    public async Task Library_sends_only_its_mongo_root_credential_for_the_pinned_revision()
    {
        var store = new FakeCredentialStore();
        store.Set("mongo", new("mongo.internal", 27017, "root", "secret") { Mongo = new("admin", true) });
        store.Set("keycloak", new("sso.internal", 8080, "root", "secret") { Keycloak = new("https", "/", "master", "admin-cli") });
        store.Set("s3", new("s3.internal", 9000, "access-key", "secret") { S3 = new("https", true, "us-east-1") });
        var post = new RecordingPostService();

        var requestId = await new PinnedInstitutionDeployment(store, post).SubmitAsync(Library, default);

        var published = Assert.Single(post.Published);
        Assert.Equal("institution/deploy", published.Reference.Address);
        var request = Assert.IsType<InstitutionDeploymentRequested>(published.Message);
        Assert.Equal(requestId, request.RequestId);
        Assert.Equal("https://github.com/aetheric-forge/library", request.Repository);
        Assert.Matches("^[0-9a-f]{40}$", request.Revision);
        Assert.Null(request.Parent);
        var mongo = Assert.Single(request.RootCredentials);
        Assert.Equal("mongo", mongo.Key);
        Assert.Equal("admin", mongo.Value.AuthDatabase);
    }

    [Fact]
    public async Task World_Forge_deploys_its_own_database_using_only_mongo_credentials()
    {
        var institution = Assert.IsType<PinnedInstitution>(PinnedInstitutions.Find("world-forge"));
        var store = new FakeCredentialStore();
        store.Set("mongo", new("mongo.internal", 27017, "root", "secret") { Mongo = new("admin", true) });
        store.Set("s3", new("s3.internal", 9000, "access-key", "secret") { S3 = new("https", true, "us-east-1") });
        var post = new RecordingPostService();
        await new PinnedInstitutionDeployment(store, post).SubmitAsync(institution, default);
        var request = Assert.IsType<InstitutionDeploymentRequested>(Assert.Single(post.Published).Message);
        Assert.Equal("https://github.com/aetheric-forge/world-forge", request.Repository);
        Assert.Equal("institution/world-forge.yaml", request.DefinitionPath);
        Assert.Equal("institution/world-forge.bindings.yaml", request.BindingsPath);
        Assert.Equal(institution.Revision, request.Revision);
        if (Environment.GetEnvironmentVariable("WORLD_FORGE_GITLINK") is { } pinnedRevision)
            Assert.Equal(pinnedRevision, request.Revision);
        Assert.Matches("^[0-9a-f]{40}$", request.Revision);
        Assert.Equal("mongo", Assert.Single(request.RootCredentials).Key);
        Assert.Null(request.Parent);
    }

    [Fact]
    public void Request_and_result_match_the_provisioning_worker_contract()
    {
        Assert.Equal(Worker.ProvisioningPost.RequestReference().Address, InstitutionDeploymentPost.RequestReference().Address);
        Assert.Equal(Worker.ProvisioningPost.RequestReference().Contract.Name, InstitutionDeploymentPost.RequestReference().Contract.Name);
        Assert.Equal(Worker.ProvisioningPost.RequestReference().Contract.Version, InstitutionDeploymentPost.RequestReference().Contract.Version);
        Assert.Equal(Worker.ProvisioningPost.ResultReference().Address, InstitutionDeploymentPost.ResultReference().Address);
        Assert.Equal(Worker.ProvisioningPost.ResultReference().Contract.Name, InstitutionDeploymentPost.ResultReference().Contract.Name);
        Assert.Equal(Worker.ProvisioningPost.ResultReference().Contract.Version, InstitutionDeploymentPost.ResultReference().Contract.Version);

        var request = new InstitutionDeploymentRequested(Guid.NewGuid(), Library.Repository, Library.Revision,
            Library.DefinitionPath, Library.BindingsPath,
            new Dictionary<string, BootstrapRootCredentialPayload> { ["mongo"] = new("mongo.internal", 27017, "root", "secret", AuthDatabase: "admin") },
            null, DateTimeOffset.UtcNow);
        var received = JsonSerializer.Deserialize<Worker.InstitutionDeploymentRequested>(JsonSerializer.Serialize(request))!;
        Assert.Equal(request.RequestId, received.RequestId);
        Assert.Equal(request.Revision, received.Revision);
        Assert.Equal(request.BindingsPath, received.BindingsPath);
        Assert.Null(received.Parent);
        Assert.Equal("admin", received.RootCredentials["mongo"].AuthDatabase);
        Assert.Equal("secret", received.RootCredentials["mongo"].Password);

        var completed = new Worker.InstitutionDeploymentCompleted(request.RequestId, false, ["consumer.delivery_failed"], DateTimeOffset.UtcNow);
        var result = JsonSerializer.Deserialize<InstitutionDeploymentCompleted>(JsonSerializer.Serialize(completed))!;
        Assert.Equal(request.RequestId, result.RequestId);
        Assert.Equal("consumer.delivery_failed", Assert.Single(result.Issues));
    }

    private sealed class FakeCredentialStore : IRootCredentialStore
    {
        private readonly Dictionary<string, RootCredential> _credentials = new(StringComparer.Ordinal);
        public void Set(string system, RootCredential credential) => _credentials[system] = credential;
        public Task SetAsync(string system, RootCredential credential, CancellationToken ct)
        { _credentials[system] = credential; return Task.CompletedTask; }
        public Task<RootCredential?> TryReadAsync(string system, CancellationToken ct) =>
            Task.FromResult(_credentials.TryGetValue(system, out var credential) ? credential : null);
    }

    private sealed class RecordingPostService(InstitutionCatalogLookup? lookup = null, InstitutionDeployment[]? records = null) : IPostService
    {
        public List<(IPostReference Reference, object? Message, IPostMetadata? Metadata)> Published { get; } = [];
        public Task<IPostReference> AcceptAsync(IPostEnvelope envelope, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IPostEnvelope?> CollectAsync(IPostReference reference, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PublishAsync<TMessage>(IPostReference reference, TMessage message, IPostMetadata? metadata = null, CancellationToken ct = default)
        {
            Published.Add((reference, message, metadata));
            if (message is not InstitutionCatalogRequested query) return Task.CompletedTask;
            var worker = JsonSerializer.Deserialize<Worker.InstitutionCatalogRequested>(JsonSerializer.Serialize(query))!;
            Assert.Equal("production", worker.Environment);
            var reply = new Worker.InstitutionCatalogReturned(worker.RequestId, records!);
            return lookup!.ConsumeAsync(JsonSerializer.Deserialize<InstitutionCatalogReturned>(JsonSerializer.Serialize(reply))!, null!, ct);
        }
        public Task SubscribeAsync<TMessage>(IPostReference reference, IMessageConsumer<TMessage> consumer, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
