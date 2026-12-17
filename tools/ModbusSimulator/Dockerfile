# syntax=docker/dockerfile:1
# Modbus TCP simulator for the compose demo only. Build context: repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-alpine3.24@sha256:044eb0d119adb0b9f8a2a9ad039742d61aa70ff17a8e9d67648464250da0193e AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/ModbusSimulator/ModbusSimulator.csproj tools/ModbusSimulator/
RUN dotnet restore tools/ModbusSimulator/ModbusSimulator.csproj
COPY tools/ModbusSimulator/ tools/ModbusSimulator/
RUN dotnet publish tools/ModbusSimulator/ModbusSimulator.csproj -c Release -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0.16-alpine3.24@sha256:38a23567ebfee147f276c2bca135aaef63899ac076bfd304222803bbcba5f896 AS final
WORKDIR /app
COPY --from=build --chown=root:root /app ./
USER 1654
ENV DOTNET_EnableDiagnostics=0
EXPOSE 5020
# Listening socket on port 5020 (0x139C) in state LISTEN (0A).
HEALTHCHECK --interval=10s --timeout=3s --start-period=20s --retries=3 \
    CMD grep -qi ':139C 00000000:0000 0A' /proc/net/tcp /proc/net/tcp6
ENTRYPOINT ["dotnet", "ModbusSimulator.dll"]
