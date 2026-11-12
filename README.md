# Modelryx NX Worker

[![Build and Test](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml/badge.svg)](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml)
[![Code Quality Analysis](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/codeql.yml/badge.svg)](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/codeql.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

A robust worker service for Siemens NX file processing and metadata extraction. Modelryx NX Worker provides deterministic normalization, metadata extraction, and transformation capabilities for NX parts and assemblies without requiring NX SDK installation.

## Features

- **SDK-Free Processing**: Extract metadata and normalize NX files without NXOpen SDK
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

Run SDK-free tests (no NX installation required):

```bash
dotnet test
```

### Start the API

```bash
dotnet run --project nx_worker/src/Modelryx.NX.Api/Modelryx.NX.Api.csproj
```

Set the `Worker:ApiKey` environment variable for API authentication.

## Architecture

```
REST API (Modelryx.NX.Api)
    ↓
Adapter Layer (Modelryx.NX.Adapter)
    ├─ Orchestration (Modelryx.NX.Automation)
    └─ Siemens NX / NXOpen (licensed host only)
    ↓
Processing Core (Modelryx.NX.Core)
```

## Project Structure

- **src/Modelryx.NX.Api**: REST API for worker services
- **src/Modelryx.NX.Core**: Metadata normalization and validation
- **src/Modelryx.NX.Adapter**: Native NX processing adapter
- **src/Modelryx.NX.Automation**: Orchestration and automation layer
- **src/Modelryx.NX.Cli**: CLI tool for file processing
- **src/Modelryx.NX.Preprocessor**: Package creation and preprocessing
- **tests/Modelryx.NX.Tests**: Comprehensive test suite

## Documentation

- [Implementation Plan](docs/implementation-plan.md) - Development roadmap and status
- [Contributing Guide](CONTRIBUTING.md) - How to contribute
- [Changelog](CHANGELOG.md) - Release history
- [Code of Conduct](docs/code-of-conduct.md) - Community guidelines

## License

This project is licensed under the MIT License - see [LICENSE](LICENSE) file for details.
