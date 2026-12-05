# Read-only MCP server of Cockpit. Build from the repository root:
#   docker build -f src/Cockpit.Mcp/Dockerfile -t cockpit-mcp .
# No secret is baked in: COCKPIT_MONGO_URI, COCKPIT_DATA_KEY and COCKPIT_MCP_TOKEN_SHA256 come from the environment at run time.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Cockpit.Core/Cockpit.Core.csproj src/Cockpit.Core/
COPY src/Cockpit.Data/Cockpit.Data.csproj src/Cockpit.Data/
COPY src/Cockpit.Mcp/Cockpit.Mcp.csproj src/Cockpit.Mcp/
RUN dotnet restore src/Cockpit.Mcp/Cockpit.Mcp.csproj
COPY src/Cockpit.Core/ src/Cockpit.Core/
COPY src/Cockpit.Data/ src/Cockpit.Data/
COPY src/Cockpit.Mcp/ src/Cockpit.Mcp/
RUN dotnet publish src/Cockpit.Mcp/Cockpit.Mcp.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    COCKPIT_SETTINGS_DIR=/config \
    COCKPIT_DATA_DIR=/tmp/cockpit
EXPOSE 8080
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD ["dotnet", "Cockpit.Mcp.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Cockpit.Mcp.dll"]
