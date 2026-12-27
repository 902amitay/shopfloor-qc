# Gateway load test

The opt-in console tool starts loopback-only Modbus simulators in the driver
and runs the real gateway host in a separate process. Each simulator updates
ten holding registers at 1 Hz. The gateway polls each device every second.
Only the gateway process is included in CPU and working-set measurements.
This tool is deliberately outside the solution's default test run.

```sh
dotnet run -c Release --project tools/LoadTest
dotnet run -c Release --project tools/LoadTest -- --devices 100 --warmup 5 --seconds 15
```

Defaults are 50 devices, a 5-second warmup and a 30-second measurement
window. The JSON summary includes poll duration by outcome, errors, dropped
measurements, sampled channel depth, connected devices, process CPU time and
peak working set. CPU percent is normalized to the logical processor count.
Poll percentiles use up to the latest 65,536 samples per outcome. Channel
depth is sampled every 250 ms, so short peaks may be missed. Drop counters
marked `SinceStart` include warmup.

## PostgreSQL

Use an isolated, disposable local PostgreSQL database whose name begins with
`shopfloor_loadtest_`. Set `SHOPFLOOR_LOADTEST_POSTGRES` in the environment
to its Npgsql connection string, then run:

```sh
dotnet run -c Release --project tools/LoadTest -- --postgres
```

The tool rejects non-loopback hosts and other database names. It applies
gateway migrations to the selected test database and writes synthetic data.
Do not point it at a shared or production database. Remove the disposable
database after the run. Keep credentials out of source control and logs.
PostgreSQL mode additionally times store write calls, including status and
limits writes, and reports persistence drops. The timings are per store
call, not per individual measurement.

## Example local results

Windows 10 x64, AMD Ryzen Threadripper 3990X, 64 logical processors,
127.9 GiB RAM, .NET SDK 10.0.100, PostgreSQL 13.4. Release build, all
processes on loopback. Five seconds of warmup preceded each run.

| Devices | Store | Window | Polls | Poll p95 | Gateway CPU time | Peak working set | Poll errors / channel drops |
|---:|---|---:|---:|---:|---:|---:|---:|
| 50 | none | 30 s | 1,500 | 0.695 ms | 2.25 s | 62.5 MiB | 0 / 0 |
| 50 | PostgreSQL | 30 s | 1,500 | 0.587 ms | 2.83 s | 114.5 MiB | 0 / 0 |
| 100 | none | 15 s | 1,500 | 0.901 ms | 1.34 s | 61.4 MiB | 0 / 0 |
| 200 | none | 15 s | 3,196 | 1.615 ms | 1.67 s | 61.6 MiB | 0 / 0 |

At 50 devices with PostgreSQL, 864 store write calls averaged 1.44 ms
(p95 0.614 ms); no persistence drops were observed. These short runs did not
establish a saturation point. The 100- and 200-device runs did not include
PostgreSQL. Loopback results exclude real PLC/network delays and do not
predict production capacity. Repeat with representative hardware, storage
and longer windows before sizing a plant.

Relevant settings include device count, poll interval, channel capacity,
storage batch size and flush interval. The test fixes the interval at 1 s
and channel capacity at 10,000; adjust the generated gateway configuration
for further experiments. Report bottlenecks separately with the run settings
and observed counters.
