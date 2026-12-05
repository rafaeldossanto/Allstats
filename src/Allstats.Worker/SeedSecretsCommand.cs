using Allstats.Core.Config;
using Allstats.Vault.Aws;

namespace Allstats.Worker;

/// <summary>
/// <c>seed-secrets</c>: copies the Allstats secrets from the Windows Credential Manager to AWS Secrets Manager, once, before
/// the worker starts. It uses the owner's local AWS profile (the standard chain: <c>AWS_PROFILE</c>, <c>~/.aws</c>) and the
/// same prefix as the worker (<c>ALLSTATS_VAULT_AWS_PREFIX</c>, default <c>allstats/</c>). It prints key names only.
/// </summary>
public static class SeedSecretsCommand
{
    /// <summary>Option that replaces secrets already in AWS (by default they are kept: the worker may have rotated them).</summary>
    public const string OverwriteOption = "--overwrite";

    /// <summary>Option, repeatable, that limits the copy to one key (for example after signing in to Google again on the PC).</summary>
    public const string OnlyOption = "--only";

    private const string Usage = "Uso: Allstats.Worker seed-secrets [--overwrite] [--only <Chave>]...";

    /// <summary>Parses the options. Returns <c>null</c> when they are invalid.</summary>
    public static (bool Overwrite, IReadOnlyList<SecretKey> Keys)? Parse(IReadOnlyList<string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        bool overwrite = false;
        var only = new List<SecretKey>();
        for (int i = 0; i < options.Count; i++)
        {
            if (options[i] == OverwriteOption)
            {
                overwrite = true;
            }
            else if (options[i] == OnlyOption && i + 1 < options.Count
                && Enum.TryParse(options[i + 1], ignoreCase: false, out SecretKey key) && SecretSeeder.Keys.Contains(key))
            {
                only.Add(key);
                i++;
            }
            else
            {
                return null;
            }
        }

        return (overwrite, only.Count > 0 ? only : SecretSeeder.Keys);
    }

    /// <summary>Runs the command. Returns the exit code.</summary>
    public static int Run(IReadOnlyList<string> options, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        if (Parse(options) is not { } parsed)
        {
            output.WriteLine(Usage);
            output.WriteLine("Chaves: " + string.Join(", ", SecretSeeder.Keys));
            return 2;
        }

        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("O seed-secrets roda no Windows, onde fica o Gerenciador de Credenciais.");
            return 2;
        }

        try
        {
            var environment = new ProcessEnvironmentVariables();
            VaultConfig config = VaultConfig.FromEnvironment(environment);
            var source = new WindowsCredentialVault(SecretCatalog.ResolveVaultPrefix(environment));
            AwsSecretsManagerVault target = AwsSecretsManagerVault.Create(config, TimeProvider.System);
            output.WriteLine($"Copiando do Gerenciador de Credenciais para o AWS Secrets Manager (prefixo {config.AwsPrefix}):");
            SecretSeeder.Copy(source, target, parsed.Overwrite, output, parsed.Keys);
            return 0;
        }
        catch (AllstatsConfigurationException ex)
        {
            output.WriteLine(ex.Message);
            return 1;
        }
    }
}

/// <summary>What <see cref="SecretSeeder.Copy"/> did with one key.</summary>
public enum SeedOutcome
{
    /// <summary>Written to the target.</summary>
    Copied,

    /// <summary>Not in the source.</summary>
    Missing,

    /// <summary>Already in the target and kept.</summary>
    Kept,
}

/// <summary>Copies secrets between two vaults, printing names and outcomes, never values.</summary>
public static class SecretSeeder
{
    /// <summary>
    /// The keys copied: every secret except the MongoDB connection string, which differs on the server (it comes from the
    /// server's own environment).
    /// </summary>
    public static IReadOnlyList<SecretKey> Keys { get; } =
        SecretCatalog.All.Where(k => k != SecretKey.MongoConnectionString).ToArray();

    /// <summary>Copies <paramref name="keys"/> (default <see cref="Keys"/>) from <paramref name="source"/> to <paramref name="target"/>.</summary>
    public static IReadOnlyDictionary<SecretKey, SeedOutcome> Copy(
        ISecretVault source,
        ISecretVault target,
        bool overwrite,
        TextWriter output,
        IReadOnlyList<SecretKey>? keys = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(output);
        var result = new Dictionary<SecretKey, SeedOutcome>();
        foreach (SecretKey key in keys ?? Keys)
        {
            if (!Keys.Contains(key))
            {
                throw new ArgumentException($"{key} is not copied to the server.", nameof(keys));
            }

            string name = SecretCatalog.VaultName(key);
            string? value = source.Read(name);
            SeedOutcome outcome;
            if (string.IsNullOrEmpty(value))
            {
                outcome = SeedOutcome.Missing;
            }
            else if (!overwrite && !string.IsNullOrEmpty(target.Read(name)))
            {
                outcome = SeedOutcome.Kept;
            }
            else
            {
                target.Write(name, value);
                outcome = SeedOutcome.Copied;
            }

            result[key] = outcome;
            output.WriteLine($"  {name}: {Describe(outcome)}");
        }

        return result;
    }

    private static string Describe(SeedOutcome outcome) => outcome switch
    {
        SeedOutcome.Copied => "copiado",
        SeedOutcome.Missing => "ausente",
        _ => "já existe na AWS (mantido; use --overwrite para trocar)",
    };
}
