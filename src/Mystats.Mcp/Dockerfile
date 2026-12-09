# Read-only MCP server of Mystats. Build from the repository root:
#   docker build -f src/Mystats.Mcp/Dockerfile -t mystats-mcp .
# No secret is baked in: MYSTATS_MONGO_URI, MYSTATS_DATA_KEY and MYSTATS_MCP_TOKEN_SHA256 come from the environment at run time.

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Mystats.Core/Mystats.Core.csproj src/Mystats.Core/
COPY src/Mystats.Data/Mystats.Data.csproj src/Mystats.Data/
COPY src/Mystats.Mcp/Mystats.Mcp.csproj src/Mystats.Mcp/
RUN dotnet restore src/Mystats.Mcp/Mystats.Mcp.csproj
COPY src/Mystats.Core/ src/Mystats.Core/
COPY src/Mystats.Data/ src/Mystats.Data/
COPY src/Mystats.Mcp/ src/Mystats.Mcp/
RUN dotnet publish src/Mystats.Mcp/Mystats.Mcp.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    MYSTATS_SETTINGS_DIR=/config \
    MYSTATS_DATA_DIR=/tmp/mystats
EXPOSE 8080
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD ["dotnet", "Mystats.Mcp.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Mystats.Mcp.dll"]
