using AdrCampus.Core.Domain;
namespace AethericAdmin.Web.Workflow;

public record Command([property: System.Text.Json.Serialization.JsonRequired] long Version, string Action, Guid Id = default, Guid Principal = default,
    string Title = "", string Context = "", string Decision = "", string Consequences = "", string Reason = "")
{
    public Revision Revision(int number, Guid author, DateTimeOffset now)
    {
        var validation = ProposalValidator.Validate(new(Title, Context, Decision, Consequences));
        return new(number, author, now, validation.Content ?? throw new ArgumentException("Invalid proposal sections."));
    }
}

public record ChangeLog(Guid By, DateTimeOffset At, string Action, Guid Target, string Reason)
{
    public Provenance? Origin { get; init; }
}

public record Provenance(string Issuer, string Subject, string? Client, Guid Participant,
    string Institution, string Capability, Guid Correlation, Guid? Appointment, Guid? RegisteredOperator);
public record Options(Guid Id, string[] Actions);
public record Workspace(long Version, Council[] Councils, CouncilReview[] Reviews,
    Interaction[] Interactions, Options[] Controls, Guid ResponsibleCouncil);

public sealed class Workflow
{
    public Governance Governance { get; init; } = new();
    public List<Interaction> Interactions { get; init; } = [];
    public List<ChangeLog> History { get; init; } = [];

    public Workspace View(Actor actor, Guid responsible)
    {
        var councils = actor.Can("council","read");
        var decisions = actor.Can("adr","read");
        var federation = actor.Can("interaction","read");
        if (!(councils || decisions || federation)) throw new UnauthorizedAccessException();
        var controls = new List<Options>();
        var start = new List<string>();
        if (councils && actor.Can("council","create")) start.Add("create");
        if (federation && actor.Can("interaction","propose") &&
            Governance.Councils.Any(c => c.Id == responsible && c.Active)) start.Add("propose");
        controls.Add(new(Guid.Empty, start.ToArray()));
        if (councils)
            foreach (var c in Governance.Councils)
            {
                var actions = new List<string>();
                if (actor.Can("council","update")) actions.AddRange(["update", c.Active ? "deactivate" : "activate"]);
                if (c.Active && actor.Can("council","appoint")) actions.Add("appoint");
                if (actor.Can("council","revoke") && c.Members.Any(m => m.Until == null)) actions.Add("revoke");
                controls.Add(new(c.Id, actions.ToArray()));
            }
        if (decisions)
            foreach (var r in Governance.Reviews.Where(r => r.Open))
            {
                var actions = new List<string>();
                if (Governance.Eligible(actor, r))
                {
                    actions.Add("comment");
                    if (!r.HasVoted(actor.Id)) actions.AddRange(["For","Against","Abstain"]);
                }
                if (actor.Can("adr","withdraw") && r.Appointments.Any(m =>
                    !actor.ActiveMember(m.Key, actor.Governance) ||
                    Governance.Councils.Single(c => c.Id == r.Council).Current(m.Key)?.Id != m.Value))
                    actions.Add("withdraw");
                controls.Add(new(r.Adr.Id.Value, actions.ToArray()));
            }
        if (federation)
            foreach (var item in Interactions)
            {
                var review = Governance.Reviews.SingleOrDefault(r => r.Adr.Id.Value == item.Round);
                var available = item.Council == responsible && Governance.Councils.Any(c => c.Id == responsible && c.Active &&
                    c.Members.Any(m => m.Until == null && actor.ActiveMember(m.Principal, actor.Governance)));
                controls.Add(new(item.Id, item.Actions(actor, review, available).ToArray()));
            }
        return new(History.Count, councils ? Governance.Councils.ToArray() : [],
            decisions ? Governance.Reviews.ToArray() : [], federation ? Interactions.ToArray() : [],
            controls.ToArray(), federation ? responsible : Guid.Empty);
    }

    public void Execute(Actor actor, Guid responsible, Command cmd, DateTimeOffset now)
    {
        var view = View(actor, responsible);
        if (cmd.Version != view.Version) throw new InvalidOperationException("Refresh before continuing.");
        if (!view.Controls.Any(o => o.Id == cmd.Id && o.Actions.Contains(cmd.Action)))
            throw new UnauthorizedAccessException();
        if (cmd.Reason is null || cmd.Reason.Length > 4000) throw new ArgumentException();
        var target = cmd.Id;
        var councils = Governance.Councils;
        switch (cmd.Action)
        {
            case "create":
            case "update":
                foreach (var field in new[] { cmd.Title, cmd.Context, cmd.Decision })
                    if (string.IsNullOrWhiteSpace(field) || field.Length > 4000) throw new ArgumentException();
                if (target == Guid.Empty) target = Guid.NewGuid();
                var previous = councils.SingleOrDefault(c => c.Id == target);
                var council = new Council(target, cmd.Title.Trim(), cmd.Context.Trim(),
                    cmd.Decision.Trim(), previous?.Active ?? true, previous?.Members ?? []);
                if (previous == null) councils.Add(council);
                else councils[councils.IndexOf(previous)] = council;
                break;
            case "activate":
            case "deactivate":
                var index = councils.FindIndex(c => c.Id == target);
                councils[index] = councils[index] with { Active = cmd.Action == "activate" };
                break;
            case "appoint":
                var body = councils.Single(c => c.Id == target);
                if (!actor.ActiveMember(cmd.Principal, actor.Governance) || body.Current(cmd.Principal) != null)
                    throw new InvalidOperationException("Check registration and current appointments.");
                body.Members.Add(new(Guid.NewGuid(),cmd.Principal,actor.Id,now));
                break;
            case "revoke":
                var members = councils.Single(c => c.Id == target).Members;
                var i = members.FindIndex(m => m.Principal == cmd.Principal && m.Until == null);
                if (i < 0) throw new InvalidOperationException();
                members[i] = members[i] with { Until = now, RevokedBy = actor.Id };
                break;
            case "propose":
                target = Guid.NewGuid();
                Interactions.Add(new(target, responsible, [cmd.Revision(1,actor.Id,now)]));
                break;
            case "comment": case "For": case "Against": case "Abstain": case "withdraw":
                var review = Governance.Reviews.Single(r => r.Adr.Id.Value == target);
                CouncilReview result;
                if (cmd.Action == "withdraw")
                {
                    ArgumentException.ThrowIfNullOrWhiteSpace(cmd.Reason);
                    result = review with { Withdrawal = new(actor.Id, now, cmd.Reason) };
                    Governance.Reviews[Governance.Reviews.IndexOf(review)] = result;
                }
                else result = Governance.Contribute(actor, review,
                    cmd.Action == "comment" ? null : Enum.Parse<Position>(cmd.Action), cmd.Reason, now);
                Interactions.Single(item => item.Id == result.Source).Receive(result);
                break;
            default:
                Interactions.Single(item => item.Id == target).Apply(actor, cmd, Governance, now);
                break;
        }
        History.Add(new(actor.Id,now,cmd.Action,target,cmd.Reason));
    }
}
