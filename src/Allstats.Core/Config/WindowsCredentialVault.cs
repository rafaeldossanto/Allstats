using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Allstats.Core.Config;

/// <summary>
/// <see cref="ISecretVault"/> over the Windows Credential Manager (generic credentials,
/// target <c>&lt;prefix&gt;&lt;name&gt;</c>, default prefix <c>Allstats:</c>). Tests must always pass a random prefix.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsCredentialVault : ISecretVault
{
    // CRED_MAX_CREDENTIAL_BLOB_SIZE.
    private const int MaxBlobBytes = 2560;
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    private readonly string _prefix;

    /// <summary>Creates a vault using <paramref name="targetPrefix"/> (default <c>Allstats:</c>).</summary>
    public WindowsCredentialVault(string targetPrefix = SecretCatalog.VaultTargetPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPrefix);
        _prefix = targetPrefix;
    }

    /// <inheritdoc />
    public string? Read(string name)
    {
        if (!CredReadW(_prefix + name, CredTypeGeneric, 0, out nint buffer))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == ErrorNotFound)
            {
                return null;
            }

            throw new AllstatsConfigurationException($"Could not read from the credential vault (Win32 error {error}).");
        }

        try
        {
            Credential credential = Marshal.PtrToStructure<Credential>(buffer);
            if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == 0)
            {
                return null;
            }

            byte[] bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            try
            {
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                Array.Clear(bytes);
            }
        }
        finally
        {
            CredFree(buffer);
        }
    }

    /// <inheritdoc />
    public void Write(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > MaxBlobBytes)
        {
            Array.Clear(bytes);
            throw new AllstatsConfigurationException($"The secret is larger than the {MaxBlobBytes}-byte limit of the credential vault.");
        }

        nint target = Marshal.StringToHGlobalUni(_prefix + name);
        nint user = Marshal.StringToHGlobalUni("Allstats");
        nint blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = user,
            };

            if (!CredWriteW(ref credential, 0))
            {
                throw new AllstatsConfigurationException($"Could not write to the credential vault (Win32 error {Marshal.GetLastPInvokeError()}).");
            }
        }
        finally
        {
            Array.Clear(bytes);
            for (int i = 0; i < bytes.Length; i++)
            {
                Marshal.WriteByte(blob, i, 0);
            }

            Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(target);
            Marshal.FreeHGlobal(user);
        }
    }

    /// <inheritdoc />
    public void Delete(string name)
    {
        if (!CredDeleteW(_prefix + name, CredTypeGeneric, 0))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != ErrorNotFound)
            {
                throw new AllstatsConfigurationException($"Could not delete from the credential vault (Win32 error {error}).");
            }
        }
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredReadW(string target, uint type, uint flags, out nint credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWriteW(ref Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
    private static partial void CredFree(nint buffer);

    // CREDENTIALW, with every pointer as nint so the struct is blittable.
    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public nint TargetName;
        public nint Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        public nint UserName;
    }
}
