using AdrCampus.Core.Domain;
namespace AethericAdmin.Web.Workflow;

public enum Stage { Proposed, UnderReview, Deadlocked, Rejected, Approved, Discovery, Outreach, Completed, Cancelled }
public record Revision(int Number, Guid By, DateTimeOffset At, ProposalContent Content);
public record Activity(Guid Adr, int Revision, Stage Stage, Guid Principal, DateTimeOffset At, string Note);

public sealed class Interaction(Guid id, Guid council, List<Revision> revisions)
{
    public Guid Id { get; } = id;
    public Guid Council { get; } = council;
    public List<Revision> Revisions { get; } = revisions;
    public List<Activity> Activities { get; init; } = [];
    public Revision Current => Revisions[^1];
    [System.Text.Json.Serialization.JsonInclude]
    public Stage Stage { get; private set; }
    [System.Text.Json.Serialization.JsonInclude]
    public Guid? Round { get; private set; }
    [System.Text.Json.Serialization.JsonInclude]
    public string[] Feedback { get; private set; } = [];

    public bool ApprovedBy(CouncilReview? review) => review != null && review.Source == Id &&
        review.Adr.Id.Value == Round && review.Council == Council &&
        review.Adr.SourceDraftVersion == Current.Number && review.Adr.Content == Current.Content &&
        review.Adr.FinalDecision?.Outcome == DecisionOutcome.Accepted;

    public void Receive(CouncilReview review)
    {
        if (Stage != Stage.UnderReview || Round != review.Adr.Id.Value || review.Source != Id ||
            review.Council != Council || review.Adr.SourceDraftVersion != Current.Number)
            throw new InvalidOperationException();
        if (review.Adr.FinalDecision?.Outcome == DecisionOutcome.Deadlocked)
            Feedback = review.Discussion.Select(d => d.Reason).Where(s => s.Length > 0).ToArray();
        Stage = review.Withdrawal != null ? Stage.Proposed : review.Adr.FinalDecision?.Outcome switch
        {
            DecisionOutcome.Accepted when ApprovedBy(review) => Stage.Approved,
            DecisionOutcome.Rejected => Stage.Rejected,
            DecisionOutcome.Deadlocked => Stage.Deadlocked,
            null => Stage.UnderReview,
            _ => throw new InvalidOperationException()
        };
    }

    public IEnumerable<string> Actions(Actor actor, CouncilReview? review, bool available)
    {
        if (actor.Can("interaction", "propose"))
        {
            if (Stage is Stage.Proposed or Stage.Deadlocked && available) yield return "submit";
            if (Stage is Stage.Proposed or Stage.Deadlocked or Stage.Approved or Stage.Discovery or Stage.Outreach)
                yield return "revise";
        }
        if (Stage == Stage.Rejected && actor.Can("interaction", "reopen")) yield return "reopen";
        if (!ApprovedBy(review)) yield break;
        if (Stage == Stage.Approved && actor.Can("interaction", "discover")) yield return "discover";
        if (Stage == Stage.Discovery && actor.Can("interaction", "discover")) yield return "recordDiscovery";
        if (actor.Can("interaction", "outreach"))
        {
            if (Stage == Stage.Discovery) yield return "outreach";
            if (Stage == Stage.Outreach)
            {
                yield return "recordOutreach";
                yield return "complete";
            }
        }
        if (Stage is Stage.Approved or Stage.Discovery or Stage.Outreach && actor.Can("interaction","cancel"))
            yield return "cancel";
    }

    public void Apply(Actor actor, Command command, Governance governance, DateTimeOffset now)
    {
        var review = governance.Reviews.SingleOrDefault(r => r.Adr.Id.Value == Round);
        var available = governance.Councils.Any(c => c.Id == Council && c.Active);
        if (!Actions(actor, review, available).Contains(command.Action)) throw new UnauthorizedAccessException();
        switch (command.Action)
        {
            case "submit":
                Round = governance.Open(actor, Council, Id, Current.Number, Current.By,
                    Current.Content, Current.At, now).Adr.Id.Value;
                Feedback = [];
                Stage = Stage.UnderReview;
                break;
            case "revise":
                Revisions.Add(command.Revision(Current.Number + 1, actor.Id, now));
                goto case "reopen";
            case "reopen":
                Round = null;
                Stage = Stage.Proposed;
                break;
            case "recordDiscovery":
            case "recordOutreach":
                ArgumentException.ThrowIfNullOrWhiteSpace(command.Reason);
                Activities.Add(new(review!.Adr.Id.Value, Current.Number, Stage, actor.Id, now, command.Reason));
                break;
            case "discover": Stage = Stage.Discovery; break;
            case "outreach": Stage = Stage.Outreach; break;
            case "complete": Stage = Stage.Completed; break;
            case "cancel": Stage = Stage.Cancelled; break;
            default: throw new InvalidOperationException();
        }
    }
}
