# Collection worker of Allstats (finance, Google Health, Strava, sites). Build from the repository root:
#   docker build -f src/Allstats.Worker/Dockerfile -t allstats-worker .
# No secret is baked in: the Mongo URI, the data key and the source secrets come from the environment or from AWS Secrets
# Manager (ALLSTATS_VAULT=aws) at run time. The settings file is mounted at /config/settings.json, read only.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Allstats.Core/Allstats.Core.csproj src/Allstats.Core/
COPY src/Allstats.Data/Allstats.Data.csproj src/Allstats.Data/
COPY src/Allstats.Sources.Finance/Allstats.Sources.Finance.csproj src/Allstats.Sources.Finance/
COPY src/Allstats.Sources.Health/Allstats.Sources.Health.csproj src/Allstats.Sources.Health/
COPY src/Allstats.Sources.Sites/Allstats.Sources.Sites.csproj src/Allstats.Sources.Sites/
COPY src/Allstats.Vault.Aws/Allstats.Vault.Aws.csproj src/Allstats.Vault.Aws/
COPY src/Allstats.Worker/Allstats.Worker.csproj src/Allstats.Worker/
RUN dotnet restore src/Allstats.Worker/Allstats.Worker.csproj
COPY src/Allstats.Core/ src/Allstats.Core/
COPY src/Allstats.Data/ src/Allstats.Data/
COPY src/Allstats.Sources.Finance/ src/Allstats.Sources.Finance/
COPY src/Allstats.Sources.Health/ src/Allstats.Sources.Health/
COPY src/Allstats.Sources.Sites/ src/Allstats.Sources.Sites/
COPY src/Allstats.Vault.Aws/ src/Allstats.Vault.Aws/
COPY src/Allstats.Worker/ src/Allstats.Worker/
RUN dotnet publish src/Allstats.Worker/Allstats.Worker.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    ALLSTATS_SETTINGS_DIR=/config \
    ALLSTATS_SETTINGS_PATH=/config/settings.json \
    ALLSTATS_DATA_DIR=/tmp/allstats
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 CMD ["dotnet", "Allstats.Worker.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Allstats.Worker.dll"]
