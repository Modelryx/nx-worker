# NX2506 development verification

Date: 2026-10-31

Status: passed â€?all 16 suites, including assembly discovery and extraction, exited zero on the
NX2506 development host. This is development-host evidence, not production qualification.

## Scope and environment

- Existing simple-part worker implementation, using Siemens NX2506 installed at
  `C:\Program Files\Siemens\NX2506` and its `NXBIN\managed_core` assemblies.
- .NET 8.0.427 SDK installed locally under ignored `.local/dotnet`; worker projects target .NET 8.
- Native operations use disposable adapter processes and isolated localhost API storage. Test fixtures,
  installed vendor samples, uploaded sources and derived native parts are not saved by extraction.
- Each adapter child runs with its working directory and `UGII_TMP_DIR`, `TEMP`, and `TMP` confined
  to that job's reconstructed workspace. Console streams are bounded and native diagnostics have a
  configurable 4 MiB aggregate budget by default; excess diagnostics fail the job with
  `NX_ADAPTER_DIAGNOSTICS_EXCEEDED` rather than growing shared host temporary storage.
- Production readiness remains disabled. Successful native API jobs can be Partial solely because
  the adapter retains its explicit development-qualification warning.

## Final sweep

Run after building Adapter/API/Preprocessor and the test projects, and generating the fixtures
described in README:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File nx_worker/tests/Invoke-NxFinalVerification.ps1
```

The sequential runner records exit codes, elapsed times and per-suite console logs under a fresh
ignored artifact directory. Each native suite also records its own job and output evidence.

Latest final-run evidence: `artifacts/final-verification-851b2dbe8f1e4f628a8dec23a028f8ff/results.json`.
The runner completed 16/16 suites in 994.82 seconds, including the strengthened assembly-only
missing-dependency and sibling-order regression. Per-suite logs and all generated job evidence
are retained beside that result file. The final process check found no test-owned adapter, translator,
or API listener left running.

| Suite | Verification |
| --- | --- |
| Core | SDK-free metadata, packages, guards, physical aggregation, deterministic thread-affinity regression |
| API | SDK-free processor/HTTP/recovery/output-validation regressions |
| UploadRepeats | Thirty uploads and intentional source-hash failures exercise storage without NX startup |
| EdgeExportsOnly | Sheet STEP; optional empty STEP preserves snapshot; required empty STEP fails with diagnostic |
| CorpusOnly | Four vendor modeling parts produce STEP; mixed modeling/drawing sample is explicitly rejected |
| AssemblyOnly | NXOpen dependency discovery, ZIP reconstruction, nested/repeated assembly evidence, metadata and preview |
| UnitsOnly | Equivalent metric/inch block volume, area, centroid and kg mass consistency |
| MultiBodyOnly | Known-density solids, weighted centroid, negative coordinates, topology, shifted/rotated WCS |
| EdgeCasesOnly | Empty and sheet-only evidence, null native measurements, honest normalized quality/zero warnings |
| Extended | Native ZIP processing, completed-job restart, and tampered manifest |
| DrawingOnly | Actual drawing-sheet document rejected before modeling metadata is published |
| TimeoutOnly | Forced native timeout and confirmed termination |
| CrashRecovery | Interrupted adapter is non-retryable; no duplicate; workspace retention and metrics |
| RoundTripOnly | Inch/metric AP242 re-import preserves volume, area, exact bounds, centroid and solid count |
| StepRepeats | Six sequential STEP jobs alternating raw and ZIP inputs, with download hash verification |
| GracefulShutdown | Hosted processor stops its adapter, persists recovery, completes one additional attempt after restart |

Corpus sources are Siemens-installed `toycar_wheel.prt`, `toycar_body.prt`, `toycar_axle.prt`,
`HoleCoordinates.prt`, and `layer_organize_test_part.prt`. The last contains drawing sheets and is
an expected rejection, not an export-capable simple-part fixture.

## Assembly reference and extraction increment

After the baseline, the common SDK-free reference normalizer and native NXOpen preprocessor were
added. Native analysis maps resolved source files to the same safe manifest paths used by the package
writer, preserves parent/child instance edges, and records missing references without substitution.
The Adapter now permits a reconstructed assembly only when every loaded prototype stays inside the
job workspace; it records occurrences separately from shared prototype files. It does not export
assembly STEP or claim aggregate component geometry/mass/material evidence.

`Invoke-NxNativeApiSmoke.ps1 -AssemblyOnly` passed both independently and as part of the 16-suite
final run. It discovered the installed
`toycar_assy.prt` graph (five packaged files and ten resolved edges), submitted that ZIP to the real
API, and verified the three authoritative/normalized outputs, output hashes, repeated/nested loaded
occurrences, package-relative prototype paths, and unchanged vendor source. Evidence:
`artifacts/native-api-56d9ef1544e9427eb60bedce017ec011/`.

A follow-up NX2506 run verifies the identity boundary explicitly: repeated placements keep distinct
occurrence IDs while sharing their native prototype journal ID and package-relative prototype path.
It found three shared-prototype groups across nine repeated placements. Evidence:
`artifacts/native-api-f0354168bd5b46f58a3a4751be443e7d/checks.json`.

The follow-up normalized-metadata check confirms that every tested toycar component retains native
prototype identity, reference set, and visibility in the assembly component list, while Modelryx
part-number/revision fields remain unset unless native evidence explicitly provides them. Evidence:
`artifacts/native-api-68b42a5819b34554b139a00790b9ae8d/checks.json`.

The NX2506 occurrence-attribute increment compiled against NXOpen and passed the SDK-free
placement-scoping test plus the real toycar assembly flow. The vendor sample has no component user
attributes, but every extracted occurrence retained its typed-attribute collection without altering
the hierarchy or normalized outputs. Evidence:
`artifacts/native-api-40f8c10629ed4bbc8cf7160b182a0838/checks.json`.

An additional disposable-package test sets `Modelryx_OCCURRENCE_NOTE=fixture-placement-only` on
one toycar occurrence with NXOpen, rediscovers and submits that copy, and verifies the exact typed
attribute appears on exactly one returned occurrence. The installed sample hash remains unchanged.
Evidence: `artifacts/native-api-6afc49e27f524faca8f39ab60d8a214a/`.

The NX2506 component representation-mode increment passed SDK-free and native assembly checks. The
toycar extraction recorded eight `Exact` and two `None` modes. NX2506 exposes no direct
reference-only or substitute flag, so native extraction now emits `reference`, `substitute`, and
`bom_structure` as JSON null rather than incorrectly asserting false or `NORMAL`. The core and
native assembly checks verify both unavailable and explicitly supplied evidence; unavailable modes
also make the assembly-quality result `partial`. Evidence:
`artifacts/native-api-87721c160d9346a3af8a0890686fc80e/`.

Assembly root attributes now follow the same explicit scope rule. A disposable toycar copy contains a
root marker and one occurrence marker; NX2506 extraction returns the former only in native document
attributes and the latter only on its placement. Evidence:
`artifacts/native-api-1eb496d8a1564b41bec809f591b83a53/`.

The same NX2506 assembly run verified the active assembly reference set is retained as `Entire Part`
instead of being omitted from normalized metadata.

Assembly metadata now adds deterministic parent-local component groups without replacing individual
occurrences. NX2506 toycar returned root axle quantity two and two wheel placements under each axle;
every group retains its exact occurrence IDs. Evidence:
`artifacts/native-api-8e4dc87fb69745aa8b76aa9a37afd290/`.

The group view is self-describing: the NX2506 axle group reports `MODEL`, `Arrangement 1`, `loaded`,
and quantity two rather than making consumers infer that context from member occurrences. Evidence:
`artifacts/native-api-b6dcfe4caf7240f8b8e4432e26baec67/`.

NX2506 raw occurrences and normalized components now retain an explicit zero-based native sibling
order. The real nested/repeated toycar flow verified a non-negative value on every occurrence and
component, so consumers do not need to use JSON array position as ordering evidence. This does not
claim support for unavailable reference-only or substitute modes. Evidence:
`artifacts/native-api-06859357b6d24826bf40604620994a0a/`.

A manifest-valid disposable toycar package omitting only `toycar_body.prt` verified native
missing/unloaded-component handling. NX2506 retained one visible `BODY` occurrence with an unresolved
prototype ID, no prototype path, its transform/reference set/sibling order, and the native load
warning; normalized assembly quality remained partial. The installed Siemens sample hash was unchanged.
Evidence: `artifacts/native-api-271fa2c4ac3942c68b37634ae21a6a2d/`.

NX2506 assembly snapshots now retain workspace-relative work/display paths (`source/toycar_assy.prt`)
instead of disposable absolute host paths. Evidence:
`artifacts/native-api-f0f71c59e77942dda391b0767477a800/`.

## Development capability disclosure

The production capability contract remains empty and `/ready` remains 503 while native processing is
unqualified. On an explicitly enabled development host, the authenticated `/api/v1/capabilities`
response now has a separate `development` block that discloses only `part`/`assembly` metadata and
preview evidence plus native dependency discovery. It does not disclose assembly STEP, GLB, drawing,
or production routing. SDK-free API tests and the real `-AssemblyOnly` NX2506 run both verified this
boundary. Evidence: `artifacts/native-api-15a2a68c89804040b055751e2248066c/checks.json`.

## Defects found and corrected during testing

- Referenced NXOpen.Utilities, selected the .NET Core SDK directory, corrected the layer namespace,
  and enabled local runtime dependency resolution.
- Handled Windows symbolic-link privilege error 1314 in the test harness without claiming coverage
  for assertions Windows could not execute.
- Rejected native drawing-sheet documents instead of misclassifying them as modeling parts.
- Explicitly selected kilogram/millimeter measurement results; NX otherwise returned native analysis
  units despite the supplied custom unit array.
- Used exact absolute-frame bounds instead of the approximate query that padded imported geometry.
- Converted WCS-relative centroids into absolute millimeters before per-body/part aggregation.
- Rejected bodyless STEP export while preserving authoritative native evidence and truthful failures.
- Preserved adapter export diagnostics when a required derived output is missing.
- Retried transient Windows atomic-rename access/sharing errors in upload publication, journal
  replacement and recovery. Retries are bounded to five attempts/500 ms total delay, are cancellable,
  and do not advance in-memory state until durable publication succeeds. Unrelated I/O errors are
  not retried; persistent failures still propagate.

The intermittent STEP omission was reproduced during the first full sweep. Its preserved diagnostic
was `Function may only be called from the main thread`. Asynchronous request/snapshot file I/O could
resume the workflow on a thread-pool thread before an NX call. The adapter now runs its entire request
workflow through a main-thread synchronization context. Deterministic SDK-free tests force asynchronous
continuations and cross-thread dispatch, verify the initiating thread is retained, and verify error
propagation/context restoration. The final sweep uses the rebuilt adapter with this fix.

Reproduction evidence: `artifacts/native-api-ba9902cb2dcc4c2088f02e1a1b473b23/jobs/8c2013bda00646baacff636c3b1ed2a9/job.json`.

## 2026-11-01 follow-up: preprocessor main-thread boundary

The NXOpen dependency-discovery preprocessor now installs the same initial-thread synchronization
context used by the adapter before it begins asynchronous package work. This prevents NXOpen calls
from resuming on a thread-pool thread after file I/O.

- The NX2506 conditional Release build passed with zero warnings/errors.
- SDK-free Core tests passed, including the existing asynchronous preprocessing/package tests.
- An explicit-package CLI smoke package of `toycar_assy.prt` passed and truthfully reported
  `dependency_discovery_complete: false`.
- Native `--discover-references` has since been rerun successfully against the NX2506 installed
  `toycar_assy.prt` sample with `UGII_BASE_DIR`, `NXBIN` on `PATH`, and `managed_core` references.
  It emitted a complete native package closure of five files and ten parent/child instance edges with
  no warnings or missing references; the temporary ZIP was removed after verification and Siemens'
  installed source files were not modified. Native discovery now also marks its manifest incomplete
  whenever NX reports an unloaded part or cannot traverse a component branch, while retaining every
  safely discovered file and reference as partial evidence.

The NX2506 native corpus smoke suite now requires every successful modeling snapshot to carry both a+non-empty native session release and the loaded NXOpen assembly version. The latest four modeling+snapshots report `system_version: "2506"` and `nx_open_version: "2506.0.0.0"`; the mixed
drawing/model sample remains an intentional explicit rejection. Evidence:
`artifacts/native-api-9948917c06944ad6b958c19ce246b705/corpus-results.json`.

The native physical-evidence fixtures were rerun after the adapter containment and version-evidence
changes. `-UnitsOnly` passed five checks for equivalent metric/inch single-body data. `-MultiBodyOnly`
passed six checks across metric and inch fixtures, including two-body topology, per-body mass,
aggregate volume/centroid, explicit-density handling, and WCS-independent absolute bounds.
`-EdgeCasesOnly` passed six checks for empty and planar-sheet documents: it preserved topology/bounds
while keeping unavailable solid physical values null and normalized quality partial or unavailable.
Evidence: `artifacts/native-api-f1b43d3accad478cad90259711c2a364/`,
`artifacts/native-api-148c5551d37247fa9c87c0e1b6ab8c30/`, and
`artifacts/native-api-14daf48f8bac40b0b6222f085a92384e/checks.json`.

The NX2506 corpus smoke now asserts native reader content, not just successful extraction. Its four
modeling vendor samples respectively returned typed-attribute/expression/feature counts of `2/7/3`,
`2/8/7`, `2/2/1`, and `2/28/8`; every returned attribute has a title/type, expression a name, and
feature an identity/type. The strengthened run passed all five checks and kept the drawing-containing
sample explicitly rejected. Evidence:
`artifacts/native-api-07ba8b22eb024b7aae6f1881da5331b8/corpus-results.json`.

A safe direct-GLB probe was added and run against NX2506. It keeps native STEP required and GLB
preferred, so a missing `nx_xr` capability would remain a diagnostic partial result with validated
STEP evidence. On this host the probe succeeded: it returned a valid 3,020-byte GLB alongside STEP,
with authoritative `siemens-nxopen-extended-reality` provenance and `license_feature: nx_xr`.
This is a single-host probe, not the repeatability or production-routing qualification needed to set
`Worker:NativeGlbQualified=true`. Evidence:
`artifacts/native-api-fd050980a86c4c23b49e978054dcc4ec/direct-glb-job.json`.

The subsequent `-DirectGlbOnly -DirectGlbRepeats 3` run passed eight checks. All three disposable
NX2506 jobs produced a 3,020-byte GLB with SHA-256
`e519d69b78c7253cd810c66a00ea24e71c38f5081326471e59e95f30ed640a0c`. Each download matched its
manifest, retained native STEP, and preserved source hashes. Evidence:
`artifacts/native-api-ae7cd9a63c464216a4992380bcfef7f6/direct-glb-repetitions.json`.
This establishes byte repeatability for the pinned simple-part fixture; assembly bindings and
broader corpus coverage remain separate checks.

Browser Draco decoding was subsequently implemented in the shared frontend viewer. Its GLTF loader
now uses DRACOLoader with Vite-bundled local JavaScript/WebAssembly assets and disposes decoder
workers when the viewer closes. Both the main frontend and standalone viewer typechecks and
production builds passed. The standalone build retains its existing large-chunk advisory.
The opt-in `front/tests/e2e/nx-draco-preview.spec.ts` test passed in headless Edge in 47.6 seconds
using `model-1.glb` from the above native run: it verified nonempty indexed Draco geometry, 0.1 m
scene bounds, successful local decoder responses, and completion of the shared viewer canvas load
path. This covers a generated simple part, not server publication or assembly occurrence selection.

Consecutive STEP fallback conversion also exposed and corrected an HTTP-client reuse bug: changing
`BaseAddress` after the first request prevented a second conversion. The client now builds absolute
request URLs with per-request authentication. API regression tests passed two consecutive jobs in
which direct GLB failed and native STEP conversion supplied the required GLB, preserving the direct
failure warning and STEP-derived output provenance.

The Adapter `--probe` now verifies its native runtime prerequisites before enabling a development
attempt. With NX/Open assemblies and the development flag but no `UGII_BASE_DIR`, it reports
`NX_RUNTIME_NOT_CONFIGURED`, `runtimeConfigured: false`, and native processing unavailable. With
NX2506 `UGII_BASE_DIR` and `NXBIN` on `PATH`, it reports `CONFIGURED_UNQUALIFIED` and
`runtimeConfigured: true`. Neither state claims a license or production qualification.

The adapter now captures non-interactive license evidence after NX starts. Operators may provide a
semicolon-separated `Worker:NativeLicenseFeatures` list; for each configured feature the snapshot
records `present`, `checked_out`, and `reserved_in_adapter` using `Session.LicenseManager`, without
reserving or releasing a feature. With no list configured, the evidence deliberately reports
`NO_REQUIRED_FEATURES_CONFIGURED`. The NX2506 corpus run passed all five checks and returned that
honest status for each of the four modeling samples; it also retained `system_version: "2506"` and
`nx_open_version: "2506.0.0.0"`. Evidence:
`artifacts/native-api-145e5c93bf6b400fb826826c9940648d/corpus-results.json`.

The later upload HTTP 500 was independently reproduced without NX startup. Captured API logs showed
an access-denied exception from atomic directory publication; extended stress also exposed a journal
replacement access error that stopped the hosted processor. The bounded atomic-rename retry fixes
both paths. Deterministic tests cover transient success, preservation of the old journal until
replacement, retry exhaustion, unrelated failures and cancellation. The 30-upload stress run passed.
No background-service exceptions are suppressed to make the test pass.

Storage reproduction logs: `artifacts/native-api-4e4c2fd555044d3da7799e9b701391df/` and
`artifacts/native-api-d040eb307bae44cb8bd743932c4c45d5/`.

## Viewer-compatible NX assembly navigation

The preview navigation contract was subsequently verified against the shared browser viewer.
`PreviewManifestBuilder` now supplies each entry's viewer-local `partId`, occurrence ID, name, node
type and source. Missing placements retain load diagnostics as navigation evidence, with no inferred
render-node binding. Core tests passed for viewer-required fields, nested hierarchy, repeated
prototypes and missing placements. The CLI regenerated a manifest from retained native toycar
snapshot evidence at `artifacts/native-api-15a2a68c89804040b055751e2248066c/` into
`artifacts/preview-navigation-contract/`. The focused Edge browser test passed in 30.4 seconds,
accepting all eleven entries unchanged and selecting repeated occurrences independently.
This verifies navigation acceptance/selection, not assembly mesh highlighting or server publication.

## Explicit exporter-binding validation

Shared Core validation now consumes existing `extras.Modelryx.partId`/`occurrenceId` metadata from
the active GLB scene and emits existing `renderOccurrenceIds` only for matching native navigation
keys attached to a mesh (including inherited metadata). It does not match labels or node names.
It rejects conflicting prototypes, unresolved native references, invalid indices, cycles and
multiple-parent render graphs, and clears stale bindings when representations are replaced.

Core coverage verifies these cases, repeated placement IDs, foreign and inactive nodes, metadata
overrides, unchanged input evidence, and offline publication. API coverage exercises successful
binding publication, removal of a conflicting preferred GLB with retained native outputs, and a
required-GLB conflict that fails publication. Dropping the conflicting preferred GLB is necessary
because the viewer can otherwise select meshes by an implicit occurrence-ID match.

The retained NX2506 block was also processed through the updated offline CLI into
`artifacts/native-glb-binding-check/`: its GLB hash was preserved and the output correctly contained
zero binding entries, since the native file has no Modelryx occurrence metadata. This work adds
the validation/publication boundary; qualified native assembly exporters still need to emit IDs.

The final Core and API suites passed. The Release API/test build completed with zero warnings and
errors, and `git diff --check` passed.

## Native per-prototype assembly STEP bundle

The internal adapter `component-bundle` role now exports one validated STEP per distinct visible
leaf prototype and a converter-compatible `manifest.json` containing explicit placement/prototype
identities and world-space row-major affine transforms in millimeters. The shared planner composes
NX parent-local transforms, preserves repeated placements and inherited suppression/visibility, and
rejects unresolved active geometry or contradictory source/revision evidence. The native exporter
also rejects assembly-owned body geometry and partial-body reference sets.

Core and API regression suites passed. The NX2506 native build succeeded with six existing warnings.
`Invoke-NxComponentBundleSmoke.ps1` passed against a disposable toycar package, producing eight
leaf placements sharing three STEP prototype files. All component identities matched the native
snapshot; installed vendor source hashes and all five reconstructed part hashes were unchanged.
Evidence: `artifacts/component-bundle-3cd4e8e4ce814023bcc0b26308c0ffb3/components.json` and
`adapter-result.json` in the same directory. This role is internal. Subsequent development-route,
unit and browser integration checks are recorded below; full native STEP conversion remains open.

## Development assembly GLB routing and units

An opt-in development route sends private component bundles to the existing STEP worker job API.
It requires negotiated `component_bundle_to_glb` and millimeter input support before upload, and
remains disabled by default and in production-qualified processing. ZIP validation checks bounded
inventories, unique placement identities, referenced geometry and finite affine transforms. Published
GLBs must bind every exported occurrence; the bundle is not a public output.

The native NX2506 smoke run passed with an explicit `geometryUnits: "millimeter"` manifest, eight
placements and three STEP prototypes. Installed and reconstructed source hashes were unchanged.
Evidence: `artifacts/component-bundle-00f40a43e760497bb521e2b13b41cab5/`.

Eight focused Python tests passed, including authenticated unit capability negotiation, real STL
bundle conversion and GLB scale preservation. Two 100 mm instances reload with 0.1 m placement
separation. The converter uses a scene scale parent so local mesh, transform and edge coordinates
retain a common coordinate system. Legacy bundles without declared units retain existing behavior.
The test environment reported existing FastAPI/Starlette deprecation warnings.

API regression cases cover successful binding publication, unsupported converters rejected before
upload, preferred/required output behavior and rejection of omitted placement bindings. The Edge
geometry-selection test passed in 22.3 seconds against the synthetic API fixture retained at
`artifacts/sdk-assembly-preview-6a4bfb76d5c14050ac7174fcdadd570a/`. It verified two distinct meshes,
highlight overlays, 0.1 m mesh size and 0.1 m placement separation.

These checks combine native bundle export, actual STL conversion, simulated converter transport
and browser rendering. They do not constitute an end-to-end native STEP conversion qualification:
this VM has no OpenCascade Python runtime or configured STEP worker service URL.

The final SDK-free API regression suite passed after the production-mode guard was added. Core
regressions passed, both PowerShell scripts parsed without errors, and `git diff --check` passed.

## Shared prototype conversion and qualification tooling

The component converter now reads/tessellates/extracts edges once per resolved source geometry file
within each job. It copies the resulting geometry for occurrence-specific metadata and appearance;
repeated placements remain separate render objects. Nine focused converter regressions passed,
including real STL conversion and a substituted OCC boundary that verifies two unique STEP files
are tessellated twice across three placements with independent colors and retained edge coordinates.
This substitution does not qualify actual STEP tessellation.

The native API smoke runner has an `-AssemblyGlbOnly` mode for a configured STEP service. Its
missing-service and authenticated incompatible-service preflights passed before workspace creation
or NX startup. The successful real-service path still requires the external converter runtime.

The new browser qualification verifier checks all placement world matrices against `components.json`,
exact prototype/binding identities, distinct nonempty selected meshes and highlight overlays. Edge
passed in 32.0 seconds using a real STL-converted synthetic fixture with translated/rotated placements:
`artifacts/assembly-matrix-contract-0b734a8cf05341aa98b5e4aec92fdad1/`. This verifies the tooling and
converter/viewer contract, not native STEP tessellation. Frontend typecheck, PowerShell parsing and
`git diff --check` also passed. README files document the real-service and browser commands.

## Real remote OpenCascade prototype conversion

The STEP worker at `http://192.168.50.53:8080` passed health/readiness and authenticated capability
checks. It reports STEP worker 2.0.0 with Python 3.11.17 and OpenCascade. All three retained native
toycar STEP prototypes converted to `READY` through its real HTTP job API. The downloaded GLBs had
valid envelopes, finite bounds and nonempty indexed geometry: wheel 2,180 triangles (75,824 bytes),
axle 164 triangles (9,348 bytes), body 4,903 triangles (288,664 bytes). Source/output SHA-256 hashes,
remote job records, GLBs and bounds are retained in
`artifacts/remote-prototype-steps-c10c198a1b0e44fdac03faba618b157c/`.

