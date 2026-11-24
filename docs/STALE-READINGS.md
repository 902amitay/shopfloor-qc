# Stale (repeated) readings

Issue #30. Modbus is a request/response protocol: the gateway reads whatever is in the device's registers at
poll time. When the gateway polls faster than the device refreshes its measurement registers, consecutive polls
return the same, already-seen value. Each repeat adds a moving range of zero to the individuals chart, which
deflates the baseline sigma (MR-bar / 1.128) and makes the frozen control limits too narrow, so in-control
data raises false Rule 1-3 alarms. This was observed in the 2026-11-24 local smoke run (poll 200 ms,
simulator refresh 200 ms).

## Options considered

| Option | Verdict |
|---|---|
| Skip a reading when its value equals the previous one | Rejected. A stable process legitimately repeats values, especially at 0.01 resolution. Dropping genuine repeats biases sigma upwards and hides a stuck sensor. |
| Gateway-side timestamps | Rejected. The gateway timestamp only says when the gateway polled, not when the device measured. |
| Require `PollIntervalMs` >= device update interval | Kept as the fallback when the device has no counter. It is a configuration rule that cannot be verified from the wire, and clock jitter between the two still produces occasional repeats. |
| **Device-provided update counter** | **Chosen.** Many PLCs and gauges expose a sequence/heartbeat register that increments on every refresh. The simulator now provides one. |

## How it works

- Configure `UpdateCounterAddress` on the device. With the legacy block it must lie inside the polled block
  (`StartAddress` .. `StartAddress + RegisterCount - 1`) so the counter and the values arrive in **one** Modbus
  response; the validator rejects anything else on start. With a register map (`Registers`), set
  `UpdateCounterArea` (Holding or Input) and place the counter adjacent to the values: adjacent registers are
  merged into one request, and the counter's request is always read first, so a stale poll costs a single read.
  If the counter ends up in a separate request, the counter and the values are no longer one snapshot.
- The counter register is not published as a measurement.
- First poll after start: published. Afterwards, a poll whose counter equals the previous poll's counter is
  skipped (metric `shopfloorqc.gateway.polls.stale_skipped`, Debug log 1002).
- The counter is 16-bit and wraps (65535 -> 0 is a normal update). A forward jump of more than one means the
  gateway missed device updates because it polls too slowly (metric `shopfloorqc.gateway.device.updates_missed`).
  A jump of more than half the counter range is treated as the counter going backwards (device restart), logged
  (Information 1003) and not counted as missed updates.
- If the counter stays unchanged for 10 consecutive polls the gateway logs a warning (1004) once, because a
  frozen counter means no measurements are reaching SPC.

Device-side recommendation: write the measurement registers first and the counter last, and place the counter at
a lower address than the values. The simulator follows this (HR0 = counter, HR1..HRn = values).

## Without a counter

Every poll is published, as before. Set `PollIntervalMs` at or above the device's update interval (slightly
above is safer than equal). The `devices` health check reports a device whose counter stays frozen as stale
(no fresh measurement within `StaleAfterMs`).
