# Demo RewriteApi. Build context is the repo root:
#   docker build -f demo/RewriteApi/Dockerfile -t shadowdiff-rewrite .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first so the package layer is cached until the project file changes.
COPY global.json Directory.Build.props ./
COPY demo/RewriteApi/RewriteApi.csproj demo/RewriteApi/
RUN dotnet restore demo/RewriteApi/RewriteApi.csproj

COPY demo/RewriteApi/ demo/RewriteApi/
RUN dotnet publish demo/RewriteApi/RewriteApi.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
# ASPNETCORE_HTTP_PORTS takes precedence over the app's localhost-only DefaultUrls and binds all interfaces.
ENV ASPNETCORE_HTTP_PORTS=8082
EXPOSE 8082
# Built-in non-root user of the official .NET 10 images (UID 1654).
USER $APP_UID
ENTRYPOINT ["dotnet", "RewriteApi.dll"]