A fresh NX2506 native export also passed with eight placements sharing three STEP prototypes,
explicit millimeter units and unchanged installed/reconstructed CAD hashes. Evidence:
`artifacts/component-bundle-35a5bdbdda024133a3218c2c926335e0/`.

The currently deployed service does not advertise `component_bundle_input_units`. The native
`-AssemblyGlbOnly` runner correctly refuses it before upload rather than treating legacy bundle
coordinates as meters. Thus actual STEP tessellation is now verified for these prototypes, while
full assembly route/scale/binding qualification still requires deployment of the updated STEP worker.
`artifacts/step-worker-assembly-update.zip` contains the worker source and rebuild instructions,
without credentials. Its SHA-256 is
`5647567DB2469F3029D0CDEDA692A748958D86FF53A5AA6EC7978FEF4A89011A`.

## Local STEP worker API and CI verification

Review confirmed that this project's STEP worker source already implements millimeter capability
reporting, explicit bundle-unit validation, meter-scale GLB output and shared-prototype conversion.
The running remote service's missing capability field is a deployed-source mismatch.

All 17 focused local tests passed, including authenticated bundle upload through the real converter
subprocess, downloaded GLB hash/size checks, exact occurrence identities, meter bounds, protected
downloads and failed unsupported units. A missing component processor does not advertise unit support.
STEP-worker CI now installs the test dependencies and runs these suites as well as syntax checks.
The expanded container smoke checks actual shared STEP geometry, negative/rotated placements, native
edges and meter-scale bounds; it remains pending execution in a rebuilt OpenCascade container.
The local tests reported five existing FastAPI/Starlette deprecation warnings.

