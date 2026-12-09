# Read-only MCP server of Allstats. Build from the repository root:
#   docker build -f src/Allstats.Mcp/Dockerfile -t allstats-mcp .
# No secret is baked in: ALLSTATS_MONGO_URI, ALLSTATS_DATA_KEY and ALLSTATS_MCP_TOKEN_SHA256 come from the environment at run time.

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Allstats.Core/Allstats.Core.csproj src/Allstats.Core/
COPY src/Allstats.Data/Allstats.Data.csproj src/Allstats.Data/
COPY src/Allstats.Mcp/Allstats.Mcp.csproj src/Allstats.Mcp/
RUN dotnet restore src/Allstats.Mcp/Allstats.Mcp.csproj
COPY src/Allstats.Core/ src/Allstats.Core/
COPY src/Allstats.Data/ src/Allstats.Data/
COPY src/Allstats.Mcp/ src/Allstats.Mcp/
RUN dotnet publish src/Allstats.Mcp/Allstats.Mcp.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    ALLSTATS_SETTINGS_DIR=/config \
    ALLSTATS_DATA_DIR=/tmp/allstats
EXPOSE 8080
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD ["dotnet", "Allstats.Mcp.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Allstats.Mcp.dll"]
