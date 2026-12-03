# Modelryx NX Worker

[![Build and Test](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml/badge.svg)](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

Standalone Siemens NX worker for Modelryx. Native file extraction requires a licensed NX host. Recorded snapshots, normalization, package validation and contract tests run without NX.

## Features

- **SDK-Free Core**: Normalize recorded native snapshots and validate packages without NXOpen
- **Deterministic Output**: Consistent, reproducible results for the same input files
- **REST API**: Standalone API for NX processing and capability reporting
- **Assembly Support**: Handle complex assemblies with occurrence graphs and transformation matrices
- **Metadata Extraction**: Extract part metadata, drawings, and component relationships
- **Quality Reporting**: Detailed quality and diagnostic information for all processing results

**⚠️ Note**: Native NX processing requires a licensed Siemens NX 2506 installation. SDK-free components work independently.

## Quick Start

### Prerequisites

- .NET 8.0 SDK or later
- PowerShell 5.1 or later (for scripts)
- Siemens NX 2506 (optional, for native adapter features)

### Build

```bash
dotnet restore
dotnet build
```

### Run Tests

Run the executable test harnesses from this repository root (no NX installation required; API tests require Windows):

```bash
dotnet run --project tests/Modelryx.NX.Tests --configuration Release
dotnet run --project tests/Modelryx.NX.ApiTests --configuration Release
```

### Start the API

```bash
dotnet run --project src/Modelryx.NX.Api/Modelryx.NX.Api.csproj
```

Set `MODELRYX_INTERNAL_WORKER_KEY` (shared with the server), or override it with `Worker__ApiKey`, for authentication via `X-Modelryx-Worker-Key`. Health and readiness probes are public.

For diagnostics or native development, use `scripts/Start-NxWorker.ps1 -Build -EnableDevelopmentNativeProcessing`.
The launcher reads the NX checkout's `.env` by default and supports `-EnvironmentFile` and `-Dotnet`.

## Register with Modelryx

For production, build the adapter with `NxOpenDirectory` pointing to `NXBIN/managed_core`.
Set `MODELRYX_NXOPEN_DIR`, `UGII_BASE_DIR`, and `MODELRYX_NX_NATIVE_ENABLED=true` for the
worker process, and put `NXBIN` on its PATH. Configure `Worker__AdapterExecutable` and, after
licensed-host qualification, set `Worker__ProcessingEnabled=true` and
`Worker__NativeProcessingQualified=true`. The development launcher keeps production readiness disabled.

In **Administrator > External CAD Workers**, enable a registration for the server-reachable URL.
NX identifies itself as `siemens_nx` and advertises the `.prt` extension. Re-register after changing
capabilities. The server's `worker-sdk/README.md` and `worker-sdk/contract/openapi.yaml` define the HTTP protocol.

| Capability | Setting on a qualified host |
| --- | --- |
| Part metadata and model navigation | Included with native processing |
| Assembly metadata and model navigation | `Worker__AssemblyProcessingQualified=true` |
| Drawing metadata | `Worker__DrawingProcessingQualified=true` and `Worker__DrawingProcessingEnabled=true` |
| Preferred part GLB | `Worker__NativeGlbQualified=true` |
| Preferred drawing PDF | Drawing metadata enabled and `Worker__DrawingPdfEnabled=true` |

Qualify each optional capability before enabling it. Generic publication requires `native-snapshot`,
`part-metadata` and `model-preview`. NX advertises preferred exports per document kind. HTTP `/analyze`
remains unsupported.

## Install the client preprocessor

On the user's Windows machine, install Siemens NX and the Modelryx Local CAD Agent, then run:

```powershell
dotnet build src/Modelryx.NX.Preprocessor -c Release '-p:NxOpenDirectory=C:/Program Files/Siemens/NX2506/NXBIN/managed_core'
.\scripts\register-preprocessor.ps1 -WorkerId nx
```

Use the exact administrator-assigned worker ID. The script installs the preprocessor with its runtime
files and accepts `-PreprocessorDirectory`, `-Version`, and `-InstallDirectory`. Set `UGII_BASE_DIR` on
the client for a non-default NX installation.

The agent passes a modeling part or assembly and an existing output directory. The preprocessor
discovers references, creates `cad-package.zip`, and returns a one-line dependency report after
reopening the package in a fresh NX process. Missing or externally resolved references block
acceptance. The preprocessor uses the client NX installation. It needs no worker key.
The existing explicit `<root.prt> <output.zip> [dependency.prt ...]` mode is available for manual use.

## Native HTTP contract

Job uploads use multipart `request` JSON and `source` bytes. Send native files as `application/octet-stream` and dependency packages as `application/zip`. Package selection follows the declared media type, which is retained with the job; legacy journals without this field default to a native file. Replays must preserve the media type. Source snapshot IDs must be canonical nonempty UUIDs and output roles must be unique within each requested list. Cancellation returns 202 for active and terminal retained jobs.

## Architecture

```
REST API (Modelryx.NX.Api)
    -> disposable Modelryx.NX.Adapter process
        -> Modelryx.NX.Automation orchestration
        -> Siemens NX / NXOpen (licensed host only)
    -> Modelryx.NX.Core normalization, validation and output contracts

Local Modelryx.NX.Preprocessor executable
    -> Modelryx.NX.Automation packaging and dependency contracts
    -> Siemens NX / NXOpen (native discovery/reopen mode only)

Offline Modelryx.NX.Cli -> Modelryx.NX.Core snapshot pipeline
```

## Project Structure

- **src/Modelryx.NX.Api**: REST API for worker services
- **src/Modelryx.NX.Core**: Metadata normalization and validation
- **src/Modelryx.NX.Adapter**: Native NX processing adapter
- **src/Modelryx.NX.Automation**: Orchestration and automation layer
- **src/Modelryx.NX.Cli**: Offline recorded-snapshot processing CLI
- **src/Modelryx.NX.Preprocessor**: Package creation and preprocessing
- **tests/Modelryx.NX.Tests**: Comprehensive test suite

## Documentation

- [Implementation Plan](docs/implementation-plan.md) - Development roadmap and status
- [Contributing Guide](CONTRIBUTING.md) - How to contribute
- [Changelog](CHANGELOG.md) - Release history
- [Code of Conduct](docs/code-of-conduct.md) - Community guidelines

## License

This project is licensed under the MIT License - see [LICENSE](LICENSE) file for details.