## Local CAD Agent NX preprocessing (2026-11-03)

Windows `.prt` selection and configuration now launch the native preprocessor with a child-scoped
NX environment and private diagnostics. Discovery creates the existing NX package; a second process
opens a reconstructed copy using package-local search directories. The validator compares the exact
loaded inventory and reference-edge multiplicities before issuing the neutral agent contract.
Explicit dependency lists, incomplete discovery, external resolution and unqualified drawing evidence
cannot certify isolated reopen. Nested native models are reported as parts/assemblies, not support files.

SDK-free Core and local-agent integration tests passed, covering repeated placements, substituted
roots, incomplete graphs/inventories, external files, scoped environments and rejection of an
unvalidated report. Agent/native-preprocessor Release builds passed with zero warnings/errors.
The installed NX2506 checks passed for the standalone block and toycar assembly: one/five native
documents, zero/ten reference edges and isolated reopen in each case. Six installed sample hashes
and every reconstructed part hash were unchanged. Evidence:
`../local_cad_agent/artifacts/nx-support-smoke-853e39f573ff4495bda7b2aada9564b8/`.
The same run's deliberately incomplete package, with the body dependency omitted, was rejected by
real NX as an incomplete isolated reopen; `missing-body-error.log` retains the diagnostic.

Frontend typecheck and production build passed. The focused Edge boundary test passed in 29.3 seconds:
NX results were then rejected before package download or staging, preventing the browser's fallback
from assigning a FreeCAD profile. This historical boundary has since been replaced by explicit
`Siemens NX`/`PRT` source staging; production extraction remains separately gated on qualification.
Installer PowerShell parsing, CI YAML validation and `git diff --check` passed. Actual Windows
installation/protocol registration and the native picker UI still require manual QA; native checks
exercise the agent's `--analyze` path.

