# Siemens NX worker design

**Status:** The SDK-free core, conditional NX/Open adapter, standalone API service, package
preprocessor, and administrator-visible remote endpoint probe are implemented in this checkout.
Production routing for `.prt` files requires a qualified, licensed worker.

This document specializes the Modelryx server repository's `docs/workers/new-cad-worker-guide.md`
for Siemens NX. Translator and automation availability depend on the licensed installation.

## Current operational boundary

Register a qualified NX endpoint under **Administrator → External CAD Workers**. For a
URL-only deployment, the Modelryx server can discover worker capabilities from
`MODELRYX_CAD_WORKER_URL`. The worker exposes public `/health` and `/ready` probes and
authenticates `/api/v1/capabilities` with the worker key (`Worker__ApiKey`). Capabilities include
`cadVersion`, the NX release the last license probe or job reported (kept in
`worker-data/nx-version.json`), which Modelryx shows in CAD server availability.

Use `scripts/Test-NxWorkerEndpoint.ps1` for a read-only check from a host that can reach
the worker. A successful probe establishes connectivity and capability reporting.
Production routing still requires a qualified worker.

## Intended scope

The first supported native documents should be:

- `.prt` parts and assemblies, distinguished after opening the file;
- NX drawings stored in `.prt` files;
- package uploads containing a declared root `.prt` and its referenced parts.

The worker supplies Modelryx PartMetadata, navigation and native occurrence evidence. The server owns
artifact publication and managed BOM records. NX-specific facts remain available in the raw snapshot
or in mapped configuration fields.

## Recommended architecture

Use a Windows worker host with a tested NX release and the required NX/Open and translator
licenses. Keep these processes separate:

1. `nx_worker` exposes the standalone capability/job API, reconstructs packages, validates paths,
   and serves verified role-based results.
2. `nx_adapter` runs as a disposable child under an NX-supported automation context. It alone
   imports NX/Open APIs and opens native documents.
3. SDK-free normalization converts `nx.snapshot.json` into `part-metadata.json` and the generic
   occurrence/BOM publication request.
4. The shared STEP-to-GLB worker is the fallback preview converter.

Do not load NX/Open into the long-running service process. A hung session, translator, dialog, or
license wait must be terminable without losing the API host. Use one native job per NX process until
concurrency and license behavior have been qualified.

## Direct GLB: preferred, but capability-gated

NX Extended Reality supports glTF and GLB export, geometry compression, assembly hierarchy,
arrangements, exploded states, cameras, decals, and visual materials. Siemens presents Extended
Reality as a license/package-dependent product capability, so its presence must be probed on the
actual worker host.

Enable preferred part GLB after all of the following pass on the production host:

- the installed NX version exposes the exporter to the chosen unattended automation mechanism;
- the worker account can acquire the required license without an interactive prompt;
- export preserves assembly hierarchy and stable node-to-occurrence binding;
- units, transforms, handedness, materials, and compression load correctly in the Modelryx viewer;
- deterministic settings can be applied without changing the source document.

Treat this as a startup capability probe, for example `native_glb`, rather than a hard requirement.
Record the NX release, exporter settings, license feature, and adapter version in Artifact
provenance. If the probe fails, export STEP or Parasolid and use the shared converter. Never report
the whole metadata job as failed only because the optional direct preview path is unavailable.

The adapter should prefer a `.glb` over a `.gltf` plus sidecar resources because a single binary
Artifact is easier to transfer and retain immutably.

## Extraction contract

Write `nx.snapshot.json` before normalization. Capture, where available:

- NX release, part units, part type, owning/application module, and active reference set;
- part attributes, expressions, material, mass properties, bounds, bodies, and feature summaries;
- assembly component occurrence identity, prototype identity, parent occurrence, instance name,
  loaded state, suppression state, reference set, arrangement, and 4x4 transform;
- prototype package-relative path and any unresolved, substituted, or partially loaded reference;
- drawing sheets, sizes, views, title-block attributes, dimensions, annotations, and PMI summaries;
- active part, displayed part, work part, and configuration/arrangement context used for extraction;
- field-scoped warnings for unavailable optional values.

NX distinguishes an assembly occurrence from its prototype part. Keep both identities. The same
prototype may be placed repeatedly with different transforms, names, suppression, or arrangement
state.

## Assembly and BOM semantics

Traverse the native component assembly from the declared root. Publish one occurrence for each
placement and retain the ordered parent-child hierarchy. Quantities are per parent; do not flatten
recursive totals in the worker.

Use this identity priority:

1. durable NX occurrence or instance identity when NX exposes one that survives save/reopen;
2. prototype identity plus parent occurrence and stable instance data;
3. package-relative prototype path plus arrangement/reference-set identity;
4. component Item identity or part-number/revision attributes;
5. an explicitly low-confidence heuristic used only by comparison.

