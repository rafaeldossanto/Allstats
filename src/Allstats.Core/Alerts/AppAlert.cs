namespace Allstats.Core.Alerts;

/// <summary>What an alert is about.</summary>
public enum AlertKind
{
    /// <summary>An unpaid bill is due soon.</summary>
    BillDue,

    /// <summary>An AI usage limit is almost used up.</summary>
    AiLimit,

    /// <summary>A site did not answer its last check.</summary>
    SiteDown,

    /// <summary>A site's certificate expires soon.</summary>
    CertificateExpiring,

    /// <summary>The Google login is gone: sign in again.</summary>
    GoogleSignIn,

    /// <summary>The Strava login is gone: sign in again.</summary>
    StravaSignIn,

    /// <summary>A source has not collected successfully for too long.</summary>
    StaleCollection,
}

/// <summary>The area an alert belongs to (the screen it links to).</summary>
public enum AlertArea
{
    /// <summary>Finance.</summary>
    Finance,

    /// <summary>AI usage.</summary>
    Ai,

    /// <summary>Sites.</summary>
    Sites,

    /// <summary>Health.</summary>
    Health,
}

/// <summary>How urgent an alert is.</summary>
public enum AlertSeverity
{
    /// <summary>Needs attention soon.</summary>
    Warning,

    /// <summary>Needs attention now.</summary>
    Critical,
}

/// <summary>
/// One alert. <see cref="Title"/> and <see cref="Detail"/> are for the screen and may name an institution, a provider or a
/// site; they never hold an amount, a health value or a merchant. <see cref="NotificationText"/> is the generic sentence
/// used in the Windows notification, which can show on a locked screen: it names nothing at all.
/// </summary>
/// <param name="Key">Stable identity: the same condition has the same key on every evaluation, so it can be told apart from a new alert.</param>
/// <param name="Kind">What it is about.</param>
/// <param name="Area">The area whose tab it links to.</param>
/// <param name="Severity">How urgent it is.</param>
/// <param name="Title">The headline, in Portuguese.</param>
/// <param name="Detail">One more line, in Portuguese.</param>
/// <param name="NotificationText">The generic sentence for the notification, in Portuguese.</param>
public sealed record AppAlert(
    string Key,
    AlertKind Kind,
    AlertArea Area,
    AlertSeverity Severity,
    string Title,
    string Detail,
    string NotificationText)
{
    /// <summary>
    /// The longer explanation the screen shows on demand: why the alert is on (the rule and its threshold), what it is about and
    /// what makes it go away. Same rules as <see cref="Detail"/>: it may name an institution, a provider or a site, never an amount.
    /// </summary>
    public string Explanation { get; init; } = "";
}
