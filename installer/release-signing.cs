#:project ../src/Allstats.Core/Allstats.Core.csproj
#:property PublishAot=false

// The owner's release signing key (Docs/Release.md). It runs on the owner's PC only: never in CI, never in an AI session.
//
//   dotnet run installer/release-signing.cs -- new-key [--key <private key file>]
//   dotnet run installer/release-signing.cs -- sign --version 1.2.3 --installer <Allstats-Setup.exe> [--key <private key file>]
//   dotnet run installer/release-signing.cs -- verify --version 1.2.3 --installer <Allstats-Setup.exe> [--signature <file>]
//
// new-key writes the private key encrypted with a password, outside the repository (by default
// %USERPROFILE%\.allstats-release\release-signing.key), and the public key to installer/release-signing.pub, the file that is
// committed and built into the app. sign writes <installer>.sig, the file the release carries: it checks the installer
// against the .sha256 next to it, when there is one, and the private key against the committed public key. --public
// <file> reads another public key (only to try the tool out). Nothing here prints a password or the private key.

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Allstats.Core.Updates;

string installerFolder = Path.GetDirectoryName(ThisFile())!;
string repository = Path.GetFullPath(Path.Combine(installerFolder, ".."));
string defaultPublicKey = Path.Combine(installerFolder, "release-signing.pub");
string defaultPrivateKey = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".allstats-release", "release-signing.key");

try
{
    return args.FirstOrDefault() switch
    {
        "new-key" => NewKey(Options(args, "key", "public")),
        "sign" => Sign(Options(args, "version", "installer", "key", "public")),
        "verify" => Verify(Options(args, "version", "installer", "signature", "public")),
        _ => Usage(),
    };
}
catch (ToolException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

int NewKey(Dictionary<string, string> options)
{
    string privateKey = Path.GetFullPath(options.GetValueOrDefault("key") ?? defaultPrivateKey);
    string publicKey = Path.GetFullPath(options.GetValueOrDefault("public") ?? defaultPublicKey);
    if (IsInside(privateKey, repository))
    {
        throw new ToolException("A chave privada não pode ficar dentro do repositório: escolha outro --key.");
    }

    foreach (string existing in new[] { privateKey, publicKey }.Where(File.Exists))
    {
        throw new ToolException($"Já existe uma chave em {existing}. Para trocar de chave, siga Docs/Release.md.");
    }

    string password = ReadPassword("Senha da chave privada (12 caracteres ou mais): ");
    if (password.Length < 12)
    {
        throw new ToolException("A senha precisa ter 12 caracteres ou mais.");
    }

    if (ReadPassword("Repita a senha: ") != password)
    {
        throw new ToolException("As senhas não conferem.");
    }

    using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    string privatePem = key.ExportEncryptedPkcs8PrivateKeyPem(
        password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    string publicPem = key.ExportSubjectPublicKeyInfoPem();

    Directory.CreateDirectory(Path.GetDirectoryName(privateKey)!);
    WriteNew(privateKey, privatePem + "\n");
    WriteNew(publicKey, publicPem + "\n");

    Console.WriteLine($"Chave privada, cifrada com a senha: {privateKey}");
    Console.WriteLine($"Chave pública: {publicKey}");
    Console.WriteLine($"Impressão digital: {ReleaseSigningKey.FromPem(publicPem).Fingerprint}");
    Console.WriteLine("Guarde uma cópia da chave privada e a senha num gerenciador de senhas. Faça commit só da chave pública.");
    return 0;
}

int Sign(Dictionary<string, string> options)
{
    Version version = ReadVersion(options);
    string installer = ReadInstaller(options);
    string sha256 = Sha256Of(installer);
    string checksum = installer + ".sha256";
    if (File.Exists(checksum) && GitHubReleases.ParseChecksumFile(File.ReadAllText(checksum)) != sha256)
    {
        throw new ToolException($"O instalador não confere com {checksum}: nada foi assinado.");
    }

    ReleaseSigningKey publicKey = ReadPublicKey(options);
    string privateKey = Path.GetFullPath(options.GetValueOrDefault("key") ?? defaultPrivateKey);
    if (!File.Exists(privateKey))
    {
        throw new ToolException($"Chave privada não encontrada: {privateKey}");
    }

    using ECDsa key = ECDsa.Create();
    try
    {
        key.ImportFromEncryptedPem(File.ReadAllText(privateKey), ReadPassword("Senha da chave privada: "));
    }
    catch (Exception ex) when (ex is CryptographicException or ArgumentException)
    {
        throw new ToolException("Não foi possível abrir a chave privada: senha errada ou arquivo inválido.");
    }

    string signature = ReleaseSignature.Sign(key, version, sha256);
    if (!ReleaseSignature.Verify(publicKey, version, sha256, signature))
    {
        throw new ToolException("Esta chave privada não é a da chave pública do app: nada foi assinado.");
    }

    string signatureFile = installer + ".sig";
    File.WriteAllText(signatureFile, signature + "\n", Encoding.ASCII);
    Console.WriteLine($"Versão {version.ToString(3)}, SHA-256 {sha256}");
    Console.WriteLine($"Assinatura: {signatureFile}");
    Console.WriteLine($"Envie para o rascunho: gh release upload v{version.ToString(3)} \"{signatureFile}\"");
    return 0;
}

int Verify(Dictionary<string, string> options)
{
    Version version = ReadVersion(options);
    string installer = ReadInstaller(options);
    string signatureFile = Path.GetFullPath(options.GetValueOrDefault("signature") ?? installer + ".sig");
    string? signature = File.Exists(signatureFile) ? ReleaseSignature.ParseFile(File.ReadAllText(signatureFile)) : null;
    bool valid = ReleaseSignature.Verify(ReadPublicKey(options), version, Sha256Of(installer), signature);
    Console.WriteLine(valid ? "Assinatura válida." : "Assinatura INVÁLIDA: o app não instalaria este arquivo.");
    return valid ? 0 : 1;
}

ReleaseSigningKey ReadPublicKey(Dictionary<string, string> options)
{
    string file = Path.GetFullPath(options.GetValueOrDefault("public") ?? defaultPublicKey);
    if (!File.Exists(file))
    {
        throw new ToolException($"Chave pública não encontrada: {file}. Crie a chave com new-key.");
    }

    try
    {
        return ReleaseSigningKey.FromPem(File.ReadAllText(file));
    }
    catch (ArgumentException)
    {
        throw new ToolException($"{file} não é uma chave pública ECDSA P-256.");
    }
}

static Dictionary<string, string> Options(string[] arguments, params string[] allowed)
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 1; i < arguments.Length; i += 2)
    {
        string name = arguments[i];
        if (!name.StartsWith("--", StringComparison.Ordinal) || !allowed.Contains(name[2..]) || i + 1 >= arguments.Length)
        {
            throw new ToolException($"Opção inválida: {name}");
        }

        options[name[2..]] = arguments[i + 1];
    }

    return options;
}

