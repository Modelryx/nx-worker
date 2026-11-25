# Property coverage (2026-11-21)

Identity aliases populate part number, revision and description from unambiguous scalar attributes
and evaluated title-block values. Mixed model/drawing files retain modeling evidence; optional drawing
capture failures do not discard their model snapshot. Prototype attributes remain distinct from
placement attributes. Prototype physical evidence is cached by package path and reference set.

Feature extraction inspects existing feature expressions and getter-only builders without committing
or saving. It retains dimensional units, hole and thread settings, blend chain radii, chamfer offsets,
extrusion limits and pattern settings when the host API provides them. Native feature type and
suppression survive normalization. Material extraction checks physical assignments before body/part
attribute fallbacks. Array indices/categories and nonnumeric expression values are retained.

Linear drawing values and signed tolerances normalize to millimeters. View scale and rotation use
UF drawing queries; projection direction uses the native view matrix. Angular dimension numeric
evidence remains native-only when its analysis unit is not explicit. Assembly totals require complete
geometry and explicit reference/substitute evidence; unavailable modes never become false defaults.

The SDK-free core/API suites and server schema checks cover this change. NXOpen assemblies and a
licensed NX runtime are absent from the current execution environment. These new native getters
still require conditional compilation and fixture qualification on the NX2506 host. Production
qualification gates are unchanged.

Run the SDK-free core suite with `MODELRYX_NX_PROPERTY_EVIDENCE` pointing to a temporary directory,
then run `python -m pytest tests/test_property_metadata_contract.py`. Set `MODELRYX_SERVER_ROOT`
to the server repository if it is not a sibling checkout named `Modelryx`. The Python test checks
the generated property evidence and the committed goldens against the server's active schema.
