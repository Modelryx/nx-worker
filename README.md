# Modelryx Siemens NX Worker

[![Build and Test](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml/badge.svg)](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/build.yml)
[![Code Quality Analysis](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/codeql.yml/badge.svg)](https://github.com/Modelryx/modelryx-nxworker/actions/workflows/codeql.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

A robust SDK-free worker service for Siemens NX file processing and metadata extraction. Modelryx Siemens NX Worker provides deterministic normalization, metadata extraction, and transformation capabilities for NX parts and assemblies.

**⚠️ Status**: This worker does not claim that NX, NX/Open, or any translator is installed or licensed. The NX adapter runs as a disposable child process and requires a licensed NX installation for native processing.

## Quick Links

- 📖 [Implementation Status](docs/implementation-plan.md)
- 🤝 [Contributing Guide](CONTRIBUTING.md)
- 📜 [Changelog](CHANGELOG.md)
- 💼 [Code of Conduct](docs/code-of-conduct.md)

The living delivery checklist, acceptance gates, current status, and implementation log are in
[`IMPLEMENTATION_PLAN.md`](docs/implementation-plan.md). Update that document in the same change that
implements or materially revises an NX worker step.

## Getting Started

### Prerequisites

- .NET 8.0 SDK or later
- PowerShell 5.1 or later (for test scripts)
- Siemens NX 2506 (for native adapter processing; not required for SDK-free components)

### Build

```bash
dotnet restore
dotnet build
```

### Test

Run SDK-free tests (no NX installation required):

```bash
dotnet test --project nx_worker/tests/Modelryx.NX.Tests/Modelryx.NX.Tests.csproj
```

### Run the API

```bash
dotnet run --project nx_worker/src/Modelryx.NX.Api/Modelryx.NX.Api.csproj
```

## Architecture

```
Modelryx server
    ↓
Modelryx.NX.Api (REST API)
    ↓
Modelryx.NX.Adapter (Disposable Process)
    ├─ Modelryx.NX.Automation (Orchestration)
    └─ Siemens NX / NXOpen
    ↓
Modelryx.NX.Core (Normalization & Validation)
```

- SDK-free NX snapshot models for parts, assemblies, and drawings stored in `.prt` files.
- Deterministic normalization to `Modelryx.part-metadata` v1.
- Separate occurrence and prototype identities, arrangement/reference-set context, and explicit
  missing or unloaded component states.
- A shared assembly occurrence graph with deterministic parent-first ordering, native sibling-order
  preservation, cycle detection, and repeated-prototype placement tests.
- Shared occurrence-transform conversion with explicit row-major 4×4 semantics, millimeter-normalized
  translation, nested composition, and negative-coordinate coverage.
- Unambiguous scalar NX root attributes promoted to generic metadata properties while all typed
  attributes remain preserved as native evidence. Each promoted key retains typed NX provenance;
  duplicate, reserved (case-insensitively), blank or whitespace-padded, and unsupported names stay native-only and set
  `quality.metadata` to `partial`. `native.attribute_property_coverage` provides counts for promoted and native-only
  untyped and typed root attributes; `native.root_attributes` retains the original untyped values
  even when they cannot be safely promoted. `native.unpromoted_attribute_properties` gives each
  retained attribute's source and reason without requiring consumers to parse warning text.
- Preview navigation retains the occurrence hierarchy without claiming unverified geometry bindings;
  component-to-render-node selection requires a qualified exporter mapping.
  Every navigation entry includes the viewer-required `partId`, occurrence ID, name and node type.
  Occurrence `partId` values are native prototype keys scoped to the preview, not managed Item or
  revision IDs. Missing placements retain their load state/diagnostic under `properties` and remain
  navigation entries. `renderOccurrenceId`/`renderOccurrenceIds` are omitted until binding evidence exists.
  When a GLB supplies `extras.Modelryx.occurrenceId` and `partId`, the API and offline pipeline
  validate them against these exact navigation keys before emitting `renderOccurrenceIds`.
  Only mesh nodes in the active scene (including inherited metadata) establish bindings. Names,
  prototype-only matches, inactive nodes and unresolved native references do not establish a binding.
  Conflicting preferred GLBs are excluded with a partial-result warning; a conflicting required GLB
  fails publication. Bundle-derived assembly geometry uses explicit exported occurrence evidence;
  direct native assembly GLB export remains unqualified.
- The internal Adapter `component-bundle` role emits a ZIP with `manifest.json` and one STEP per
  distinct visible leaf prototype. Placement records use native `occurrenceId`/`partId`, `parentId`,
  and composed world-space row-major affine transforms with `transformUnits: millimeter`.
  Repeated placements share geometry files. The bundle is private processing data; development GLB
  conversion can be enabled as described below.
  The development exporter rejects unresolved visible geometry, revision/source conflicts,
  assembly-owned bodies, and reference sets that do not contain every prototype body.
  After building the native Adapter and Preprocessor, run
  `powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxComponentBundleSmoke.ps1`
  on the NX2506 host to verify the disposable toycar package, identities and unchanged source hashes.
- Safe reconstruction of root-document ZIP packages.
- Offline staging of raw evidence, normalized metadata, preview navigation, and an optional derived
  STEP, Parasolid, GLB, or PDF artifact.
- Tests that run without Siemens NX.
- A shared SDK-free automation layer with replaceable dependency-analysis and extraction-backend
  contracts.
- An explicit-dependency preprocessor, plus an opt-in NXOpen discovery mode on a licensed development
  host, that creates portable `.prt` packages with explicit reference evidence.
- An authenticated standalone API and bounded disposable-adapter job processor with truthful
  unverified-license and readiness reporting. Native submissions require explicit development gates;
  production readiness remains unavailable until qualification is complete.

Run the SDK-free checks with:

```powershell
dotnet run --project nx_worker/tests/Modelryx.NX.Tests/Modelryx.NX.Tests.csproj
```

Normalize a recorded adapter snapshot with:

```powershell
dotnet run --project nx_worker/src/Modelryx.NX.Cli/Modelryx.NX.Cli.csproj -- nx.snapshot.json output
```

Create a package when you already know the dependency files:

```powershell
dotnet run --project nx_worker/src/Modelryx.NX.Preprocessor/Modelryx.NX.Preprocessor.csproj -- root.prt source.zip dependency1.prt dependency2.prt --max-files 500 --max-bytes 2147483648
```

The archive contains a `Modelryx.nx-package` v1 manifest. In explicit mode its reference and
missing-reference collections are empty and `dependency_discovery_complete` is false; only the
conditional licensed NXOpen discovery mode may claim native reference discovery. Reconstruction verifies a present
manifest's root, inventory, roles, references, sizes, and hashes. Legacy ZIP packages without a
manifest remain supported but do not carry this manifest-based integrity evidence.
For the same ordered inputs on the same runtime, package entries use a fixed ZIP timestamp so
repeat builds are byte-identical; this does not guarantee identical compression across runtimes.
Reconstruction requires an empty destination and validates files in a temporary subdirectory before
copying them into that destination. Failed publication attempts remove files created by that attempt
on a best-effort basis; exclusive access to the destination is required.

Drawing metadata identifies the native `.prt` file and does not imply that a PDF exists. Where
geometry measurements are unavailable, the shared metadata schema requires zero placeholders;
consumers must check the geometry quality and warnings before using those values.

Start the API after setting `Worker:ApiKey` and, on a licensed host, `Worker:AdapterExecutable`:

```powershell
dotnet run --project nx_worker/src/Modelryx.NX.Api/Modelryx.NX.Api.csproj
```

## Remote Modelryx server registration

An administrator can register an NX worker endpoint in **Administrator �?Operations �?Licensed CAD
servers**. A deployment default can instead use `Modelryx_NX_WORKER_URL`; an administrator-saved
URL is stored as `cad.siemens_nx.server_url` and takes precedence. The Modelryx server uses the
configured URL for authenticated health, readiness and capability checks, and for capability-gated NX processing.
Set the NX worker's `Worker__ApiKey` to the same secret as the Modelryx server's
`Modelryx_INTERNAL_WORKER_KEY`; never expose that secret to the browser.

The Operations status identifies whether the effective endpoint is a deployment default, an
administrator override, or explicitly disabled by an administrator.

The Operations screen can therefore confirm that a remote NX2506 host is reachable and identifies as
`siemens_nx`. The browser calls the Modelryx server, not the NX worker directly. Registration alone
does not authorize processing: production dispatch requires qualified readiness and the requested
capabilities; development dispatch requires explicit server opt-in outside production.

For Siemens NX only, the Operations check also calls authenticated `/ready`. Its **Production gate**
is `READY` only when the worker reports its adapter present, processing enabled, and native processing
qualified. Server-side routing separately checks the requested document kind and metadata/preview
capabilities. Drawing and assembly development support does not widen the production capability set.

When it is not ready, the worker returns one of `NX_ADAPTER_NOT_CONFIGURED`,
`NX_PROCESSING_DISABLED`, or `NX_NATIVE_PROCESSING_UNQUALIFIED` with the operator-facing reason.

From the Modelryx server or another machine that can reach the worker, run the read-only contract
probe below. It calls `/health`, authenticated `/api/v1/capabilities`, and authenticated `/ready`; it
does not submit a CAD file or enable routing. Add `-RequireReady` only when a deployment check must
fail for an unqualified host.

```powershell
$env:Modelryx_INTERNAL_WORKER_KEY = '<the same secret configured on the server and worker>'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/scripts/Test-NxWorkerEndpoint.ps1 `
  -WorkerUrl http://nx-vm.example.internal:5092
```

Probe the isolated adapter boundary without NX:

```powershell
dotnet run --project nx_worker/src/Modelryx.NX.Adapter/Modelryx.NX.Adapter.csproj -- --probe
```

On a licensed development host, pass the Siemens managed-assembly directory as the
`NxOpenDirectory` MSBuild property or set `Modelryx_NXOPEN_DIR`. The probe treats assembly presence
only as unverified evidence. The explicit development gate reports `CONFIGURED_UNQUALIFIED` so an
extraction can be attempted, but it never reports a verified license or production qualification.

The Adapter contains a conditional development backend for simple parts and package-contained assembly
occurrence evidence. Build it on the NX host with:

```powershell
dotnet build nx_worker/src/Modelryx.NX.Adapter/Modelryx.NX.Adapter.csproj -c Release -p:NxOpenDirectory="C:\Program Files\Siemens\NX2506\NXBIN\managed_core"
```

For an unqualified development attempt only, set `Modelryx_NXOPEN_DIR` to the same directory and
`Modelryx_NX_NATIVE_ENABLED=true` before running the Adapter. The backend opens only the temporary
reconstructed root without saving. For an assembly package it loads components, rejects any prototype
resolved outside the job workspace, and captures occurrence hierarchy, placement, reference-set,
arrangement, visibility, suppression, load state, and package-relative prototype evidence. It does not
retarget references or infer revision identity. Native prototype journal identity is retained separately
from that package-relative path, so repeated placements remain distinct occurrences while referencing
the same prototype. Simple parts capture basic native document evidence,
typed attributes, expressions, and feature summaries, and restore the prior NX load option. Optional
collection failures remain field-scoped warnings. The conditional source also captures body kind,
visibility, topology counts, and millimeter-normalized per-body and part bounds. Do not use this switch
as production qualification. Solid bodies are measured individually in explicit metric units; complete
totals and a mass-weighted center are emitted only when every solid body succeeds. Explicit NX body
material assignments remain body-scoped unless every body has the same assignment; mixed or incomplete
assignments never become a guessed part material. Translators remain disabled until they are compiled
and tested against the selected NX release and license bundle. A conditional simple-part AP242 exporter
is now present for that licensed-host qualification: it disables external references, requests precise
geometry and validation data, writes through a temporary file, validates the STEP envelope, and closes
the reopened staged part without saving. It is not an advertised or production-qualified capability.

The API processor is disabled by default. `Worker:ProcessingEnabled=true` starts its bounded
single-job processor. Until native qualification, job submission additionally requires
`Worker:AllowUnqualifiedAdapter=true`; this development switch does not make `/ready` succeed.
Production readiness requires `Worker:NativeProcessingQualified=true`, which must only be set after
licensed-host qualification. Without the conditional NXOpen build and explicit native-development
gate, the production adapter uses an unavailable backend and returns a structured terminal failure.
The test-only fake backend proves orchestration without claiming NX capability.

The native adapter processes the document's saved state unless `configuration.name` selects an
assembly arrangement. `configuration.referenceSet` selects root reference-set membership; assembly
selection retains excluded placements as hidden navigation evidence, while part STEP export uses
only the selected bodies. NX reference-set names are resolved case-insensitively and their canonical
native name is recorded. Unknown selections fail explicitly. Non-root component membership and
drawing selections remain unqualified. Selections affect only the disposable copy, which is closed
without saving. Direct GLB for selected reference sets uses STEP fallback until qualified.

`Worker:MaxUploadBytes` bounds each uploaded source (512 MiB by default). Kestrel and multipart
parsing allow that source size plus 128 KiB for request JSON and multipart headers. A source above
the configured limit is rejected with HTTP 413.

Each native adapter process runs in its disposable job workspace. Its NX temporary directory
(`UGII_TMP_DIR`) and Windows `TEMP`/`TMP` variables point to `workspace/adapter/diagnostics`, and
the API rejects diagnostic output above `Worker:MaxNativeDiagnosticsBytes` (4 MiB by default).
This prevents native logs from accumulating in a shared host temporary directory; raise the limit
only when a retained diagnostic is necessary for a specific investigation.

The API supplies a private `resultPath` in the internal adapter request. The adapter writes that
JSON result atomically after extraction, and the API validates its identity, size and workspace
containment. This prevents native PDF/translator progress on stdout from corrupting the result
contract. Legacy adapters can still return clean stdout JSON; direct drawing-PDF requests must
provide `resultPath`. Native console streams remain bounded diagnostics.

To record real license evidence for the native operations required on a host, configure
`Worker:NativeLicenseFeatures` as a semicolon-separated list of exact NX feature names supplied by
the NX license administrator. The launcher accepts the equivalent repeatable
`-RequiredLicenseFeature` parameter. The adapter only queries `LicenseManager` for feature presence,
checkout, and its own reserved context; it never reserves, releases, or changes license bundles.
Each native snapshot then records `native.license`. An empty list records
`NO_REQUIRED_FEATURES_CONFIGURED`, and a positive result is evidence only—not production
qualification.

For a controlled NX2506 development launch, use the foreground launcher. It validates
`managed_core`, `UGII_BASE_DIR`, and `NXBIN`; it leaves job processing disabled unless the explicit
development switch is supplied, and never sets a production qualification flag:

The Modelryx server can dispatch NX source and regeneration jobs when the NX worker is ready.
For a development-only unqualified host, set `Modelryx_NX_ALLOW_UNQUALIFIED_PROCESSING=true`
on the Modelryx server and its general processing worker; production environments do not honor
this opt-in. The worker must advertise its development capability for the requested document kind.
For GLB conversion, set `-StepWorkerUrl` to the STEP service address reachable from the NX host,
for example `-StepWorkerUrl http://192.168.50.53:8080`. If omitted, the launcher uses
`StepWorker__ServiceUrl` or `Modelryx_STEP_WORKER_URL` from its root `.env`. Configure the
STEP service with the same worker key or set `StepWorker__ApiKey` separately. Missing or failed
GLB conversion leaves metadata available with a warning.

`Start-NxWorker.ps1` reads `Modelryx_INTERNAL_WORKER_KEY` from the repository-root `.env` by
default. An explicit `-ApiKey` wins, followed by an existing process environment value; use
`-EnvironmentFile <path>` to select a different env file. The launcher reads only that key and
never prints it.

```powershell
# Explicit development extraction (builds first, then runs in this console):
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/scripts/Start-NxWorker.ps1 -Build -EnableDevelopmentNativeProcessing
# Diagnostic endpoint only; no native job processing:
# powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/scripts/Start-NxWorker.ps1
```

### Local CAD Agent preprocessing

The Local CAD Agent can now invoke this preprocessor for Windows NX2506 part/assembly discovery.
Its second-process `--validate-package <package.zip> <empty-reopen-directory>` mode checks the
reconstructed document inventory and reference graph against native evidence, then emits the agent's
neutral report. It refuses incomplete discovery, unqualified drawings and external resolution.
See `local_cad_agent/README.md` for installation, configuration and current browser integration limits.

### GLB export selection

Assembly bundles can include root- and subassembly-owned bodies alongside placed component geometry.
Owned bodies retain their assembly occurrence identity and never replace child placements. Root
geometry requires its explicit package-relative native source path; subassembly reference sets still
control which owned bodies are exported. Native aggregate assembly mass remains unavailable.

### Development drawings

Pass `-EnableDevelopmentDrawings` with `-EnableDevelopmentNativeProcessing` to the launcher for
native sheet order, millimeter sheet sizes, views, notes, dimension text/native numeric evidence,
title-block cells and PMI. Add `-EnableDevelopmentDrawingPdf` only on a host where native PDF export
is available. The equivalent settings are `Worker:DrawingProcessingEnabled` and
`Worker:DrawingPdfEnabled`, both false by default. PDF failure preserves drawing metadata as a
partial result. Ambiguous multi-sheet annotation associations produce warnings rather than guessed
page assignments. Production capability disclosure and readiness are unchanged.

Drafting annotations use native UF sheet/view dependencies. Modern title-block cells resolve through
their native table sections; source cell text is preserved exactly, with evaluated and wrapped display
text retained separately, including attribute-driven fields updated before save. Semantic PMI preserves
note text, linear/angular dimension values, datum labels and ordered feature-control-frame tolerances
with primary/secondary/tertiary datum references and material modifiers. Qualified linear values retain
part units and angular values retain degrees in native properties; generic PMI value/unit fields remain
unset. Unsupported dimension kinds are not assigned inferred units.

The supported corpus contains metric/inch parts, each with A3 and Letter sheets, modern title blocks,
sheet-specific notes/dimensions/GD&T and semantic PMI. Generate it by setting
`Modelryx_NX_DRAWING_FIXTURE_DIRECTORY` to a new directory under `nx_worker/artifacts` and invoking
`tests/create_native_drawing_pmi_fixture.py` with NX's `NXBIN/run_journal.exe`. Then run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxDrawingPmiSmoke.ps1 -FixtureDirectory <generated-directory> -BuildConfiguration Enhancement
python nx_worker/tests/verify_drawing_pmi_evidence.py <evidence-directory>
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -DrawingPmiOnly -DrawingPmiFixtureDirectory <generated-directory> -BuildConfiguration Enhancement
```

Set `Modelryx_NX_ADVANCED_DRAWING_FIXTURE=true` before generation to add a 60-degree angular PMI,
a datum feature symbol attached to a generated block face, a two-row composite position frame referencing
datum A, and an attribute-linked title-block revision changed from A to B. The generator records native
linked expressions independently; NX may rewrite `<W@...>` into persistent `<WID...@...>` references.
Both unit systems are checked against native truth without parsing localized dimension display text.
`Invoke-NxDrawingPmiSmoke.ps1 -RuntimeDirectory <release-directory>` tests an isolated versioned runtime.

The Python semantic verifier requires `pypdf` and the server metadata-validator dependencies/import
path. It checks native values, sheet ownership, normalized metadata, PDF text/page separation, and
physical dimensions/orientation. Inspect the rendered PDF pages as well; text checks alone do not
establish layout quality. These development checks leave source hashes unchanged.

`tests/verify_server_drawing_publication.py --server-url <url> --fixture-directory <generated-directory>`
adds an opt-in platform test that creates labeled drawing Items and verifies native drawing dispatch,
semantic metadata, derived PDF/manifest lineage and authenticated downloads. It checks drawing
capabilities before creating Items. Its optional `--temporary-worker-url` changes the server-wide NX
target and restores the original afterward; use that option only with explicit operator approval.

The 2026-11-04 deployed-server retry passed 32 live drawing/PMI/PDF checks for both generated unit
systems after the server's `DRAWING` artifact dispatch/lineage fix. Both metadata extractions are
READY. Original worker URLs were restored and the temporary worker stopped; production drawing
readiness remains disabled. Evidence: `artifacts/server-drawing-52c8ca1960274efb92d8c2a70c19c1da/`.

Expanded qualification passed 66 native semantic/PDF/schema checks and 42 live publication checks:
`artifacts/drawing-pmi-e2061b9ed5c6444ea71ae443badea455/` and
`artifacts/server-drawing-a2f4b458ae7f45b7865e99a341415f8d/`. The opt-in browser test opens those
published Items through the real server and checks rendering, both pages, zoom, keyboard navigation,
no accidental downloads, and rejection of missing/invalid authorization. Credentials and tokens remain
in memory; tracing is disabled for this live test.

```powershell
$env:Modelryx_NX_DRAWING_EVIDENCE = '<absolute-live-evidence-directory>'
$env:Modelryx_PLAYWRIGHT_CHANNEL = 'msedge'
# Run from front/ with the normal Playwright/Vite setup:
npx playwright test tests/e2e/nx-drawing-live.spec.ts tests/e2e/pdf-preview.spec.ts --workers=1
```

### Versioned development runtime

`Start-NxWorker.ps1 -RuntimeDirectory <directory> -Build` builds separate `adapter/` and `api/`
outputs so a running worker's binaries stay available for rollback. Omit `-Build` to start an already
verified runtime. The drawing-capable development runtime is deployed at the normal endpoint
`192.168.50.209:5092`; its 27 pre-existing jobs were preserved. The current non-secret launch profile
is recorded in ignored `nx_worker/worker-data/active-runtime.json`. Preserve its runtime directory
under `.local/nx-worker-releases/`, or build a replacement before restarting. The launcher remains a
foreground development process; no Windows service or automatic-start registration is installed.

To restart the current runtime after stopping its existing listener:

```powershell
$profile = Get-Content nx_worker/worker-data/active-runtime.json -Raw | ConvertFrom-Json
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/scripts/Start-NxWorker.ps1 -RuntimeDirectory $profile.runtimeDirectory -DataDirectory $profile.dataDirectory -EnableDevelopmentNativeProcessing -EnableDevelopmentAssemblyGlb -EnableDevelopmentDrawings -EnableDevelopmentDrawingPdf
```

The shared key is loaded from the existing environment/root `.env`. Production readiness remains
disabled, as requested; no production account or license-feature profile is inferred.

The post-deployment run through the normal endpoint passed all 41 live publication checks and
independent metadata schema/engineering validation for both drawings. Evidence:
`artifacts/server-drawing-02876f63015f4c71a3cee74ab2fc5caa/`.

Run `tests/Invoke-NxEnhancementSmoke.ps1 -BuildConfiguration Enhancement` after a conditional native
build to check disposable selection, assembly-owned geometry and drawing/PDF fixtures. A running
worker can keep its Release binaries while these checks use the separate Enhancement build.

### Live platform publication qualification

`tests/create_native_publication_fixture.py` is an opt-in NX journal that creates a new synthetic
block and two-placement assembly below `nx_worker/artifacts`. Set
`Modelryx_NX_PUBLICATION_FIXTURE_DIRECTORY` to a new directory there and invoke it with the
installed `NXBIN/run_journal.exe`. It refuses existing directories and uses no user CAD inputs.

Then run this explicit live test against the selected development server:

```powershell
python nx_worker/tests/verify_server_publication.py --server-url http://192.168.50.53:8000 --fixture-directory nx_worker/artifacts/<generated-fixture-directory>
```

This creates two uniquely named `NX-QA-*` Items and retains them for inspection. It signs in using
the configured bootstrap administrator credentials (environment or local environment files, then
documented development defaults), without printing or storing the password or token. It verifies
real native processing, commit idempotency, repeated explicit child revisions, unchanged BOM
identities/transforms, derived result-manifest lineage and authenticated download hashes. It does
not change worker configuration or production flags. The deployed server must already allow the
worker's actual qualified capability or explicitly opted-in development processing.

The 2026-11-04 live run passed 15 checks. Evidence:
`artifacts/server-publication-c2d891eee8d74dafb353c872b68ea40f/`. This complements the isolated
`Modelryx_test` pytest regression, which requires remote shell/container access.

### Assembly conversion

Development assembly previews use the component bundle when `Worker:AssemblyGlbEnabled=true`
and production qualification is disabled. Configure `StepWorker:ServiceUrl`/`ApiKey` for an updated
STEP worker, then pass `-EnableDevelopmentAssemblyGlb` together with
`-EnableDevelopmentNativeProcessing` to the launcher. The API checks authenticated `/capabilities`
for `component_bundle_to_glb` and `component_bundle_input_units: ["millimeter"]` before uploading.
Older converters are refused before any bundle transfer. This switch defaults to false.

The component exporter selects bodies from each occurrence's named reference set. Occurrences
that share a prototype and reference set reuse one STEP file; different reference sets produce
separate geometry while retaining the original occurrence and prototype identities. A missing
reference set or one without directly selected bodies is reported as unsupported instead of
silently exporting the entire part.

The STEP worker wraps declared millimeter geometry in a meter-scale scene parent, preserving local
edge coordinates and world placements. Every exported placement must have a validated GLB binding.
Outputs retain `source_role=component-bundle` and `conversion=component-step-to-glb` provenance;
the ZIP is not exposed as a public output. A required preview fails if conversion is unavailable or
loses a placement; an optional preview preserves metadata with a partial-result diagnostic.

To qualify this boundary against a running STEP worker after building the native Adapter,
Preprocessor and API, run the isolated native smoke mode:

```powershell
$env:StepWorker__ServiceUrl = 'http://<step-worker-host>:8080'
$env:StepWorker__ApiKey = '<shared secret>'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -AssemblyGlbOnly
```

The mode rejects missing or incompatible converter configuration before starting NX. With a compatible
service, it packages the installed toycar assembly, requires the GLB through the NX API, checks download
hashes/provenance and all eight occurrence bindings, confirms that the component ZIP stays private,
and checks the installed/reconstructed CAD hashes. Its fresh artifact directory includes `model.glb`,
`model-preview.json` and `components.json` for the browser transform/selection check described in
`front/README.md`. This mode has not yet passed against a real OpenCascade service on this VM.

Direct part GLB export is disabled in the development launcher and the default configuration.
Parts use STEP conversion and assemblies use component-bundle conversion to preserve occurrence
bindings. Direct part export requires the explicit setting `Worker:NativeGlbQualified=true`.
Set that value only after the installed NX release, `nx_xr` license,
unattended automation, and output validation have passed the qualification fixtures. The adapter always
also obtains a STEP representation for a GLB request: if direct GLB export is unavailable or fails for
that job, the API sends that validated STEP file to the shared converter configured by
`StepWorker:ServiceUrl` and `StepWorker:ApiKey` (or `Modelryx_INTERNAL_WORKER_KEY`). The resulting
GLB is marked with `source_role=step` and `conversion=step-to-glb-fallback`; a direct NX GLB remains
marked `source_role=authoritative-native` with its NX generator and license feature. An unconfigured
converter leaves an optional GLB as a partial result and makes a required GLB fail, while preserving
the extracted native evidence and STEP output.
Converter timeouts also preserve optional native outputs as a partial result with a warning;
explicit job cancellation still cancels the job, and a required GLB timeout fails publication.

On the tested NX2506 assembly, direct GLB had no Modelryx occurrence identifiers. Temporary
object and instance-name markers were not retained by the exporter, so identical component names
cannot safely establish occurrence bindings. A direct part GLB that fails validation or binding is
discarded and the worker attempts STEP conversion, retaining the fallback's provenance.

`Invoke-NxNativeApiSmoke.ps1 -DirectGlbOnly` is the safe host probe: it keeps STEP required and GLB
preferred, validates direct GLB headers/provenance when available, and preserves the STEP result when
`nx_xr` is unavailable. Passing that probe alone does not authorize `NativeGlbQualified=true`.
Pass `-DirectGlbRepeats 3` to verify consecutive exports of the pinned fixture. The probe records
each job, validates manifest sizes and SHA-256 hashes, and requires identical GLB bytes across
successful repetitions. This does not check browser decoding or assembly-to-preview bindings.

On an explicitly enabled unqualified host, `/api/v1/capabilities` keeps its top-level production
`documentKinds` and `capabilities` empty, but its `development` block reports the narrowly supported
`part`/`assembly` metadata and preview path (`assembly-occurrences-v1` and
`dependency-discovery-v1`). This does not make `/ready` succeed, enable assembly STEP, or authorize
production routing.

When a future adapter succeeds, the API accepts only workspace-contained output paths, normalizes
the raw snapshot through Core, validates known output formats and required roles, hashes every
published file, persists `result-manifest.json`, and serves downloads through semantic role routes.
Each manifest output carries its own provenance when supplied. A derived-export failure preserves the
already-captured authoritative native snapshot as a partial adapter result. Missing preferred roles
produce a partial result; missing required roles fail the job. Derived outputs are rejected when their
declared media type does not match the semantic role or when source/generator provenance is absent.
STEP files are checked at both the adapter and API boundaries for a bounded ISO-10303-21 envelope,
including HEADER, DATA, and closing markers.

Operational defaults are three attempts with a two-second retry delay, seven-day terminal-job
retention, and cleanup every fifteen minutes. Configure these with `Worker:MaxAttempts`,
`Worker:RetryDelayMilliseconds`, `Worker:RetentionHours`, and `Worker:CleanupIntervalMinutes`.
`Worker:MaxSnapshotBytes` limits the adapter snapshot before normalization (default 16 MiB).
Multipart submissions require exactly one request file and one source file; request JSON is limited
to 64 KiB after form parsing.
Cleanup is restricted to terminal GUID-named directories below `Worker:DataDirectory`; active jobs
are preserved. Jobs with failed or unconfirmed adapter termination are also retained because their
workspaces may still be in use. They require operator investigation; there is no automatic cleanup
override. Authenticated Prometheus-style worker metrics are exposed at `/metrics`.
The `Modelryx_nx_jobs_retained_unconfirmed_termination` gauge reports jobs held for this reason.

`tests/Modelryx.NX.FakeAdapter` is a test-only executable used to verify the complete API processor
success path without NX. It must not be deployed, configured as a production adapter, or used as
evidence that NX licensing or native extraction works.

## Licensed-host boundary (next milestone)

### NX2506 development verification (2026-10-30)

Use `NXBIN\managed_core` for this .NET 8 adapter; `NXBIN\managed` contains the
.NET Framework assemblies and cannot compile the measurement code against .NET 8.
The conditional build copies its three NXOpen runtime references into the local build output.
Keep these vendor binaries on the licensed host.

For direct adapter execution, configure the current PowerShell process:

```powershell
$env:Modelryx_NXOPEN_DIR = 'C:\Program Files\Siemens\NX2506\NXBIN\managed_core'
$env:Modelryx_NX_NATIVE_ENABLED = 'true'
$env:UGII_BASE_DIR = 'C:\Program Files\Siemens\NX2506'
$env:PATH = 'C:\Program Files\Siemens\NX2506\NXBIN;' + $env:PATH
dotnet nx_worker/src/Modelryx.NX.Adapter/bin/Release/net8.0/Modelryx.NX.Adapter.dll --request C:\path\to\request.json
```

Use a fresh workspace-contained snapshot path and empty output directory per attempt.
The adapter probe reports `NX_RUNTIME_NOT_CONFIGURED` rather than attempting native work when the
development flag is enabled but `UGII_BASE_DIR` or the corresponding `NXBIN` runtime path is missing.
The local SDK installed for this verification is `.local\dotnet\dotnet.exe`;
substitute it for `dotnet` when no SDK is on PATH.

Both SDK-free test executables passed. Windows denied symbolic-link creation, so those
Core assertions were explicitly skipped. Native metadata extraction succeeded on a copy
of Siemens' `UGOPEN\SampleNXOpenApplications\Java\Selection_UIStyler\Block.prt`:
100 mm bounds per axis, volume 1,000,000 mm³, area 60,000 mm², and center (50, 50, 50) mm.
Offline normalization also succeeded. The copied source retained the vendor sample's SHA-256:
`4A7E73A269B19ECD0D13F78FE6293F3603D2E37DDF1F1A38781387CDAC2E6E9D`.
Local evidence is under `nx_worker/artifacts/nx2506-smoke/` (ignored by Git).

The direct metadata-plus-STEP attempt also returned `Succeeded`, producing a validated
AP242 `step-outputs/model.step` and `step.snapshot.json` (`step-result.json` records the result).

This is a single-part development check. Assemblies, drawings, broader license coverage,
and production readiness are not qualified by it.
The Siemens launcher attempt captured a snapshot but did not return from STEP export
before operator termination. The subsequent direct invocation above completed both operations.

### Repeatable native API checks

After Release builds of the Adapter (using `managed_core`), API, and Preprocessor, run these opt-in tests
on a licensed NX2506 Windows host from the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -TimeoutOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -Extended
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -DrawingOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -CorpusOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -EdgeExportsOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -StepRepeats 6
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -UploadRepeats 30
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -CrashRecovery
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -RoundTripOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -MultiBodyOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -EdgeCasesOnly
```

For the complete ordered development-host qualification sweep, use:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxFinalVerification.ps1
```

Add `-IncludeAssemblyGlb -IncludeEnhancements` to include the configured remote STEP conversion
and native selection/owned-body/drawing checks. `-BuildConfiguration Enhancement` uses isolated
development binaries. The runner records binary hashes and configuration; resume refuses changed
binaries or options so evidence cannot silently mix builds. Remote assembly conversion transfers
derived vendor-sample geometry to the configured STEP worker.

On 2026-11-04 the isolated Enhancement build passed all 18 groups with both options, including
27 native enhancement checks. Evidence:
`artifacts/final-verification-a87330394e1240dd8e5d4287a1a501d9/results.json`.

On 2026-10-31 this runner passed all 16 suite groups in 994.82 seconds. Its immutable local
evidence is `artifacts/final-verification-851b2dbe8f1e4f628a8dec23a028f8ff/results.json`; see
[`VERIFICATION_REPORT.md`](VERIFICATION_REPORT.md) for the exact scope and remaining gates.

The script uses `.local\dotnet\dotnet.exe` by default; pass `-Dotnet` for another .NET 8
host, `-NxDirectory` for another NX installation, or `-Port` to change localhost port 5187.
The execution-policy override applies only to that PowerShell process.
It starts an isolated localhost API with a random API key, a disposable copy of the vendor sample,
fresh job storage, and explicit development-only native processing. It stops its API process
tree in `finally`; generated evidence remains under ignored `nx_worker/artifacts/native-api-*`.
Do not run it against production worker storage or treat it as release qualification.

On 2026-10-30 the full API check passed native extraction, AP242 STEP export, metadata/preview
generation, authenticated downloads with size and SHA-256 verification, corrupt-part failure,
source-hash rejection, preservation of metadata when a preferred Parasolid export is unsupported,
and cancellation during extraction. The separate one-second timeout check passed with
`NX_ADAPTER_TIMEOUT`; missing API keys returned 401. Source hashes remained unchanged.
No test adapter process remained after cleanup.

The successful API job is `Partial`, with all four requested outputs present, because the adapter
continues to emit its qualification warning. `/ready` remains 503 and no production qualification
setting is enabled. Direct GLB, successful assembly/drawing processing, OS-level service/console
shutdown signals, and broader CAD corpus coverage still need separate testing.

`-Extended` also passed native ZIP extraction plus STEP, completed-job restart recovery with download
hash verification and no reprocessing, and rejection of a tampered manifest before native processing.

### Assembly reference discovery and worker extraction

Build the Preprocessor with the same `managed_core` property, then use native discovery rather than
an explicit dependency list:

```powershell
dotnet build nx_worker/src/Modelryx.NX.Preprocessor/Modelryx.NX.Preprocessor.csproj -c Release -p:NxOpenDirectory="C:\Program Files\Siemens\NX2506\NXBIN\managed_core"
dotnet nx_worker/src/Modelryx.NX.Preprocessor/bin/Release/net8.0/Modelryx.NX.Preprocessor.dll root-assembly.prt assembly.zip --discover-references
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -AssemblyOnly
```

Native discovery produces the same `Modelryx.nx-package` manifest as explicit packaging, but marks
`dependency_discovery=nxopen` and records resolved parent/child edges plus missing-reference evidence.
The shared package layout keeps files below the selected root in place and maps distinct outside source
directories to deterministic `external1`, `external2`, �?folders. It never substitutes a similarly
named missing component.

The NX2506 assembly check packages Siemens' `toycar_assy.prt` through native discovery (five files,
ten reference edges), submits it to the isolated API, and verifies native snapshot, normalized metadata,
preview hierarchy, download hashes, nested/repeated occurrences, workspace-contained prototypes, and
unchanged vendor source. Its repeated-placement check also verifies that distinct occurrence IDs share
the same native prototype journal identity separately from their package-relative file path. Normalized
component evidence retains that native ID together with the captured reference set and visibility; it
also retains any readable occurrence-scoped NX user attributes. None of these fields infer a Modelryx
part number or revision. It also records NX's native component representation mode (`Exact`,
`Lightweight`, `Partial`, or `None`) as occurrence evidence. NX2506 exposes no direct authoritative
reference-only or substitute mode; native extraction therefore writes `reference`, `substitute`, and
`bom_structure` as JSON `null`, never as guessed `false`/`NORMAL`, and marks assembly evidence
`partial`. Assembly jobs deliberately do not request STEP: assembly geometry aggregation,
component material/mass roll-up, drawing handling, and assembly export remain unqualified.

The assembly smoke test proves occurrence-attribute extraction without modifying Siemens' sample: it
adds a string attribute to one occurrence in an extracted disposable package, rediscovers and submits
that package, then requires the exact value on that placement in returned metadata. It similarly
checks a root-document attribute stays document-scoped rather than being copied to an occurrence.

Normalized assembly metadata retains every component occurrence and additionally provides
`assembly.component_groups`: a deterministic, parent-local quantity view keyed by compatible native
prototype evidence. Each group carries its exact occurrence IDs, so repeated-placement counts never
flatten hierarchy or discard transforms and placement-specific evidence. Group rows also retain the
reference set, arrangement, load state, visibility/suppression, document kind, representation mode,
and position status that define the compatible count.
Each raw occurrence and normalized component also retains its zero-based native `sibling_order` /
`occurrence_order`, so consumers need not infer placement ordering from serialized array order.

Native work/display document evidence is also package-relative; the worker rejects a native session
that resolves either path outside the reconstructed job workspace rather than exposing host paths.

The assembly regression also removes `toycar_body.prt` only from a disposable, manifest-valid package
and declares that original reference missing. NX2506 then returns the visible `BODY` placement as
missing/unloaded evidence, preserving its unresolved ID, transform, reference set, and sibling order;
the native load warning and normalized partial quality remain visible. The installed Siemens sample is
not modified.

`-DrawingOnly` exposed a misclassification: a native `.prt` containing drawing sheets was emitted
as a modeling part. The backend now rejects any document containing drawing sheets before snapshot
capture or STEP export. The drawing regression passed with source hashes unchanged.

Native inch testing also exposed incorrect measurement labels: a 1 × 2 × 3 inch block returned
6 as `volume_mm3`, 22 as `surface_area_mm2`, and inch centroid coordinates. Setting NX
`MeasureBodies.InformationUnit` explicitly to `KilogramMillimeter` fixes this independently of
the custom unit array supplied when creating the measurement. Equivalent inch and metric blocks
now report 98,322.384 mm³, 14,193.52 mm², centroid (12.7, 25.4, 38.1) mm, and matching kg mass
within tolerance. Their native source units remain distinct in the snapshot.

Generate these new test fixtures once, then run the unit regression:

```powershell
$env:Modelryx_NX_TEST_FIXTURE_DIRECTORY = Join-Path (Get-Location) 'nx_worker\artifacts\unit-fixtures'
& 'C:\Program Files\Siemens\NX2506\NXBIN\run_journal.exe' (Join-Path (Get-Location) 'nx_worker\tests\create_native_test_block.py')
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -UnitsOnly
```

The generator refuses to overwrite existing fixture files. The unit test checks native volume,
surface area, centroid, mass consistency across source unit systems, and unchanged fixture hashes.

An intermittent packaged STEP omission was later reproduced during the full verification sweep.
The preserved adapter diagnostic was `Function may only be called from the main thread`.
Asynchronous request/snapshot file I/O could move the continuation onto a thread-pool thread before
NX export. The adapter now pumps its entire request workflow on its initiating thread. Deterministic
SDK-free regressions force asynchronous continuations and cross-thread dispatch and verify thread
affinity, exception propagation, and context restoration. See VERIFICATION_REPORT.md for the final sweep.

The post-fix sweep also passed six sequential native API jobs, alternating raw `.prt` and
manifest-bearing ZIP uploads. Every job produced STEP, downloaded hashes matched the manifests,
source hashes were unchanged, and test-owned processes were cleaned up. `-StepRepeats` accepts
1�?0 jobs and records per-job diagnostics, durations, manifests and STEP downloads, continuing
through failed jobs before reporting failure at the end. This is one sample on one host, not a
production reliability qualification.

`-CrashRecovery` passed with an actual native adapter: the test waits for NX snapshot capture
while the job remains Extracting, then kills only its API host. After restart the job becomes
Failed with non-retryable `NX_ADAPTER_TERMINATION_UNCONFIRMED`, keeps the same attempt count,
and exposes no downloads. A second restart exercises startup retention using test-only terminal
journals aged by two hours: the ordinary failed control is deleted at the configured one-hour
retention, while the unconfirmed workspace is preserved. The retained-termination metric is one
and no duplicate adapter starts. Finally the harness terminates its captured orphan process tree.
This test changes timestamps only in its generated artifact directory, never in production storage.

The separate opt-in graceful processor lifecycle test also passed:

```powershell
.\.local\dotnet\dotnet.exe run --project nx_worker/tests/Modelryx.NX.ApiTests/Modelryx.NX.ApiTests.csproj -- --native-shutdown C:\work\Modelryx-platform-main 'C:\Program Files\Siemens\NX2506'
```

It calls the real `JobProcessor` hosted-service `StopAsync` after native snapshot capture, confirms
the adapter process exits, and checks the job is persisted as Queued/`recovered_after_shutdown`
with retryable `WORKER_STOPPED`. A fresh processor loads and completes the job with exactly one
additional processing attempt, preserving the request's attempt identity. Native snapshot, metadata,
preview manifest and STEP sizes/hashes match their manifests, and the source remains unchanged.
The normal SDK-free API suite still passes with no native arguments. This checks the processor's
graceful shutdown boundary; it does not test Windows service-control or console-signal delivery.

`-RoundTripOnly` uses the generated inch/metric fixtures described above, exports AP242 through
the API, imports each STEP through NX's installed journal runner into a new derived `.prt`, and
extracts that derived part through the API. Both cases passed native volume/area comparisons
(relative tolerance 1e-6, absolute floor 0.0001), bounds/centroid comparisons (0.0001 mm), and
solid-count preservation. Source, STEP and derived native hashes remain unchanged by subsequent
reads/extraction. Import logs are retained beside paired original/re-imported snapshots.
This checks geometry; it does not qualify feature-history, material, or density preservation.

The first comparison exposed an approximate-bounds difference: the imported body box expanded
by 0.0025 mm per side despite matching volume, area, centroid, and topology. Siemens' installed
`uf_modl_utilities.h` documents that `UF_MODL_ask_bounding_box` favors speed over accuracy.
The backend now uses `AskBoundingBoxExact` with a temporary explicit absolute CSYS instead of
the user's WCS. The strict tests pass without relaxing their bounds tolerance. These temporary
native objects exist only in the disposable, never-saved adapter session. Exact bounds can cost
more on complex bodies; this two-block test is not a performance benchmark or broad translator
qualification. The opt-in import journal refuses to overwrite an existing output.

The multi-body/WCS regression also passes for equivalent metric and inch parts. Generate its
new fixtures once:

```powershell
$env:UGII_BASE_DIR = 'C:\Program Files\Siemens\NX2506'
$env:Modelryx_NX_TEST_FIXTURE_DIRECTORY = Join-Path (Get-Location) 'nx_worker\artifacts\multibody-fixtures'
& "$env:UGII_BASE_DIR\NXBIN\run_journal.exe" (Join-Path (Get-Location) 'nx_worker\tests\create_native_multibody_fixture.py')
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -MultiBodyOnly
```

Each fixture contains disjoint 10 × 20 × 30 mm and 20 × 10 × 10 mm solids, including negative
coordinates, with densities explicitly set to 1,000 and 8,000 kg/m³. The test verifies 8,000 mm³
volume, 3,200 mm² area, 0.022 kg mass, 2,750 kg/m³ aggregate density, per-body masses, and
mass-weighted centroid (80, -17.272727�? 23.181818�? mm. Bounds remain absolute despite a WCS
shift to (800, 900, 1000) mm and a 90-degree rotation. Both fixtures retain two solids, twelve
faces, twenty-four edges and sixteen vertices; density does not invent a material assignment.

This test exposed that `MeasureBodies.Centroid` uses WCS coordinates even when result units
are explicitly metric. The backend now maps the centroid through the WCS axes and origin,
converting the native-unit origin to millimeters. Per-body and aggregate centroids therefore
share the bounds' absolute frame. Both multi-body cases and the original single-body inch/metric
regression pass with unchanged source hashes. The fixture journal uses Siemens' documented C
density setter because NX2506's Python wrapper omits it; it refuses to overwrite existing files.

Empty-part and sheet-only native checks pass as well. Generate their fixtures once:

```powershell
$env:Modelryx_NX_TEST_FIXTURE_DIRECTORY = Join-Path (Get-Location) 'nx_worker\artifacts\edge-fixtures'
& 'C:\Program Files\Siemens\NX2506\NXBIN\run_journal.exe' (Join-Path (Get-Location) 'nx_worker\tests\create_native_edge_fixtures.py')
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxNativeApiSmoke.ps1 -EdgeCasesOnly
```

The empty part retains zero bodies, null native physical evidence, and unavailable geometry quality.
The 10 × 20 mm planar sheet retains one sheet body, one face, four edges and planar bounds;
unmeasured volume/mass/density remain null and geometry quality remains partial. For both, required
native snapshot/metadata outputs remain available in a Partial job. Normalized schema-required zero
volume values carry explicit placeholder warnings, and physical quality stays partial. Fixture
hashes remain unchanged. These checks do not qualify sheet area measurement or sheet/empty STEP
export. The journal refuses to overwrite files; `Modelryx_NX_TEST_FIXTURE_NAME` optionally selects
one fixture for a retry after a partial generation failure.

Evidence from this run:

- `artifacts/native-api-eaa43221695d45e79a8d8a97af8e704c/`: five job records, success and partial
  manifests, downloaded outputs, and `checks.json`.
- `artifacts/native-api-d1a6af7b6a86455dbdfd852cfc4d485a/`: timeout job and `checks.json`.
- `artifacts/native-api-66e5fd7e2620490d8c312ec433898ab5/`: extended package/restart/assembly suite.
- `artifacts/native-api-9be26bab7776404a8c9c75cb9dace337/`: passing drawing regression.
- `artifacts/native-api-c18668fb3d93463491077bf29deac30e/`: passing inch/metric regression.
- `artifacts/native-api-1c37fc0395bc4f7ba401c9b353258546/`: intermittent required-STEP failure.
- `artifacts/native-api-c4062b99d3574e7a97211a5e9dc7711b/`: final passing extended regression after fixes.
- `artifacts/nx2506-smoke/regression-result.json`: successful direct STEP diagnostic after fixes.
- `artifacts/native-api-82c016934f73466fbc4662a790f8e57d/`: six passing sequential STEP jobs;
  `repetitions.json` records raw/ZIP input kind, durations, job IDs, and errors.
- `artifacts/native-api-9b6eb4f06b4143079780db4a557f656d/`: passing native crash/restart/retention
  checks, before/after job records and recovery metrics.
- `artifacts/native-shutdown-521cf12ccd16450ab4b13b8fdb7fa473/`: passing graceful native processor
  shutdown/restart, stopped/restarted job records and checks.json.
- `artifacts/native-api-c26101a3e70446cb97b31aa5360ac4dc/`: original approximate-bounds mismatch.
- `artifacts/native-api-1ad3a03f9ca74926a49da42ac3b0fea1/`: passing inch/metric AP242 round trips,
  paired snapshots, native re-imports, and translator logs.
- `artifacts/native-api-11b4eed048644f139d69bf896173a502/`: original WCS-relative centroid failure.
- `artifacts/native-api-0d7cadd3665d418bb1c12ff51cfb42c3/`: passing metric/inch multi-body/WCS checks.
- `artifacts/native-api-a3327981711a4e048fe1fa61359f2587/`: passing single-body unit regression after centroid fix.
- `artifacts/native-api-220cbc7679ca4dc399922cd1add023f6/`: passing empty/sheet-only checks with paired
  raw snapshots, normalized metadata, and checks.json.

Continue qualification of the `INxExtractionBackend` backend inside `Modelryx.NX.Adapter` on a controlled
Windows host with the selected NX release. That disposable process is the only project allowed to
reference `NXOpen.dll`/`NXOpen.UF.dll`. It must open the temporary package root without saving and
return native evidence to the shared service, which writes `nx.snapshot.json` before requesting any
derived export. Do not reference NXOpen from Automation, Core, CLI, API host, or Modelryx server.

Before enabling `.prt` routing, qualify license acquisition, unattended startup, part and assembly
extraction, missing references, arrangements/reference sets, drawing PDF, timeout cleanup, and at
least one neutral geometry fallback. Advertise direct GLB only after a host probe proves that the
installed NX release and license expose a deterministic unattended exporter.

See `docs/roadmap/siemens-nx-worker.md` and `docs/integrations/new-cad-worker-guide.md` for the full
architecture and qualification ladder.

