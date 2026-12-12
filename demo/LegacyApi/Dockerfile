# Demo LegacyApi. Build context is the repo root:
#   docker build -f demo/LegacyApi/Dockerfile -t shadowdiff-legacy .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first so the package layer is cached until the project file changes.
COPY global.json Directory.Build.props ./
COPY demo/LegacyApi/LegacyApi.csproj demo/LegacyApi/
RUN dotnet restore demo/LegacyApi/LegacyApi.csproj

COPY demo/LegacyApi/ demo/LegacyApi/
RUN dotnet publish demo/LegacyApi/LegacyApi.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
# ASPNETCORE_HTTP_PORTS takes precedence over the app's localhost-only DefaultUrls and binds all interfaces.
ENV ASPNETCORE_HTTP_PORTS=8081
EXPOSE 8081
# Built-in non-root user of the official .NET 10 images (UID 1654).
USER $APP_UID
ENTRYPOINT ["dotnet", "LegacyApi.dll"]
