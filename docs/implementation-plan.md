# Siemens NX worker implementation plan

This is the living delivery plan for the Modelryx Siemens NX worker. Update it in the same change
that implements or materially revises a step. A checked item means its acceptance criteria were
verified; creating a file or partial scaffold is not sufficient.

## How to maintain this document

For every NX worker implementation change:

1. Update the relevant checklist and its status.
2. Record the verification performed and any remaining gap.
3. Add a dated entry to the implementation log.
4. Do not mark licensed-host work complete using SDK-free fixtures alone.
5. Keep unsupported or unverified capabilities visibly disabled in the worker contract.

Status summaries distinguish implementation, SDK-free verification, licensed development-host
verification, and production qualification. Completion at one level does not imply the next.

Phase numbers are stable delivery-plan references, not runtime stages, dependency order, or project
names. Work across these areas overlaps. Use capability or responsibility names in source code and
comments; retain phase numbers here so historical verification entries remain traceable.
The dated log records evidence at the time of each run, not qualification of subsequent changes.

## Engineering boundaries

- The native `.prt` source is authoritative. STEP, Parasolid, GLB, PDF, metadata, and previews are
  derived outputs with source-snapshot and generator provenance.
- Only `Modelryx.NX.Adapter` and `Modelryx.NX.Preprocessor` may reference Siemens assemblies,
  through conditional NX-enabled builds.
- The adapter runs as a disposable child process; NXOpen must not load into the API, Core,
  Modelryx server, or SDK-free test runner. The separately invoked Preprocessor executable may
  load NXOpen for native dependency discovery and isolated package-reopen validation.
- An assembly occurrence and its prototype are separate identities. Repeated placements remain
  separate occurrences.
- Missing or unloaded dependencies remain visible and make assembly extraction partial rather than
  silently flattening or omitting structure.
- Worker output remains staged until the Modelryx server validates and authorizes publication.
- The worker never retargets an assembly reference to a newer component revision.
- Direct GLB, drawing PDF, and translators are capability- and license-gated on the actual host.

## Current architecture

```text
Modelryx server
    -> Modelryx.NX.Api
        -> disposable Modelryx.NX.Adapter process
            -> Modelryx.NX.Automation orchestration
            -> Siemens NX / NXOpen
        -> Modelryx.NX.Core normalization and validation
        -> role-based output manifest

Local preprocessing caller
    -> Modelryx.NX.Preprocessor executable
        -> Modelryx.NX.Automation packaging and dependency contracts
        -> Siemens NX / NXOpen (native discovery/reopen mode only)

Modelryx.NX.Cli
    -> Modelryx.NX.Core offline snapshot pipeline
```

`Modelryx.NX.Automation` contains the SDK-free preprocessor and extraction orchestration shared by
the CLIs and test backend. It defines replaceable dependency-analysis and native-extraction backend
contracts without referencing Siemens assemblies. The preprocessor creates a portable root-document
package. The NX2506 development backend discovers native references and validates isolated package
reopen. Explicit-dependency mode remains available without claiming discovery completeness.

## Phase 1 â€?SDK-free foundation

**Status:** complete

- [x] Create NX snapshot models for parts, assemblies, drawings, expressions, features, physical
  properties, and occurrences.
- [x] Keep occurrence ID and prototype ID separate.
- [x] Normalize recorded snapshots to `modelryx.part-metadata` v1.
- [x] Produce preview navigation metadata.
- [x] Stage optional STEP, Parasolid, GLB, or PDF output without claiming exporter availability.
- [x] Reject duplicate occurrence IDs and invalid 4Ã—4 transforms.
- [x] Add an SDK-free synthetic assembly fixture.
- [x] Validate generated metadata with the authoritative Modelryx schema and engineering validator.
- [x] Validate occurrence parent references and reject hierarchy cycles.
- [x] Add typed native attributes, topology/body summaries, PMI, drawing entities, and component
  physical properties.
- [x] Promote only unambiguous scalar root attributes into generic properties with typed native
  provenance; preserve ambiguous and unsupported values as native-only evidence.
- [x] Add golden fixtures for a part, repeated occurrences, nested assembly, missing dependency,
  suppression, arrangements, reference sets, drawing, and negative coordinates.
- [x] Add deterministic golden comparison that ignores extraction timestamps.

**Exit gate:** all SDK-free contracts and goldens pass without NX; no temporary path is used as
persistent identity; missing references remain actionable.

## Phase 2 â€?Preprocessor and package contract

**Status:** development-host complete; production routing remains gated by Phase 3 qualification.

- [x] Create an explicit-dependency `.prt` packager.
- [x] Preserve relative paths for files under the root directory.
- [x] Hash packaged files and identify the root logical path.
- [x] Reject missing, duplicate, non-`.prt`, and logical-path collision inputs.
- [x] Safely reconstruct ZIP packages with count, expanded-size, traversal, duplicate-path, and root
  validation.
- [x] Write a package manifest into the archive with file roles, hashes, sizes, reference edges, and
  unresolved references.
- [x] Add CLI limits for files and expanded bytes.
- [x] Add tests for external filename collisions, drive-qualified paths, oversized input, and
  malformed archives.
- [x] Add a shared dependency-analyzer contract and route the Preprocessor CLI through it.
- [x] Preserve analyzer discovery evidence, references, missing references, and warnings in the
  package manifest.
- [x] Validate analyzer root identity and package reference endpoints before writing a package.
- [x] Verify manifest-bearing package inventory, roles, reference endpoints, sizes, and hashes during reconstruction.
- [x] Validate extracted packages in a temporary staging directory and reject occupied destinations.
- [x] Reject package output paths that would overwrite a root or dependency source file.
- [x] Compute manifest hashes and sizes from the bytes written to each ZIP entry, enforcing the byte limit during copying.
- [x] Promote a completed package by same-directory rename instead of copying over the destination.
- [x] Add NXOpen-backed native reference discovery after the adapter exists.
- [x] Mark native dependency discovery incomplete when NX reports an unloaded part or cannot traverse a component branch.

**Exit gate:** explicit packages reconstruct deterministically and never claim reference discovery
is complete; native mode records every resolved and unresolved reference reported by NX.

## Phase 3 â€?NXOpen adapter

**Status:** NX2506 simple-part and package-contained assembly-occurrence development checks pass; production qualification remains incomplete. See VERIFICATION_REPORT.md.

- [x] Select NX2506 as the first development release; production support remains subject to the remaining qualification gates.
- [x] Create `src/Modelryx.NX.Adapter` with configurable Siemens assembly paths.
- [x] Define versioned adapter request and result contracts.
- [x] Add shared extraction orchestration with a replaceable NX backend contract.
- [x] Add a conditionally compiled, explicitly enabled simple-part NXOpen backend without changing
  the truthful SDK-free probe.
- [x] Start NX through a disposable adapter process using `Session.GetSession()`; this is verified for NX2506 development processing, not production qualification.
- [x] Query and report configured NX license-feature state without prompting or reserving licenses; an empty feature configuration remains explicitly unqualified.
- [x] Open only the reconstructed package copy, make no save call, and close that copy in `finally`.
- [x] Restrict reference resolution to the job workspace and reject resolved prototype paths outside it.
- [x] Record NX release, work/display part, units, active arrangement, and reference set where NX exposes each value.
- [x] Record the loaded NXOpen assembly version alongside the NX session release.
- [x] Write `nx.snapshot.json` before normalization or optional export, then validate it before
  invoking exporters.
- [x] Capture the actual NX session release in each native snapshot, with a field-scoped warning when unavailable.
- [x] Refuse a native development attempt when the required `UGII_BASE_DIR`/`NXBIN` runtime environment is incomplete.
- [x] Add an explicit foreground NX2506 launcher that enables unqualified native processing only by operator opt-in.
- [x] Restore changed load options and close opened parts in `finally`; the disposable adapter process owns its NX session lifetime.
- [x] Bound adapter stdout/stderr and confine `UGII_TMP_DIR`/Windows temp diagnostics to the job workspace with a configurable aggregate size limit.

**Exit gate:** a licensed host extracts one simple `.prt` part through a disposable adapter process;
the API survives adapter termination and NXOpen is absent from all long-running processes.

## Phase 4 â€?Part extraction

**Status:** conditional NX2506 reader builds and simple-part development checks pass; broader qualification remains incomplete. See VERIFICATION_REPORT.md.

- [x] Extract typed part attributes and expressions.
- [x] Add and test SDK-free field-scoped optional-evidence fallback behavior.
- [x] Add and test strict millimeter normalization for metric/imperial points, body bounds, negative
  coordinates, and multi-body enclosure.
- [x] Add and test strict metric physical-property validation, density derivation, mass-weighted
  center aggregation, and incomplete-body suppression of totals.
- [x] Add and test conservative body-to-part material resolution for uniform, incomplete, and
  conflicting explicit assignments.
- [x] Compile and qualify native typed-attribute, expression, and feature readers against the pinned
  NX release.
- [x] Compile and qualify native body, topology, visibility, and bounding-box extraction against the
  pinned NX release.
- [x] Extract typed attributes, expressions, feature summaries, and body/material evidence with bounds,
  volume, area, mass, density, and center of mass in source units.
- [x] Normalize metric and imperial body/physical evidence deterministically.
- [x] Treat optional body and physical NX evidence as nullable and emit field-scoped warnings.
- [x] Qualify single-body, multi-body, no-solid, missing-material, metric, and imperial fixtures.

The attribute/expression/feature readers are implemented in
[`NxOpenSimplePartBackend.cs`](src/Modelryx.NX.Adapter/NxOpenSimplePartBackend.cs).
Their NX2506 development-corpus checks are in
[`Invoke-NxNativeApiSmoke.ps1 -CorpusOnly`](tests/Invoke-NxNativeApiSmoke.ps1).
The four modeling samples passed with attribute/expression/feature counts of `2/7/3`, `2/8/7`,
`2/2/1`, and `2/28/8`. See the [verification report](VERIFICATION_REPORT.md) for the recorded run.
Qualification here covers these tested fixtures; broader NX attribute types and feature forms
still require additional fixtures.

The newer property-coverage readers extend this earlier baseline. Identity aliases, feature
parameters, indexed attributes and typed expressions have SDK-free coverage; the new NX getters
still require compilation and fixture qualification on the NX2506 host. See
[property coverage](property-coverage.md). Earlier checked items do not qualify those additions.

**Exit gate:** known physical values and bounds match qualified fixtures within documented
tolerances; unknown values are omitted instead of guessed.

## Phase 5 â€?Assembly extraction and generic BOM

**Status:** NX2506 package-contained assembly occurrence traversal passes a vendor nested/repeated sample; broader native qualification remains pending.

- [x] Add a shared occurrence graph that validates hierarchy and emits deterministic parent-first order.
- [x] Prove repeated prototype placements remain distinct occurrences in SDK-free tests.
- [x] Preserve missing-component, arrangement, reference-set, and load-state evidence through the graph.
- [x] Add deterministic row-major occurrence transform conversion, unit normalization, and nesting.
- [x] Count explicitly identified active subassembly occurrences rather than treating nested parts as subassemblies.
- [x] Traverse the native component tree from the declared root.
- [x] Extract occurrence/prototype identity, parent, order, transform, instance name, prototype path,
  load state, suppression, visibility, reference set, and arrangement.
- [x] Preserve repeated placements as distinct occurrences with per-parent quantity.
- [x] Preserve native missing/unloaded components as partial occurrence evidence, retaining NX load warnings.
- [ ] Preserve substituted, reference-only, and other specialized component forms.
- [x] Generate component evidence for parts and nested subassemblies.
- [x] Emit viewer-compatible navigation identities and node types while retaining repeated placements
  and missing-component diagnostics; prototype keys are local to the preview, not managed Item IDs.
- [ ] Publish generic `BomViewRevision` and `BomLine` data through existing server services.
- [ ] Verify recursive comparison, where-used, and component preview selection without an NX-specific
  product model.

**Exit gate:** nested and repeated assembly fixtures retain hierarchy and explicit referenced
revisions; missing dependencies produce partial quality and remain visible.

## Phase 6 â€?Geometry and preview outputs

**Status:** conditional AP242 builds and simple-part round trips pass on NX2506; production and broader exporter qualification remain open. See VERIFICATION_REPORT.md.

- [x] Add conditional simple-part STEP AP242 export source with explicit settings and provenance.
- [x] Preserve authoritative native evidence as a partial result when an optional export fails.
- [x] Carry per-output provenance into the terminal result manifest.
- [x] Validate the STEP exchange envelope at both adapter and API publication boundaries.
- [x] Reject derived outputs with mismatched media types or missing source/generator provenance.
- [x] Compile and verify the AP242 exporter on the pinned NX2506 development host; production license-bundle qualification remains in Phase 10.
- [ ] Add AP214 only if a supported downstream consumer requires it.
- [ ] Implement qualified Parasolid output where required.
- [x] Use the shared STEP worker for browser GLB fallback, retaining STEP-derived provenance.
- [x] Add per-prototype geometry plus occurrence transforms when monolithic export loses hierarchy; qualify the native toycar bundle and remote GLB bindings.
- [x] Export an internal NX2506 component bundle with shared prototype STEP files and explicit
  world-millimeter placement transforms; qualify the nested/repeated toycar sample.
- [x] Add opt-in development bundle-to-GLB routing with converter unit-capability negotiation,
  meter-scale output, complete-placement binding checks and API/browser regression coverage.
- [x] Emit component-bundle occurrence-to-preview-node evidence and reject ambiguous name-only matches; direct native assembly GLB remains unqualified.
- [x] Validate explicit GLB occurrence/prototype identities at API and offline publication boundaries,
  reject conflicting or cyclic render evidence, and never derive bindings from names alone.
- [x] Add the conditional NX Extended Reality GLB export source, host qualification gate, and direct-export provenance.
- [x] Probe direct GLB on the supported NX2506 release and `nx_xr` license bundle.
- [x] Verify three consecutive direct GLB exports of the pinned simple-part fixture are byte-identical,
  with authenticated download hash checks and retained native STEP fallback evidence.
- [x] Decode the pinned NX2506 Draco GLB in the shared browser viewer using local decoder assets,
  verifying indexed geometry and meter-scale bounds in headless Edge.
- [ ] Advertise `native_glb` only after deterministic unattended qualification.

**Exit gate:** the browser representation has correct units, transforms, hierarchy, repeated
components, and negative coordinates; optional preview failure does not discard successful metadata.

## Phase 7 â€?Drawings and PMI

**Status:** supported NX2506 development corpus and live platform publication qualified: metric/inch two-sheet drawings, modern/attribute-linked title blocks, notes, dimensions, flatness GD&T, angular PMI, datum symbols and composite position frames. Additional specialized PMI forms remain corpus extensions. Production qualification is deferred by operator choice.