## Installed NX preprocessor and source installer (2026-11-03)

The default source-checkout installer previously published only the agent, leaving NX unavailable
unless its separate build switch was supplied. It now also publishes the native NX preprocessor
when building the agent from source and the configured NX runtime is installed. Four isolated
installer cases passed: source with/without NX, and release with/without a bundled NX preprocessor.
The two release cases made zero SDK calls. Script parsing, CI YAML and whitespace checks passed.

A self-contained NX2506 preprocessor was published and installed into the existing per-user agent's
`preprocessors/nx` directory. Only its two NX settings changed; six other settings were verified
unchanged and a local settings backup was retained. The actual installed agent executable then
analyzed the vendor block successfully using that installed preprocessor, reporting one part and
validated isolated reopen with the source hash unchanged. Evidence:
`../local_cad_agent/artifacts/installed-nx-check-385c19500f7e4a789dcbae0cc38931cc/agent-report.json`.
The existing protocol registration was preserved; native file-dialog UI verification remains manual.

## Sequential enhancement verification (2026-11-04)

The development build now applies explicit native arrangements and root reference sets, exports
assembly-owned bodies without duplicating component geometry, and supports opt-in drawing evidence
and native PDF output. Unknown sheet associations are retained as native-only evidence with warnings.
An atomic workspace result file isolates the adapter protocol from native PDF console progress.
Server processing validates job/source/configuration identity, authenticated output paths and
download hashes before publication, and retains the immutable worker manifest as derived provenance.

