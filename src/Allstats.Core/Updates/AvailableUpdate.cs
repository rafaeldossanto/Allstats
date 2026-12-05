namespace Allstats.Core.Updates;

/// <summary>A newer Allstats, ready to download: its installer and the SHA-256 the file must have.</summary>
/// <param name="Version">The version of the release.</param>
/// <param name="Installer">Where the installer is (an <c>https://github.com</c> address).</param>
/// <param name="Sha256">The expected SHA-256 of the installer, 64 hexadecimal characters in upper case.</param>
public sealed record AvailableUpdate(Version Version, Uri Installer, string Sha256);
