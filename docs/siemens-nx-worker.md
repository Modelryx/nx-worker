# Siemens NX worker design

**Status:** The SDK-free core, conditional NX/Open adapter, standalone API service, package
preprocessor, and administrator-visible remote endpoint probe are implemented in `nx_worker/`.
Licensed-host qualification and server-side `.prt` job routing remain incomplete. A reachable,
contract-compatible worker is therefore not a production routing target.

This document specializes the [generic CAD worker design guide](../integrations/new-cad-worker-guide.md)
for Siemens NX. It is a design and qualification plan, not a claim that every NX installation has
the same translators or automation entitlements.

## Current operational boundary

The PartForge server can hold a deployment default in `PARTFORGE_NX_WORKER_URL`, or an administrator
can save an override under **Administrator → Operations → Licensed CAD servers**. The server checks
the remote worker's `/health`, authenticated `/api/v1/capabilities`, and authenticated `/ready`
endpoints. The Operations page distinguishes the endpoint configuration source, online contract state,
development-only capability disclosure, and NX readiness reason.

This connection is diagnostic only. The browser never calls the NX worker directly, and the server
does not submit `.prt` files or authorize production routing based on this probe. Use
`nx_worker/scripts/Test-NxWorkerEndpoint.ps1` for the same read-only verification from a host that can
reach the worker.

## Intended scope

The first supported native documents should be:

- `.prt` parts and assemblies, distinguished after opening the file;
- NX drawings stored in `.prt` files;
- package uploads containing a declared root `.prt` and its referenced parts.

The worker must publish generic PartForge metadata, Artifacts, occurrences, `BomViewRevision`, and
`BomLine` records. NX-specific concepts belong in the raw snapshot or mapped configuration fields,
not in a parallel NX product model.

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

Use direct GLB when all of the following pass on the production host:

- the installed NX version exposes the exporter to the chosen unattended automation mechanism;
- the worker account can acquire the required license without an interactive prompt;
- export preserves assembly hierarchy and stable node-to-occurrence binding;
- units, transforms, handedness, materials, and compression load correctly in the PartForge viewer;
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
generated subassembly revision with its own BOM so recursive PartForge comparison and where-used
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

## Drawing strategy

Export NX drawing sheets to PDF when the installed license supports it, while extracting sheet and
view metadata through NX/Open. Do not infer engineering dimensions from PDF pixels. A PDF failure
may be a partial representation failure if normalized drawing metadata was extracted successfully.

## Package and load policy

Follow [CAD root-document packaging](../architecture/cad-root-document-packaging.md). Reconstruct safe relative
paths in a unique workspace. Open the temporary root read-only and direct NX reference resolution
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