Test Teamcenter-managed identifiers separately from native file-system paths. Never persist a
worker staging path as identity. Missing or unloaded prototypes must remain visible as unresolved
occurrences with diagnostics.

NX reference sets, arrangements, suppression, and promoted/deformed or other specialized component
forms can change visible structure. Preserve their native values in the snapshot before deciding
how they map to generic `included`, `excluded`, `reference`, or unresolved semantics. Publish each
generated subassembly revision with its own BOM so recursive Modelryx comparison and where-used
remain generic.

## Geometry strategy

Use the following order:

1. qualified native GLB for browser preview;
2. native STEP AP242/AP214 or Parasolid export followed by the shared converter;
3. per-prototype geometry plus occurrence transforms when a monolithic export loses hierarchy;
4. metadata-only partial success when geometry export is unavailable but the document is readable.

For component selection, emit an occurrence-to-GLB-node binding manifest. Accept a binding only
when it is based on a durable exporter identifier or a verified one-to-one mapping. Repeated display
names are not sufficient. When direct GLB preserves hierarchy but renames nodes, retain the mapping
evidence in the raw snapshot or manifest.

The assembly preview implementation prefers component STEP bundles with explicit occurrence
bindings. `Worker:AssemblyStepGlbEnabled` enables a whole-assembly STEP backup for cases such as
promoted geometry or a converter that cannot process component bundles. Production also requires
`AssemblyStepGlbQualified`, `AssemblyStepExportQualified` and assembly/native qualification. Whole-model
STEP is bound only to the native assembly root; component labels or mesh order never establish
child identities. The native navigation tree remains available, with a warning that component
selection is unavailable. Both attempts share the job deadline, and a failed candidate GLB is deleted
before the next attempt. Missing required component geometry still fails publication.

## Drawing strategy

Export NX drawing sheets to PDF when the installed license supports it, while extracting sheet and
view metadata through NX/Open. Do not infer engineering dimensions from PDF pixels. A PDF failure
may be a partial representation failure if normalized drawing metadata was extracted successfully.

## Package and load policy

Follow the source contract in the Modelryx server's worker guide. Reconstruct safe relative paths
in a unique workspace. Open the temporary root read-only and direct NX reference resolution
only to that workspace. Do not search arbitrary host directories, user profiles, or production
Teamcenter caches to make a broken upload appear complete.

Define and test two operating modes explicitly:

- **native file mode:** the upload contains the root and dependencies;
- **managed mode:** a future connector resolves a pinned Teamcenter dataset/version before the
  native adapter starts.

Do not silently combine the modes.

## Failure and cleanup policy

Classify NX startup/license acquisition, document load, missing reference, NX/Open extraction,
direct GLB translation, neutral translation, drawing export, normalization, and publication as
separate stages. Bound NX syslog and adapter output before returning diagnostics.

On timeout, terminate the disposable NX session and retain the failed workspace according to the
worker policy. Restore application-global preferences in `finally` blocks and never save the
authoritative source.

## Qualification fixtures

Before enabling routing for `.prt`, qualify:

- one parametric part with expressions, attributes, material, and known mass properties;
- a nested assembly with repeated prototypes and nontrivial transforms;
- two arrangements and at least two reference-set choices;
- suppressed, unloaded, and missing components;
- a portable relative-reference package;
- a multi-sheet drawing with PMI and title-block attributes;
- direct GLB with hierarchy, materials, negative coordinates, and repeated components;
- the same model through neutral export to compare bounds and component count;
- a renamed/moved prototype revision for row matching;
- a Teamcenter-managed sample only when managed mode is in scope.

## Delivery gates

1. Build SDK-free snapshot models, normalizer tests, and recorded goldens.
2. Prove NX/Open read-only extraction for a part and assembly.
3. Run a native GLB automation spike and record the exact license/API result.
4. Implement the GLB path only if the spike is unattended and deterministic.
5. Implement neutral and component-bundle fallback regardless of the GLB result.
6. Publish nested generic BOMs and pass the cross-CAD comparison/where-used suite.
7. Qualify drawings, missing references, cancellation, timeouts, cleanup, and stale-runtime checks.
8. Pin the supported NX release and repeat native qualification before widening the version range.

## Vendor references

- Siemens, [NX Extended Reality GLTF/GLB support](https://blogs.sw.siemens.com/designcenter/visualizing-the-digital-twin-enhancements-in-the-latest-nx-release/).
- Siemens, [NX design add-on overview](https://blogs.sw.siemens.com/wp-content/uploads/sites/2/2020/11/NX-Add-on-Module-Brochure.pdf).

Vendor capabilities and licensing change by NX release and bundle. Recheck them when selecting the
production version; the qualification result for the actual host is authoritative.
