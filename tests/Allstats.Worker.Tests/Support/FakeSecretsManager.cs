using System.Reflection;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;

namespace Allstats.Worker.Tests.Support;

/// <summary>
/// An in-memory AWS Secrets Manager, built as a <see cref="DispatchProxy"/> over <see cref="IAmazonSecretsManager"/>: only
/// GetSecretValue, PutSecretValue and CreateSecret are implemented; any other call fails the test. No network.
/// </summary>
public class FakeSecretsManager : DispatchProxy
{
    public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

    public List<string> Calls { get; } = [];

    /// <summary>When set, every call throws it.</summary>
    public Exception? Failure { get; set; }

    public static (IAmazonSecretsManager Client, FakeSecretsManager State) Create()
    {
        IAmazonSecretsManager client = Create<IAmazonSecretsManager, FakeSecretsManager>();
        return (client, (FakeSecretsManager)(object)client);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        Calls.Add(targetMethod.Name);
        if (Failure is not null)
        {
            return FromException(targetMethod, Failure);
        }

        switch (targetMethod.Name)
        {
            case nameof(IAmazonSecretsManager.GetSecretValueAsync) when args![0] is GetSecretValueRequest get:
                return Secrets.TryGetValue(get.SecretId, out string? value)
                    ? Task.FromResult(new GetSecretValueResponse { Name = get.SecretId, SecretString = value })
                    : Task.FromException<GetSecretValueResponse>(new ResourceNotFoundException("Secrets Manager can't find the specified secret."));
            case nameof(IAmazonSecretsManager.PutSecretValueAsync) when args![0] is PutSecretValueRequest put:
                if (!Secrets.ContainsKey(put.SecretId))
                {
                    return Task.FromException<PutSecretValueResponse>(new ResourceNotFoundException("Secrets Manager can't find the specified secret."));
                }

                Secrets[put.SecretId] = put.SecretString;
                return Task.FromResult(new PutSecretValueResponse { Name = put.SecretId });
            case nameof(IAmazonSecretsManager.CreateSecretAsync) when args![0] is CreateSecretRequest create:
                Secrets[create.Name] = create.SecretString;
                return Task.FromResult(new CreateSecretResponse { Name = create.Name });
            default:
                throw new NotSupportedException($"The fake does not implement {targetMethod.Name}.");
        }
    }

    private static object FromException(MethodInfo method, Exception exception)
    {
        Type result = method.ReturnType.GetGenericArguments()[0];
        MethodInfo fromException = typeof(Task).GetMethod(nameof(Task.FromException), 1, [typeof(Exception)])!.MakeGenericMethod(result);
        return fromException.Invoke(null, [exception])!;
    }
}