- [x] Enumerate NX drawing sheets and native ordering.
- [x] Extract sheet sizes, views, title-block source/evaluated/display text, dimensions, annotations, drawing GD&T and PMI evidence; qualify the supported development corpus.
- [x] Export PDF with explicit development enablement and native runtime success; no production drawing capability is advertised.
- [x] Keep drawing metadata when optional PDF generation fails.
- [x] Qualify metric/inch multi-sheet drawings with modern title blocks, dimensions, notes, flatness GD&T and semantic PMI; inspect PDF content and rendered pages.
- [x] Verify live platform drawing/PDF publication, native metadata, source lineage and authenticated downloads for both generated unit systems.
- [x] Qualify attribute-linked title-block updates, angular PMI units, datum labels and two-row composite frames with datum/material modifiers in metric/inch parts.
- [x] Verify real Item-page PDF rendering, page navigation, zoom, keyboard interaction and missing/invalid authorization; cover modal/error behavior with focused browser tests.
- [x] Deploy the verified drawing-capable development runtime to the normal endpoint while preserving existing worker jobs.

**Exit gate:** drawing metadata is native evidence rather than PDF inference; PDF failure produces an
accurate partial result.

## Phase 8 â€?Standalone API and job processor

**Status:** complete

- [x] Add public health/readiness probes and authenticated capabilities, job-list, job-detail,
  submission, output-download, cancellation and metrics routes.
- [x] Use constant-time worker-key comparison.
- [x] Persist idempotent local job identity and uploaded source bytes.
- [x] Report license, direct GLB, adapter, and processing availability truthfully.
- [x] Reject submission while native processing is unavailable.
- [x] Add a bounded background queue and one-job native concurrency.
- [x] Verify upload SHA-256 before processing.
- [x] Honor configured HTTP source-size limits above the default Kestrel/multipart limits,
  preserve native outputs on optional conversion timeout, and reject unsupported named selections
  before native extraction (SDK-free boundary verification).
- [x] Reconstruct packages into unique bounded workspaces.
- [x] Launch and supervise the disposable adapter with timeout and process-tree termination.
- [x] Add cancellation, retry classification, retention, cleanup, and recovery after API restart.
- [x] Validate raw snapshot, normalized metadata, and every output before terminal success.
- [x] Add role-based output downloads and immutable terminal manifests.
- [x] Add worker metrics and bounded diagnostics.

**Exit gate:** a job progresses through explicit stages to `ready_to_publish`, `partial`, `failed`,
or `cancelled`; successful outputs survive unrelated optional-output failures.

## Phase 9 â€?Modelryx server integration

**Status:** implementation in progress. Live generated-part/assembly publication and preservation of explicit BOM references passed through the deployed server. The isolated database regression and broader generic cross-CAD qualification remain open.

- [ ] Register `siemens_nx` in the generic CAD-worker registry.
- [ ] Route `.prt` only when a qualified worker advertises the required capability.
- [x] Support a single native file and a declared-root dependency package; verified through live generated part/assembly processing.
- [ ] Keep future Teamcenter-managed resolution as a separate operating mode.
- [x] Publish native files as authoritative Artifacts and neutral/preview files as derived
  representations with lineage; live drawing publication remains separately gated.
- [ ] Revalidate metadata and server authorization before publication.
- [ ] Add fake-worker tests for authentication, idempotency, partial success, cancellation, failure,
  and immutable publication.
- [ ] Pass generic cross-CAD BOM, comparison, where-used, search, and preview contract tests.

Implemented boundaries include declared-root source packaging, qualified/development dispatch gates,
result/source/configuration identity checks, canonical authenticated download paths, bounded verified
downloads, metadata revalidation and immutable result-manifest provenance. The NX staging regression
now exercises publication and checks that committed child revision references are not rewritten;
it has not been run locally without an available `Modelryx_test` PostgreSQL database.
The complementary live HTTP qualification passed 15 checks against `192.168.50.53:8000`, including
real native processing, immutable manifest lineage, commit idempotency and unchanged managed BOM
references. Evidence: `artifacts/server-publication-c2d891eee8d74dafb353c872b68ea40f/`.

**Exit gate:** server publication uses existing generic Item, ItemRevision, Artifact, representation,
and BOM services without an NX-specific product model.

## Phase 10 â€?Licensed-host and production qualification

**Status:** development-host simple-part verification passed; complete production qualification remains open. See VERIFICATION_REPORT.md.

- [ ] Qualify startup, license acquisition, simple part, nested/repeated assembly, missing reference,
  arrangements, reference sets, drawing, and neutral export.
- [ ] Verify timeout, cancellation, forced process-tree termination, and workspace cleanup.
- [ ] Compare native and neutral-export bounds and component counts.
- [x] Run a real server-to-worker-to-publication flow; generated part/two-placement assembly passed with explicit development opt-in and production readiness disabled.
- [ ] Verify browser preview, component selection, structure, comparison, and where-used.
- [ ] Record supported NX release, translator/license requirements, and fixture provenance.
- [ ] Enable `.prt` production routing only after all required gates pass.

### 2026-10-30 â€?NX2506 final simple-part development sweep

- Added a sequential `Invoke-NxFinalVerification.ps1` runner that records each suite's exit code,
  elapsed time, and console log under one ignored evidence directory. It runs SDK-free Core/API
  checks plus upload storage stress, native extraction/export, corpus, units, multi-body/WCS,
  edge geometry/export, drawing rejection, timeout, crash recovery, AP242 round trip, STEP
  repetition, and hosted graceful shutdown.
- The post-fix run passed all 15/15 suite groups in 808.72 seconds. Evidence:
  `artifacts/final-verification-e9aede4d6b48428fa914d6e2b8ad561a/results.json`.
- Reproduced and corrected two intermittent failures before that final run: NX calls resuming off
  the initiating thread after asynchronous I/O, and transient access/sharing failures while
  atomically publishing uploads or replacing journals. The former is constrained by the adapter
  main-thread synchronization context; the latter has narrow cancellable five-attempt retries and
  deterministic SDK-free coverage. The 30-upload stress test passed without starting NX.
- The final cleanup check found no test-owned adapter, translator, or API listener. Windows
  symbolic-link assertions remain skipped where the host denies that privilege, and four existing
  native nullable/obsolete warnings remain. This evidence does not enable production readiness,
  `.prt` server routing, or unsupported assembly/drawing/GLB/Parasolid workflows.

## Failure taxonomy

Use stable stage-specific failures, including:

- `NX_NOT_INSTALLED`
- `NX_LICENSE_UNAVAILABLE`
- `NX_STARTUP_TIMEOUT`
- `NX_DOCUMENT_OPEN_FAILED`
- `NX_ROOT_NOT_FOUND`
- `NX_REFERENCE_MISSING`
- `NX_SOURCE_INVALID`
- `NX_EXTRACTION_FAILED`
- `NX_STEP_EXPORT_FAILED`
- `NX_GLB_UNAVAILABLE`
- `NX_DRAWING_EXPORT_FAILED`
- `NX_ADAPTER_TIMEOUT`
- `NX_OUTPUT_INVALID`
- `JOB_CANCELLED`

Every error records a safe message, stage, retryable flag, worker version, NX version when known, and
job correlation ID.

## Next implementation milestone

Run the isolated database staging/publication regression, then qualify the deployment's license
requirements and production account. The live staging â†?NX worker â†?immutable publication/BOM flow
passed for generated part/assembly data. Native toycar â†?remote STEP worker â†?GLB
conversion and browser component transforms/selection have passed. Named arrangement/reference-set
selection, assembly-owned bodies and gated native drawing/PDF handling now have development
implementation and dedicated checks. Specialized reference/substitute policies, promoted/deformed
geometry, broad drawing/PMI corpus coverage and production enablement remain separate gates.

## Implementation log

### 2026-12-03 - External CAD worker alignment

- Added per-document publication capabilities and aligned qualification checks with the server's
  generic external worker registration and job type.
- Added Local CAD Agent registration and a two-argument NX preprocessor entry point. The packaging
  workflow verifies the discovered references in a fresh NX process before acceptance.
- Verified server capability validation and the worker SDK conformance probe with a test adapter.
  Verified Local CAD Agent registration in a temporary installation. Licensed NX preprocessing,
  optional exports and live publication still require host verification.

### 2026-12-03 - NX worker naming cleanup

- Standardized Modelryx environment variables and fixture names across the launcher, API,
  adapter, and test scripts. Evidence validators resolve the renamed CLI from the worker checkout.
- Verified the SDK-free API suite, the existing Core harness against rebuilt libraries, the
  launcher, recorded snapshot normalization, and mocked server qualification checks.
  Licensed NX and live server qualification remain pending.

### 2026-11-25 - Architecture and phase-reference review

- Retained phase numbers as delivery-plan identifiers; source, test and script names and comments
  contain no numbered-phase references.
- Corrected the native assembly boundary to include the conditional NX-enabled Preprocessor,
  documented its separate execution path and the offline CLI, and corrected probe authentication.
- Distinguished earlier native fixture qualification from newer property-reader changes that still
  require NX2506 verification. This review does not qualify native or production work.

### 2026-11-04 â€?Expanded drawings and normal-endpoint deployment

- Added opt-in advanced synthetic fixtures: 60-degree angular PMI, datum A on a generated planar
  block face, two-row composite position tolerance frames, and title-block revisions linked to a
  native attribute updated from A to B. Native source expressions, evaluated/display values and
  ordered datum references/material modifiers remain separate evidence.
- Passed 66 native semantic/PDF/schema checks, source immutability checks and visual inspection of
  all four pages. Passed 42 expanded live platform checks through the approved temporary target,
  restored the original target, and passed five Edge browser checks (three real-server checks plus
  two focused PDF control/error checks). SDK-free API/Core, 41 focused server/restoration checks,
  four launcher checks, lint and whitespace checks passed.
- Added isolated RuntimeDirectory builds/launching. Deployed the verified Release candidate to
  `192.168.50.209:5092` using the existing data directory; all 27 prior jobs remain available. The
  non-secret active runtime profile is retained under `worker-data/active-runtime.json`; the previous
  runtime is retained for rollback. This is a foreground development launcher, not a Windows service.
- Evidence: `artifacts/drawing-pmi-e2061b9ed5c6444ea71ae443badea455/` and
  `artifacts/server-drawing-a2f4b458ae7f45b7865e99a341415f8d/`.
- The final normal-endpoint run passed all 41 live checks without a target override. Both published
  metadata documents independently pass the authoritative schema and engineering validator. Evidence:
  `artifacts/server-drawing-02876f63015f4c71a3cee74ab2fc5caa/`.
- Operator explicitly requested keeping development mode. Production license-feature and service
  account qualification are deferred; readiness and production capability lists remain disabled.

### 2026-11-04 â€?Drawing and PMI coverage

- Added synthetic metric/inch documents with four sheets, modern title-block cells, native drawing
  notes, dimensions/GD&T, and semantic PMI notes, linear dimensions and flatness frames. Sources
  are generated in new artifact directories and never use user CAD.
- Corrected drafting-sheet resolution: NX rejects the model-PMI GetViews API for ordinary drafting
  annotations. Use native UF view-dependency/member evidence, and resolve title-block cells through
  their native table sections. Preserve unresolved/conflicting associations as native-only evidence.
- Preserve title-block source strings exactly, with evaluated/display strings separately; automatic
  wrapping no longer changes field values. PMI now retains dimension display/semantic evidence and
  native feature-control-frame characteristics/tolerance text. Numeric evidence remains native-only.
- Passed 50 semantic/PDF/schema checks and visual inspection of all four exported pages. Passed
  authenticated native drawing/PDF API publication, ten existing vendor drawing checks, SDK-free
  API/Core suites and 39 focused server tests. Two temporary-target restoration tests also pass.
  Native builds retain six pre-existing warnings.
- Native evidence: `artifacts/drawing-pmi-40e7e4c1be574f91bc02682289a18d5a/`; HTTP evidence:
  `artifacts/native-api-49745b5849cd490fb9905c6a7f3196f6/`. Live platform drawing publication
  requires a drawing-capable target. The approved temporary-target live test exposed the invalid
  CAD_DRAWING artifact label; dispatch/source lineage now use the platform's DRAWING type. The
  original target was restored before any Item was created. After the operator rebuilt the API and
  general worker, the retry passed all 32 live drawing/PMI/PDF checks. Both metadata extractions are
  READY, each retaining two pages, 14 drawing entities and three PMI entities. Evidence:
  `artifacts/server-drawing-52c8ca1960274efb92d8c2a70c19c1da/`. Original worker URLs were independently
  verified restored and the temporary worker stopped. Production qualification stays disabled.

### 2026-11-04 â€?Live deployed server publication qualification

- Added an opt-in native synthetic fixture generator and HTTP qualification runner. They create
  two labeled test Items from a generated block and two-placement assembly, without user CAD inputs.
- The deployed server at `192.168.50.53:8000` and its NX worker at `192.168.50.209:5092` passed all
  15 live checks: native processing, repeated child references, commit idempotency, unchanged BOM
  identities/transforms, derived manifest lineage and authenticated download hashes.
- Independent schema/engineering validation, authoritative source hashes and appended publication
  snapshots passed. Part metadata is READY; assembly metadata remains accurately PARTIAL. Both
  processing jobs succeeded. Evidence: `artifacts/server-publication-c2d891eee8d74dafb353c872b68ea40f/`.
- The isolated `Modelryx_test` regression is still unexecuted because remote shell/database access
  is unavailable. Existing Items, worker configuration and production flags were not modified.

### 2026-11-04 â€?Sequential NX enhancement implementation

- Verified the live STEP worker now advertises millimeter component-bundle input. The approved native
  toycar flow passed authenticated output hashes/provenance and eight exact bindings, followed by an
  Edge check of every world transform and independent mesh selection/highlight. Evidence:
  `artifacts/native-api-6a081ecae46c43cc9221075544084a21/`.
- Implemented named arrangements and canonical root reference-set selection, with explicit failures
  for unknown/unsupported selections and no source saves. Added root/subassembly-owned body planning
  and own-body-only STEP export; promoted geometry is refused pending occurrence-specific qualification.
- Added opt-in native drawing sheets, views, notes, dimensions, title-block-cell and PMI readers plus
  PDF export. Unknown sheet associations remain native-only evidence with warnings. Both retained
  two-sheet PDFs have the correct page count and native physical sheet sizes. Drawing evidence:
  `artifacts/enhancement-a783d0a318584b34bd6ad04c0be68efb/`.
- Native PDF helpers emit console progress. Added an atomic, validated workspace result file to the
  adapter boundary so this cannot corrupt job-result parsing; clean legacy stdout remains supported.