The live STEP service now advertises explicit millimeter bundle support. With user approval, the
native toycar assembly passed real remote conversion, eight exact occurrence bindings, authenticated
download hashes and output provenance. Evidence:
`artifacts/native-api-6a081ecae46c43cc9221075544084a21/`. The existing Edge assembly regression passed
in 19.6 seconds, checking every world transform and independent component selection/highlight.
This supersedes the historical deployed-capability mismatch above; no SSH deployment was needed.

The dedicated drawing run passed ten native checks. Both PDFs have two pages and physical sizes
matching their native sheets within 1 mm. All four snapshots pass the authoritative server metadata
schema and engineering validator. Evidence:
`artifacts/enhancement-a783d0a318584b34bd6ad04c0be68efb/`.

Focused server contract/metadata tests passed (34 tests), as did STEP conversion tests (11 tests,
five existing FastAPI/Starlette deprecation warnings). The new database-backed staging/publication
regression is collected but has not run: no isolated PostgreSQL `Modelryx_test` service is available.
It exercises authenticated worker dispatch, source identity, derived-manifest lineage and preservation
of committed BOM child revision references. It must run before claiming full platform integration.

A follow-up environment check found the repository's existing `db-test` Compose profile, which uses
an isolated PostgreSQL 17/pgvector database named `Modelryx_test` with temporary database storage.
This Windows host has no PostgreSQL/container service, Docker/Podman executable, WSL installation or
saved SSH/Docker connection profile. The native portable alternative also lacks compiler tooling for
the required pgvector extension. No usable test-server connection was found. The test service now
mounts the shared canonical NX fixtures read-only at `/nx_worker/fixtures`, matching the publication
helper's container path; these fixtures were previously outside its Docker build context.

The final native regression sweep passed **18/18 suite groups in 1,215.25 seconds**, including SDK-free
Core/API checks, 30 uploads, export edge cases, native corpus, assemblies, metric/inch and multi-body
measurements, empty/sheet geometry, drawing rejection, timeout, crash recovery, AP242 round trips,
six repeated STEP jobs, graceful shutdown/restart, real remote assembly conversion and the native
enhancement suite. Suite logs, exit codes, elapsed times and binary/configuration fingerprints:
`artifacts/final-verification-a87330394e1240dd8e5d4287a1a501d9/`.

