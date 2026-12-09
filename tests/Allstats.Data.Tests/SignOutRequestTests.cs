using Allstats.Core.Collection;
using Allstats.Data.Repositories;
using Allstats.Data.Tests.Support;

namespace Allstats.Data.Tests;

public sealed class SignOutRequestTests(MongoFixture mongo)
{
    private static readonly DateTimeOffset T0 = TestHost.Now;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request_stays_pending_until_its_first_outcome_is_recorded()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var requests = new SignOutRequestRepository(host.Database);

        string first = await requests.RequestAsync(SourceIds.Strava, T0, Ct);
        string second = await requests.RequestAsync(SourceIds.Health, T0.AddSeconds(5), Ct);

        IReadOnlyList<SignOutRequest> pending = await requests.PendingAsync(10, Ct);
        Assert.Equal([first, second], pending.Select(r => r.Id));
        Assert.All(pending, r => Assert.Equal(SignOutOutcome.Pending, r.Outcome));
        Assert.Equal([first], (await requests.PendingAsync(1, Ct)).Select(r => r.Id));

        await requests.CompleteAsync(first, SignOutOutcome.Revoked, T0.AddMinutes(1), Ct);
        await requests.CompleteAsync(first, SignOutOutcome.Failed, T0.AddMinutes(2), Ct);

        SignOutRequest done = (await requests.GetAsync(first, Ct))!;
        Assert.Equal(SourceIds.Strava, done.Source);
        Assert.Equal(T0, done.RequestedAt);
        Assert.Equal(SignOutOutcome.Revoked, done.Outcome);
        Assert.Equal(T0.AddMinutes(1), done.CompletedAt);
        Assert.Equal([second], (await requests.PendingAsync(10, Ct)).Select(r => r.Id));
        Assert.Null(await requests.GetAsync("missing", Ct));
    }

    [Fact]
    public async Task In_demonstration_mode_a_request_still_goes_to_the_owner_database_the_worker_reads()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var requests = new SignOutRequestRepository(host.Database);
        string owner = host.DatabaseName;
        host.Settings.Current = host.Settings.Current with { DemoMode = true };

        string id = await requests.RequestAsync(SourceIds.Health, T0, Ct);

        host.Settings.Current = host.Settings.Current with { DemoMode = false };
        Assert.Equal(owner, host.Database.Database.DatabaseNamespace.DatabaseName);
        Assert.Equal(SignOutOutcome.Pending, (await requests.GetAsync(id, Ct))!.Outcome);
        Assert.Single(await requests.PendingAsync(10, Ct));
    }

    [Fact]
    public async Task A_request_is_completed_with_an_outcome_never_with_pending()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var requests = new SignOutRequestRepository(host.Database);
        string id = await requests.RequestAsync(SourceIds.Health, T0, Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => requests.CompleteAsync(id, SignOutOutcome.Pending, T0, Ct));
    }
}
