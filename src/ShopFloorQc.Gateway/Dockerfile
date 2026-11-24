# syntax=docker/dockerfile:1
# Gateway image (Modbus TCP -> SPC -> PostgreSQL). Build context: repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404-alpine3.24@sha256:0294f285d062afacc8b5f6d7febb0cd4ee879320e5585fa15f2f4ebf1feb9ba7 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ShopFloorQc.Spc/ShopFloorQc.Spc.csproj src/ShopFloorQc.Spc/
COPY src/ShopFloorQc.Storage/ShopFloorQc.Storage.csproj src/ShopFloorQc.Storage/
COPY src/ShopFloorQc.Storage.Postgres/ShopFloorQc.Storage.Postgres.csproj src/ShopFloorQc.Storage.Postgres/
COPY src/ShopFloorQc.Gateway/ShopFloorQc.Gateway.csproj src/ShopFloorQc.Gateway/
RUN dotnet restore src/ShopFloorQc.Gateway/ShopFloorQc.Gateway.csproj
COPY src/ShopFloorQc.Spc/ src/ShopFloorQc.Spc/
COPY src/ShopFloorQc.Storage/ src/ShopFloorQc.Storage/
COPY src/ShopFloorQc.Storage.Postgres/ src/ShopFloorQc.Storage.Postgres/
COPY src/ShopFloorQc.Gateway/ src/ShopFloorQc.Gateway/
RUN dotnet publish src/ShopFloorQc.Gateway/ShopFloorQc.Gateway.csproj -c Release -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0.15-alpine3.24@sha256:7518aaad9e4328001518006a7e8b3fcf6ce8f8816355574f7264c1fa0a0ce188 AS final
WORKDIR /app
COPY --from=build --chown=root:root /app ./
USER 1654
ENV DOTNET_EnableDiagnostics=0 \
    Gateway__HealthFilePath=/tmp/health/gateway
# The gateway has no HTTP endpoint: its health publisher rewrites this file every 15 s.
HEALTHCHECK --interval=15s --timeout=3s --start-period=40s --retries=4 \
    CMD test -n "$(find /tmp/health/gateway -mmin -1 2>/dev/null)" && ! grep -q '^Unhealthy' /tmp/health/gateway
ENTRYPOINT ["dotnet", "ShopFloorQc.Gateway.dll"]
