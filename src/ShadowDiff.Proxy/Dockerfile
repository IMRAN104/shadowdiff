# ShadowDiff proxy. Build context is the repo root:
#   docker build -f src/ShadowDiff.Proxy/Dockerfile -t shadowdiff-proxy .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first so the package layer is cached until a project file changes.
COPY global.json Directory.Build.props ./
COPY src/ShadowDiff.Core/ShadowDiff.Core.csproj src/ShadowDiff.Core/
COPY src/ShadowDiff.Proxy/ShadowDiff.Proxy.csproj src/ShadowDiff.Proxy/
RUN dotnet restore src/ShadowDiff.Proxy/ShadowDiff.Proxy.csproj

COPY src/ShadowDiff.Core/ src/ShadowDiff.Core/
COPY src/ShadowDiff.Proxy/ src/ShadowDiff.Proxy/
RUN dotnet publish src/ShadowDiff.Proxy/ShadowDiff.Proxy.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
# Built-in non-root user of the official .NET 10 images (UID 1654).
USER $APP_UID
ENTRYPOINT ["dotnet", "ShadowDiff.Proxy.dll"]
