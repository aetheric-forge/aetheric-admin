using AethericForge.Runtime.Institutions.Abstractions.Models;

namespace AethericAdmin.Web.Workflow;

// Descriptors are a projection of the same authorized workspace used by the desk.
internal sealed class InstitutionalCapabilities
{
    internal record Capability(CapabilityDefinition Definition, string Institution, string Kind,
        string Input, string Output, string Requires, string Constraint, Guid[] Targets, bool Available = true);

    readonly Dictionary<string, (Capability Description, object? Data)> operations = new(StringComparer.Ordinal);
    readonly Workflow workflow;
    readonly Actor actor;
    readonly Guid council;
    readonly Workspace view;
    readonly string institution;

    public InstitutionalCapabilities(Workflow workflow, Actor caller, Guid council, string institution)
    {
        this.workflow = workflow;
        this.council = council;
        this.institution = institution;
        if (caller.Governance == caller.Federation || string.IsNullOrWhiteSpace(institution))
            throw new UnauthorizedAccessException();
        var domain = institution == caller.Governance ? "governance" :
            institution == caller.Federation ? "federation" :
            institution == "world-forge" ? "world-forge" : throw new UnauthorizedAccessException();
        actor = caller with { Permissions = caller.Permissions.Where(p =>
            p.StartsWith($"campus:{domain}:", StringComparison.Ordinal)).ToArray() };
        view = workflow.View(actor, council);

        void Read(string name, string purpose, string output, string requires, object data)
        {
            var id = $"{domain}.{name}";
            operations.Add(id, (new(new(id, purpose), institution, "query", "none", output,
                requires, "Active participation and current resource access", []), data));
        }

        if (actor.Can("council", "read"))
            Read("councils", "Inspect councils and appointments", "Council[]", "campus:governance:council:read", view.Councils);
        if (actor.Can("adr", "read"))
            Read("reviews", "Inspect motions, electorate, discussion and decisions", "CouncilReview[]",
                "campus:governance:adr:read", view.Reviews);
        if (actor.Can("interaction", "read"))
        {
            const string grant = "campus:federation:interaction:read";
            Read("interactions", "Inspect proposals, revisions and stage", "Interaction[]", grant, view.Interactions);
            Read("relationships", "Inspect routing and proposal links to reviewing councils and rounds",
                "{ResponsibleCouncil, links[]}", grant, new { view.ResponsibleCouncil,
                    links = view.Interactions.Select(i => new { i.Id, i.Council, i.Round }) });
            var self = actor.Registry.FindParticipation(actor.Id, institution)!;
            Read("participation", "Inspect your affiliation and accountability links", "Participant reference", grant,
                new { self.Id, self.PrincipalId, self.Institution, self.State, self.Sponsor, self.Operator });
        }
        Read("actions", "Inspect currently authorized actions by target", "Options[]", "Resource read", view.Controls);
        foreach (var group in view.Controls.SelectMany(o => o.Actions.Select(action => (action, o.Id))).GroupBy(x => x.action))
        {
            var id = $"{domain}.{group.Key}";
            operations.Add(id, (new(new(id, $"Perform workflow action {group.Key}"), institution, "command",
                CommandInput(group.Key),
                "{version, Target}", "Resource read and current action authority",
                "Listed target and current version only. Appointments and stage are rechecked.",
                group.Select(x => x.Id).ToArray()), null));
        }
    }

    static string CommandInput(string action)
    {
        var fields = action switch
        {
            "create" or "update" => "Title, Context, Decision",
            "appoint" or "revoke" => "Principal (target principal UUID)",
            "propose" or "revise" => "Title, Context, Decision, Consequences",
            "comment" or "withdraw" or "recordDiscovery" or "recordOutreach" => "Reason",
            _ => "Reason?"
        };
        return $"Command: Version (integer), Action = {action}, Id (target UUID), {fields}";
    }

    public object Discover() => new { view.Version, capabilities = operations.Values.Select(v => v.Description) };

    public object Query(string id) => operations.TryGetValue(id, out var op) && op.Data != null
        ? new { view.Version, data = op.Data } : throw new UnauthorizedAccessException();

    public object Execute(string id, Command command, string issuer, string subject, string? client, Guid correlation)
    {
        if (!operations.TryGetValue(id, out var op) || op.Description.Kind != "command" ||
            !op.Description.Targets.Contains(command.Id) || !id.EndsWith("." + command.Action, StringComparison.Ordinal))
            throw new UnauthorizedAccessException();
        var self = actor.Registry.FindParticipation(actor.Id, institution)!;
        var appointment = view.Reviews.SingleOrDefault(r => r.Adr.Id.Value == command.Id)?
            .Appointments.GetValueOrDefault(actor.Id);
        workflow.Execute(actor, council, command, DateTimeOffset.UtcNow);
        var entry = workflow.History[^1];
        workflow.History[^1] = entry with { Origin = new(issuer, subject, client, self.Id,
            institution, id, correlation, appointment == Guid.Empty ? null : appointment, self.Operator) };
        return new { version = workflow.History.Count, entry.Target };
    }
}