- Added server-side NX result/source/metadata validation, bounded downloads, drawing dispatch and
  immutable result-manifest lineage. Assembly occurrence evidence without aggregate geometry now
  remains partial rather than invalid. Added a database-backed staged BOM/publication regression;
  local execution awaits an isolated PostgreSQL database named `Modelryx_test`.
- Added opt-in assembly/enhancement modes and explicit build configuration to qualification tooling.
  The development binaries use the isolated `Enhancement` configuration because a running worker
  holds Release API files. No existing worker was stopped and no production gate was enabled.
- Final regression sweep passed all 18 suite groups in 1,215.25 seconds, including 27 native
  enhancement checks. All eight retained enhancement snapshots pass the authoritative server schema
  and engineering validator; both two-page PDFs match native physical sheet sizes within 1 mm.
  Evidence: `artifacts/final-verification-a87330394e1240dd8e5d4287a1a501d9/` and
  `artifacts/enhancement-d31acaddaf3a4c2a86b5fb3ed9e28b53/`. Focused server tests passed (34),
  STEP conversion tests passed (11), and the Edge assembly transform/selection test passed (1).
  Native builds retain the six existing nullable/obsolete warnings; Windows symbolic-link
  assertions remain skipped. Database-backed publication and production/license gates remain open.
- Follow-up database discovery found the existing isolated Compose `db-test` profile but no local
  PostgreSQL, Docker/Podman, WSL or saved remote connection. Added the missing read-only canonical
  NX fixture mount to the test service so the publication regression can run in that profile once
  a container host is available. No production database was used.

### 2026-11-04 â€?Configuration, converter timeout, and upload boundaries

- Reject unsupported named arrangement/reference-set selection at the production adapter entry
  point before extraction, with `NX_REQUEST_INVALID`; saved-state requests remain supported.
- Preserve native evidence, normalized metadata and STEP when an optional GLB converter times
  out. Explicit job cancellation still propagates and required GLB timeouts still fail publication.
- Align Kestrel and multipart parsing limits with `Worker:MaxUploadBytes`, with a bounded 128 KiB
  allowance for request JSON and multipart headers; source-size validation still rejects HTTP 413.
- Added SDK-free regressions for the real production adapter entry point, preferred/required
  conversion timeouts, cancellation during conversion, and real HTTP uploads at a 129 MiB limit
  and one byte above it. The API and Core SDK-free suites passed, and both test projects built
  with zero warnings/errors. Core's symbolic-link check was skipped because Windows link creation
  is unavailable. Licensed-host validation of saved-state processing remains outstanding; no
  native qualification flag was changed.

### 2026-11-03 â€?Default source installer includes installed NX

- Fixed the source-checkout fallback: when the default Windows install builds the agent, it also
  publishes a native NX preprocessor if the configured NX installation is present. Prebuilt release
  installation still makes no SDK calls; Autodesk builds remain explicit.
- Added four isolated installer regression cases to Windows CI. All passed, along with script/YAML
  parsing and whitespace checks.
- Published a self-contained NX2506 preprocessor and repaired the existing per-user install, preserving
  the six non-NX settings. The installed agent/preprocessor pair passed real block analysis, isolated
  reopen and unchanged-source hashing. Evidence:
  `local_cad_agent/artifacts/installed-nx-check-385c19500f7e4a789dcbae0cc38931cc/`.

### 2026-11-03 â€?Local CAD Agent NX preprocessing

- Added Windows `.prt` selection, NX2506 installation/preprocessor configuration, scoped native child
  environments and native preprocessor packaging in the agent installer. NX-only source installation
  builds the updated agent without requiring Autodesk SDKs.
- Added a fresh-process package-reopen validator with package-only search directories and exact
  inventory/reference checks. Neutral reports preserve nested/repeated references and native document
  kinds; incomplete, external or unqualified drawing evidence is refused.
- SDK-free Core and agent integration suites passed. Native NX2506 part and toycar assembly checks
  passed: one/five documents and zero/ten edges, with six installed sample hashes and all reconstructed
  hashes unchanged. Evidence: `local_cad_agent/artifacts/nx-support-smoke-853e39f573ff4495bda7b2aada9564b8/`.
- Browser/server NX source staging now preserves the isolated package as `Siemens NX`/`PRT`, with
  the root document classified from native analysis and repeated package ownership permitted for
  assembly components. NX processing jobs are now dispatched only when the worker reports qualified
  production readiness, or when an explicitly opted-in non-production server connects to an enabled
  development worker. Real server-to-worker publication remains to be verified on the deployment.

### 2026-11-03 â€?Single-part STEP preview selection

- Bind STEP-converted single-part mesh nodes to the known NX root and validate the active-scene
  binding before publishing. Assembly previews still require exporter-provided occurrence identities.

### 2026-11-02 â€?Local STEP worker contract verification

- Reviewed the project's STEP worker: the millimeter capability, declared-unit conversion and GLB
  scale-parent implementation are already present in source. The remote service lacks the new field,
  confirming a deployed-source mismatch rather than a missing local implementation.
- Added real API-upload/subprocess/download regressions for meter-scale bundles and failed unsupported
  units. Missing converters no longer pass the unit-capability regression. All 17 focused tests passed.
- STEP-worker CI now runs these contracts instead of syntax checks alone. The container smoke also
  covers real shared STEP geometry, rotated/negative placements, edge metadata and meter bounds;
  that expanded OpenCascade smoke remains pending execution in a rebuilt container.

### 2026-11-02 â€?Real remote OpenCascade prototype conversion

- Authenticated the STEP worker on `192.168.50.53:8080`; health/readiness and ordinary STEP
  conversion are available. Three native toycar prototypes converted to valid, nonempty GLBs
  through the real job API, with hashes, bounds and job records retained under
  `artifacts/remote-prototype-steps-c10c198a1b0e44fdac03faba618b157c/`.
- Fresh native bundle export passed eight placements/three prototypes and unchanged source hashes
  under `artifacts/component-bundle-35a5bdbdda024133a3218c2c926335e0/`.
- The deployed service lacks the new millimeter input capability. Assembly preflight correctly
  rejects it. Prepared a credential-free worker source update archive; full assembly qualification
  remains pending server deployment, not absence of an OpenCascade service.

### 2026-11-02 â€?Shared prototype conversion and assembly qualification runner

- Component conversion now caches geometry/edge extraction by resolved source file within each job.
  Occurrences retain independent metadata, transforms and appearance; caches do not cross jobs.
- Added `Invoke-NxNativeApiSmoke.ps1 -AssemblyGlbOnly` for a configured STEP service. It preflights
  authenticated millimeter support, requires a native toycar GLB through the public NX API, verifies
  hashes/provenance and eight exact bindings, and retains browser-ready component transform evidence.
- Added a browser verifier for every component's full world matrix, distinct selected meshes and
  highlight overlays. It passed on a real STL-converted synthetic assembly with rotation and translation.
- Nine converter regressions, frontend typecheck, PowerShell parsing and whitespace checks passed.
  Missing-service and incompatible authenticated-service preflights passed. Native STEP tessellation
  and the runner's successful real-service path remain unqualified without an OpenCascade service.

### 2026-11-02 â€?Development assembly GLB integration and units

- Added private component-bundle conversion through the existing STEP worker endpoint. The route is
  explicitly enabled with `AssemblyGlbEnabled`, remains disabled for production-qualified mode, and
  requires negotiated millimeter bundle support from the converter before uploading.
- Native bundles declare geometry units. The converter adds one meter-scale parent per scene while
  preserving local mesh/edge coordinates and occurrence identities. Legacy undeclared units are unchanged.
- Bundle validation checks bounded inventories, unique placements, geometry references and affine
  transforms. Converted GLBs must bind every exported placement; ZIP intermediates stay private.
- Core/API, eight focused Python tests and a focused Edge geometry-selection test passed. The browser
  verified distinct meshes/highlight overlays and 0.1 m separation using API regression evidence.
  Full native STEP-to-GLB service qualification remains open: this VM has no OpenCascade Python
  runtime or configured STEP service URL. STL conversion and simulated converter transport were tested.

### 2026-11-02 â€?Native per-prototype assembly STEP bundle

- Added a shared component planner that composes parent-local NX transforms into world millimeters,
  shares geometry across repeated prototypes and rejects unresolved or contradictory revision/source
  evidence. Suppression and visibility propagate through the full occurrence hierarchy.
- The internal adapter `component-bundle` output exports one STEP per leaf prototype with explicit
  occurrence/prototype IDs. It rejects assembly-owned bodies and partial-body reference sets.
  Public API outputs and assembly GLB capabilities are unchanged.
- Core/API suites passed; the NX2506 build passed with six existing nullable/obsolete API warnings.
  The native smoke run emitted eight toycar placements sharing three STEP files, with exact native
  identity matches and unchanged installed/reconstructed source hashes. Evidence:
  `artifacts/component-bundle-3cd4e8e4ce814023bcc0b26308c0ffb3/`.
- STEP-worker bundle conversion, meter-scale GLB verification and assembly highlighting remain open.

### 2026-11-02 â€?Explicit exporter binding validation

- Added shared validation for existing `extras.Modelryx` occurrence/prototype IDs in a GLB's active
  scene, including child-mesh metadata inheritance. Preview output uses existing `renderOccurrenceIds`.
- Name-only, foreign-ID and inactive-node evidence stays unbound. Conflicting prototype keys,
  unresolved references, invalid indices, cycles and multiple-parent graph nodes are rejected.
  A replacement GLB cannot reuse bindings from an earlier representation.
- API processing excludes a conflicting preferred GLB with a partial warning and fails a required
  GLB, preventing the viewer's implicit ID lookup from selecting conflicting geometry. Offline
  processing validates before promoting the derived GLB. Native assembly exporter identity emission
  and geometric qualification remain open.
- Final Core/API suites passed with a zero-warning Release build. Offline processing of a retained
  native NX2506 GLB preserved its hash and correctly emitted no binding without explicit IDs.

### 2026-11-02 â€?Viewer-compatible NX assembly navigation

- Preview manifests now include the viewer-required `partId` and node types. Repeated native
  prototypes share viewer-local keys while occurrence IDs and parents remain distinct.
- Missing placements remain part navigation entries with load-state/diagnostic properties, so they
  are not removed by the viewer's reference-node filter. No render binding is inferred from names.
- Core tests passed. An updated manifest regenerated from retained NX2506 toycar evidence loaded
  all eleven navigation entries in headless Edge; the test preserved the full tree and selected
  repeated placements independently. Geometry highlighting still requires exporter binding evidence.
- The SDK-free API regression suite passed with the updated preview publisher.

### 2026-11-02 â€?Browser decoding of direct NX2506 GLB

- Wired the shared viewer's GLTF loader to Three.js DRACOLoader with locally bundled decoder assets
  and decoder-worker disposal. Both frontend builds use the same loader.
- Added an opt-in Playwright check using a real generated NX block GLB; headless Edge decoded
  indexed geometry, checked 0.1 m bounds, and completed the shared viewer canvas load path.
- Main-app and standalone typechecks/builds passed; the browser test passed in 47.6 seconds.
  Production routing and assembly-to-render bindings remain separate qualification items.

### 2026-11-02 â€?Consecutive GLB conversion and native repeatability

- STEP conversion now uses absolute URLs and request-scoped authentication, so one HTTP client can
  process successive jobs without modifying its BaseAddress after its first request.
- Added a processor regression for two consecutive failed direct GLB exports recovered through STEP
  conversion, retaining the native diagnostic, validated STEP, and STEP-derived GLB provenance.
- Added `-DirectGlbRepeats` to the NX2506 native probe with per-job evidence, manifest download
  verification, and byte-repeatability checks for the pinned fixture.
- API tests passed for both consecutive fallback jobs. The native `-DirectGlbOnly -DirectGlbRepeats 3`
  run passed eight checks and produced three identical 3,020-byte GLBs. Evidence:
  `artifacts/native-api-ae7cd9a63c464216a4992380bcfef7f6/direct-glb-repetitions.json`.

### 2026-11-01 â€?Root-attribute metadata promotion and provenance

- The SDK-free normalizer now promotes unique scalar root `NxAttribute` values (string/reference/time,
  real, integer, and boolean) to generic `properties` for metadata consumers. It does not populate or
  alter Modelryx Item/Revision identity fields.
- Every promoted key has `native.promoted_attribute_properties` provenance with its NX type, unit, and
  category. The complete typed collection remains in `native.attributes`.
- Repeated, blank, or whitespace-padded titles, case-insensitive collisions with normalized/reserved properties, and unsupported scalar forms remain
  native-only and emit an actionable warning rather than choosing a value. `quality.metadata` is
  `partial` whenever a root attribute cannot safely be represented as a generic property.
  `native.attribute_property_coverage` counts promoted and retained native-only root attributes,
  while `native.root_attributes` keeps the original untyped values for audit and recovery.
  `native.unpromoted_attribute_properties` gives every retained root attribute a structured reason.
- Updated the SDK-free assembly golden and added promotion/provenance regressions. Core and API
  SDK-free test suites pass; native NXOpen collection behavior remains subject to licensed-host
  qualification.

### 2026-11-02 â€?Revision-safe assembly component grouping

- Component-group aggregation now includes the occurrence's explicit part number and revision in its
  key and output. Placements that share a native prototype but reference different revisions remain
  separate groups; no parent assembly reference is retargeted or inferred.

### 2026-10-30 â€?Common NX reference discovery and assembly occurrence extraction

- Added shared SDK-free native-reference normalization. It converts NX parent/prototype evidence to
  deterministic manifest edges and missing-reference records, while package layout allocates
  collision-free `externalN` folders and keeps resolved source bytes distinct from occurrences.
- Added the conditional `--discover-references` NXOpen Preprocessor mode. It traverses the selected
  root's component tree read-only, packages only the discovered transitive `.prt` files, and preserves
  repeated instance edges instead of collapsing them to one prototype relation.
- Extended the adapter to extract a package-contained assembly hierarchy. Every loaded prototype must
  resolve within the reconstructed workspace; repeated prototype placements receive distinct occurrence
  identities and share a separately captured native prototype identifier; missing/unreadable prototypes remain explicit missing evidence. No reference is
  substituted or retargeted.
- `-AssemblyOnly` passed using Siemens' nested/repeated toycar sample: native discovery produced five
  files and ten edges; the isolated API returned verified snapshot, normalized metadata, and preview
  outputs with loaded workspace-relative occurrences. Evidence:
  `artifacts/native-api-56d9ef1544e9427eb60bedce017ec011/`.
