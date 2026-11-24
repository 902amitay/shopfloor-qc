# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project intends to use [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- Initial skeleton (GHI-003):
  - `ShopFloorQc.Spc`: statistics, X-bar/R limits, Cp/Cpk, Western Electric rules 1-4.
  - `ShopFloorQc.Gateway`: multi-device Modbus TCP polling worker (FluentModbus), bounded channel, SPC monitor.
  - `tools/ModbusSimulator`: loopback Modbus TCP simulator for development and CI.
  - xUnit unit and integration tests; React + Vite + TypeScript dashboard with Vitest tests.
  - CI (build/test, dependency audit, gitleaks), Dependabot, contribution and security docs, MVP roadmap.
