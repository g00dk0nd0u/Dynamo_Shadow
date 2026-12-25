# Numerical projection research (B2)

This is an isolated, host-independent experiment, **not** the Revit formal
projection/union or a permit calculation. It does not change Dynamo Player,
production defaults, Revit calls, legal comparison, or certification. The
existing unified snapshot is already post-union 2D loops and is not the 3D
input to this experiment. Neither CPU agreement nor GPU agreement establishes
agreement with Revit. Revit 2025/2026 and RTX hardware runs remain unverified.

## Contract and method

`tools/research_shadow_projection.py` consumes a Python/JSON-compatible
snapshot with `vertices_m` (local-origin XYZ triples), `triangles` (zero-based
vertex indices), `plane_z_m`, `grid` (`origin_x_m`, `origin_y_m`, `spacing_m`,
`nx`, `ny`), and `samples` (strictly increasing `minute`, `sun_to_source` XYZ
triples in model axes). All distances are metres. Directions point from the
plane toward the sun, have positive Z, need not be normalized, and must already
include the resolved True North transform. No Revit objects, units, or view state
cross this boundary. There is no implicit grid, time, or accuracy fallback.

Each triangle is clipped to `z >= plane_z_m`, then projected in the direction
opposite the sun. Zero-area projected triangles are discarded. Triangles are
filled inclusively with an edge-distance tolerance of 1e-9 m; components and
overlaps are ORed per sample, so triangulated holes must be represented by
missing triangles, not filled boundary loops. Input topology, watertightness,
occlusion, curve tessellation and mesh quality are the caller's responsibility.
The source must represent all relevant casting surfaces. Nearly horizontal sun
directions are accepted when positive and finite; projected overflow is an
error, not a silently altered direction. Durations use the existing trapezoid
rule. This triangle boundary rule is not identical to the existing polygon
boundary rule and neither is an exact-arithmetic geometric predicate.

The point-first reference and triangle-bounds-first candidate share projection
and inclusion predicates but traverse the raster differently. Full masks and
durations are compared; mismatch points within 1e-9 m of a projected triangle
edge are counted separately from other mismatches. Equal-time contours use the
existing marching-squares implementation. The comparison reports contour count,
total length and exact geometry equality, maximum value and maximum-position
set differences. Shared predicates mean agreement alone cannot establish
correctness; known-answer and randomized tests supplement it.

**Standard API considered:** the existing Revit 2024.3 path uses
`BooleanOperationsUtils.CutWithHalfSpace`, `SolidUtils.SplitVolumes`,
`ExtrusionAnalyzer` and `Face.GetEdgesAsCurveLoops`, followed by native Boolean
union. Dynamo standard geometry nodes are intended for preview, not a separate
host-independent benchmark. Neither supplies a host-independent GPU numeric
experiment or per-stage transferable buffers. **Custom fallback scope:** this
independent triangle model only; it is not a fallback for formal projection.
Revit 2024.3 remains the Python host target, compiled Revit hosts target
2025/2026; no Revit API is used or required by this experiment. Native curves,
Revit tessellation and numerical parity with Revit are not validated here.
See `revit_api_strategy.md` and `revit_api_shadow_projection_feasibility.md`.

## CPU reproduction and observations

Requires Python 3 and the repository's existing pytest for tests; no new
dependency or license is introduced. From the repository root:

```text
python -m pytest -q tests/unit/test_research_shadow_projection.py
python tools/benchmark_research_projection.py --sizes 50 100 200 --repeats 3
```

The deterministic synthetic scene has four triangles, three samples at
0/30/60 minutes, and a 1 m grid, including both endpoints. Cases differ only in
scene extent and grid dimensions; both CPU paths use the identical snapshot.
JSON reports median and nearest-rank p95 per stage. Three repeats are a smoke
measurement, not a stable p95 estimate. Total includes validation, projection,
mask and integration, but excludes snapshot creation, comparison, and contours.
Snapshot creation has its own timing. Retained bytes use recursive
`sys.getsizeof`, not peak process/GPU memory. Timing and memory figures are
informational, not an acceptance threshold or a Revit performance claim.

Example Linux x86-64, CPython 3.12.3, 4 vCPU AMD EPYC 7763, three repeats:

| Extent | Snapshot ms med/p95 | CPU | Projection ms med/p95 | Mask ms med/p95 | Accumulation ms med/p95 | Total ms med/p95 | Retained bytes |
|---|---:|---|---:|---:|---:|---:|---:|
| 50 m | .024/.040 | reference | .046/.051 | 78.20/78.44 | .602/.625 | 78.87/79.16 | 97,389 |
| 50 m | .024/.040 | bounded | .041/.043 | 2.071/2.085 | .577/.587 | 2.708/2.713 | 97,071 |
| 100 m | .021/.029 | reference | .043/.043 | 309.59/314.56 | 2.156/2.229 | 311.89/316.78 | 366,266 |
| 100 m | .021/.029 | bounded | .043/.044 | 8.079/8.123 | 2.297/2.299 | 10.44/10.49 | 363,071 |
| 200 m | .021/.038 | reference | .047/.048 | 1190.90/1199.60 | 8.653/8.672 | 1199.63/1208.19 | 1,422,711 |
| 200 m | .021/.038 | bounded | .043/.047 | 28.95/29.19 | 8.965/9.101 | 38.03/38.23 | 1,420,071 |

Snapshot retained-size estimate was 3,547 bytes in each case. There were zero
boundary/other mask mismatches, duration differences, maximum-position
differences, contour count/length differences, or contour geometry differences.
These results do not imply that accumulation itself accelerated: both variants
use the same accumulation. Projection cost is included but native Revit union,
mesh extraction, and actual GPU transfer/dispatch/readback are not.

## GPU status

No GPU result has been measured on this Linux host. The benchmark reports
transfer, dispatch and readback as `null`, not zero. D3D11 compute is a native
Windows facility, but GPU double precision is optional and float32 does not
reproduce the reference's double-precision 1e-9 m boundary rule. Hardware
adapter selection, shader precision, boundary classification, overflow, resource
limits and actual transfers must be measured and recorded on Windows; a mock or
WARP execution is not an RTX result. Use identical input/grid/sun samples and
compare all masks, durations, contours and maximum locations before claiming
parity. Test RTX 3060 and RTX 4080 separately and record Windows version, GPU,
driver, CPU, commit, inputs, repeat count, median/p95 and peak memory. GPU
availability and Revit validation are both prerequisites to any further
integration; no production switch is authorized by this experiment.