- Assembly STEP, component geometry/material/mass roll-up, drawings, server publication, and production
  routing remain disabled. The latest expanded full sweep passed all 16 cases in 994.82 seconds;
  it includes the missing-dependency and explicit sibling-order assembly regressions. Evidence:
  `artifacts/final-verification-851b2dbe8f1e4f628a8dec23a028f8ff/results.json`.
- Added a separate `development` capability block for explicitly enabled unqualified hosts. It exposes
  only development-tested assembly evidence/discovery while production `documentKinds`, capabilities,
  and readiness remain unavailable. SDK-free and NX2506 harness checks cover this distinction.
- Follow-up native validation separates the shared NX prototype journal identity from each occurrence's
  package-relative prototype path. The repeated-placement regression found three shared-prototype
  groups across nine distinct occurrence IDs; evidence:
  `artifacts/native-api-f0354168bd5b46f58a3a4751be443e7d/checks.json`.
- Normalized assembly component evidence now retains native prototype identity, reference set, and
  visible state separately from optional Modelryx-facing part-number/revision fields; no managed
  identity is inferred from NX file names or journal identifiers.
- The native reader also captures readable component user attributes on each occurrence rather than
  attaching them to the shared prototype or promoting them to managed identity.
- Assembly-root user attributes are captured as document-level native evidence, separately from
  occurrence attributes. Native validation proves the two scopes remain distinct.
- The assembly-level active reference set now records NX's root-component value rather than leaving
  metadata blank; NX2506 toycar returned `Entire Part`.
- Normalized assembly metadata now exposes a parent-local quantity grouping alongsideâ€”not instead
  ofâ€”individual occurrences. Each group retains its member occurrence IDs, preserving hierarchy and
  placement evidence and the configuration/load-state context that defines a compatible count.
  NX2506 toycar validates root axle quantity two and per-axle wheel quantity two.
- Native child-array order is now carried as non-negative `sibling_order` evidence on every raw
  occurrence and `occurrence_order` on its normalized component. It is distinct from parent-local
  quantity grouping and prevents consumers from treating JSON array position as the native contract.
  The NX2506 nested/repeated toycar check passed end-to-end:
  `artifacts/native-api-06859357b6d24826bf40604620994a0a/`.
- A manifest-valid disposable package that omits `toycar_body.prt` now proves the NX2506 reader
  preserves the unloaded `BODY` placement instead of failing or omitting it. Its unresolved native
  prototype ID, transform, reference set, sibling order, and NX load warning are retained, and
  normalized assembly quality is partial. Evidence:
  `artifacts/native-api-271fa2c4ac3942c68b37634ae21a6a2d/`.
- Work and display document evidence is normalized to package-relative paths and rejected if NX
  resolves either outside the reconstructed workspace; NX2506 toycar returns `source/toycar_assy.prt`.
- Native validation creates an attribute only in a disposable copy of the Siemens toycar assembly;
  it returns exactly that value on its marked occurrence after discovery, packaging, and worker
  extraction, while the installed source remains unchanged.
- The NX2506 `Component` API exposes representation mode but no direct reference-only or substitute
  flag. The worker records the direct `Exact`/`Lightweight`/`Partial`/`None` value and intentionally
  emits `reference`, `substitute`, and `bom_structure` as null pending an authoritative API source;
  it must not present unavailable evidence as false or `NORMAL`. Any assembly with unavailable
  component modes is quality `partial`.

### 2026-10-30 â€?Empty and sheet-only native evidence checks

- Added a new-file-only empty/sheet fixture journal and `-EdgeCasesOnly` native API harness mode.
  Adjusted fixture generation for Python enum naming and iterable BodyCollection API differences.
- Both cases pass. Empty parts have no bodies/physical evidence and unavailable geometry quality;
  sheets retain planar bounds/topology with null unmeasured volume/mass/density and partial quality.
- Required native snapshot and metadata remain available as Partial jobs. Schema-required zero
  placeholders retain explicit warnings; no solid body or physical values are invented.
- Source hashes remain unchanged. No production code/settings changed. Sheet area measurement and
  empty/sheet STEP export remain outside this test's scope.
- Evidence: artifacts/native-api-220cbc7679ca4dc399922cd1add023f6/.

### 2026-10-30 â€?Multi-body mass and rotated-WCS centroid verification

- Added new-file-only metric/inch multi-body fixture journal and opt-in `-MultiBodyOnly` API checks.
  Two disjoint solids have explicit 1,000/8,000 kg/mÂ³ densities, negative coordinates and shifted,
  rotated WCS. The Python wrapper omitted the density setter; the test journal uses the documented
  installed C API instead.
- Native testing found centroid evidence was WCS-relative despite metric measurement units. The
  backend now maps it through WCS axes/origin into absolute millimeters, matching absolute bounds.
- Both unit systems pass known volume/area/mass/density, per-body mass, weighted centroid, absolute
  bounds and topology checks. No material is inferred from density. Source hashes are unchanged.
- The original single-body inch/metric regression also passes. Conditional Release build passes
  with four existing nullable/obsolete warnings; production qualification remains disabled.
- Evidence: native-api-0d7cadd3665d418bb1c12ff51cfb42c3 (multi-body) and
  native-api-a3327981711a4e048fe1fa61359f2587 (single-body), under artifacts/.

### 2026-10-30 â€?AP242 geometry round-trip verification

- Added opt-in `-RoundTripOnly` API harness mode and a new-output-only NX Python import journal.
  Inch and metric fixture exports are re-imported as separate derived native parts and measured.
- Initial comparison found matching volume/area/centroid/topology but 0.0025 mm padding per side
  in imported bounds. Installed Siemens documentation identifies the previous bounding query
  as approximate. Switched to AskBoundingBoxExact with explicit absolute CSYS, avoiding WCS dependence.
  Native temporary coordinate objects are confined to the disposable never-saved adapter session.
- Both round trips pass strict volume, area, bounds, centroid and solid-count comparisons.
  Source/STEP/derived-part hashes are unchanged by extraction. Fixed the PowerShell runner handle
  capture after its initial exit-code assertion failed despite a successful import.
- Conditional NX2506 Release build passes with four existing nullable/obsolete warnings. Complex-body
  performance, material/history preservation and broader translation coverage remain unqualified.
- Evidence: artifacts/native-api-1ad3a03f9ca74926a49da42ac3b0fea1/.

### 2026-10-30 â€?Graceful native processor shutdown/restart

- Added explicit `--native-shutdown <repository-directory> <NX-directory>` mode to the API test
  executable, implemented in NativeShutdownChecks without any NXOpen dependency in the test host.
- After real native snapshot capture, BackgroundService.StopAsync confirms the adapter exits and
  persists Queued/recovered_after_shutdown with retryable WORKER_STOPPED and one processing attempt.
- A fresh processor recovers the job, completes exactly one additional processing attempt, and
  preserves request attempt identity. All four output sizes and hashes match manifests; source hash
  is unchanged. The default SDK-free API suite also passes.
- Corrected Windows path normalization in the new harness after its initial process-identification
  assertion failed. No production code/settings changed. OS-level service/console signal delivery
  remains outside this test's scope.
- Evidence: artifacts/native-shutdown-521cf12ccd16450ab4b13b8fdb7fa473/.

### 2026-10-30 â€?Interrupted native process recovery and retention

- Added `-CrashRecovery` to the opt-in native API harness. It captures the test-owned native
  adapter process, waits for NX snapshot capture during Extracting, and kills only its API host.
- Verified restart marks the job Failed with non-retryable NX_ADAPTER_TERMINATION_UNCONFIRMED,
  unchanged attempt count, and no exposed downloads or duplicate adapter process.
- Verified another restart retains the unconfirmed workspace beyond configured retention while
  deleting an ordinary failed control. Only generated terminal journals are artificially aged.
  The retained-unconfirmed-termination metric correctly reports one.
- The harness cleans up both its API and captured orphan adapter tree in finally; no native
  test adapter remains. Production code/settings were unchanged.
- Evidence: artifacts/native-api-9b6eb4f06b4143079780db4a557f656d/.

### 2026-10-30 â€?Sequential native STEP repetition check

- Added bounded `-StepRepeats` (1â€?0) to the native API harness. It alternates raw `.prt` and
  manifest-bearing ZIP uploads, records each job/duration/error, verifies STEP download hashes,
  and continues after a native failure so all attempted results remain reviewable.
- Six sequential jobs passed on NX2506: three raw and three ZIP. All returned the expected
  qualification-warning Partial status with STEP present; source hashes remained unchanged.
- The previous intermittent STEP omission did not recur. No speculative product fix was made;
  its root cause remains unknown and production qualification remains disabled.
- Evidence: artifacts/native-api-82c016934f73466fbc4662a790f8e57d/repetitions.json and checks.json.

### 2026-10-30 â€?Native packages, restart recovery, and unit/drawing regressions

- Extended the opt-in native API harness with manifest-bearing packages, terminal-job restart
  recovery/download verification, manifest-hash tampering, and a packaged Siemens assembly.
  All passed; assemblies are explicitly rejected by the current simple-part backend.
- Added a real drawing rejection regression. It initially failed because DrawingSheet.prt was
  classified as a modeling part. The backend now rejects native drawing sheets during extraction
  and STEP export; the regression passes and source hashes remain unchanged.
- Added a new-file-only NX Python journal that generates equivalent inch and metric blocks, plus
  a native API unit regression. Reproduced 6 inÂ³ being mislabeled as 6 mmÂ³ (area, mass and centroid
  also retained native analysis units). Explicitly selecting KilogramMillimeter on MeasureBodies
  corrects the evidence. Inch and metric blocks now pass expected metric volume/area/centroid and
  kg mass consistency checks with unchanged source hashes.
- NX2506 conditional Release build passes with four existing nullable/obsolete warnings. Commands
  and local evidence are in README. No production qualification or assembly/drawing support enabled.
- One post-fix packaged job omitted required STEP output; a direct diagnostic and the subsequent
  extended suite passed. Treat this as an unresolved intermittent export concern. The API now
  preserves adapter export code/message in missing-required-output failures, with a passing
  SDK-free regression. Final extended evidence: native-api-c4062b99d3574e7a97211a5e9dc7711b.

### 2026-10-30 â€?NX2506 native API and failure-path verification

- Added opt-in `tests/Invoke-NxNativeApiSmoke.ps1`, using isolated localhost API storage,
  a random API key, a copied Siemens sample, explicit unqualified processing, and process cleanup.
- Release API build passed with zero warnings/errors. The native API path produced snapshot,
  normalized metadata, preview navigation, and AP242 STEP; every downloaded size and SHA-256
  matched the manifest. All required outputs are present; qualification warnings correctly keep
  the API result Partial and `/ready` at 503.
- Real native failure checks passed: invalid `.prt` yields NX_EXTRACTION_FAILED; wrong source
  hash yields NX_SOURCE_INVALID before extraction; unsupported preferred Parasolid preserves
  native metadata as Partial; cancellation yields JOB_CANCELLED.
- Separate one-second native timeout yields NX_ADAPTER_TIMEOUT with confirmed adapter termination.
  Missing API keys yield 401. Source hashes are unchanged and no test adapter remains running.
- Evidence and repeatable commands are recorded in README. Production qualification, native
  packaged inputs/restart recovery, assemblies/drawings, direct GLB, and broader corpus remain open.

### 2026-10-30 â€?First NX2506 host verification

- Installed a local .NET 8.0.427 SDK under ignored `.local/dotnet` because the host had runtimes only.
- Fixed the missing NXOpen.Utilities reference and qualified the layer-state namespace.
- Selected NX2506 NXBIN/managed_core rather than its .NET Framework managed directory.
  Enabled local runtime dependency copying for direct adapter execution.
- Fixed the Core test's privilege-error handling for Windows symbolic links (Win32 error 1314).
  Core and API SDK-free suites pass; symbolic-link assertions are skipped on this host.
- Native metadata capture and offline normalization pass for Siemens' sample 100 mm block;
  source SHA-256 is unchanged. Initial clean compilation has four existing nullable/obsolete warnings.
- Direct native extraction plus AP242 STEP export returned Succeeded after the launcher attempt
  stalled and was terminated. Native API job qualification,
  assemblies, drawings, and production readiness remain open. See README for local setup/evidence.

### 2026-10-29 â€?Verification of latest five steps

- Both Release test-project builds completed with zero warnings and errors. Core tests passed,
  including cancelled evidence writes; API tests passed for valid and inconsistent recovered results.
- Offline evidence promotion is atomic per file, not across the whole output set. Native NXOpen
  compilation and real CAD validation remain pending a licensed host.

### 2026-10-29 â€?Recovered terminal consistency (steps 4â€?)

- Reject recovered completed results whose warning presence contradicts complete or partial status.
- Require recovered successful jobs to have terminal progress, no cancellation request, and no
  terminal error before exposing their results.

### 2026-10-29 â€?Atomic offline evidence files (steps 1â€?)

- Write raw snapshot, normalized metadata, and preview JSON through unique same-directory temporary
  files, then promote each after a cancellation check. Failed writes preserve the previous file and
  clean up the temporary file where filesystem access permits.
- The files are promoted individually, not as an atomic three-file transaction; raw snapshot remains
  intentionally available before normalization.

### 2026-10-29 â€?Verification of latest steps 1â€?

- Both Release test-project builds completed with zero warnings and errors; the SDK-free core and
  API suites passed. Core coverage includes STEP, GLB, PDF and Parasolid staging; API coverage
  includes availability combinations and a recovered result with the wrong media type.
- Copied-file mutation and cancellation precisely at journal promotion have not been fault-injected.
  Native NXOpen and real translator qualification remain pending a licensed host.

### 2026-10-29 â€?Recovered output media types (step 5)

- Validate each recovered output's media type against its semantic role before exposing a successful
  terminal journal. A malformed recovered media type is rejected in the SDK-free API tests.

### 2026-10-29 â€?Cancellation before journal promotion (step 4)

- Check the caller's cancellation token immediately before promoting a newly created job directory
  or replacing an existing journal, keeping memory and durable state aligned when cancellation is
  already observed at that boundary.

### 2026-10-29 â€?Validate staged derived bytes (steps 2â€?)

- Revalidate the actual copied STEP, GLB, or PDF temporary file before promotion, using an extension
  appropriate to its role. This catches a malformed copy even if the source passed its initial check.
- Check copied Parasolid files remain nonempty and preserve cancellation and temporary-file cleanup
  before replacing a previous staged output. Parasolid structure remains unqualified.

### 2026-10-29 â€?Capability availability (step 1)

- Advertise qualified document kinds and features only when the adapter exists and processing is
  enabled, matching readiness. Explicit development access still does not imply qualification.

### 2026-10-29 â€?Verification of latest steps 1â€?0

