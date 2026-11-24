# Modbus simulator

`tools/ModbusSimulator` is a loopback-only Modbus TCP slave used for local development and by the integration
tests (`SimulatedDevice`, in-process). Modbus TCP has no authentication: never bind it to a network interface. The only exception is `--bind 0.0.0.0` inside the docker compose `plant` network, which is internal and not published to the host (see [DOCKER.md](DOCKER.md)).

## Register layout (CLI)

| Register | Content |
|---|---|
| HR0 | Update counter, incremented after every refresh (modulo 65536); see [STALE-READINGS.md](STALE-READINGS.md) |
| HR1..HRn | Measurements, int16, value x 100 (`--registers n`) |

Registers are stored big-endian, as on the Modbus wire. In-process tests can also write input registers
(FC04), uint16 and float32 values in either word order (`SetRaw`, `SetFloat32`).

## Scenarios (#6)

```bash
dotnet run --project tools/ModbusSimulator -- --scenario <name> [--start-after 50] [--magnitude M] [--duration 10] [--period 50] [--disconnect-ms 3000]
```

All scenarios start with `--start-after` in-control samples so SPC can build a clean baseline. Units are
samples (device refreshes) and process sigmas (`--sigma`, default 0.05).

| Scenario | Effect from sample `start-after` on | Default magnitude | Expected SPC reaction |
|---|---|---|---|
| `steady` | none (in-control noise) | - | no systematic violations |
| `drift` | mean += magnitude sigma per sample (tool wear) | 0.05 sigma/sample | rule 4 / 3, then rule 1 as the drift grows |
| `shift` | mean += magnitude sigma, persistent (new batch, wrong offset) | 2 sigma | rule 2/3/4 quickly, rule 1 for large shifts |
| `noise-burst` | sigma x magnitude for `duration` samples every `period` samples | x4 | rule 1 inside bursts |
| `disconnect` | device offline for `disconnect-ms` every `period` samples; values in control | - | gateway backs off, health degrades, recovers |

Scenarios are deterministic for a given `--seed`. Covered by `SimulatorScenarioTests` (shape and detection
through simulator -> gateway -> SPC) and `ReconnectSimulatorTests` (offline / dropped connections).
