# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed
- `part-metadata` is written as `modelryx.part-metadata` 2.0. Modelryx must be at database revision 0021
  or later. Each fact has one place: definitions and placements replace component groups, and
  arrangement and reference set are `configurations`. What NX did not say is left out; there are no
  zero placeholders. `nx.snapshot.json` does not change.
- PMI and drawing dimensions have their value and signed limits in mm or degrees. Numbers that NX
  keeps for a tolerance that the dimension does not show are no longer sent as limits.
- The launcher listens on `127.0.0.1` by default. Add `-ListenUrl http://0.0.0.0:5094` when Modelryx
  runs in Docker or on another computer.
- Every STEP-to-GLB conversion has its own key, so an old failure is not returned for the same file.
  A conversion that is no longer needed is cancelled at the STEP server.
- When a job expires during a component conversion, the worker no longer starts a second conversion.
- Modelryx owns retries of native timeouts: an `NX_ADAPTER_TIMEOUT` job fails once as retryable
  instead of being retried by the worker (`Worker__RetryTimeouts=true` restores worker retries).
  Native runs and STEP-to-GLB conversions stop at the job's `expiresAt`.
- `/ready` returns status `starting` with `Retry-After: 15` until the first license check after
  start finishes, and `Retry-After: 60` on every other 503.
- Per-worker keys: the launcher reads `Worker__ApiKey` and `StepWorker__ApiKey` from `.env` and
  passes the STEP key to the API; the shared `MODELRYX_INTERNAL_WORKER_KEY` is a logged fallback.
  The API warns when the STEP key equals `Worker__ApiKey`.
- The launcher's default listener moved from port 5092 (also the Solid Edge worker's) to 5094.
  Re-register the worker URL in Modelryx if you used the default.

### Added
- Initial Modelryx NX Worker release
- SDK-free NX snapshot models for parts, assemblies, and drawings
- Deterministic normalization to `modelryx.part-metadata`
- Separate occurrence and prototype identities with arrangement/reference-set context
- Shared assembly occurrence graph with deterministic parent-first ordering
- Occurrence-transform conversion with explicit row-major 4×4 semantics
- Unambiguous scalar NX root attributes promotion to generic metadata properties
- Preview navigation retaining occurrence hierarchy
- Internal Adapter `component-bundle` role for STEP export
- Safe reconstruction of root-document ZIP packages
- Offline staging of raw evidence, normalized metadata, preview navigation
- Authenticated standalone API with bounded job processor
- SDK-free automation layer with replaceable dependency-analysis contracts
- Explicit-dependency preprocessor for portable `.prt` packages

### Fixed
- Preserve identity aliases, mixed model/drawing evidence, prototype properties, material assignments,
  feature parameters and suppression, indexed attributes, and typed expression evidence through conversion.
- Normalize drawing dimensions and configuration search fields; retain unsupported or ambiguous values as native evidence.
- Keep NXOpen version evidence in the native section to satisfy the server metadata schema.
- Align production capability fields and anonymous readiness probes with the shared server contract.
- Keep intermediate STEP exports out of job result manifests unless the caller requested them.
- Initial quality assurance on SDK-free components

## [0.0.1] - 2024-01-01

### Added
- Foundation release
- Core NX worker infrastructure
- Basic API server implementation

---

## Version Format

Versions follow [Semantic Versioning](https://semver.org/):
- **MAJOR**: Breaking changes
- **MINOR**: New features (backward compatible)
- **PATCH**: Bug fixes (backward compatible)
