# syntax=docker/dockerfile:1
# Modbus TCP simulator for the compose demo only. Build context: repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404-alpine3.24@sha256:0294f285d062afacc8b5f6d7febb0cd4ee879320e5585fa15f2f4ebf1feb9ba7 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/ModbusSimulator/ModbusSimulator.csproj tools/ModbusSimulator/
RUN dotnet restore tools/ModbusSimulator/ModbusSimulator.csproj
COPY tools/ModbusSimulator/ tools/ModbusSimulator/
RUN dotnet publish tools/ModbusSimulator/ModbusSimulator.csproj -c Release -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0.15-alpine3.24@sha256:7518aaad9e4328001518006a7e8b3fcf6ce8f8816355574f7264c1fa0a0ce188 AS final
WORKDIR /app
COPY --from=build --chown=root:root /app ./
USER 1654
ENV DOTNET_EnableDiagnostics=0
EXPOSE 5020
# Listening socket on port 5020 (0x139C) in state LISTEN (0A).
HEALTHCHECK --interval=10s --timeout=3s --start-period=20s --retries=3 \
    CMD grep -qi ':139C 00000000:0000 0A' /proc/net/tcp /proc/net/tcp6
ENTRYPOINT ["dotnet", "ModbusSimulator.dll"]
