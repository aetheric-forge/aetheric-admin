using AdrCampus.Core.Domain;
using AethericForge.Runtime.Institutions.Campus.Participation;
using static AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle.IdentityState;

namespace AethericAdmin.Web.Workflow;

public record Appointment(Guid Id, Guid Principal, Guid By, DateTimeOffset From,
    Guid? RevokedBy = null, DateTimeOffset? Until = null);
public record Council(Guid Id, string Name, string Description, string Mandate, bool Active,
    List<Appointment> Members)
{
    public string Policy => CouncilReview.Majority;
    public Appointment? Current(Guid principal) =>
        Members.SingleOrDefault(m => m.Principal == principal && m.Until == null);
}

public record Actor(Guid Id, string[] Permissions, ParticipationRegister Registry, string Governance, string Federation)
{
    public bool ActiveMember(Guid id, string institution) =>
        Registry.FindPrincipal(id) is { State: Active, Kind: PrincipalKind.Human or PrincipalKind.Agentic }
        && Registry.FindParticipation(id, institution)?.State == Active;

    public bool Can(string resource, string operation)
    {
        var federation = resource == "interaction";
        var domain = federation ? "federation" : "governance";
        return ActiveMember(Id, federation ? Federation : Governance)
            && Permissions.Contains($"campus:{domain}:{resource}:{operation}");
    }
}

public sealed class Governance
{
    public List<Council> Councils { get; init; } = [];
    public List<CouncilReview> Reviews { get; init; } = [];

    public CouncilReview Open(Actor actor, Guid councilId, Guid source, long revision,
        Guid author, ProposalContent content, DateTimeOffset created, DateTimeOffset now)
    {
        var council = Councils.Single(c => c.Id == councilId && c.Active);
        var members = council.Members.Where(m => m.Until == null &&
            actor.ActiveMember(m.Principal, actor.Governance)).ToDictionary(m => m.Principal, m => m.Id);
        if (members.Count == 0) throw new InvalidOperationException("No active electorate.");
        var adr = new AdrProposal(AdrId.New(), new(council.Id.ToString()), new(author.ToString()),
            new(actor.Id.ToString()), content, created, now, revision);
        var review = new CouncilReview(adr, source, council.Id, council.Mandate, council.Policy, members, []);
        Reviews.Add(review);
        return review;
    }

    public bool Eligible(Actor actor, CouncilReview review) =>
        actor.Can("adr", "vote") && Councils.Single(c => c.Id == review.Council) is { Active: true } c
        && c.Current(actor.Id) is { } m && review.Eligible(actor.Id, m.Id);

    public CouncilReview Contribute(Actor actor, CouncilReview review, Position? vote, string reason, DateTimeOffset now)
    {
        if (!Eligible(actor, review)) throw new UnauthorizedAccessException();
        var updated = review.Participate(review.Appointments[actor.Id], new(actor.Id, now, reason, vote));
        Reviews[Reviews.IndexOf(review)] = updated;
        return updated;
    }
}
