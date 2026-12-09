using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Strava;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Worker.Tests;

public sealed class SignOutProcessorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Rig
    {
        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero));

        public MemoryRequests Requests { get; } = new();

        public MemoryLeases Leases { get; } = new();

        public FakeAccount Google { get; } = new();

        public FakeAccount Strava { get; } = new();

        public SignOutProcessor Processor => _processor ??= new SignOutProcessor(
            Requests, Leases, Google, Strava, Time, NullLogger<SignOutProcessor>.Instance);

        private SignOutProcessor? _processor;

        public async Task<SignOutRequest> RunAsync(string source)
        {
            string id = await Requests.RequestAsync(source, Time.GetUtcNow(), Ct);
            await Processor.ProcessAsync(Ct);
            return (await Requests.GetAsync(id, Ct))!;
        }
    }

    [Fact]
    public async Task A_login_the_provider_revoked_is_recorded_as_revoked_and_the_lease_is_given_back()
    {
        var rig = new Rig();
        rig.Google.SignedIn = true;

        SignOutRequest request = await rig.RunAsync(SourceIds.Health);

        Assert.Equal(SignOutOutcome.Revoked, request.Outcome);
        Assert.Equal(rig.Time.GetUtcNow(), request.CompletedAt);
        Assert.False(rig.Google.SignedIn);
        Assert.Equal(0, rig.Strava.SignOuts);
        Assert.Equal([SourceIds.Health], rig.Leases.Taken.Select(t => t.Source));
        Assert.StartsWith(WorkerApp.HolderRole + "-sign-out:", rig.Leases.Taken[0].Holder, StringComparison.Ordinal);
        Assert.Empty(rig.Leases.Held);
    }

    [Fact]
    public async Task A_login_deleted_without_the_provider_confirming_is_recorded_as_deleted()
    {
        var rig = new Rig();
        rig.Strava.SignedIn = true;
        rig.Strava.Revokes = false;

        SignOutRequest request = await rig.RunAsync(SourceIds.Strava);

        Assert.Equal(SignOutOutcome.Deleted, request.Outcome);
        Assert.False(rig.Strava.SignedIn);
    }

    [Fact]
    public async Task Without_a_login_nothing_is_called_and_the_outcome_says_so()
    {
        var rig = new Rig();

        SignOutRequest request = await rig.RunAsync(SourceIds.Strava);

        Assert.Equal(SignOutOutcome.NothingStored, request.Outcome);
        Assert.Equal(0, rig.Strava.SignOuts);
    }

    [Fact]
    public async Task A_vault_that_cannot_delete_the_token_is_a_failure()
    {
        var rig = new Rig();
        rig.Google.SignedIn = true;
        rig.Google.Failure = new AllstatsConfigurationException("Could not delete the secret GoogleRefreshToken in AWS Secrets Manager.");

        SignOutRequest request = await rig.RunAsync(SourceIds.Health);

        Assert.Equal(SignOutOutcome.Failed, request.Outcome);
        Assert.Empty(rig.Leases.Held);
    }

    [Fact]
    public async Task A_login_still_stored_after_the_sign_out_is_a_failure_even_if_the_provider_revoked_it()
    {
        var rig = new Rig();
        rig.Google.SignedIn = true;
        rig.Google.Sticks = true;

        SignOutRequest request = await rig.RunAsync(SourceIds.Health);

        Assert.Equal(SignOutOutcome.Failed, request.Outcome);
    }

    [Fact]
    public async Task An_unexpected_error_is_a_failure_and_the_worker_goes_on()
    {
        var rig = new Rig();
        rig.Strava.SignedIn = true;
        rig.Strava.Failure = new InvalidOperationException("detail that could hold data");

        SignOutRequest request = await rig.RunAsync(SourceIds.Strava);

        Assert.Equal(SignOutOutcome.Failed, request.Outcome);
        Assert.Empty(rig.Leases.Held);
    }

    [Fact]
    public async Task While_a_collection_holds_the_source_the_request_waits_for_the_next_round()
    {
        var rig = new Rig();
        rig.Strava.SignedIn = true;
        DateTimeOffset now = rig.Time.GetUtcNow();
        Assert.True(await rig.Leases.TryAcquireAsync(SourceIds.Strava, "worker:collector", now, now.AddMinutes(10), Ct));

        SignOutRequest waiting = await rig.RunAsync(SourceIds.Strava);

        Assert.Equal(SignOutOutcome.Pending, waiting.Outcome);
        Assert.Equal(0, rig.Strava.SignOuts);

        await rig.Leases.ReleaseAsync(SourceIds.Strava, "worker:collector", Ct);
        await rig.Processor.ProcessAsync(Ct);

        Assert.Equal(SignOutOutcome.Revoked, (await rig.Requests.GetAsync(waiting.Id, Ct))!.Outcome);
        Assert.False(rig.Strava.SignedIn);
    }

    [Fact]
    public async Task An_unknown_source_fails_without_touching_any_login_or_lease()
    {
        var rig = new Rig();
        rig.Google.SignedIn = true;
        rig.Strava.SignedIn = true;

        SignOutRequest request = await rig.RunAsync(SourceIds.Finance);

        Assert.Equal(SignOutOutcome.Failed, request.Outcome);
        Assert.Equal(0, rig.Google.SignOuts + rig.Strava.SignOuts);
        Assert.Empty(rig.Leases.Taken);
    }

    [Fact]
    public async Task A_handled_request_is_not_handled_again()
    {
        var rig = new Rig();
        rig.Google.SignedIn = true;
        await rig.RunAsync(SourceIds.Health);

        rig.Google.SignedIn = true; // signed in again later
        await rig.Processor.ProcessAsync(Ct);

        Assert.Equal(1, rig.Google.SignOuts);
        Assert.True(rig.Google.SignedIn);
    }

    internal sealed class FakeAccount : IHealthAccount, IStravaAccount
    {
        public bool SignedIn { get; set; }

        public bool Revokes { get; set; } = true;

        /// <summary>The token survives the sign-out (a vault that did not really delete it).</summary>
        public bool Sticks { get; set; }

        public Exception? Failure { get; set; }

        public int SignOuts { get; private set; }

        public bool IsSignedIn => SignedIn;

        public Task<HealthSignInResult> SignInAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The worker never signs in.");

        public Task<bool> SignOutAsync(CancellationToken cancellationToken = default)
        {
            SignOuts++;
            if (Failure is not null)
            {
                throw Failure;
            }

            SignedIn = Sticks;
            return Task.FromResult(Revokes);
        }
    }

    internal sealed class MemoryRequests : ISignOutRequestStore
    {
        private readonly List<SignOutRequest> _requests = [];

        public Task<string> RequestAsync(string source, DateTimeOffset at, CancellationToken cancellationToken = default)
        {
            string id = Guid.NewGuid().ToString("N");
            _requests.Add(new SignOutRequest(id, source, at, SignOutOutcome.Pending, null));
            return Task.FromResult(id);
        }

        public Task<SignOutRequest?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_requests.FirstOrDefault(r => r.Id == id));

        public Task<IReadOnlyList<SignOutRequest>> PendingAsync(int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SignOutRequest>>(
                _requests.Where(r => r.Outcome == SignOutOutcome.Pending).OrderBy(r => r.RequestedAt).Take(limit).ToList());

        public Task CompleteAsync(string id, SignOutOutcome outcome, DateTimeOffset at, CancellationToken cancellationToken = default)
        {
            int index = _requests.FindIndex(r => r.Id == id && r.Outcome == SignOutOutcome.Pending);
            if (index >= 0)
            {
                _requests[index] = _requests[index] with { Outcome = outcome, CompletedAt = at };
            }

            return Task.CompletedTask;
        }
    }

    internal sealed class MemoryLeases : ICollectorLeaseStore
    {
        public Dictionary<string, string> Held { get; } = new(StringComparer.Ordinal);

        public List<(string Source, string Holder)> Taken { get; } = [];

        public Task<bool> TryAcquireAsync(string source, string holder, DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        {
            if (Held.TryGetValue(source, out string? current) && current != holder)
            {
                return Task.FromResult(false);
            }

            Held[source] = holder;
            if (!holder.StartsWith("worker:", StringComparison.Ordinal))
            {
                Taken.Add((source, holder));
            }

            return Task.FromResult(true);
        }

        public Task ReleaseAsync(string source, string holder, CancellationToken cancellationToken = default)
        {
            if (Held.TryGetValue(source, out string? current) && current == holder)
            {
                Held.Remove(source);
            }

            return Task.CompletedTask;
        }
    }
}