static Version ReadVersion(Dictionary<string, string> options)
{
    string text = (options.GetValueOrDefault("version") ?? string.Empty).TrimStart('v');
    string[] parts = text.Split('.');
    return parts.Length == 3 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) && Version.TryParse(text, out Version? version)
        ? version
        : throw new ToolException("Informe --version como 1.2.3 (a versão da tag v1.2.3).");
}

static string ReadInstaller(Dictionary<string, string> options)
{
    string installer = Path.GetFullPath(options.GetValueOrDefault("installer")
        ?? throw new ToolException($"Informe --installer com o caminho do {GitHubReleases.InstallerName}."));
    return Path.GetFileName(installer) == GitHubReleases.InstallerName
        ? installer
        : throw new ToolException($"O instalador precisa se chamar {GitHubReleases.InstallerName}, o nome do arquivo na release.");
}

static string Sha256Of(string file)
{
    if (!File.Exists(file))
    {
        throw new ToolException($"Arquivo não encontrado: {file}");
    }

    using FileStream stream = File.OpenRead(file);
    return Convert.ToHexString(SHA256.HashData(stream));
}

static string ReadPassword(string prompt)
{
    Console.Error.Write(prompt);
    if (Console.IsInputRedirected)
    {
        return Console.ReadLine() ?? string.Empty;
    }

    var text = new StringBuilder();
    while (true)
    {
        ConsoleKeyInfo key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            break;
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            text.Length = Math.Max(0, text.Length - 1);
        }
        else if (!char.IsControl(key.KeyChar))
        {
            text.Append(key.KeyChar);
        }
    }

    Console.Error.WriteLine();
    return text.ToString();
}

static void WriteNew(string path, string text)
{
    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
    stream.Write(Encoding.ASCII.GetBytes(text));
}

static bool IsInside(string path, string folder) =>
    path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

static string ThisFile([CallerFilePath] string path = "") => path;

static int Usage()
{
    Console.Error.WriteLine("Uso: dotnet run installer/release-signing.cs -- new-key [--key <arquivo da chave privada>]");
    Console.Error.WriteLine("     dotnet run installer/release-signing.cs -- sign --version 1.2.3 --installer <Allstats-Setup.exe> [--key <arquivo>]");
    Console.Error.WriteLine("     dotnet run installer/release-signing.cs -- verify --version 1.2.3 --installer <Allstats-Setup.exe> [--signature <arquivo>]");
    return 2;
}

/// <summary>A refusal with a message for the owner; it never carries a password or a key.</summary>
internal sealed class ToolException(string message) : Exception(message);