- Release builds for the core and API test projects passed with zero warnings and errors. Both
  SDK-free suites passed, including deterministic publication rollback, package reproducibility,
  bounded queue, PDF envelope, and terminal journal recovery tests.
- Reproducibility was verified for repeated builds on this runtime, not across compression-library
  versions. Native NXOpen compilation and real CAD/export validation remain pending a licensed host.

### 2026-10-29 â€?Drawing PDF envelope (steps 19â€?0)

- Screen PDF version syntax and require the EOF marker at the end apart from whitespace; an
  embedded marker followed by unrelated bytes no longer passes. Added negative fixtures for both.

### 2026-10-29 â€?Bounded queue checks (steps 16â€?8)

- Added direct tests for full-queue backpressure, duplicate suppression and FIFO ordering, and
  re-enqueueing after a cancelled pending write. These supplement the processor recovery test.

### 2026-10-29 â€?Cancellation in preprocessor evidence (steps 13â€?5)

- Check cancellation while mapping source paths, validating resolved reference edges, and validating
  missing-reference evidence, before any package is promoted.

### 2026-10-29 â€?Terminal journal recovery (steps 9â€?2)

- Validate recovered successful result identity, source hash, CAD system and request attempt before
  exposing it; require terminal status to agree with the journal state.
- Reject missing or malformed result collections, invalid hashes and sizes, duplicate roles, and
  results missing required outputs. This validates journal structure, not the current bytes on disk.

### 2026-10-29 â€?Reproducible package evidence (steps 5â€?)

- Give every packaged file and manifest entry the same portable ZIP timestamp, avoiding output
  differences and source timestamp leakage between otherwise identical builds.
- Normalize resolved-reference endpoints and missing-reference parents to portable separators before
  checking membership and serializing them. Missing target text remains unchanged as native evidence.

### 2026-10-29 â€?Deterministic package rollback tests (steps 1â€?)

- Added an internal publication boundary for SDK-free fault injection without changing the public
  reconstruction contract. It allows tests to exercise copy failure and cancellation after files
  have been published, including cleanup of created nested directories and staging data.

### 2026-10-29 â€?Verification of latest steps 1â€?0

- Release builds for both SDK-free test projects passed with zero warnings and errors. Core tests
  passed including the updated drawing golden; API integration tests passed including duplicate and
  oversized multipart request files and a source digest mismatch. All three metadata golden files
  also passed the server's PartMetadata v1 JSON Schema validation.
- Publication rollback is best effort and has not been fault-injected during an active copy. Native
  NXOpen compilation and real drawing/export qualification remain pending a licensed host.

### 2026-10-29 â€?Offline path and preview validation (steps 19â€?0)

- Reject existing linked output paths before offline staging to avoid writing through a symlink.
- Require a nonblank preview root display name even when preview generation is used independently
  of metadata normalization.

### 2026-10-29 â€?Offline artifacts and source diagnostics (steps 17â€?8)

- Reject empty derived artifacts in offline staging, including Parasolid files whose format cannot yet
  be validated beyond basic presence.
- Classify upload size and digest mismatches as non-retryable `NX_SOURCE_INVALID` during source
  verification, rather than reporting them as an adapter output error.

### 2026-10-29 â€?Analyzer and API boundaries (steps 12â€?6)

- Reject incomplete dependency-analysis evidence and over-limit analyzer inventories before packaging.
- Require exactly one request and source multipart file and bound the request JSON file to 64 KiB.
- Serve outputs only for successful or partial terminal jobs, and reject linked output paths before
  download. Existing filesystem-link checks remain subject to a documented check/use race.

### 2026-10-29 â€?Package publication rollback (steps 9â€?1)

- Track files and directories created while publishing a validated package into its empty target.
- On cancellation or a copy failure, attempt to remove only those files and empty directories;
  never recursively delete the destination or overwrite existing content.
- Cleanup is best effort if the filesystem refuses deletion, so job workspace retention remains the
  fallback. Direct cancellation during the copy boundary still needs a deterministic fault-injection test.

### 2026-10-29 â€?Snapshot consistency (steps 5â€?)

- Require a portable `.prt` source basename in snapshots and reject blank warning entries.
- Where sheet evidence exists, reject drawing entities that reference an unrecorded sheet page.
- Added SDK-free regression checks for each condition.

### 2026-10-29 â€?Drawing and preview evidence (steps 1â€?)

- Drawing metadata identifies the actual native source filename and does not claim a PDF was
  produced; native drawing entities are retained alongside native sheets.
- Warn when the shared metadata schema requires zero placeholders for unavailable geometry.
- Preview visibility now includes suppressed or hidden ancestors while retaining the original
  per-occurrence native visibility evidence.

### 2026-10-29 â€?Verification of latest steps 1â€?0

- Release builds for core and API tests completed with zero warnings and errors; the SDK-free core
  and fake-adapter API suites passed, including malformed adapter-result cases.
- The disconnected-client enqueue scenario has not been exercised end-to-end under a full queue.
  Native NXOpen compilation and real translator outputs remain unqualified without a licensed host.

### 2026-10-29 â€?Cancellation and evidence edge cases (steps 16â€?0)

- Observe cancellation before native extraction begins and while enumerating explicit dependencies.
- Reject null occurrence-graph evidence and a null center-of-mass input with data-validation errors.
- Validate every supplied body measurement even when the aggregate is incomplete, preventing a
  missing field from masking a negative or non-finite measured value.

### 2026-10-29 â€?Representation extensions (steps 11â€?5)

- Check STEP, Parasolid, GLB, and drawing PDF output extensions against their declared roles in the
  extraction service and API.
- Reject binary `.x_b` Parasolid in the API's current fixed `.x_t` destination, rather than relabeling
  binary bytes as text. The offline path continues to preserve the original Parasolid extension.

### 2026-10-29 â€?Validate derived formats (steps 6â€?0)

- Validate GLB header and declared length, bounded JSON-first chunks, chunk alignment and bounds,
  glTF asset version, and duplicate standard chunks before staging.
- Require drawing PDFs to include both their header and an EOF marker. The same GLB/PDF validation
  now applies to offline staging and the worker API; these checks do not replace full format validation.

### 2026-10-29 â€?Submission and adapter contract handling (steps 1â€?)

- Queue persisted submissions using host lifetime rather than client lifetime, and enqueue an
  idempotently resubmitted queued job so an interrupted response cannot strand it.
- Check adapter result contract version and job identity before trusting failure diagnostics, and
  require failed results to carry an error.
- Apply the shared portable relative-path rules to both extraction export paths and API output paths.

### 2026-10-29 â€?Verification of steps 1â€?0

- Release builds of the core and API test projects completed with zero warnings and errors. The
  SDK-free core suite and fake-adapter API integration suite both passed.
- Native NXOpen compilation, translator behavior, and licensed-host qualification remain pending.

### 2026-10-29 â€?Evidence quality and identity validation (steps 15â€?0)

- Geometry quality is partial when bounds, volume or area are missing; physical quality is partial
  when mass or density is missing.
- Reject duplicate feature, PMI and drawing-entity identities, and reject typed attributes without a
  value type. Added SDK-free checks for each case.

### 2026-10-29 â€?Portable workspace paths (steps 10â€?4)

- Added shared NX relative-path validation for traversal, Windows device names, forbidden characters,
  empty components and trailing dots or spaces.
- Applied it to package creation and reconstruction, API root requests, adapter paths, and assembly
  prototype paths so the same evidence is interpreted consistently across environments.

### 2026-10-29 â€?Package evidence bounds and consistency (steps 6â€?)

- Bound generated and directly read manifest JSON to 4 MiB, with tests for both directions.
- Reject blank warnings both when building and reconstructing a manifest-bearing package.
- Require manifest-listed native files to use the `.prt` extension, matching the producer contract.

### 2026-10-29 â€?Recovery journal validation (steps 1â€?)

- Validate persisted request structure before recovering a journal, while allowing an expired job to
  reach the normal expiration transition.
- Ignore unknown persisted job states, negative processing-attempt counts, out-of-range progress,
  and blank stages. Added malformed-journal recovery coverage for each condition.

### 2026-10-29 â€?SDK-free verification of the latest increments

- Release builds for the core and API test projects completed with zero warnings and errors.
  Both SDK-free test executables passed, including fake-adapter API and recovery coverage.
- Native NXOpen compilation and live CAD/license validation remain pending an installed, licensed NX environment.

### 2026-10-29 â€?Accurate default dependency discovery warning

- Emit the default explicit-dependency warning only for explicit discovery. Native discovery no
  longer receives a contradictory warning when callers supply no warnings. Added coverage for both.

### 2026-10-29 â€?Detect inconsistent material assignment counts

- Reject material evidence with more body assignments than the expected body count; incomplete and
  conflicting assignments remain explicitly unresolved. Added an SDK-free regression case.

### 2026-10-29 â€?Detect inconsistent body measurement counts

- Reject physical aggregates when the measured-body count exceeds the expected solid-body count;
  fewer measurements still produce incomplete evidence without guessed totals. Added an SDK-free test.

### 2026-10-29 â€?Persist safe recovery decisions

- When reconstruction or post-adapter validation is safely requeued after restart, the recovered
  state is now written to the journal before being exposed. Added a test reading the persisted journal.

### 2026-10-29 â€?Enforce attempt limit after recovery

- A recovered queued job that has already used the configured maximum attempts now fails with a
  non-retryable `NX_RETRY_LIMIT_EXCEEDED` rather than starting an extra native process. Added a
  fake-worker recovery test.

### 2026-10-29 â€?Cancellation at package publication boundary

- ZIP reconstruction checks cancellation during manifest reference validation and immediately before
  reporting the reconstructed root. Cancellation cannot be reported as a successful reconstruction
  simply because it arrived after the final copy chunk.

### 2026-10-29 â€?Bind native evidence to the staged root: two steps

- The shared extraction service validates the native snapshot source filename against the declared
  staged root before writing or exporting evidence.
- The API applies the same check independently while normalizing an adapter snapshot; the offline CLI
  may omit the expected root when processing previously recorded evidence. Added a mismatch regression.

### 2026-10-29 â€?Avoid duplicate optional-output diagnostics

- A rejected preferred representation now produces one specific rejection warning instead of also
  reporting the same role as merely missing. Extended the fake-adapter partial-result assertion.

### 2026-10-29 â€?Propagate normalized metadata quality

- The API carries normalized metadata warnings and partial/unavailable quality states into the
  terminal result. A snapshot without physical evidence cannot be reported fully complete merely
  because its adapter warning list is empty. Added a fake-adapter integration case.

### 2026-10-29 â€?Propagate optional-evidence cancellation

- Optional native evidence capture no longer converts cancellation into an unavailable-field warning.
  Cancellation propagates to the job processor; normal field-specific failures still use fallbacks.
  Added an SDK-free regression test.

### 2026-10-29 â€?Protect reserved metadata properties

- Native generic attributes no longer overwrite the normalized document type, native units, or active
  configuration properties. Conflicts add a warning and remain available in the authoritative raw
  snapshot. Added an SDK-free native-units collision test.

### 2026-10-29 â€?Preserve feature extraction quality

- A field-scoped feature-extraction failure now marks normalized feature quality partial instead of
  claiming an empty fallback collection is complete. Added an SDK-free regression using the warning
  emitted by the existing evidence-capture boundary.

### 2026-10-29 â€?Cancel API representation staging

- Copy validated derived representations into the job output directory with the job cancellation
  token. A cancelled copy cannot yield a terminal publishable result; existing fake STEP API tests
  exercise successful staging.

### 2026-10-29 â€?Cancel offline derived-output staging

- Offline derived files now copy asynchronously through a temporary file with cancellation support,
  then promote only after a successful copy. The native snapshot and metadata remain available if an
  optional export fails. Added a successful STEP staging and byte-equivalence regression test.

### 2026-10-29 â€?Cancel raw native-source staging

- The API now copies a standalone uploaded `.prt` into the isolated source workspace asynchronously
  with the job cancellation token, rather than using an uncancellable synchronous file copy. Existing
  fake-adapter API jobs exercise the raw-source path.

### 2026-10-29 â€?Cancel manifest integrity verification

- Manifest SHA-256 verification now checks the job cancellation token while reading each extracted
  source. This prevents a large package integrity pass from delaying an already-cancelled job.

### 2026-10-29 â€?Cancel packaging and reconstruction: two steps

- Propagate cancellation from the preprocessor into dependency enumeration and package byte copying;
  cancelled builds do not promote a package.
- Propagate job cancellation into ZIP reconstruction and check it between entries and copied chunks,
  including final workspace copying. A partially copied workspace remains possible during cancellation
  and is reset by the job processor before retry.
- Added SDK-free cancellation cases for dependency enumeration and pre-cancelled reconstruction.

### 2026-10-29 â€?Optional representation validation

- Invalid preferred derived representations are omitted with a partial-result warning while native
  snapshot and required metadata remain available. Invalid required outputs still fail; unsafe paths,
  duplicate roles and unrequested roles remain invalid adapter contracts.
- Added fake-adapter API cases for invalid and missing preferred outputs and missing required output.

### 2026-10-29 â€?Stream deadline and package evidence: four steps

- Bound the wait for adapter stdout/stderr closure by the adapter deadline. If a descendant holds an
  inherited pipe after the adapter exits, report non-retryable unconfirmed termination and preserve the
  workspace rather than waiting indefinitely or starting another NX process.
- Reject enclosing boxes whose finite endpoints still produce non-finite extents; added a regression test.
- Reject null dependency-reference and missing-reference records with controlled validation errors.
- Reject package manifests missing the required warnings collection instead of accepting an incomplete
  evidence contract. Native descendant-process behavior still needs licensed-host qualification.
- All ten steps in this increment passed Core/Automation and API Release builds and SDK-free suites
  with zero warnings using approved outside-sandbox access. The held-descendant-pipe timeout branch
  was not directly exercised; its cancellation/retention state interaction has a store-level test.

### 2026-10-29 â€?Bound native snapshot input

- Check the adapter snapshot size before reading it for normalization, with a configurable
  `Worker:MaxSnapshotBytes` default of 16 MiB. An oversized snapshot is an invalid output, not a
  successful or partial job. Added fake-adapter coverage and documented the setting.

### 2026-10-29 â€?Adapter response contract: five steps

- Reject undefined adapter status values and missing adapter versions.
- Reject missing or blank warning entries instead of publishing ambiguous diagnostics.
- Reject a success result that also claims an error.
- Reject structured errors lacking a code, message, or stage; partial results may still have no error.
- Added fake-adapter integration cases for each boundary; this validates contract consistency, not NX
  licensing or native behavior.

### 2026-10-29 â€?Bounded dependency enumeration

