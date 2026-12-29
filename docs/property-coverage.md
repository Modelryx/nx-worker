# Property coverage (2026-12-28)

Identity aliases populate part number, revision and description from unambiguous scalar attributes
and evaluated title-block values. Mixed model/drawing files retain modeling evidence; optional drawing
capture failures do not discard their model snapshot. Prototype attributes remain distinct from
placement attributes. Prototype physical evidence is cached by package path and reference set.

Feature extraction inspects existing feature expressions and getter-only builders without committing
or saving. It retains dimensional units, hole and thread settings, blend chain radii, chamfer offsets,
extrusion limits and pattern settings when the host API provides them. Native feature type and
suppression are fields of the feature. In `part-metadata.json` a setting that is there in mm or degrees is not
repeated as a raw number; `nx.snapshot.json` has both. Material extraction checks physical assignments before body/part
attribute fallbacks. Array indices/categories and nonnumeric expression values are retained.

Linear drawing values and signed tolerances normalize to millimeters. View scale and rotation use
UF drawing queries; projection direction uses the native view matrix. Angular dimension numeric
evidence remains native-only when its analysis unit is not explicit. Assembly totals require complete
geometry from every participating occurrence. Optional reference/substitute attributes remain
nullable and no longer prevent physical measurement. Explicit reference-only/non-geometric
branches are excluded, and selected reference sets have separate participation evidence.

## Where a value goes in PartMetadata 2.0

| NX | `part-metadata.json` |
| --- | --- |
| Part units | `source.native_units`; all values are in mm, degrees and kg |
| Arrangement, reference set | `configurations` with the kind `arrangement` or `reference_set` |
| Prototype: number, revision, material, mass, own attributes | `assembly.definitions`, once for equal placements |
| Placement: position in the parent, suppression, reference set | `assembly.components` |
| Attributes of the placement | only `nx.snapshot.json` |
| Structured and parts-only BOM | `assembly.bom_views` |
| Expression | `parameters`; text and yes/no values in `text` |
| PMI | `pmi`, with value, signed limits, geometric tolerance and datums |
| Title block | `drawings[].title_block`, when all sheets have the same value |
| Attribute with several values or no plain value | a warning, and `native.unpromoted_attribute_properties` |

The limits of a dimension follow its NX tolerance type: `None` has none, `Basic` and `Reference` are marks, and a
type whose numbers are not certain is only sent as `tolerance_text`. A quantity that is a length or "as required"
is only in the BOM views, because `components[].bom.quantity` counts pieces.

The SDK-free core/API suites cover these contracts. The adapter and preprocessor also compile
against the installed NX 2506 assemblies. Native runtime qualification is a separate check; run
`tests/Invoke-NxAssemblySemanticsSmoke.ps1 -IncludePreprocessor` on the licensed host to verify native assembly totals,
reference-set/arrangement selection and source immutability. Production qualification gates are
unchanged. `nx-bom-v2` views implement explicit occurrence-derived filtering, phantom promotion,
purchased/inseparable leaves, compatible quantity merging and parent-count roll-up while retaining
the unmodified native occurrence evidence.

Promoted-body physical aggregation remains unqualified. The generated promotion fixture used by
`tests/Invoke-NxAssemblyStepFallbackSmoke.ps1` exports and re-imports two solids totaling 12,000 mm³,
while occurrence-based assembly physical aggregation reports 18,000 mm³ because it also counts the
promoted root body. Whole-assembly preview fallback preserves the exported shape and does not qualify
these physical totals. Promotion-aware participation still needs implementation and native tests.

Run the SDK-free core suite with `MODELRYX_NX_PROPERTY_EVIDENCE` pointing to a temporary directory,
then run `python -m pytest tests/test_property_metadata_contract.py`. Set `MODELRYX_SERVER_ROOT`
to the server repository if it is not a sibling checkout named `Modelryx`. The Python test checks
the generated property evidence and the committed goldens against the server's active schema.
