using System.Collections.Concurrent;
using Aetheric.Provisioning.Engine;
using AethericForge.Runtime.Abstractions.Interfaces.Post;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Consumers;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Primitives;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Services;
using AethericForge.Runtime.Models.Post;

namespace AethericAdmin.Web.Provisioning;

public sealed record InstitutionCatalogRequested(Guid RequestId, string Environment, string? ParentDeploymentId = null);
public sealed record InstitutionCatalogReturned(Guid RequestId, IReadOnlyList<InstitutionDeployment> Institutions);

// Only retain in-flight requests. Operations rechecks the selected parent when executing the deployment.
public sealed class InstitutionCatalogLookup : MessageConsumerBase<InstitutionCatalogReturned>
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<InstitutionCatalogReturned>> pending = new();

    public static IPostReference RequestReference() => new PostReference(ProvisioningPost.Domain, "institution/catalog",
        new PostContract("institution-catalog-requested", "1.0", PostIntent.Request));
    public static IPostReference ResultReference() => new PostReference(ProvisioningPost.Domain, "institution/catalog/result",
        new PostContract("institution-catalog-returned", "1.0", PostIntent.Response));
    public override IPostContract Contract => ResultReference().Contract;

    public override Task ConsumeAsync(InstitutionCatalogReturned message, IPostContext context, CancellationToken ct = default)
    {
        if (pending.TryGetValue(message.RequestId, out var completion)) completion.TrySetResult(message);
        return Task.CompletedTask;
    }

    public async Task<string> ResolveAsync(IPostService post, string owner, string? campusId, CancellationToken ct)
    {
        var request = new InstitutionCatalogRequested(Guid.NewGuid(), "production");
        var completion = new TaskCompletionSource<InstitutionCatalogReturned>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.TryAdd(request.RequestId, completion)) throw new InvalidOperationException();
        InstitutionCatalogReturned response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await post.PublishAsync(RequestReference(), request, ct: timeout.Token);
            response = await completion.Task.WaitAsync(timeout.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            throw new PinnedInstitutionDeployment.MissingOwnerException("Operations did not return the catalog. Check the worker and retry. No deployment was submitted.");
        }
        finally { pending.TryRemove(request.RequestId, out _); }

        var records = response.Institutions.Where(x => x.Provisioned is { Status: InstitutionDeploymentStatus.Succeeded } p &&
            p.Environment == request.Environment && x.DeploymentId == p.DeploymentId &&
            p.DeploymentId == InstitutionDeploymentAttempt.Identity(p.DefinitionSource.Repository, p.InstitutionId, p.Environment))
            .Select(x => x.Provisioned!).ToArray();
        var campuses = records.Where(x => x.InstitutionId == "campus" &&
            (string.IsNullOrWhiteSpace(campusId) || x.DeploymentId == campusId)).ToArray();
        var campus = Unique(campuses, "Campus", "Verify the Campus record or use recovery on the University page.");
        if (owner == "Campus") return campus.DeploymentId;

        var federation = records.Where(x => x.InstitutionId == "federation-faculty" &&
            x.Parent?.DeploymentId == campus.DeploymentId &&
            x.DefinitionSource.Repository == PinnedInstitutions.Find("federation-faculty")!.Repository).ToArray();
        return Unique(federation, "Federation", "Provision Federation under this Campus first.").DeploymentId;
    }

    private static InstitutionDeploymentAttempt Unique(InstitutionDeploymentAttempt[] matches, string name, string action) =>
        matches.Length switch
        {
            1 => matches[0],
            0 => throw new PinnedInstitutionDeployment.MissingOwnerException($"No provisioned production {name} found. {action}"),
            _ => throw new PinnedInstitutionDeployment.MissingOwnerException($"Multiple production {name} records found. Configure Activation__{name}DeploymentId to select one.")
        };
}