- Enforce the package file-count limit as declared dependencies are enumerated, instead of first
  materializing an unbounded sequence. Added an SDK-free regression using an unending dependency
  source to verify prompt rejection.
- All ten steps below passed the Core/Automation and API Release builds and SDK-free suites with zero
  warnings. Filesystem and loopback tests used approved outside-sandbox access. Native NX evidence and
  exporter behavior remain unqualified.

### 2026-10-29 â€?Offline staging boundary: two steps

- Prevent offline generated metadata, snapshot, preview and derived output paths from overwriting
  their input evidence. Added a source-preservation regression test.
- Validate optional offline STEP files using the shared exchange-envelope validator. A failed optional
  STEP leaves the already-written native snapshot available. Added a regression test.

### 2026-10-29 â€?Snapshot consistency: seven steps

- Require explicit native units and feature identities/types in recorded snapshots.
- Reject duplicate or missing body identities and missing body kinds.
- Require PMI identities/types and drawing-entity identities/types with positive page numbers.
- Reject missing or duplicate drawing-sheet identities and missing sheet names.
- Mark geometry quality partial when physical evidence exists but bounds are unavailable.
- Added SDK-free tests for these seven boundaries. No item or revision mapping is inferred.

### 2026-10-29 â€?Recheck archived source size

- Reject a source that becomes empty after the initial file check but before or during archiving. This
  prevents the preprocessor from producing a manifest-bearing package its extractor must reject.
  Concurrent mutation beyond this check still requires a controlled source workspace.
- All ten steps below passed the Core/Automation and API Release builds and SDK-free test suites with
  zero warnings, using approved outside-sandbox filesystem and loopback access. The concurrent source
  truncation path was not exercised deterministically; native NX remains unqualified.

### 2026-10-29 â€?Reject ambiguous provenance

- Require exactly one case-insensitive source-role key and one generator key in output provenance.
  Conflicting case variants are rejected rather than allowing dictionary iteration order to choose an
  identity. Added an SDK-free regression case.

### 2026-10-29 â€?Bound STEP header inspection

- Limit the initial STEP header line to 255 characters rather than reading an unbounded line from a
  malformed file. Added an SDK-free oversized-header regression case.

### 2026-10-29 â€?Recorded engineering evidence: seven steps

- Validate finite, non-negative physical values across part, body, and occurrence evidence.
- Validate ordered finite bounds, finite extents, and finite centers before normalization.
- Reject non-finite expression values and malformed expression identities.
- Reject non-finite typed attribute, PMI, and drawing-entity numeric values.
- Validate positive finite drawing-sheet dimensions and non-negative view counts when present.
- Reject missing required snapshot collections with a controlled data error.
- Calculate bounding-box centers without overflowing when two large same-sign coordinates are added.
- Added SDK-free regression cases. These checks validate recorded evidence; they do not qualify NX APIs.

### 2026-10-29 â€?Manifest nonempty source inventory

- Reject manifest-bearing packages that declare an empty source file, including a supporting file with
  a matching empty-file hash. Added an SDK-free regression fixture that modifies both archive and
  manifest, so rejection is not merely a hash mismatch.
- All ten steps below passed the Core/Automation and API Release builds and SDK-free test suites with
  zero warnings, using approved outside-sandbox filesystem and loopback access. These checks do not
  qualify Siemens NX APIs, licensing, native assembly transforms, or production routing.

### 2026-10-29 â€?Validate aggregate input bounds

- Validate each body bound as finite and ordered before calculating an enclosing box. Added SDK-free
  coverage for non-finite and inverted inputs, preventing invalid bounds from contaminating aggregate
  engineering evidence.

### 2026-10-29 â€?Deep assembly graph: two steps

- Replaced recursive parent-first occurrence traversal with an explicit stack while preserving sibling
  order, avoiding call-stack exhaustion for deep assemblies.
- Reused completed ancestor paths during cycle detection, avoiding repeated full-chain scans. Added a
  12,000-level reversed-input SDK-free fixture alongside existing cycle tests.

### 2026-10-29 â€?Occurrence transform integrity

- Reject null occurrence entries and missing or non-affine 4Ã—4 transforms before normalization or
  preview generation. Added SDK-free validation cases; native transform conventions remain subject
  to licensed-host verification.

### 2026-10-29 â€?API source and document-kind contracts: two steps

- Reject job submissions with an empty source or missing source snapshot identity.
- Validate the declared document kind against the existing part, assembly, drawing and model contract,
  case-insensitively. This does not advertise or enable unqualified native document support.
- Added SDK-free validator cases for both steps.

### 2026-10-29 â€?Adapter request boundary: three steps

- Reject missing output lists or workspace paths as invalid requests rather than null dereferences.
- Reject empty staged native root files before backend startup.
- Reject an output directory nested beneath the snapshot filename, preventing a file/directory collision.
- Added focused SDK-free cases for all three steps; native NX format validation remains a host task.

### 2026-10-29 â€?Retained-workspace visibility

- Added an authenticated worker metric counting failed jobs retained because adapter termination is
  failed or unconfirmed. This makes operator investigation visible without adding an unsafe cleanup
  override. Added an SDK-free metric assertion and documented the gauge in the worker README.
- All five increments below passed the Core/Automation and API Release builds and SDK-free suites
  with zero warnings. The suites used approved outside-sandbox access for filesystem rename and
  loopback HTTP. None constitutes licensed NXOpen qualification.

### 2026-10-29 â€?Enforce package extraction byte limits while reading

- ZIP reconstruction now checks positive limits and enforces both declared and actual expanded-byte
  counts while copying each entry. An entry whose streamed size does not match its declaration is
  rejected. Existing staging cleanup prevents failed validation from publishing extracted files.

### 2026-10-29 â€?Reject empty native package files

- The preprocessor rejects empty root and dependency `.prt` files; reconstruction also rejects an empty
  declared root in legacy or manifest-bearing ZIPs. Added SDK-free tests for both package creation and
  extraction. This detects an empty file only and does not claim native format validation.

### 2026-10-29 â€?Cancellation between native calls

- Recheck cancellation after extraction and each export, and before returning a result, even if a
  backend call returns without observing its token. A regression test verifies captured native evidence
  remains on disk and later exporters do not start after cancellation.

### 2026-10-29 â€?Adapter export metadata contract

- The extraction service now validates the role-specific media type and source/generator provenance
  before reporting a derived export. Invalid evidence becomes a partial result while preserving other
  outputs. Added SDK-free regression cases for incorrect media type and missing provenance.

### 2026-10-29 â€?Validate adapter export files

- The shared extraction service now verifies that a backend's returned derived path is relative,
  traversal-free, inside the designated output directory, free of existing filesystem links, and a
  nonempty file before reporting that output. Invalid exports produce a scoped partial result while
  retaining the native snapshot and other successful outputs.
- Added SDK-free coverage for missing and empty files, source-directory output, and path traversal,
  alongside the existing wrong-role and independent-export tests. Core/Automation and API Release
  builds and suites pass with zero warnings using approved filesystem and loopback access.
- The API continues its own media-type, provenance and format validation. Link checks are point-in-time;
  native exporter behavior and process isolation still require licensed-host qualification.

### 2026-10-29 â€?Cancel retry delays promptly

- Retry delays now use the active job's cancellation token as well as the host shutdown signal. A
  cancelled retry releases the single worker without waiting for the configured delay; shutdown still
  leaves an uncancelled retry queued for recovery.
- Added a fake-adapter integration test that cancels a job during a 20-second retry delay and verifies
  the next queued job completes promptly. The API Release build and suite pass with zero warnings using
  approved loopback and journal rename access. Native NX cancellation remains unqualified.

### 2026-10-29 â€?Serialize job creation with cleanup

- Job creation and idempotent lookup now acquire the same striped job lock used by terminal cleanup,
  cancellation, and updates. Retention cannot remove a job directory concurrently with a submission
  or idempotency check for the same job ID.
- Added a gated-upload concurrency test proving cleanup waits for creation and does not remove the
  newly created active job. The API Release build and SDK-free integration suite pass with zero
  warnings using approved loopback and journal rename access.

### 2026-10-29 â€?Preserve workspaces with uncertain adapter termination

- Retention refuses to remove terminal jobs reporting `NX_ADAPTER_TERMINATION_UNCONFIRMED` or
  `NX_ADAPTER_TERMINATION_FAILED`, preserving their workspaces while an NX process may still exist.
  No automatic process-confirmation or cleanup override is provided yet.
- Replaced removable per-job semaphores with a fixed set of striped locks. This keeps locking bounded
  while preventing a waiter from using a discarded lock concurrently with a replacement lock.
- Added tests for both protected termination outcomes. The API Release build and SDK-free integration
  suite pass with zero warnings using approved loopback and journal rename access.

### 2026-10-29 â€?Cancellation recovery across restart

- Persisted cancellation during reconstruction or validation is finalized as cancelled on restart.
  Cancellation during adapter execution instead becomes non-retryable
  `NX_ADAPTER_TERMINATION_UNCONFIRMED`, because a restarted API cannot prove the old NX process exited.
  The recovery decision is journaled before the job is exposed and survives another restart.
- The same non-retryable unconfirmed-termination result applies to any restart during adapter
  execution, even without a cancellation request. The worker will not automatically overlap a
  potentially orphaned NX process; reconstruction and post-adapter validation can still be recovered.
- Added SDK-free restart tests for all three stages and repeated loading. The API Release build and
  integration suite pass with zero warnings using approved loopback and journal rename access.
- Orphan detection and cleanup for an actual NX process remain licensed-host qualification tasks.

### 2026-10-29 â€?Atomic cancellation and terminal state

- Cancellation is now serialized with job journal updates. A cancellation request checks and updates
  the current state under the job lock, then signals any active adapter. Terminal jobs reject late
  cancellation and later updates cannot overwrite terminal state.
- The processor rechecks queued state after registering for cancellation and handles cancellation that
  races with retry/failure scheduling. If adapter termination cannot be confirmed, the non-retryable
  termination failure remains reportable.
- Added store-level race-boundary tests and a live HTTP test cancelling a delayed fake adapter job.
  The API Release build and integration suite pass with zero warnings using approved loopback access.
  Licensed NX process-tree cancellation remains a host qualification requirement.

### 2026-10-29 â€?Reject overflowing physical evidence

- Length conversion now rejects non-finite inputs and results. Physical normalization validates body
  measurements and aggregate volume, area, mass, density, and center, preventing negative or overflowed
  values from becoming engineering evidence.
- SDK-free tests cover conversion and density overflow, invalid body mass, and aggregate overflow.
  The Core/Automation Release build and test suite pass with zero warnings; package rename tests ran
  outside the sandbox with approved access. NX measurement APIs remain unqualified.

### 2026-10-29 â€?Confirm adapter termination before retry

- Timeout and cancellation handling now waits up to five seconds for the adapter process to exit
  after process-tree termination. If termination cannot be confirmed, the worker reports a non-retryable
  `NX_ADAPTER_TERMINATION_FAILED` instead of starting a potentially overlapping NX attempt.
- The API Release build and SDK-free integration suite, including the delayed fake adapter and retry,
  pass with zero warnings using approved loopback and temporary-file rename access. The inability-to-kill
  branch is not directly exercised by the fake adapter.
- Native process-tree termination and descendant cleanup still require licensed-host qualification.

### 2026-10-29 â€?Journal update ordering

- Job state updates now publish the completed journal by same-directory rename before updating the
  in-memory record. A failed journal replacement no longer advances the in-memory state alone.
- Added a regression test that blocks journal replacement and verifies the in-memory state remains
  unchanged. The API Release build and integration suite pass with zero warnings using approved
  loopback and temporary-file rename access. Filesystem crash durability remains a host concern.

### 2026-10-29 â€?Recoverable job creation

- New uploads and journals are written in a unique worker-owned temporary directory, then promoted
  to the job directory only after both writes succeed. Failed creation cleans its temporary directory
  and leaves the job ID available for retry; an existing destination is not overwritten.
- Added a failing-upload regression and a subsequent successful retry using the same job ID. The API
  Release build and full SDK-free integration suite pass with zero warnings; the test uses approved
  outside-sandbox access for directory rename and loopback HTTP.
- Filesystem rename durability and native NX runtime qualification remain separate host concerns.

### 2026-10-29 â€?Restrict journal discovery

- Restart recovery now reads only direct GUID-named job directories, rejects linked directories and
  journal files, and verifies the directory ID against both the journal and its request. Nested package
  files named `job.json` cannot become worker journals.
- Added regression tests for a forged nested journal and a mismatched top-level journal. The API
  Release build and integration suite pass with zero warnings, with approved loopback access.

### 2026-10-29 â€?Queue recovery and job identity

- Recovery now enqueues concurrently with the bounded queue reader, avoiding a startup deadlock when
  more than 32 persisted jobs are queued. Retry attempts remain with the current job rather than
  enqueueing from the single consumer into a full queue.
- Job ID reuse now compares the complete submitted request, including root, source snapshot, output
  roles, configuration, and expiry; conflicting requests return the existing conflict response.
- Added tests for conflicting job reuse and 40 recovered jobs with a retrying timeout. The API
  Release build and integration suite pass with zero warnings; live loopback tests ran outside the
  sandbox with approved access. Real NX runtime behavior still requires host qualification.

### 2026-10-28 â€?Adapter timeout classification

- Adapter timeouts now report the existing `NX_ADAPTER_TIMEOUT` failure code, native-extraction stage,
  and retryable status instead of the generic processing-failure code. Cancellation remains separate.
- A delayed test-only adapter verifies the timeout classification through the job processor. The API
  Release build and SDK-free integration suite pass with zero warnings; loopback tests ran outside the
  sandbox with approved access. Native process-tree behavior still requires licensed-host qualification.

### 2026-10-28 â€?Adapter stream integration coverage

- Added fake-adapter jobs that emit a valid JSON result over 4,000 characters and a result exceeding
  the 1 MiB character limit. The API retains the complete valid warning and rejects the oversized
  result as invalid output, exercising the real child-process and job paths.
- Added a child-process test emitting 200,000 stderr characters to verify the bounded reader keeps
  draining the pipe and does not block successful processing.
- The API Release build and full SDK-free integration suite pass with zero warnings; the live HTTP
  portion ran outside the sandbox with approved loopback access. Native NX remains unqualified.

### 2026-10-28 â€?Live API submission coverage

- Added a temporary loopback API process test with a fake adapter. It verifies unqualified capability
  reporting, HTTP 400 responses for missing CAD system, source, hash, and root path, and HTTP 202 for
  a valid multipart submission.
- The API Release build and SDK-free integration suite pass with zero warnings. Loopback access was
  denied by the sandbox, so the suite was run with approved outside-sandbox access. This does not
  exercise Siemens NX or establish native licensing or production qualification.

