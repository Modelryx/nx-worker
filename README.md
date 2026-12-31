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

**⚠️ Note**: Native NX processing requires a licensed Siemens NX installation.
Native NX Open calls remain untested because a Siemens NX license is unavailable.
SDK-free components work independently.

## Quick Start

### Prerequisites

- .NET 8.0 SDK or later
- PowerShell 5.1 or later (for scripts)
- Siemens NX (optional, for native adapter features)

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

Set `Worker__ApiKey` to this worker's key from the Modelryx server's `MODELRYX_CAD_WORKER_KEYS`
(keyed by the URL you register, for example `http://host.docker.internal:5094`). Requests
authenticate with `X-Modelryx-Worker-Key`; health and readiness probes are public. Set
`StepWorker__ApiKey` to a different key, listed in the server's `MODELRYX_STEP_WORKER_CLIENT_KEYS`,
for STEP/GLB conversion. The legacy shared `MODELRYX_INTERNAL_WORKER_KEY` is still accepted when
`Worker__ApiKey` is empty, and is the STEP key fallback; the worker warns when the STEP key equals
`Worker__ApiKey`.

For diagnostics or native development, use `scripts/Start-NxWorker.ps1 -Build -EnableDevelopmentNativeProcessing`.
The launcher reads the NX checkout's `.env` by default and supports `-EnvironmentFile` and `-Dotnet`.
It listens on `http://127.0.0.1:5094` by default, so only programs on this computer can reach it. When
Modelryx runs in Docker or on another computer, use `-ListenUrl http://0.0.0.0:5094` and firewall the
port from public networks. (5092 is the Solid Edge worker's port.)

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
| Assembly GLB with occurrence selection | Assembly metadata enabled, `Worker__AssemblyGlbEnabled=true`, `Worker__AssemblyGlbQualified=true` |
| Whole-assembly STEP preview fallback | Assembly metadata and assembly STEP qualified, `Worker__AssemblyStepGlbEnabled=true`, `Worker__AssemblyStepGlbQualified=true` |
| Part / assembly STEP | `Worker__StepExportQualified=true` / `Worker__AssemblyStepExportQualified=true` |
| Curve and point GLB | `Worker__ReferenceGeometryEnabled=true`, `Worker__ReferenceGeometryQualified=true` |
| Related drawing PDFs | Drawing/PDF support enabled, `Worker__RelatedDrawingsEnabled=true`, `Worker__RelatedDrawingsQualified=true` |
| Saved and existing exploded-view images | `Worker__SavedViewsEnabled=true`, `Worker__SavedViewsQualified=true` |
| Job-owned graphical NX execution | `Worker__GraphicalProcessingEnabled=true`, `Worker__GraphicalProcessingQualified=true`, `Worker__GraphicalExecutable` set to `NXBIN/ugraf.exe` |

Qualify each optional capability before enabling it. Generic publication requires `native-snapshot`,
`part-metadata` and `model-preview`. NX advertises preferred exports per document kind. HTTP `/analyze`
remains unsupported.

Whole-assembly preview fallback is opt-in and requires a configured shared STEP worker. When enabled,
the adapter also exports assembly STEP, including when promoted geometry prevents component export.
The API tries the component bundle first, then whole-assembly STEP if component conversion fails or
its occurrence bindings are incomplete. A whole-assembly preview binds geometry only to the assembly
root, retains the native component tree, and reports that per-component selection is unavailable.
Its GLB provenance uses `conversion=assembly-step-to-glb-fallback` and `binding_scope=assembly-root`.
It never substitutes for required `component-geometry`, and internal STEP is published only when
the caller requests it. Development testing also requires `Worker__AllowUnqualifiedAdapter=true`;
production fallback additionally requires native, assembly and assembly STEP qualification.

Run `tests/Invoke-NxAssemblyStepFallbackSmoke.ps1 -BuildConfiguration <native-build>` on a licensed
NX host to verify native promotion rejection, whole-assembly STEP round-trip solids/volume, rejection
of missing components and source immutability.
The core and API test harnesses cover root-only bindings, converter failures, qualification gates,
cancellation and expiry. Qualify the shared converter on representative complex assemblies before
enabling the production fallback flag.
Promotion-aware physical totals remain a separate [coverage gap](docs/property-coverage.md).

`/ready` additionally requires current evidence that the exact features in the semicolon-separated
`Worker__NativeLicenseFeatures` setting were observed checked out or reserved in an NX session.
Qualification flags alone do not verify licensing. A disposable, file-free native probe refreshes
evidence every `Worker__LicenseProbeSeconds` (900 by default); its timeout is 90 seconds. Probes
share the job execution gate and do not compete with extraction for the single native slot.
Successful extraction also refreshes evidence. Evidence persists across restarts and becomes stale
after `Worker__LicenseEvidenceMaxAgeSeconds` (86400 by default). No required feature configuration
means unverified licensing. `Worker__LicenseProbeEnabled=false` disables periodic refresh.

Until the first license check after start finishes, a configured worker's `/ready` returns 503 with
status `starting` and `Retry-After: 15`. Every other 503 has status `not_ready`, a `reasonCode`
and `Retry-After: 60`. Modelryx waits and asks again instead of failing the job.

Retries have one owner per kind of failure. The worker retries I/O errors and retryable adapter
failures up to `Worker__MaxAttempts`. A native timeout (`NX_ADAPTER_TIMEOUT`) is retryable, but the
worker does not retry it, because a file that hung for the whole `Worker__NativeTimeoutSeconds`
usually hangs again; the job fails and Modelryx decides. `Worker__RetryTimeouts=true` brings back
worker retries of timeouts. A native run or STEP-to-GLB conversion never continues past the job's
`expiresAt`, and no retry starts when the job expires within 30 seconds.

Reference-only geometry uses the standard `glb` role and meters, without requiring the XR exporter.
Curves are sampled native paths and unrelated points remain separate. Component bundles retain
per-occurrence RGB/RGBA colors while sharing prototype geometry. Native BOM evidence retains
quantity type/value/unit, as-required text, non-geometric state and family selection criteria;
structured/parts-only views use the explicit `nx-bom-v2` policy: exclusions and reference-only branches
are filtered, phantom children are promoted, purchased/inseparable assemblies remain single rows,
and compatible prototype/configuration quantities are rolled up. Real units remain distinct and
as-required values remain text. These are occurrence-derived views, not authoritative managed BOMs.
Physical totals use actual loaded geometry, independently of BOM quantity overrides and optional
reference/substitute attributes. Explicit reference-only and non-geometric branches are excluded;
missing participating geometry still prevents a complete total. Reference-set participation is kept
separate from display visibility. Specialized policies still require production corpus qualification.

Qualified assembly component export also exposes the `component-geometry` ZIP role with
`component-geometry-step-v1`. It retains per-occurrence transforms and shared, validated STEP files
and can be requested without a GLB converter. Occurrence IDs use escaped instance-name paths rather
than sibling indices; existing revisions keep their original immutable identifiers.

Related drawing export searches only the provided workspace/package. The local preprocessor scans
up to 500 sibling `.prt` candidates and includes drawing documents referencing the selected model
graph, together with their dependencies. It does not search other client folders or Teamcenter.
`drawing-representations` uses `related-drawing-v1`; `presentation-representations` uses
`saved-views-v1`. Both ZIPs contain a bounded manifest and per-export failure records. Saved-view
rendering applies the requested arrangement and reference-set filter and requires a graphical NX
session. The optional graphical route starts a new NX process
with its native `USER_STARTUP` hook and the adapter's `Startup()` entry point. It stages only
Modelryx assemblies, uses the installed NX bindings, waits for an atomic result and confirms
termination of the owned process before publication. Timeout/cancellation still use the native
process-tree controls and execution gate. Existing desktop sessions are not attached to.

The standalone adapter runs in batch mode and reports `NX_GRAPHICS_SESSION_REQUIRED` for image
requests. Both saved-view and graphical qualification flags are required for production advertising.
Graphical execution needs an interactive Windows desktop account with NX configured and licensed;
qualify that actual account and license bundle before enabling it. Production flags default to off.
Run `tests/Invoke-NxSavedViewGraphicalCheck.ps1` against a native `Parity` build to check automatic
startup, seven native saved cameras and unchanged source bytes. The batch counterpart is
`tests/Invoke-NxSavedViewBatchCheck.ps1`. Add `-ExplodedAssembly` to the graphical check for a
generated two-placement assembly with a native explosion. Broader exploded-view corpora still
require qualification.
Add `-SelectionFixture -ExplodedAssembly` to generate native arrangement/reference-set fixtures.
Reuse that run's `fixture` directory with `-FixtureDirectory` for `-Arrangement Modelryx_Service`,
`-ReferenceSet Modelryx_Subset`, and `-ReferenceSet Empty`. Each capture checks the snapshot and
image manifest selections, native occurrence participation and source hashes, and writes extracted
PNGs under `images` plus `verified-graphical.json`. Run
`tests/Compare-NxSavedViewGraphicalEvidence.ps1` with `-FullEvidence`, `-ArrangementEvidence`,
`-ReferenceSetEvidence`, and `-EmptyEvidence` pointing to the four evidence directories. It verifies
that rendered geometry changes with selection while the saved isometric camera stays unchanged.
After a graphical check, run the API test harness with `--graphical-evidence <evidence-directory>`
to verify the real native artifacts through API normalization, configuration, required roles and
digest validation. The receiving server must support the `saved-views-v1` bundle contract before
that capability is advertised.

## Install the client preprocessor

On the user's Windows machine, install Siemens NX and the Modelryx Local CAD Agent, then run:

```powershell
$env:UGII_BASE_DIR = 'C:\Program Files\Siemens\NX2506' # Use the installed release directory.
dotnet build src/Modelryx.NX.Preprocessor -c Release "-p:NxOpenDirectory=$env:UGII_BASE_DIR/NXBIN/managed_core"
.\scripts\register-preprocessor.ps1 -WorkerId nx
```

Use the exact administrator-assigned worker ID. The script installs the preprocessor with its runtime
files and accepts `-PreprocessorDirectory`, `-Version`, and `-InstallDirectory`. Set `UGII_BASE_DIR` on
the client for a non-default NX installation.

The agent passes a part, assembly or drawing and an existing output directory. The preprocessor
discovers references, creates `cad-package.zip`, and returns a one-line dependency report after
reopening the package in a fresh NX process. Missing or externally resolved references block
acceptance. The preprocessor uses the client NX installation. It needs no worker key.
It also writes `analysis-status.json` during discovery/reopen/extraction and `part-metadata.json`
from the certified package copies for local duplicate-check consumers. Deploy the complete build
directory, including the shared adapter assemblies; the Local CAD Agent's metadata UI is separate.
The existing explicit `<root.prt> <output.zip> [dependency.prt ...]` mode is available for manual use.
Drawing discovery includes master-model components, interpart parents and native view parents.
An unexplained loaded document, incomplete graph or externally resolved dependency prevents
certification. Drawings use the same exact isolated inventory/edge checks as assemblies.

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
