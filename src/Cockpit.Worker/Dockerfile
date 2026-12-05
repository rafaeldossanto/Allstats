# Collection worker of Cockpit (finance, Google Health, Strava, sites). Build from the repository root:
#   docker build -f src/Cockpit.Worker/Dockerfile -t cockpit-worker .
# No secret is baked in: the Mongo URI, the data key and the source secrets come from the environment or from AWS Secrets
# Manager (COCKPIT_VAULT=aws) at run time. The settings file is mounted at /config/settings.json, read only.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Cockpit.Core/Cockpit.Core.csproj src/Cockpit.Core/
COPY src/Cockpit.Data/Cockpit.Data.csproj src/Cockpit.Data/
COPY src/Cockpit.Sources.Finance/Cockpit.Sources.Finance.csproj src/Cockpit.Sources.Finance/
COPY src/Cockpit.Sources.Health/Cockpit.Sources.Health.csproj src/Cockpit.Sources.Health/
COPY src/Cockpit.Sources.Sites/Cockpit.Sources.Sites.csproj src/Cockpit.Sources.Sites/
COPY src/Cockpit.Vault.Aws/Cockpit.Vault.Aws.csproj src/Cockpit.Vault.Aws/
COPY src/Cockpit.Worker/Cockpit.Worker.csproj src/Cockpit.Worker/
RUN dotnet restore src/Cockpit.Worker/Cockpit.Worker.csproj
COPY src/Cockpit.Core/ src/Cockpit.Core/
COPY src/Cockpit.Data/ src/Cockpit.Data/
COPY src/Cockpit.Sources.Finance/ src/Cockpit.Sources.Finance/
COPY src/Cockpit.Sources.Health/ src/Cockpit.Sources.Health/
COPY src/Cockpit.Sources.Sites/ src/Cockpit.Sources.Sites/
COPY src/Cockpit.Vault.Aws/ src/Cockpit.Vault.Aws/
COPY src/Cockpit.Worker/ src/Cockpit.Worker/
RUN dotnet publish src/Cockpit.Worker/Cockpit.Worker.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    COCKPIT_SETTINGS_DIR=/config \
    COCKPIT_SETTINGS_PATH=/config/settings.json \
    COCKPIT_DATA_DIR=/tmp/cockpit
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 CMD ["dotnet", "Cockpit.Worker.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Cockpit.Worker.dll"]
