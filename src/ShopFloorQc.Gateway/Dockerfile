# syntax=docker/dockerfile:1
# Gateway image (Modbus TCP -> SPC -> PostgreSQL). Build context: repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-alpine3.24@sha256:044eb0d119adb0b9f8a2a9ad039742d61aa70ff17a8e9d67648464250da0193e AS build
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

FROM mcr.microsoft.com/dotnet/runtime:10.0.16-alpine3.24@sha256:38a23567ebfee147f276c2bca135aaef63899ac076bfd304222803bbcba5f896 AS final
WORKDIR /app
COPY --from=build --chown=root:root /app ./
USER 1654
ENV DOTNET_EnableDiagnostics=0 \
    Gateway__HealthFilePath=/tmp/health/gateway
# The gateway has no HTTP endpoint: its health publisher rewrites this file every 15 s.
HEALTHCHECK --interval=15s --timeout=3s --start-period=40s --retries=4 \
    CMD test -n "$(find /tmp/health/gateway -mmin -1 2>/dev/null)" && ! grep -q '^Unhealthy' /tmp/health/gateway
ENTRYPOINT ["dotnet", "ShopFloorQc.Gateway.dll"]