The enhancement suite passed **27 native checks**, including arrangement suppression, exactly one
selected root placement, unknown-arrangement rejection, root-owned geometry alongside all eight
component placements, optional PDF failure and both native PDFs. Installed sources and the
post-generation disposable selection fixture retain their hashes. All eight snapshots pass the
authoritative server schema and engineering validator; both two-page PDFs match native physical
sheet sizes within 1 mm. Evidence:
`artifacts/enhancement-d31acaddaf3a4c2a86b5fb3ed9e28b53/`.
The final sweep's remote conversion evidence is
`artifacts/native-api-a8f8220e059748f485769928105d21bf/`.

PowerShell parsing (four scripts), focused new-server-file Ruff checks, Python compilation and
`git diff --check` passed. Binaries use the isolated `Enhancement` configuration because the existing
user worker holds Release files. This verification does not deploy those binaries, restart that
worker or enable production qualification.

## Live server publication and managed BOM (2026-11-04)

After the updated server started at `http://192.168.50.53:8000`, its liveness/readiness checks passed,
protected routes rejected unauthenticated access, and an explicitly approved development sign-in
confirmed that it reaches the NX worker at `http://192.168.50.209:5092`. That worker advertises
development processing; production readiness remains disabled. SSH and PostgreSQL ports on the
server are unavailable, so the isolated `Modelryx_test` pytest regression was not executed.

A new native journal generated a 10 x 20 x 30 mm block and an assembly containing two translated
placements, using no installed sample or user CAD inputs. The opt-in live qualification runner
staged both native files, committed two uniquely named qualification Items through existing APIs,
and allowed the deployed server/general worker/NX adapter/converter pipeline to publish the results.
All **15 live checks passed**, including:

- Both NX processing jobs reached `SUCCEEDED`/`COMPLETED`.
- Two repeated BOM placements retain one explicit managed child revision.
- Repeating the same commit is idempotent.
- Publication preserves BOM line identities, child revisions, quantities and transforms.
- Both documents publish one derived worker result manifest with authoritative-source lineage.
- Authenticated manifest downloads match their stored byte sizes and SHA-256 hashes.
- Generated source files retain their local hashes.

Independent validation of the retained evidence also passed: both normalized documents satisfy the
authoritative schema and engineering validator, authoritative native-file hashes match the uploaded
files, and assembly publication appends a new content snapshot instead of replacing the source
snapshot. The part metadata is `READY`; assembly metadata is correctly `PARTIAL`, with unavailable
aggregate geometry and explicit reference-only/substitute warnings. Both manifests include GLB;
the part also includes STEP. This flow does not qualify aggregate assembly physical properties or
broader specialized component behavior.

Evidence: `artifacts/server-publication-c2d891eee8d74dafb353c872b68ea40f/`.
Fixture: `artifacts/native-publication-fixture-9cc4691feab143fbb69bb2c1f7b8498c/`.
The retained test Items are `NX-QA-ASM-c2d891eee8d74dafb353c872b68ea40f` and
`NX-QA-PART-c2d891eee8d74dafb353c872b68ea40f`; assembly revision
`69ed80e0-5683-4895-97b6-9bbd9e2bbf15`. Existing Items, worker settings and production flags were
not changed. Python compilation, Ruff checks/formatting and whitespace checks passed for the new
qualification tools. These tools complement the isolated database regression; they do not report
that unexecuted regression as passing.

## Drawing and PMI coverage (2026-11-04)

New synthetic metric/inch documents each contain A3 and Letter sheets, modern title-block cells,
sheet-specific notes, dimensions and flatness GD&T, plus semantic PMI notes, linear dimensions and
flatness frames. Native sources were generated independently of user CAD in
`artifacts/drawing-pmi-fixture-fdfa57f124c74f8bbe2e7ee2fe3c9cd3/`.

The corpus exposed and fixed two extraction defects. `Annotation.GetViews()` rejects ordinary
drafting annotations, so their page associations now use native UF view dependency/member evidence.
Title-block ownership comes from each cell's native table section; unknown or conflicting ownership
is retained explicitly. Native title-block display/evaluated strings can contain automatic wrapping,
so source field text is preserved exactly and the evaluated/display text is recorded separately.
Drawing GD&T and PMI dimension/feature-control-frame evidence now retain native text and semantics.
Values remain native-only; unqualified units or PMI forms are not assigned guessed generic meanings.

All **50 semantic/PDF/schema checks passed**. They verify both source-unit systems, native sheet
order/size/orientation, exact title-block values, sheet-specific notes/dimensions/GD&T, semantic PMI
nominal/type/flatness values, PDF page contents/separation, physical paper sizes and authoritative
metadata/engineering validation. Four rendered pages were inspected with Poppler at 100 dpi: notes
are within margins, dimensions and flatness symbols are legible, and wrapped title cells remain fully
visible. Optional PDF failure preserves metadata and sources retain their hashes. Evidence:
`artifacts/drawing-pmi-40e7e4c1be574f91bc02682289a18d5a/`.

The authenticated native HTTP mode passed for both generated documents, including explicit drawing
capabilities, production readiness remaining disabled, raw/normalized/preview/PDF publication and
download sizes/hashes. Evidence: `artifacts/native-api-49745b5849cd490fb9905c6a7f3196f6/`.
The existing two vendor drawings passed all ten native/PDF checks:
`artifacts/enhancement-562206c11c5c401295aedef41f25ac5f/`.
SDK-free API/Core suites passed; Windows symbolic-link assertions remain skipped. Focused server
contract/metadata tests passed (39 tests), including drawing/PDF results without GLB, rejection
of source document-kind confusion, authoritative DRAWING dispatch for both owning Item types and
derived PDF source lineage. Two isolated HTTP-double tests also passed for temporary-target
restoration, concurrent unrelated-setting preservation and retained restoration-failure evidence.
Native builds retain six pre-existing warnings. Ruff, Python
compilation, PowerShell parsing and whitespace checks passed.

The deployed NX target advertises part/assembly development capabilities only. After explicit user
approval, a temporary target at `192.168.50.209:5193` was used for the live test. This exposed an
integration defect: the platform accepts artifact type `DRAWING`, whereas NX dispatch and derived
source lookup used the nonexistent `CAD_DRAWING` label. The test stopped at proposal validation,
before creating any Item, and restored `192.168.50.209:5092` automatically. Evidence:
`artifacts/server-drawing-589fb18ce7f84246bf1e49f6d9fac635/`.

