using System.Text.Json.Serialization;
using Mystats.Core.Collection;

namespace Mystats.Core.Config;

/// <summary>Per-source switches in <c>settings.json</c>.</summary>
public sealed record SourceSettings
{
    /// <summary>Whether the scheduler runs this source. Defaults to <c>true</c>.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Interval between runs; <c>null</c> uses the collector's <c>DefaultInterval</c>.</summary>
    public TimeSpan? Interval { get; init; }
}

/// <summary>Finance settings.</summary>
public sealed record FinanceSettings
{
    /// <summary>Pluggy Item IDs to read. They are identifiers, not credentials.</summary>
    public IReadOnlyList<string> PluggyItemIds { get; init; } = [];
}

/// <summary>Health (Google login) settings.</summary>
public sealed record HealthSettings
{
    /// <summary>
    /// A fixed port for the login's loopback redirect (<c>http://127.0.0.1:port/</c>), or <c>null</c> for an ephemeral one.
    /// Only needed with a "Web Server" OAuth client, which accepts nothing but redirect URIs registered with their port.
    /// </summary>
    public int? LoopbackPort { get; init; }

    /// <summary>The nightly sleep goal in minutes, used by the sleep debt. Defaults to 480 (8 hours).</summary>
    public int SleepGoalMinutes { get; init; } = 480;

    /// <summary>The goal to use: <see cref="SleepGoalMinutes"/>, or 8 hours when it is out of range (3 to 14 hours).</summary>
    public int EffectiveSleepGoalMinutes => SleepGoalMinutes is >= 180 and <= 840 ? SleepGoalMinutes : 480;
}

/// <summary>When alerts fire and whether they pop a notification.</summary>
public sealed record AlertSettings
{
    /// <summary>An unpaid bill alerts when it is due within this many days (today included). Defaults to 3.</summary>
    public int BillDueDays { get; init; } = 3;

    /// <summary>An AI limit alerts when its use is above this percent. Defaults to 90.</summary>
    public double AiLimitPercent { get; init; } = 90;

    /// <summary>A certificate alerts when it expires in fewer than this many days. Defaults to 14.</summary>
    public int CertificateDays { get; init; } = 14;

    /// <summary>A source alerts when its last success is older than this many times its interval. Defaults to 3.</summary>
    public double StaleIntervalMultiplier { get; init; } = 3;

    /// <summary>Whether a new alert pops a Windows notification from the tray icon. Defaults to <c>true</c>.</summary>
    public bool NotificationsEnabled { get; init; } = true;
}

/// <summary>Update checks.</summary>
public sealed record UpdateSettings
{
    /// <summary>Whether the app looks for a newer release when it opens and every 24 hours. Defaults to <c>true</c>.</summary>
    public bool CheckEnabled { get; init; } = true;
}

/// <summary>Where the sources are collected.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CollectionMode>))]
public enum CollectionMode
{
    /// <summary>The app collects every source (the default).</summary>
    Local,

    /// <summary>
    /// A server worker collects finance, health, Strava and sites into the shared database; the app collects only AI usage
    /// (it reads local files) and shows the other sources' status from <c>sync_runs</c>.
    /// </summary>
    Remote,
}

/// <summary>Where collection happens.</summary>
public sealed record CollectionSettings
{
    /// <summary>Local (default) or remote collection.</summary>
    public CollectionMode Mode { get; init; } = CollectionMode.Local;

    /// <summary>Whether the app collects <paramref name="sourceId"/> itself: always in local mode, only AI in remote mode.</summary>
    public bool RunsInApp(string sourceId) => Mode == CollectionMode.Local || string.Equals(sourceId, SourceIds.Ai, StringComparison.Ordinal);
}

/// <summary>A site shown in the Sites area.</summary>
public sealed record SiteSettings
{
    /// <summary>Stable identifier used as <c>site</c> in the database (for example <c>exemplo</c>).</summary>
    public string Id { get; init; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Public URL probed by the uptime check.</summary>
    public string Url { get; init; } = "";

    /// <summary>Cloudflare zone id (proxied sites), when the zone analytics apply.</summary>
    public string? CloudflareZoneId { get; init; }

    /// <summary>Cloudflare Web Analytics site tag (sites without proxy), when it applies.</summary>
    public string? WebAnalyticsSiteTag { get; init; }

    /// <summary>
    /// Cloudflare account id (an identifier, not a credential). The Web Analytics query is scoped to the account, so a
    /// site with a <see cref="WebAnalyticsSiteTag"/> needs it too.
    /// </summary>
    public string? CloudflareAccountId { get; init; }
}

/// <summary>
/// Everything configurable that is not a secret, stored in <c>settings.json</c>. Secrets never appear here:
/// see <see cref="ISecretStore"/>.
/// </summary>
public sealed record MystatsSettings
{
    /// <summary>Suffix appended to <see cref="DatabaseName"/> in demonstration mode.</summary>
    public const string DemoDatabaseSuffix = "_demo";

