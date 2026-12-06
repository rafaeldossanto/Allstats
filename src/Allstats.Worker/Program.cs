using Allstats.Worker;

// Commands: (none) runs the worker; `--healthcheck` is the container's HEALTHCHECK; `seed-secrets` copies the secrets
// from the Windows Credential Manager to AWS Secrets Manager (run once by the owner, on Windows).
return args switch
{
    ["--healthcheck"] => Heartbeat.Check(),
    ["seed-secrets", .. var options] => SeedSecretsCommand.Run(options, Console.Out),
    _ => await WorkerApp.RunAsync(args),
};
