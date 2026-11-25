# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- Initial Modelryx NX Worker release
- SDK-free NX snapshot models for parts, assemblies, and drawings
- Deterministic normalization to `modelryx.part-metadata` v1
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

### Changed
- Project renamed from PartForge to Modelryx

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

## Migration Guide

### From PartForge to Modelryx

If you were using the PartForge version of this project, here's what changed:

1. **Namespace Updates**: All namespaces changed from `PartForge.NX.*` to `Modelryx.NX.*`
   ```csharp
   // Old
   using PartForge.NX.Api;
   
   // New
   using Modelryx.NX.Api;
   ```

2. **Project Names**: All project names were updated
   - `PartForge.NX.Adapter` → `Modelryx.NX.Adapter`
   - `PartForge.NX.Api` → `Modelryx.NX.Api`
   - etc.

3. **Environment Variables**: If you used `PARTFORGE_*` environment variables, update them:
   - `PARTFORGE_NXOPEN_DIR` → `MODELRYX_NXOPEN_DIR`

All functionality remains the same; only names have changed.
