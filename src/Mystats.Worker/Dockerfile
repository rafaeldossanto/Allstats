# Collection worker of Mystats (finance, Google Health, Strava, sites). Build from the repository root:
#   docker build -f src/Mystats.Worker/Dockerfile -t mystats-worker .
# No secret is baked in: the Mongo URI, the data key and the source secrets come from the environment or from AWS Secrets
# Manager (MYSTATS_VAULT=aws) at run time. The settings file is mounted at /config/settings.json, read only.

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Mystats.Core/Mystats.Core.csproj src/Mystats.Core/
COPY src/Mystats.Data/Mystats.Data.csproj src/Mystats.Data/
COPY src/Mystats.Sources.Finance/Mystats.Sources.Finance.csproj src/Mystats.Sources.Finance/
COPY src/Mystats.Sources.Health/Mystats.Sources.Health.csproj src/Mystats.Sources.Health/
COPY src/Mystats.Sources.Sites/Mystats.Sources.Sites.csproj src/Mystats.Sources.Sites/
COPY src/Mystats.Vault.Aws/Mystats.Vault.Aws.csproj src/Mystats.Vault.Aws/
COPY src/Mystats.Worker/Mystats.Worker.csproj src/Mystats.Worker/
RUN dotnet restore src/Mystats.Worker/Mystats.Worker.csproj
COPY src/Mystats.Core/ src/Mystats.Core/
COPY src/Mystats.Data/ src/Mystats.Data/
COPY src/Mystats.Sources.Finance/ src/Mystats.Sources.Finance/
COPY src/Mystats.Sources.Health/ src/Mystats.Sources.Health/
COPY src/Mystats.Sources.Sites/ src/Mystats.Sources.Sites/
COPY src/Mystats.Vault.Aws/ src/Mystats.Vault.Aws/
COPY src/Mystats.Worker/ src/Mystats.Worker/
RUN dotnet publish src/Mystats.Worker/Mystats.Worker.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0@sha256:521b9fe16b7ddb58d74c6b8c2a9a5cce1c1b75cfa9a76a51086a88362a10f4d8 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    MYSTATS_SETTINGS_DIR=/config \
    MYSTATS_SETTINGS_PATH=/config/settings.json \
    MYSTATS_DATA_DIR=/tmp/mystats
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 CMD ["dotnet", "Mystats.Worker.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Mystats.Worker.dll"]
