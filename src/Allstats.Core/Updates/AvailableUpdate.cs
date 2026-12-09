namespace Allstats.Core.Updates;

/// <summary>A newer Allstats, ready to download: its installer, the SHA-256 the file must have and the owner's signature of both.</summary>
/// <param name="Version">The version of the release.</param>
/// <param name="Installer">Where the installer is (an <c>https://github.com</c> address).</param>
/// <param name="Sha256">The expected SHA-256 of the installer, 64 hexadecimal characters in upper case.</param>
/// <param name="Signature">The owner's signature of the version and the SHA-256 (<see cref="ReleaseSignature"/>), in base64.</param>
public sealed record AvailableUpdate(Version Version, Uri Installer, string Sha256, string Signature);
