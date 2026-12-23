using System.Collections.Immutable;
using AethericForge.Runtime.Abstractions.Interfaces.Post.Primitives;
using AethericForge.Runtime.Models.Post;

namespace AethericAdmin.Web.Provisioning;

public sealed record CatalogAdoptionRequested(Guid RequestId, InstitutionConfig University, InstitutionConfig Campus,
    IReadOnlyDictionary<string, BootstrapRootCredentialPayload> RootCredentials, Guid? ApprovedPreviewId);

public static class CatalogAdoptionPost
{
    public static IPostReference RequestReference() => new PostReference(
        ProvisioningPost.Domain, "institution/catalog/adoption",
        new PostContract("institution-catalog-adoption-requested", "1.0", PostIntent.Command));

    public static IPostReference ResultReference() => new PostReference(
        ProvisioningPost.Domain, "institution/catalog/adoption/result",
        new PostContract("institution-catalog-adoption-completed", "1.0", PostIntent.Event));
}

public enum AdoptionStatus { AlreadyRecorded, Ready, Restored }
public sealed record AdoptionEntry(string Name, string DeploymentId, AdoptionStatus Status);
public sealed record CatalogAdoptionCompleted(Guid RequestId, ImmutableArray<AdoptionEntry> Entries, string? Error);
