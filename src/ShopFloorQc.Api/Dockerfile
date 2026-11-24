# syntax=docker/dockerfile:1
# Web API image. Build context: repository root (docker compose sets it).
FROM mcr.microsoft.com/dotnet/sdk:10.0.404-alpine3.24@sha256:0294f285d062afacc8b5f6d7febb0cd4ee879320e5585fa15f2f4ebf1feb9ba7 AS build
WORKDIR /src
# Restore first (cached layer): only build props and project files.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ShopFloorQc.Spc/ShopFloorQc.Spc.csproj src/ShopFloorQc.Spc/
COPY src/ShopFloorQc.Storage/ShopFloorQc.Storage.csproj src/ShopFloorQc.Storage/
COPY src/ShopFloorQc.Storage.Postgres/ShopFloorQc.Storage.Postgres.csproj src/ShopFloorQc.Storage.Postgres/
COPY src/ShopFloorQc.Api/ShopFloorQc.Api.csproj src/ShopFloorQc.Api/
RUN dotnet restore src/ShopFloorQc.Api/ShopFloorQc.Api.csproj
COPY src/ShopFloorQc.Spc/ src/ShopFloorQc.Spc/
COPY src/ShopFloorQc.Storage/ src/ShopFloorQc.Storage/
COPY src/ShopFloorQc.Storage.Postgres/ src/ShopFloorQc.Storage.Postgres/
COPY src/ShopFloorQc.Api/ src/ShopFloorQc.Api/
RUN dotnet publish src/ShopFloorQc.Api/ShopFloorQc.Api.csproj -c Release -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-alpine3.24@sha256:21c3f9798416cba4c0576a947c286231cb71ea2884896cb968253f5c9668f930 AS final
WORKDIR /app
COPY --from=build --chown=root:root /app ./
# Non-root: the image's built-in "app" user (UID 1654). Files stay root-owned and read-only for it.
USER 1654
# appsettings.json binds 127.0.0.1:5080 (overrides HTTP_PORTS); the container listens on 8080 on all interfaces.
# The API's start-up guard refuses that unless Api__AllowRemoteAccess=true is set (compose sets it).
ENV Urls=http://+:8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=3s --start-period=30s --retries=6 \
    CMD wget -q -O /dev/null http://127.0.0.1:8080/health || exit 1
ENTRYPOINT ["dotnet", "ShopFloorQc.Api.dll"]
