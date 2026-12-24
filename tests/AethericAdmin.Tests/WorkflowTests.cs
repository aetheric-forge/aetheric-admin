using System.Text.Json;
using AethericAdmin.Web.Workflow;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AdrCampus.Core.Domain;
using Xunit;
using State = AethericAdmin.Web.Workflow.Workflow;

public class WorkflowTests
{
    State state = new();
    readonly Guid council, first = Guid.NewGuid(), second = Guid.NewGuid(), outsider = Guid.NewGuid();
    readonly ParticipationRegister register;
    readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    readonly Actor admin;
    Interaction Item => state.Interactions.Single();
    CouncilReview Round => state.Governance.Reviews.Last();

    Actor User(Guid id, params string[] permissions) =>
        new(id, permissions.Select(p => "campus:" + p).ToArray(), register, "gov", "fed");
    Actor Voter(Guid id) => User(id,"governance:adr:read","governance:adr:vote");
    void Run(Actor user, string action, Guid target = default, Guid member = default)
    {
        state.Execute(user,council,new(state.History.Count,action,target,member,
            "Pilot exercise", "Test subject", "Test authorization", "Test limit", "Discussion note"),now);
        state = JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(state,Endpoints.Format),Endpoints.Format)!;
    }

    public WorkflowTests()
    {
        var sponsor = Guid.NewGuid();
        Change[] entries = [
            new RegisterPrincipal(first,PrincipalKind.Human),
            new RegisterPrincipal(second,PrincipalKind.Agentic),
            new RegisterPrincipal(outsider,PrincipalKind.Human),
            new Admit(sponsor,first,"gov","A","",null,null),
            new Admit(Guid.NewGuid(),second,"gov","B","",sponsor,null),
            new Admit(Guid.NewGuid(),outsider,"gov","C","",null,null),
            new Admit(Guid.NewGuid(),first,"fed","A","",null,null)];
        register = ParticipationRegister.Replay(entries.Select(c => new Entry("fixture", now, c)));
        admin = User(first,"governance:council:read","governance:council:create","governance:council:appoint",
            "governance:council:revoke","governance:adr:read","governance:adr:withdraw",
            "federation:interaction:read","federation:interaction:propose","federation:interaction:discover",
            "federation:interaction:outreach","federation:interaction:reopen");
        Run(admin,"create");
        council = state.Governance.Councils.Single().Id;
        Run(admin,"appoint",council,first);
        Run(admin,"appoint",council,second);
        Run(admin,"propose");
    }

    [Fact]
    public void AuthorityIsCheckedBeforeRenderingAndExecuting()
    {
        Assert.Throws<InvalidOperationException>(() => Run(admin,"appoint",council,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => Run(admin,"appoint",council,first));
        Assert.Throws<UnauthorizedAccessException>(() => Run(User(second,"federation:interaction:read","federation:interaction:propose"),"propose"));
        Assert.Throws<UnauthorizedAccessException>(() => Run(admin,"discover",Item.Id));
        Run(admin,"submit",Item.Id);
        var id = Round.Adr.Id.Value;
        foreach (var denied in new[]{User(first,"governance:adr:read"), Voter(outsider)})
        {
            Assert.Empty(state.View(denied,council).Controls.Single(o => o.Id == id).Actions);
            Assert.Throws<UnauthorizedAccessException>(() => Run(denied,"For",id));
            Assert.Throws<UnauthorizedAccessException>(() => Run(denied,"comment",id));
        }
        Run(Voter(first),"comment",id);
        Run(Voter(first),"For",id);
        Assert.Throws<UnauthorizedAccessException>(() => Run(Voter(first),"Against",id));
        Assert.Null(Round.Adr.FinalDecision);
        Run(admin,"revoke",council,second);
        Run(admin,"appoint",council,second);
        Assert.Throws<UnauthorizedAccessException>(() => Run(Voter(second),"For",id));
        Run(admin,"withdraw",id);
        Assert.Equal(Stage.Proposed,Item.Stage);
        Assert.Equal(2,Round.Discussion.Length);
        Assert.NotNull(Round.Withdrawal);
    }

    [Theory]
    [InlineData("For","Abstain",Stage.Approved)]
    [InlineData("Against","Abstain",Stage.Rejected)]
    [InlineData("Against","For",Stage.Deadlocked)]
    [InlineData("Abstain","Abstain",Stage.Deadlocked)]
    public void ClosureAndHistory(string a,string b,Stage expected)
    {
        Run(admin,"submit",Item.Id);
        var id = Round.Adr.Id.Value;
        Run(Voter(first),a,id);
        Assert.Equal(Stage.UnderReview,Item.Stage);
        Assert.Throws<UnauthorizedAccessException>(() => Run(admin,"outreach",Item.Id));
        Run(Voter(second),b,id);
        Assert.Equal(expected,Item.Stage);
        Assert.Equal(2,Round.Discussion.Length);
        Assert.Throws<UnauthorizedAccessException>(() => Run(Voter(first),"comment",id));
        if (expected == Stage.Approved)
        {
            Assert.Throws<UnauthorizedAccessException>(() => Run(admin,"outreach",Item.Id));
            Run(admin,"discover",Item.Id);
            Run(admin,"recordDiscovery",Item.Id);
            Run(admin,"outreach",Item.Id);
            Run(admin,"recordOutreach",Item.Id);
            Assert.All(Item.Activities, a => Assert.Equal(id, a.Adr));
            Assert.Equal(2,Item.Activities.Count);
        }
        else
        {
            Assert.Throws<UnauthorizedAccessException>(() => Run(admin,"discover",Item.Id));
            if (expected == Stage.Rejected) Run(admin,"reopen",Item.Id);
            else Assert.Contains("Discussion note",Item.Feedback);
        }
        var old = Round;
        Run(admin,"revise",Item.Id);
        Assert.False(Item.ApprovedBy(old));
        Assert.Throws<UnauthorizedAccessException>(() => Run(admin,"discover",Item.Id));
        Run(admin,"submit",Item.Id);
        Assert.NotEqual(id,Round.Adr.Id.Value);
        Assert.Equal(2,Round.Adr.SourceDraftVersion);
        Assert.Equal(old.Adr,state.Governance.Reviews.First().Adr);
        Assert.Equal(old.Discussion,state.Governance.Reviews.First().Discussion);
    }
}