The fix uses the authoritative `DRAWING` taxonomy and has the regression coverage above.
A reviewable patch/deployment package is retained at
`artifacts/drawing-server-fix-696b6491470b4c7f8370ab5ce48a5b15/drawing-server-fix.zip`
(SHA-256 `D18A5A99B34BE189C7CC9C93C0EA2808E2D038C3E14C67F8829ABA4A32CCC09E`). No database
migration was required.

After the operator rebuilt/restarted the API and general worker, the retry passed **32 live
drawing/PMI/PDF publication checks**. Both native processing jobs reached `SUCCEEDED`/`COMPLETED`.
Each published metadata extraction is `READY` and retains two sheets, 14 drawing entities and three
semantic PMI entities. The server dispatched `documentKind=drawing` with preferred PDF output.
Authoritative source hashes, derived PDF/manifest lineage, authenticated byte sizes/SHA-256 hashes,
PDF sheet-specific contents and omission of unrelated GLB conversion all passed.

Independent validation also passed for both published documents: authoritative metadata schema and
engineering checks, two PDF pages each, and physical page sizes/orientation within 1 mm of A3/Letter.
All original AutoCAD/Inventor/NX URLs were independently verified restored, the original NX worker
is online at `192.168.50.209:5092`, production qualification remains disabled, and the temporary
worker was stopped. Evidence:
`artifacts/server-drawing-52c8ca1960274efb92d8c2a70c19c1da/`.

Retained qualification Items:

- `NX-QA-DRAW-METRIC-52c8ca1960274efb92d8c2a70c19c1da`, revision `04b2e653-51a1-4641-83f5-bb1f4e602b39`.
- `NX-QA-DRAW-INCH-52c8ca1960274efb92d8c2a70c19c1da`, revision `fdb51b14-d4c9-448e-b89a-b397ab2023d8`.

Existing Items were not modified. This initial run qualified the live API/publication path; the
expanded corpus and real browser interaction evidence are recorded below.

## Expanded drawings, browser QA and deployment (2026-11-04)

The advanced generator adds angular PMI at 60 degrees, native datum A on a generated block face,
and a two-row composite position frame with tolerances `0.1` and `0.05`, each referencing A at
regardless-of-feature-size condition. Both metric and inch parts retain these semantics. Linear
values retain native part units; angular values retain degrees in native properties. Generic PMI
value/unit fields remain unset. The adapter captures native datum labels and ordered primary,
secondary and tertiary references/material modifiers without inferring missing references.