    /// <summary>
    /// Demonstration mode: reads the synthetic database (<see cref="EffectiveDatabaseName"/>), uses
    /// <see cref="DemoCatalog.Sites"/> and runs no collector.
    /// </summary>
    public bool DemoMode { get; init; }

    /// <summary>Whether closing the window hides the app in the tray instead of exiting. Defaults to <c>true</c>.</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>Whether money and health numbers are masked on screen (to share the screen). Defaults to <c>false</c>.</summary>
    public bool HideValues { get; init; }

    /// <summary>The window zoom (Ctrl + mouse wheel), 1 = normal size. Read through <see cref="EffectiveZoom"/>.</summary>
    public double Zoom { get; init; } = ZoomSteps.Default;

    /// <summary><see cref="Zoom"/> snapped to one of the <see cref="ZoomSteps.Levels"/>.</summary>
    public double EffectiveZoom => ZoomSteps.Nearest(Zoom);

    /// <summary>
    /// Name of the real MongoDB database. Defaults to <c>mystats</c>; an install carried over from a former name keeps its
    /// database, <c>allstats</c> or <c>cockpit</c> (written here by <see cref="LegacyNameMigration"/>), so its data never moves.
    /// </summary>
    public string DatabaseName { get; init; } = "mystats";

    /// <summary>Switches by source id (see <see cref="SourceIds"/>). A missing entry means enabled with the default interval.</summary>
    public IReadOnlyDictionary<string, SourceSettings> Sources { get; init; } = new Dictionary<string, SourceSettings>();

    /// <summary>Finance settings.</summary>
    public FinanceSettings Finance { get; init; } = new();

    /// <summary>Health settings.</summary>
    public HealthSettings Health { get; init; } = new();

    /// <summary>Alert thresholds and the notification switch.</summary>
    public AlertSettings Alerts { get; init; } = new();

    /// <summary>Update checks.</summary>
    public UpdateSettings Updates { get; init; } = new();

    /// <summary>Sites to monitor.</summary>
    public IReadOnlyList<SiteSettings> Sites { get; init; } = [];

    /// <summary>Where the sources are collected (the app or a server worker).</summary>
    public CollectionSettings Collection { get; init; } = new();

    /// <summary>The database the app reads and writes now: <see cref="DatabaseName"/>, or the same with <c>_demo</c> in demonstration mode.</summary>
    public string EffectiveDatabaseName => DemoMode ? DatabaseName + DemoDatabaseSuffix : DatabaseName;

    /// <summary>The sites the Sites area shows now: the configured ones, or the fictitious ones in demonstration mode.</summary>
    public IReadOnlyList<SiteSettings> EffectiveSites => DemoMode ? DemoCatalog.Sites : Sites;

    /// <summary>The switches of one source (defaults when absent).</summary>
    public SourceSettings GetSource(string sourceId) =>
        Sources.TryGetValue(sourceId, out SourceSettings? source) ? source : new SourceSettings();

    /// <summary>The time between runs of a source: the configured interval, or the collector's default.</summary>
    public TimeSpan EffectiveInterval(string sourceId, TimeSpan defaultInterval) =>
        GetSource(sourceId).Interval is { } value && value > TimeSpan.Zero ? value : defaultInterval;

    /// <summary>
    /// Whether the scheduler should run the source. Always <c>false</c> in demonstration mode, so real
    /// collectors can never write into the synthetic database.
    /// </summary>
    public bool IsSourceActive(string sourceId) => !DemoMode && GetSource(sourceId).Enabled;

    /// <summary>Returns a copy with one source's switches replaced.</summary>
    public MystatsSettings WithSource(string sourceId, SourceSettings source)
    {
        var sources = new Dictionary<string, SourceSettings>(Sources) { [sourceId] = source };
        return this with { Sources = sources };
    }
}

/// <summary>Fixed fictitious data for demonstration mode.</summary>
public static class DemoCatalog
{
    /// <summary>The demonstration sites (<c>example.com</c> domains only).</summary>
    public static IReadOnlyList<SiteSettings> Sites { get; } =
    [
        new SiteSettings { Id = "exemplo", Name = "Exemplo", Url = "https://exemplo.com" },
        new SiteSettings { Id = "portfolio", Name = "Portfólio", Url = "https://portfolio.example.com" },
    ];
}
