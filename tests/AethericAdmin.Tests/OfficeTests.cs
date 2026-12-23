using AethericAdmin.Web.Provisioning;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AethericAdmin.Tests;

public sealed class OfficeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly PinnedInstitution world = PinnedInstitutions.Find("world-forge")!;
    private readonly Guid id = Guid.NewGuid();

    [Fact]
    public void Restart_and_duplicate_results_preserve_first_completion_without_provider_text()
    {
        var store = new InstitutionDeploymentResultStore(root);
        store.Begin(world, id, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => store.Begin(world, Guid.NewGuid(), DateTimeOffset.UtcNow));
        store.Unconfirmed(id);
        new InstitutionDeploymentResultStore(root).Record(new(id, true, ["sensitive"], DateTimeOffset.UtcNow));
        store.Record(new(id, false, [], DateTimeOffset.UtcNow));
        Assert.True(Assert.Single(new InstitutionDeploymentResultStore(root).List()).Succeeded);
        Assert.DoesNotContain("sensitive", File.ReadAllText(Directory.GetFiles(root).Single()));
    }

    [Fact]
    public void Activation_requires_completed_request_and_fresh_matching_host_confirmation()
    {
        var store = new InstitutionDeploymentResultStore(Path.Combine(root, "history"));
        var observed = Directory.CreateDirectory(Path.Combine(root, "observed")).FullName;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Activation:DesiredDirectory"] = root, ["Activation:ObservedDirectory"] = observed
        }).Build();
        var control = new ActivationControl(config, store);
        Assert.Throws<InvalidOperationException>(() => control.Set(true));
        store.Begin(world, id, DateTimeOffset.UtcNow);
        store.Record(new(id, true, [], DateTimeOffset.UtcNow));
        control.Set(true);
        var intent = control.Status().Desired!;
        Assert.Equal(id, intent.Request);
        control.Set(true);
        Assert.Equal(intent, control.Status().Desired);
        void Report(DateTimeOffset time) => File.WriteAllText(Path.Combine(observed, "world-forge.json"),
            System.Text.Json.JsonSerializer.Serialize(new Observation(intent.Change, "Running", time)));
        Report(DateTimeOffset.UtcNow.AddMinutes(-3));
        Assert.Equal("Unknown", control.Status().Observed);
        Report(DateTimeOffset.UtcNow);
        Assert.Equal("Confirmed", control.Status().Reconciliation);
        const string other = "external-relations";
        var office = PinnedInstitutions.Find(other)!;
        Assert.Equal("0.3.0", office.Version);
        var previous = Guid.NewGuid();
        store.Begin(office with { Revision = "44f489df8aeb2d3978d9e96817ddd9cc93997350" }, previous, DateTimeOffset.UtcNow.AddMinutes(-1));
        store.Record(new(previous, true, [], DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Throws<InvalidOperationException>(() => control.Set(true, other));
        var request = Guid.NewGuid();
        store.Begin(PinnedInstitutions.Find(other)!, request, DateTimeOffset.UtcNow);
        store.Record(new(request, true, [], DateTimeOffset.UtcNow));
        control.Set(true, other);
        Assert.Equal(request, control.Status(other).Desired!.Request);
        Assert.Equal("8f3a3d997b0d98a3fdec316876cf01ba3b60d7c3", control.Status(other).Desired!.Revision);
        Assert.Equal("Confirmed", control.Status().Reconciliation);
        control.Set(false, other);
        Assert.False(control.Status(other).Desired!.Enabled);
        Assert.True(control.Status().Desired!.Enabled);
        control.Set(false);
        Assert.Equal("Pending", control.Status().Reconciliation);
        Assert.All(store.List(), item => Assert.True(item.Succeeded));
    }

    [Theory]
    [InlineData("source.rate_limited", "source.rate_limited")]
    [InlineData("review.source_missing: source - confidential", "review.source_missing")]
    [InlineData("consumer.delivery_failed", "consumer.delivery_failed")]
    [InlineData("unrecognized.confidential", null)]
    public void Failure_history_retains_only_known_codes(string issue, string? expected)
    {
        var store = new InstitutionDeploymentResultStore(root);
        store.Begin(world, id, DateTimeOffset.UtcNow);
        store.Record(new(id, false, [issue], DateTimeOffset.UtcNow));
        Assert.Equal(expected, Assert.Single(new InstitutionDeploymentResultStore(root).List()).FailureCode);
        Assert.DoesNotContain("confidential", File.ReadAllText(Directory.GetFiles(root).Single()));
    }

    public void Dispose() => Directory.Delete(root, true);
}