Each sheet's REVISION cell links to the native `QA_LINKED_REVISION` attribute. The fixture changes
that attribute from A to B before saving. Source expressions (including NX's persistent WID form),
evaluated value B and display text B remain distinct; exported PDFs display B on all four sheets.

- Final generated sources: `artifacts/drawing-advanced-fixture-7bab18eba03c445691f056ae8e875081/`.
- Release candidate native evidence: `artifacts/drawing-pmi-e2061b9ed5c6444ea71ae443badea455/`:
  **66 semantic/PDF/schema checks passed**, optional-PDF evidence preserved, source hashes unchanged.
  All four rendered pages were inspected; revision B, notes, dimensions and GD&T are legible and
  unclipped. Native wrapping remains intact in the deliberately narrow title-block cells.
- Temporary-target live evidence: `artifacts/server-drawing-a2f4b458ae7f45b7865e99a341415f8d/`:
  **42 checks passed**, including advanced PMI, linked fields, PDF content, source/derived lineage
  and authenticated download hashes. The original server target was restored.
- Real Edge browser tests opened both newly published Items. Rendering, two-page navigation,
  zoom, keyboard activation and absence of downloads passed. Missing/invalid tokens return 401
  without PDF content. Two focused PDF tests additionally cover modal close and invalid-PDF errors:
  **5 browser tests passed**. Role-specific access using a second account was not exercised.
- SDK-free API/Core suites passed (Windows symlink creation remains unavailable), **41 focused
  server/restoration tests**, four environment/versioned-launcher checks, Ruff and whitespace checks
  passed. Native builds retain six existing nullable/obsolete warnings.

The isolated Release runtime was then deployed at `192.168.50.209:5092`. Idle-job and persisted-path
checks preceded stopping the original API. All **27 pre-existing jobs** reloaded from the same data
directory. The original binaries are retained for rollback; the new runtime and deployment manifest
are under `.local/nx-worker-releases/drawing-5d87a07a88d94ef4b56df97d49d63695/`. The non-secret
launch profile is `nx_worker/worker-data/active-runtime.json`. No Windows service was installed.

The final live test used the server's unchanged normal target and passed **41 publication checks**
(the temporary-target preflight check does not apply). Both metadata documents independently passed
the authoritative schema and engineering validator. Evidence:
`artifacts/server-drawing-02876f63015f4c71a3cee74ab2fc5caa/`. The two new jobs completed successfully.
The temporary listener on 5193 was stopped. Final health/capability checks found 29 normal-worker
jobs (the preserved 27 plus these two), drawing enabled in development, and `/ready` returning 503.

The operator chose to keep development mode. Production qualification remains false; `/ready`
remains unavailable and production document/capability lists remain empty. Production license
features and a service-account profile are deferred.

## Remaining qualification boundaries

- Windows denied symbolic-link creation; those assertions are explicitly skipped.
- The native build has six existing nullable/obsolete API warnings.
- License evidence and production qualification are not automatically certified by a successful
  test. Operators must configure the exact required features, and production qualification remains
  a separate gate.
- Named arrangements/root reference sets and the two-sheet drawing/PDF corpus have development
  evidence above. Specialized substitute/reference-only policies, promoted/deformed geometry,
  broader title-block/PMI forms beyond the supported drawing corpus, Parasolid, Teamcenter and the isolated database regression suite
  remain separate qualification work. Live platform publication passed for the generated fixture
  above; that fixture does not qualify these broader cases.
- Windows service-control/console signal delivery, visibility-specific cases, much larger corpora,
  and complex-body exact-bounds performance remain separate qualification work.
- Round trips validate geometry, not preservation of feature history, material assignment or density.

No source CAD files should be edited to run these checks. The final runner uses only generated test
storage, and test-owned processes are stopped by each suite. See README for fixture generation and
individual mode commands. No production configuration or `.prt` routing is enabled by this report.


## AutoCAD/Inventor parity changes (2026-12-03)

Implemented the reviewed priority order: independently qualified production assembly GLB routing;
durable/current license reporting with a periodic disposable probe and shared execution gate;
native BOM quantity/non-geometric/family evidence; drawing dependency preprocessing; public
qualified part/assembly STEP; point/curve GLB; related drawing bundles; occurrence colors; and
saved/exploded-view image bundle export with the server's explicit saved-views-v1 contract.

Verification completed:

- SDK-free Core and API harnesses passed, including production assembly GLB conversion, license
  persistence/staleness/feature changes/failure/periodic refresh, representation manifest validation,
  artifact digest checks and durable result recovery.
- Native NX2506 Adapter and Preprocessor builds passed. The adapter retains existing native API
  warnings and uses one deprecated UF image-capture fallback for older graphical sessions.
- The final native toycar smoke passed whole-assembly STEP plus the shared-prototype bundle:
  eight placements, three geometry files, native BOM evidence and normalized occurrence colors.
  Vendor and reconstructed source hashes were unchanged. Evidence:
  artifacts/component-bundle-b4bd1c2437214a848ea9d8eef7eed233/.
- Generated metric/inch reference parts produced native GLBs without the XR exporter. A separate
  master-model drawing produced a related PDF and passed fresh-process isolated package reopening
  with exactly two native files. Original fixture hashes were unchanged. The file-free license
  probe honestly reported NO_REQUIRED_FEATURES_CONFIGURED. Evidence:
  artifacts/parity-ad9fb5e0697e4a0b87936b98c7dc0a4b/.
- Dependency-free Python tests passed against the actual server output policy and bundle validator,
  including invalid PNG, camera identity, dimensions, undeclared inventory and contract rejection.
  The full server pytest suite could not run because pytest is absent in the local Python runtime.
- Whitespace and PowerShell syntax checks passed. Windows denied symbolic-link creation, so the
  existing Core link test remains explicitly skipped.

Saved-view rendering is implemented but is not qualified in the standalone batch adapter. NX's
image builder and UF image fallback reject the graphics context; all seven views retain failure
records rather than placeholder images. SavedViewsEnabled and SavedViewsQualified remain false.
The default native parity smoke fails this case; -SkipSavedViewQualification explicitly allows
the unrelated reference/PDF/dependency/license checks to run without certifying rendering.

Production flags remain false. Broader native reference/substitute/family semantics, production
assembly conversion through a real geometry service, graphics-host saved/exploded views and broader
corpus qualification remain open. Related drawing search is restricted to files supplied in the
workspace/package and does not discover reverse references elsewhere on the client.
## Desktop graphics verification (2026-12-04)

NX 2506 is installed and its graphical desktop session was exercised directly. Seven saved views
(Back, Bottom, Front, Isometric, Left, Right and Top) exported successfully using the native
ImageExportBuilder, with zero export failures. The isometric PNG was visually inspected. The copied
source SHA-256 remained 879784cc55a4529d3ce5436cfea486ac2c86096b7e7bc6d5511ef84d9206c6b1.
Evidence: artifacts/desktop-check-b70d5a69634b454fa0c1b5898f03d093/graphical-saved-views/manifest.json.
The reusable qualification journal is tests/qualify_graphical_saved_views.py.

This corrects the earlier host-level interpretation: desktop graphics works on this machine.
The standalone NXOpen adapter is a batch session. It now checks Session.IsBatch and reports
NX_GRAPHICS_SESSION_REQUIRED before attempting image builders, while retaining native snapshot
evidence. Graphical worker transport and exploded-view corpus qualification remain open; desktop
journal success alone does not qualify those paths or enable production capabilities.

## Automatic graphical worker verification (2026-12-04)

This supersedes the graphical transport gap in the desktop-only check above. The worker now starts
its own graphical NX process with the native USER_STARTUP/Startup() extension hook, publishes an
atomic native result and confirms termination of that owned process before API publication. It uses
installed NX bindings and stages only Modelryx assemblies; no existing user session is attached.

- The installed NX2506 automatic graphical check passed seven saved views with zero export failures
  and unchanged source bytes. The isometric PNG was visually inspected with the full body visible.
  Native source cameras are preserved. Only newly generated test fixtures are fitted before the
  worker's source hash baseline; exports do not refit saved user cameras.
- Real graphical outputs passed API normalization, all four required roles, representation inventory,
  provenance, byte-size and SHA-256 validation. Evidence:
  artifacts/saved-view-graphical-28136e93e84d49659ac3f05ff0786ff8/.
  API publication evidence: publication-3e5eafd5ff4f48da8169020b82e1a45f/ within that directory.
- Final SDK-free Core and API harnesses passed, including graphical transport through the fake adapter,
  timeout/cancellation, durable publication and license checks. The API build passed without warnings.
- Focused Python tests against the actual server bundle policy/validator passed. Full server pytest
  remains unavailable in the installed runtime. Windows symbolic-link creation remains unavailable.
- PowerShell syntax and repository whitespace checks passed.

This verifies development-host saved-view rendering and the automatic graphics hook, not exploded
assemblies or general production readiness. Graphical execution requires an interactive Windows
account with the actual NX profile and licenses qualified. SavedViewsQualified and
GraphicalProcessingQualified remain false in checked-in defaults, alongside the other production
qualification flags. No production endpoint was changed.


### 2026-12-04 - Native exploded assembly follow-up

The graphical check now accepts -ExplodedAssembly. It generates a two-placement assembly with a
native displaced-component explosion, exports seven saved views plus that explosion, and verifies
all source .prt hashes. The installed NX2506 run passed eight views and zero export failures.
The exploded PNG was visually inspected; API normalization/publication and the actual server bundle
validator accepted the real eight-view ZIP. The API evidence reader now uses the snapshot's native
document kind for both part and assembly checks. Final API build: zero warnings and errors.

Evidence: artifacts/saved-view-graphical-93aaa3c1ffa241f39a1d57486dcc3d67/.
API publication evidence: publication-07bc0f591ad4466896e8b08fa18bf7bd/ within that directory.
This verifies a generated explosion on this host. Complex assemblies, multiple explosions,
production desktop accounts and broader production corpora still require qualification. All
production enablement and qualification defaults remain false.