### 2026-10-28 â€?Bounded adapter streams

- Adapter stdout and stderr are drained with bounded in-memory storage. Stdout accepts up to 1 MiB of
  characters for the JSON contract; oversized results fail explicitly rather than silently truncating
  valid JSON at 4,000 characters. Stderr remains bounded to 4,000 characters for diagnostics.
- Added SDK-free checks for truncation and intact results larger than 4,000 characters. The API Release
  build and integration suite pass with zero warnings. Syslog and diagnostic-file limits remain open,
  as does live multipart HTTP coverage.

### 2026-10-28 â€?Testable submission validation

- Extracted submission contract validation into a shared API validator used by the actual endpoint.
  Added SDK-free checks for valid input, missing CAD system, source, hash and root path, and traversal.
- The API Release build and integration suite pass with zero warnings. The validation logic is tested
  directly; live multipart HTTP validation remains an open coverage gap.

### 2026-10-28 â€?Malformed submission handling

- Submission validation now handles missing CAD system, source object, source hash, and root path
  without null dereferences, returning the existing bad-request responses instead of a server error.
- The API Release build and SDK-free integration suite pass with zero warnings. The malformed HTTP
  cases were not exercised through a live HTTP endpoint and remain a test-coverage gap.

### 2026-10-28 â€?Conservative native capability reporting

- The API no longer advertises unqualified assembly, drawing, STEP, or Parasolid native capability.
  Before host qualification it reports no native document kinds or processing capabilities; after the
  explicit qualification setting it reports only simple-part metadata and preview navigation.
- The accepted job contract remains unchanged for development and future qualified implementations.
  Capability advertisement must be extended only when the corresponding host and feature are qualified.
- Added SDK-free assertions for both qualification settings; the API Release build and integration
  suite pass with zero warnings. The qualification flag itself remains a host-operator assertion.

### 2026-10-28 â€?Native snapshot declaration validation

- The API now requires exactly one native-snapshot declaration matching the requested snapshot path,
  JSON media type, and nonempty source/generator provenance before normalizing the snapshot. Missing
  output or warning collections are rejected as invalid adapter results.
- Added SDK-free API cases for omitted snapshot declarations, incorrect paths and media types, and
  missing provenance. The API Release build and integration suite pass with zero warnings.
- These checks validate the adapter contract and evidence labels; they do not authenticate the adapter
  or replace licensed NXOpen qualification.

### 2026-10-28 â€?Workspace link checks

- Added a shared workspace path guard that rejects existing filesystem links in path components.
  Adapter request validation applies it to source, snapshot, and output paths; the API checks the
  snapshot and derived outputs before reading them.
- SDK-free tests cover regular paths, paths outside the workspace, linked files, and linked ancestor
  directories. Core and API Release builds and test suites pass with zero warnings. Link creation and
  package rename tests ran outside the sandbox; the test reports a skip if Windows denies link creation.
- This is a point-in-time check, not an atomic defence against concurrent path replacement or hard
  links. Strong isolation and licensed-host qualification remain open.

### 2026-10-28 â€?API derived-output boundary

- Reject duplicate, invalid, or unrequested adapter roles and require derived output paths to be
  inside the configured adapter output directory. Format validation now applies regardless of role
  casing, so uppercase STEP cannot bypass the STEP checks.
- Added SDK-free API integration cases for duplicate roles, a source-file output path, an unrequested
  output, and an invalid uppercase STEP. The Release build and API test suite pass with zero warnings.
- Path checks are lexical and do not yet establish protection against filesystem links introduced by
  a compromised adapter; native-host isolation and qualification remain open.

### 2026-10-28 â€?Validate exporter response roles

- Each derived-export request must return exactly one matching semantic output role. Empty, duplicate,
  and mismatched responses now produce a scoped `NX_EXPORT_INVALID_RESULT` partial result while
  retaining the native snapshot and allowing other requested exports to continue.
- Added SDK-free regression tests for all three invalid response forms. Core/Automation and API
  Release builds and test suites pass with zero warnings; Core tests ran outside the sandbox for the
  existing Windows package rename test. Native NXOpen execution remains unqualified.

### 2026-10-28 â€?Independent derived exports

- The shared extraction service now requests each distinct derived output separately, retaining
  successful outputs and scoped warnings when another exporter fails. Cancellation still propagates;
  the API continues to fail missing required outputs and mark missing preferred outputs partial.
- Added an SDK-free mixed-export regression with unavailable GLB followed by successful STEP. Core
  and API Release builds and tests pass with zero warnings; Core tests require the approved unsandboxed
  run for the existing Windows package rename test. The conditional NX exporter remains unqualified.

### 2026-10-28 â€?API source isolation regression

- Added an end-to-end SDK-free API job using a ZIP with source files named like the adapter request,
  native snapshot, and STEP output. The test confirms processing succeeds and all staged source bytes
  remain unchanged after the fake adapter runs.
- The API test Release build and suite pass with zero warnings. This covers the legacy ZIP path; actual
  NX loading and dependency resolution remain subject to licensed-host qualification.

### 2026-10-28 â€?Separate staged source and adapter outputs

- The API now reconstructs uploaded source files under a dedicated `workspace/source` directory;
  adapter requests, snapshots, and exports live outside that source tree. A package entry named like
  an adapter control file can no longer be overwritten by normal API processing.
- Adapter request validation rejects an existing snapshot target, a nonempty output directory, and
  output directories containing the root or snapshot. Added tests for dependency-directory and
  snapshot collisions, and verified the SDK-free Core and API Release builds and test suites.
- Core tests were run outside the sandbox because package rename tests require Windows filesystem
  operations denied by its temporary-directory policy. Native NXOpen behavior remains unqualified.

### 2026-10-28 â€?Extraction result correctness

- Corrected conditional native simple-part snapshot constructor arguments so physical evidence is
  assigned to the physical field instead of a text identity field. Native compilation remains pending.
- Made adapter output-role selection case-insensitive, matching request validation, and preserve an
  adapter's partial status even when it supplies no warning text.
- Extended the SDK-free API integration test with uppercase STEP and a warning-free partial adapter
  result. The API test Release build and suite pass with zero warnings. This does not compile or run
  the conditional NXOpen source.

### 2026-10-28 â€?Package output promotion

- Replaced the final overwrite-copy with a same-directory rename after the ZIP and manifest are fully
  closed. Validation failures leave an existing destination untouched; successful builds replace it.
- Added tests for preservation after an input-limit failure and successful replacement of an existing
  output. The SDK-free Release build passed with zero warnings; the test suite passed outside the
  sandbox because its Windows filesystem policy denied file renames within the temporary test directory.
- Rename guarantees depend on the destination filesystem; this does not claim durability across a
  sudden power failure or protect concurrent writers targeting the same output path.

### 2026-10-28 â€?Hash archived source bytes

- Package creation now hashes and counts each source while streaming the same bytes into its ZIP entry,
  and enforces the total size limit during that stream. The manifest therefore describes the archived
  bytes even if a source changes between the initial size check and the archive read.
- Verified the SDK-free Core/Automation Release build and test suite, including manifest reconstruction,
  tampering detection, and package size limits. The build completed with zero warnings.
- This does not guarantee a consistent point-in-time snapshot if another process modifies a source
  during its read; native preprocessing still requires a controlled source workspace.

### 2026-10-28 â€?Protect package source files

- Reject a package output path that resolves to the root or any declared dependency before creating
  the archive. Added regression tests covering both collisions and verifying source bytes remain intact.
- The SDK-free Core/Automation Release build and tests pass with zero warnings. Path comparison
  protects normalized path names; hard-link or other filesystem aliases are not resolved by this check.

### 2026-10-28 â€?Isolated package reconstruction

- Extract and validate archives in a uniquely named staging directory before copying validated files
  into the job workspace. Reject non-empty or directly linked destination directories and never
  overwrite existing files. Invalid archive contents are removed with the staging directory.
- Added regression tests proving tampered packages leave no extracted files and pre-existing destination
  content remains unchanged. Core/Automation and API Release builds and SDK-free tests pass with zero
  warnings. A filesystem failure during final copying can still leave a partial workspace; the API
  resets its job workspace before retrying and does not run the adapter after such a failure.

### 2026-10-28 â€?Package reconstruction integrity

- Reconstruction now verifies a present package manifest against the declared root, extracted file
  inventory, root/supporting roles, sizes, SHA-256 hashes, reference endpoints, and discovery evidence.
  Packages without a manifest retain the existing root-document ZIP behavior and cannot provide this
  manifest-based integrity evidence.
- Added regression tests for a modified packaged dependency and a conflicting requested root; the
  existing valid and legacy archive fixtures still pass.
- Core/Automation and API SDK-free Release builds and tests pass with zero warnings. Manifest hashes
  provide integrity checking, not authentication of the package producer.

### 2026-10-28 â€?Dependency evidence boundary

- The preprocessor now rejects an analyzer that substitutes a different root document. Resolved
  reference edges must connect packaged logical paths, and missing references must identify a
  packaged referring document and retain their reference text.
- Explicit dependency lists cannot claim complete native discovery. Complete discovery may still
  report missing references: completeness describes discovery, not successful resolution.
- Added SDK-free regression tests for root substitution, invalid edges, missing-reference provenance,
  and the distinction between complete discovery and missing dependencies. The Core/Automation
  Release build and test suite pass with zero warnings.
- Actual NXOpen reference discovery and licensed-host qualification remain pending.

### 2026-10-28 â€?Honest preview navigation

- Removed speculative render occurrence IDs from NX preview navigation: occurrence IDs alone do not
  establish a mapping to exported geometry. Hierarchy and visibility remain available as navigation.
- Validate the occurrence graph when building previews and choose a deterministic synthetic root ID
  that cannot collide with an actual occurrence ID.
- Added coverage for root collisions, nested hierarchy, missing parents, and absent unverified bindings.
  Core/Automation and API Release builds and SDK-free tests pass with zero warnings.
- Verified node binding and component selection remain open until a qualified exporter provides
  durable identifiers or a verified one-to-one mapping.

### 2026-10-28 â€?Correct subassembly summary

- Corrected `subassembly_count` to count unsuppressed occurrences explicitly identified as
  `subassembly`, regardless of their depth. Nested parts no longer inflate the count and root-level
  subassemblies are included. Occurrences with an unknown document kind are not guessed.
- Added a regression test combining a root subassembly, a nested part, and a suppressed subassembly.
  The SDK-free Core/Automation Release build and tests pass, including the existing metadata goldens.
- Native document-kind detection and completeness qualification remain pending on an NX host.

### 2026-10-28 â€?Shared assembly transform boundary

- Added SDK-free conversion from native 3Ã—3 rotation plus translation evidence into the worker's
  row-major homogeneous 4Ã—4 convention, with translation normalized from NX source units to millimeters.
- Added deterministic parent/local matrix composition for nested occurrences and rejected incomplete,
  non-finite, or non-affine transform evidence.
- Added tests for imperial translation, negative coordinates, rotated-parent nesting, and malformed
  native matrices.
- Confirmed the repository contract says PartMetadata is searchable extraction evidence, not the
  authoritative BOM. Repeated placements therefore remain separate occurrence rows with their own
  transforms; quantity aggregation is intentionally deferred to existing server BOM services.
- Verified warning-free Release builds for the Adapter and both SDK-free test projects; all Core,
  Automation, and API tests pass. Mapping the selected NX release's matrix fields remains a native-host
  qualification task.

### 2026-10-28 â€?Shared assembly occurrence graph

- Added an SDK-free assembly graph boundary that accepts occurrence evidence plus native sibling order,
  validates identity, prototype identity, parent references, finite 4Ã—4 transforms, load-state evidence,
  package-relative prototype paths, and acyclic hierarchy, then emits deterministic parent-first order.
- Reused the graph validator from metadata normalization so recorded snapshots and the future NXOpen
  traversal cannot silently diverge on assembly integrity rules.
- Added tests with out-of-order native evidence, nested missing components, repeated placements of one
  prototype, arrangement/reference-set context, stable sibling order, and invalid native order.
- Verified warning-free Release builds for the SDK-free Adapter, Core/Automation tests, and API tests.
  Native component traversal and NX-specific occurrence identifiers remain pending on the licensed host.

### 2026-10-28 â€?Shared neutral-artifact validation

- Added an SDK-free Core validator for STEP files. It requires the `.step`/`.stp` extension, exact
  ISO-10303-21 exchange-file header, HEADER and DATA sections within a bounded inspection window,
  and the closing exchange-file marker near the end of the file.
- Reused the same validator before the conditional NXOpen exporter promotes its temporary output and
  before the API accepts a STEP representation for publication, removing divergent weak checks.
- The API now rejects adapter outputs whose declared media type does not match their semantic role.
  Derived STEP, Parasolid, GLB, and drawing-PDF outputs must include non-empty `source_role` and
  `generator` provenance before they can enter the terminal manifest.
- Updated the fake adapter to emit a structurally valid minimal STEP envelope and added tests for valid,
  truncated, and provenance-free representations.
- Verified warning-free Release builds for the Adapter and both SDK-free test projects; all Core,
  Automation, and API tests pass. Native translator execution remains pending on a licensed NX host.

### 2026-10-28 â€?Conditional STEP AP242 export boundary

- Extended the shared adapter output contract and API terminal manifest with per-output provenance.
  Native snapshots, Core-derived metadata/previews, and neutral geometry can now retain distinct
  source-role and generator evidence.
- Changed the shared extraction service so a derived-export failure no longer discards a successfully
  captured native snapshot. The adapter returns `partial` with the snapshot and a scoped export error;
  the API still enforces required versus preferred output roles before publication readiness.
- Added a conditional NXOpen simple-part AP242 exporter. It reopens only the staged root, disables
  component loading and external references, rejects assemblies, requests precise geometry plus
  validation data, writes through a temporary file, validates the STEP envelope, atomically promotes
  the output, closes without saving, and restores the prior load option.
- Added SDK-free coverage for partial export failure and end-to-end provenance persistence through the
  fake adapter. Verified warning-free Release builds plus the Core/Automation and API test executables.
- The NXOpen branch could not be compiled or run on this machine. The precise `StepCreator` API surface,
  AP242 output, license acquisition, translator behavior, source immutability, and cleanup still require
  qualification on the selected licensed NX release, so the native qualification gate remains open.

### 2026-10-28 â€?Explicit body material provenance

- Added SDK-free material resolution that trims and compares explicit body assignments
  case-insensitively while retaining the source spelling.
- Part-level material is emitted only when every body has the same non-empty assignment. Conflicting
  or incomplete assignments remain body-scoped and produce actionable warnings instead of a guessed
  part material.
