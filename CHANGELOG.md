# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project intends to use [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- Stale-reading detection (#30): optional per-device `UpdateCounterAddress`; polls whose device update counter
  has not changed are skipped instead of feeding repeated values to SPC. Counter wrap, missed updates and device
  restarts are handled; new metrics `shopfloorqc.gateway.polls.stale_skipped` and
  `shopfloorqc.gateway.device.updates_missed`; warning when the counter is frozen. The simulator now publishes an
  update counter at HR0 and measurements at HR1..HRn (`SimulatedDevice.PublishUpdate`). See docs/STALE-READINGS.md.
- Validator: block must not run past address 65535.

### Added
- Initial skeleton (GHI-003):
  - `ShopFloorQc.Spc`: statistics, X-bar/R limits, Cp/Cpk, Western Electric rules 1-4.
  - `ShopFloorQc.Gateway`: multi-device Modbus TCP polling worker (FluentModbus), bounded channel, SPC monitor.
  - `tools/ModbusSimulator`: loopback Modbus TCP simulator for development and CI.
  - xUnit unit and integration tests; React + Vite + TypeScript dashboard with Vitest tests.
  - CI (build/test, dependency audit, gitleaks), Dependabot, contribution and security docs, MVP roadmap.
- QA fixes for PR #1:
  - SPC monitor now uses frozen individuals-chart limits from a baseline (`SpcBaselineSize`, replaces `SpcWindowSize`); the tested point no longer influences its own sigma, so Rule 1 fires with small baselines and sustained shifts are not masked. New `IndividualsChart` in the SPC library.
  - Retargeted to .NET 10 (LTS); Microsoft.Extensions.* 10.0.15; CI runs .NET on Linux and Windows.
  - Nested device options validated on start (`GatewayOptionsValidator`), unique device names required.
  - Async connect with timeout, all resolved addresses tried, descriptive error for unresolvable hosts, per-read timeout.
  - Readers disposed when reader creation fails; dropped measurements counted and logged.
  - Dashboard no longer crashes on zero-variation data; Node engines declared (22.12+ or 24).
  - LICENSE holder set to Amitay Manzur (MIT).
