# Modelryx NX Worker

[![Build and Test](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml/badge.svg)](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml)
[![Code Quality Analysis](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/codeql.yml/badge.svg)](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/codeql.yml)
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

The API starts with native processing disabled. Configure `Worker__AdapterExecutable`, `Worker__ProcessingEnabled` and qualify the licensed host before production registration. Development processing is available through `scripts/Start-NxWorker.ps1 -Build -EnableDevelopmentNativeProcessing`; `/ready` remains unavailable until production qualification. The launcher reads `.env` from this repository by default; use `-EnvironmentFile` to select the server's environment file. It uses the installed `dotnet` command unless `-Dotnet` is supplied.

Register the qualified URL in the server's **Administrator > External CAD Workers**, then re-register after capability changes. Generic publication uses `native-snapshot`, `part-metadata` and `model-preview`; optional geometry exports depend on host qualification. Dependency preprocessing is a separately installed local executable; HTTP `/analyze` is not advertised.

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