- Extended the conditional NXOpen reader to inspect the native body `Material` assignment attribute;
  loaded-but-unused library materials and arbitrary part attributes are not treated as assignments.
- Added uniform, conflicting, and incomplete material tests and re-ran the Adapter build,
  Core/Automation tests, and complete API tests.
- Native material API behavior remains subject to compilation and fixture qualification on the
  selected NX release; the corresponding Phase 4 native gate remains unchecked.

### 2026-10-28 â€?Conservative solid-body physical properties

- Added SDK-free physical normalization for explicitly metric volume, surface area, mass, density,
  and center-of-mass evidence, rejecting negative and non-finite native values.
- Added conservative multi-body aggregation: volume, area, mass, density, and center are emitted only
  when every solid body measured successfully. Partial and sheet-only results keep bounds without
  claiming complete solid totals.
- Extended the conditional NXOpen backend to measure each solid body independently using explicit
  square-millimeter, cubic-millimeter, kilogram, millimeter, and newton units. Per-body failures add
  scoped warnings and do not remove body/topology evidence.
- Material remains unset because no qualified material assignment source has been selected.
- Verified the SDK-free Adapter build, physical normalization tests, Core/Automation tests, and full
  API tests. Native measurement compilation and numerical qualification remain pending on the
  licensed NX host.

### 2026-10-28 â€?Body, topology, and bounds extraction source

- Added strict shared length conversion for millimeter and inch NX evidence, including finite-value,
  min/max ordering, negative-coordinate, and multi-body enclosure validation.
- Extended the conditional NXOpen part backend to enumerate solid and sheet bodies, unique faces and
  edges, edge endpoints, blank/layer visibility, and per-body native bounds. Part bounds enclose all
  extracted bodies and are normalized to millimeters before entering the snapshot contract.
- Kept volume, area, mass, density, center of mass, and material absent rather than inferred. The
  complete body/topology collection remains field-scoped if NX cannot provide it.
- Verified the SDK-free Adapter build, conversion tests, Core/Automation tests, and complete API
  processor tests. The native source still requires compilation and qualification on the selected
  licensed NX release, so its Phase 4 qualification item remains unchecked.

### 2026-10-28 â€?Simple-part attributes, expressions, and features

- Extended the conditional simple-part backend to read non-unset typed part attributes, numeric
  expressions with formulas and units, and feature journal identifiers, names, types, and suppression
  state into the existing snapshot contract.
- Added shared `NxEvidenceCapture.Optional` behavior so an unavailable optional NX collection adds a
  field-scoped warning and falls back to an empty collection without discarding other native evidence.
- Added an SDK-free failure-isolation test and re-ran the Core/Automation and complete API tests.
- The default Adapter build remains warning-free and truthful without NX. The native reader branch
  remains uncompiled and unqualified on this machine, so the Phase 4 native extraction items remain
  unchecked until they pass on the selected licensed NX release.

### 2026-10-28 â€?Conditional NXOpen simple-part backend

- Added an Adapter-only `NxOpenSimplePartBackend`, compiled only when both Siemens managed
  assemblies are supplied through `NxOpenDirectory` or `MODELRYX_NXOPEN_DIR`.
- Added a separate `MODELRYX_NX_NATIVE_ENABLED=true` development gate. Merely finding DLLs does
  not enable processing, and an adapter built without NXOpen reports
  `ADAPTER_BUILT_WITHOUT_NXOPEN` even if DLLs appear later at runtime.
- The first native increment opens only the workspace root, captures source identity, units,
  work/display part, and load warnings, and closes without saving. It disables component loading
  before open, rejects assemblies, and restores the prior host load option in `finally` so NX cannot
  resolve assembly prototypes through host-global paths during this part-only step.
- Optional translators remain disabled and requested derived outputs fail explicitly. Detailed
  attributes, expressions, features, physical properties, assemblies, drawings, and exports remain
  future qualified increments.
- Verified the SDK-free Adapter Release build, truthful no-NX probe, and complete API tests. The
  conditional NXOpen branch could not be compiled or run because this machine has no Siemens
  assemblies, installation, or license; none of the licensed-host Phase 3 gates are marked complete.

### 2026-10-28 â€?Common preprocessor and extractor orchestration

- Added SDK-free `Modelryx.NX.Automation` contracts and services shared by the Preprocessor,
  production Adapter, and test-only fake backend. NXOpen remains isolated to the future Adapter
  backend implementation.
- Routed explicit packaging through `INxDependencyAnalyzer`; analyzer discovery mode, completeness,
  resolved references, missing references, and warnings now flow into the package manifest.
- Added `INxExtractionBackend` plus an extraction service that validates workspace-contained
  requests, persists and validates the raw snapshot, then invokes optional exports. The production
  adapter uses a truthful unavailable backend until licensed NX integration exists.
- Refactored the fake adapter onto the shared extraction service and added a test proving the raw
  snapshot is written before the exporter runs.
- Verified warning-free Release builds for Automation, Preprocessor, Adapter, and FakeAdapter, plus
  the SDK-free Core/Automation tests and full API processor tests. Serial MSBuild remains necessary
  in this environment because parallel evaluation can exit without diagnostics.
- Native NX startup, licensing, extraction, export, and reference discovery remain pending and are
  not advertised as available.

### 2026-10-28 â€?Phase 8 completed with SDK-free end-to-end test

- Added `Modelryx.NX.FakeAdapter` under `nx_worker/tests` only. It emits a recorded-style part
  snapshot and minimal STEP file and is never included in production capability reporting.
- Extended the API test to run the real queue and processor through upload verification, workspace
  staging, adapter request/result contracts, Core normalization, STEP validation, output hashing,
  terminal manifest persistence, and `ready_to_publish` state.
- Verified all required semantic roles (`native-snapshot`, `part-metadata`, `model-preview`, and
  `step`) plus non-empty sizes and SHA-256 hashes.
- Phase 8 is complete at the SDK-free contract level. Licensed NX behavior and production readiness
  remain gated by Phases 3â€? and 10; server `.prt` routing remains disabled.

### 2026-10-28 â€?Phase 8 retries, retention, and metrics

- Added bounded retry attempts and delay for retryable adapter/infrastructure failures while keeping
  source, contract, and output-validation failures terminal.
- Added a retention service that removes only terminal jobs older than the configured threshold.
  Cleanup validates the exact GUID directory under `Worker:DataDirectory` and refuses active jobs.
- Added Prometheus-style metrics for submissions, duplicates, retries, cleanup, queue depth, active
  jobs, oldest queued age, job states, and failure codes.
- Added SDK-free API tests for idempotent creation, persisted failure state, metric rendering,
  terminal-directory cleanup, and active-job preservation.
- Verified the API release build, the Core SDK-free tests, and the API test executable. The API test
  project required a serial MSBuild invocation in this environment because parallel project
  evaluation exited without a diagnostic.

### 2026-10-28 â€?Phase 8 terminal output boundary

- Added versioned terminal job results with adapter/NX provenance, source hash, output hashes and
  sizes, warnings, configuration context, diagnostics, and role-based download URLs.
- A successful adapter result must match the job identity and contract, and every returned path must
  remain inside the unique workspace. Unknown roles and traversal are rejected.
- Raw snapshots are normalized through the SDK-free Core into `part-metadata.json` and
  `model-preview.json`. JSON, STEP, GLB, PDF, Parasolid, non-empty files, required roles, and
  preferred-role partial results are validated before terminal success.
- Added persisted `result-manifest.json`, `ready_to_publish`/`partial` terminal states, and downloads
  restricted to known semantic roles and filenames.
- Verified the API release build and SDK-free Core tests. The current adapter still cannot return
  success, so native end-to-end qualification remains pending.

### 2026-10-28 â€?Phase 8 processor foundation

- Added a bounded 32-job queue with a single reader, restart recovery for interrupted jobs, and
  persisted processing stages.
- Added upload size/SHA-256 verification and safe staging of raw `.prt` uploads or bounded root
  document packages into unique job workspaces.
- Added versioned adapter-request generation, disposable process launch, timeout, cancellation,
  process-tree termination, and 4,000-character stdout/stderr diagnostic bounds.
- Added terminal propagation of structured adapter failures such as `NX_NOT_INSTALLED`, plus a
  cancellation endpoint and explicit expired/recovered states.
- Processing remains disabled by default. Development use requires both `ProcessingEnabled` and
  `AllowUnqualifiedAdapter`; `/ready` still requires `NativeProcessingQualified`. A successful
  adapter response is intentionally rejected until native outputs and terminal manifests are
  validated.
- Verified the API release build and existing SDK-free Core tests.

### 2026-10-28 â€?Phase 3 adapter boundary scaffold

- Added the isolated `Modelryx.NX.Adapter` executable. It is the only NX worker project permitted
  to reference `NXOpen.dll` and `NXOpen.UF.dll`; references are resolved conditionally from the
  `NxOpenDirectory` build property or `MODELRYX_NXOPEN_DIR`.
- Added versioned adapter request/result, output, error, and probe contracts in the SDK-free Core.
- Added request validation that requires read-only operation, supported output roles, an existing
  `.prt` root, and root/snapshot/output paths contained within the unique job workspace.
- Added a truthful `--probe` command. On the current machine it reports `NOT_INSTALLED`, license
  `UNVERIFIED`, and native processing unavailable. The adapter refuses extraction even if assemblies
  are merely present, until NX startup, licensing, and native extraction are implemented and
  qualified.
- Verified request-boundary tests and a warning-free Adapter release build. No supported NX release
  has been selected because there is no licensed qualification host yet.

### 2026-10-28 â€?Phase 2 SDK-free package hardening

- Moved explicit dependency packaging into the SDK-free Core so it is independently testable and
  reused by the Preprocessor CLI.
- Added embedded `modelryx.nx-package` v1 manifests with root/supporting roles, logical paths,
  streaming SHA-256 hashes, sizes, reference and missing-reference collections, discovery mode, and
  an explicit incomplete-discovery flag.
- Added `--max-files` and `--max-bytes` CLI limits and off-path archive construction.
- Added tests for manifest reconstruction, count and byte limits, external filename collisions,
  traversal, drive-qualified archive paths, expanded-size limits, and malformed archives.
- Verified the SDK-free test executable and an end-to-end Preprocessor CLI smoke package. Native
  reference discovery remains pending until the licensed NXOpen adapter exists.

### 2026-10-28 â€?Phase 1 completed

- Added typed NX attributes, topology and body evidence, PMI, drawing entities, title-block
  attributes, component physical evidence, and component document-kind evidence to the SDK-free
  snapshot contract.
- Added validation for missing occurrence parents, self-parenting, hierarchy cycles, unsafe
  prototype paths, negative topology counts, and invalid drawing page numbers.
- Added checked-in part, comprehensive assembly, and multi-sheet drawing fixtures plus normalized
  metadata goldens. The assembly fixture covers repeated prototypes, nesting, missing and suppressed
  occurrences, two arrangements, two reference sets, and negative coordinates.
- Added deterministic golden comparison with `source.extracted_at` excluded.
- Verified SDK-free tests, release builds for CLI, Preprocessor, and API, and all three goldens with
  both the authoritative Modelryx JSON schema and engineering validator.

### 2026-10-28 â€?SDK-free worker start

- Added Core snapshot models, metadata normalization, preview manifest generation, package
  reconstruction, offline pipeline, CLI, synthetic fixture, and SDK-free tests.
- Verified the Core test executable, release build, Modelryx metadata schema, and engineering
  validator.
- Added the explicit-dependency Preprocessor and standalone API scaffold.
- Verified Preprocessor and API release builds. The API starts, but native processing remains
  intentionally unavailable because the NXOpen adapter and job processor do not yet exist.


## 2026-12-03 - AutoCAD/Inventor worker parity

Implementation follows the reviewed priority order. Production qualification flags remain disabled.

- [x] Add separately qualified production assembly-bundle GLB routing and capability advertisement.
- [x] Persist actual NX license evidence, invalidate stale/changed/failed requirements, and refresh it
  with a bounded disposable native probe sharing the extraction execution gate.
- [x] Retain native component quantity type/value/unit, as-required text, non-geometric state and
  family criteria; add explicitly occurrence-derived structured/parts-only evidence.
- [x] Implement drawing/master-model/interpart dependency discovery and exact isolated reopen checks.
- [x] Implement qualified public STEP advertisement and whole-assembly STEP export.
- [x] Implement native point/curve GLB export in meters through the existing GLB publication role.
- [x] Implement bounded related-drawing PDF bundles and manifest failure reporting.
- [x] Preserve per-occurrence colors while sharing prototype STEP geometry.
- [x] Implement saved/exploded-view image bundle export and the generic saved-views-v1 server contract.
- [x] Verify saved-view image rendering and automatic graphical startup on the installed NX2506 host.
  Seven native cameras and API artifact publication passed; production advertising stays off.
- [x] Verify a generated two-placement native exploded assembly and its API/server bundle validation.
- [ ] Qualify complex exploded views and the graphical deployment account against broader production corpora.
- [ ] Qualify specialized native reference/substitute/family policies, full real-converter production
  assembly routing, and broader production corpora. These are not certified by SDK-free fixtures.

Verification: SDK-free core/API regressions passed; NX2506 native adapter/preprocessor builds passed.
Native toycar export retained eight placements, three shared STEP prototypes, BOM and color evidence.
Metric/inch reference-only GLBs and a related drawing PDF were exported from generated sources.
Focused dependency-free checks exercised the actual server saved-view bundle policy and invalid
PNG/inventory/contract rejection. The full server pytest suite was unavailable (pytest is absent).
See README for the new qualification flags and tests/Invoke-NxParitySmoke.ps1 for native checks.

## 2026-12-04 - Automatic graphical worker transport

- Implemented a job-owned graphical NX process using USER_STARTUP and Startup(), with only Modelryx
  assemblies staged beside the extension. Installed NX bindings are resolved in the NX process.
- Graphical processing uses the existing native execution gate, timeout/cancellation controls,
  isolated diagnostics and atomic result file; owned process termination precedes publication.
- Saved-view advertising requires independent graphical and saved-view qualification flags.
  Default production flags remain disabled. Interactive desktop account qualification is required.
- Installed NX2506 exported all seven native saved views automatically with zero export failures.
  The source hash stayed unchanged; the isometric PNG was visually inspected. The generated fixture
  prepares its cameras before hashing; the exporter retains the source's actual saved cameras.
- Real native artifacts passed API normalization, required-output and digest validation. Core/API
  regressions and focused actual-server bundle contract checks passed. Broader exploded-view and
  production-corpus qualification remain open.
- Evidence: artifacts/saved-view-graphical-28136e93e84d49659ac3f05ff0786ff8/.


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
