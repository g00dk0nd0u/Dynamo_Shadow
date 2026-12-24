# Forward Shadow Grid memory benchmark

## Scope and method

This is a Pure Python benchmark only; it does not change or validate the
production calculation. `tools/benchmark_forward_grid_memory.py` constructs
each candidate independently and measures retained and peak traced allocations
with `tracemalloc`. The figures below are the median of three runs on CPython
3.12.13, 64-bit Linux. The host had 17 GiB available, so the 1M-point run was
considered safe. NumPy and multiprocessing were not used.

The representative row chunk is the existing three-field dict shape, capped at
1,024 points. The two-row case retains two `array('d')` rows. Coordinates for
duration-only representations are reconstructed from `grid_spec` (origin,
resolution, width, and row-major index), rather than stored at every point.
The current-grid case matches production's allocation topology: one y-coordinate
float is created by the outer row loop and shared by every point dict in that row.

`tracemalloc` reports Python-traced allocations, not process RSS, allocator
fragmentation, Revit/libG objects, or Dynamo serialization copies. Results are
therefore implementation- and runtime-specific. Peak values were nearly equal
to retained values for all six container constructors.

## Measured results

Retained memory is shown in MiB; bytes/point applies to a full grid. Streaming
rows/chunks are bounded working sets, so their parenthesized value is the actual
resident allocation rather than a meaningful full-grid bytes/point ratio.

| Points | Current list of dict | Duration list | `array('d')` | `array('f')` | Two `array('d')` rows | Representative dict row chunk |
|---:|---:|---:|---:|---:|---:|---:|
| 10k | 2.30 MiB / 240.77 B | 0.31 MiB / 32.52 B | 0.08 MiB / 8.08 B | 0.04 MiB / 4.05 B | 1.88 KiB | 23.66 KiB |
| 40k | 9.19 MiB / 240.90 B | 1.25 MiB / 32.78 B | 0.31 MiB / 8.21 B | 0.16 MiB / 4.11 B | 3.42 KiB | 47.03 KiB |
| 160k | 36.63 MiB / 240.08 B | 4.89 MiB / 32.02 B | 1.27 MiB / 8.29 B | 0.63 MiB / 4.15 B | 6.56 KiB | 93.91 KiB |
| 250k | 57.28 MiB / 240.27 B | 7.68 MiB / 32.22 B | 1.93 MiB / 8.12 B | 0.97 MiB / 4.06 B | 8.20 KiB | 117.50 KiB |
| 1M | 229.33 MiB / 240.47 B | 30.95 MiB / 32.45 B | 7.80 MiB / 8.18 B | 3.90 MiB / 4.09 B | 16.38 KiB | 235.31 KiB |

The current shape therefore costs about **240 bytes/point** on this runtime.
Keeping only durations in a Python list saves about **86.5%**. A full
`array('d')` saves about **96.6%**, while retaining double precision. The x/y
saving cannot be isolated completely from the container change in these cases;
the measured current-to-duration-only-list difference is about 208 bytes/point
and includes the removal of per-point dicts as well as x/y float objects.

## Estimated full-grid memory

These values are linear projections, clearly separated from the measurements
above. They use the 1M measured bytes/point for full-grid containers; 250k is
included as a projection cross-check and is close to its direct measurement.

| Points | Current list of dict | Duration list | `array('d')` | `array('f')` |
|---:|---:|---:|---:|---:|
| 250k | 57.33 MiB | 7.74 MiB | 1.95 MiB | 0.98 MiB |
| 1M | 229.33 MiB | 30.95 MiB | 7.80 MiB | 3.90 MiB |
| 2M | 458.67 MiB | 61.89 MiB | 15.61 MiB | 7.80 MiB |

These are container-only estimates. During a migration, simultaneously holding
the old grid, new buffer, `OUT`/JSON-safe conversion, and contour results can
multiply the process peak.

## `shadow_contours` temporary memory

The benchmark also called the current `build_equal_time_contours` with a smooth
radial synthetic field and four levels (60, 120, 180, 240 minutes). The input
list-of-dict grid was already retained before measuring the incremental peak.

| Points | Input grid baseline | Additional peak | Additional retained result | Contours |
|---:|---:|---:|---:|---:|
| 10k | 2.28 MiB | 0.08 MiB | 0.00 MiB | 0 |
| 40k | 9.17 MiB | 1.11 MiB | 0.49 MiB | 13 |
| 160k | 34.80 MiB | 2.46 MiB | 0.92 MiB | 4 |
| 250k | 53.39 MiB | 3.20 MiB | 0.92 MiB | 4 |

The current contour function first creates a full Python `values` list, which
alone adds roughly 8 bytes/point for references when the existing float objects
are reused. It then creates per-level segment tuples, stitching dictionaries,
sets, adjacency lists, and JSON-safe point dicts. Consequently, contour memory
is data-dependent: a smooth field is modest, while checkerboard/noisy fields or
many levels can create far more segments. The table is representative, not a
worst-case bound and not a 1M/2M estimate.

Container measurements accept any positive point count. Contour measurements
additionally require a regular grid with at least two rows and two columns. If
factorization collapses a requested count to one dimension (for example, the
prime count 101), `--with-contours` exits with an explicit error instead of
recording a silent zero-contour success.

## Recommendation

The simplest safe Large Grid representation is **one full row-major
`array('d')`, plus the existing compact `grid_spec`**.

* It reduces the measured 1M duration buffer to 7.80 MiB and avoids storing x/y
  per point; x/y remain deterministic from the row-major index.
* Double precision avoids introducing a new numerical-precision decision merely
  to save about 4 MiB per million points. `array('f')` should require a separate
  accuracy/tolerance study before consideration.
* A full buffer supports marching-squares neighbor access and other downstream
  consumers directly. Two-row streaming is not required for the tested sizes.
* Two-row streaming only becomes worthwhile under a much tighter total-memory
  budget or substantially larger grids. It would require redesigning duration
  output, contour level discovery, contour stitching, site-mask/comparison
  consumers, and serialization; its tiny row buffer does not bound those other
  allocations.
* Before any production change, benchmark inside Revit 2024.3 / Dynamo 3.3
  CPython and redesign `shadow_contours` to consume the array without copying it
  into a Python list. Production output-contract compatibility must also be
  decided explicitly.

## Safe Duration Engine v2-A informational benchmark

`tools/benchmark_forward_duration_v2a.py` compares the same v2-A traversal with
conservative bounding-box pruning disabled and enabled. It reports elapsed time,
grid/time-sample counts, selected chunk, bbox rejects, containment evaluations,
compact-buffer bytes, and the available process-memory observations. Timing is
informational only and is not a CI pass/fail gate. The disabled run is a useful
containment-work baseline; mathematical parity is enforced separately by focused
legacy-reference, chunk-invariance, and pruning-invariance tests.

The chunk is an execution partition only. V2-A still retains one complete row-major
`array('d')` and then materializes the legacy list-of-dictionaries output, so chunk
selection alone does not bound end-to-end peak memory. Bounded-memory downstream
consumption is intentionally deferred to #119; sparse tiling remains deferred to
#118.

On the initial CPython/Linux development run, `--size 100 --chunk 8192` produced
19,881 grid points and four time samples. The compact duration buffer was 159,048
bytes. Pruning rejected 38,720 loop tests and reduced actual containment calls from
79,524 to 40,804. Windows/Revit process-memory observations remain required because
this Linux run intentionally reports memory telemetry as unavailable.

```bash
python tools/benchmark_forward_duration_v2a.py --size 100 --chunk 8192
```

Reproduce the full container run with:

```bash
python tools/benchmark_forward_grid_memory.py --repeats 3
```

Run the representative contour measurement with:

```bash
python tools/benchmark_forward_grid_memory.py \
  --counts 10000 40000 160000 250000 --with-contours
```

## Opt-in CPU parallel duration research (2026-12-24)

This experiment does not change Dynamo Player, the default sequential engine,
formal Revit projection/union, or certification. `ResearchParallelWorkers`
must be explicitly set above 1 on `BuildWithField`; 1 is the existing default.
Tiles own disjoint grid points, each worker owns its states and counters, and
the reduction combines integer counts and maxima. Time samples are integrated
in the existing order. The existing active-tile work and memory preflight
remains in force; the parallel estimate additionally accounts for worker state.
The estimates are not measured peak memory and do not guarantee allocation.
Input snapshots must not be modified while a build is running.

Run the standalone, non-gating comparison (no GPU or Revit required):

```sh
dotnet run -c Release --project tools/ForwardDurationBenchmark -- 100 10 4
python tools/benchmark_forward_duration_v2a.py --size 100 --chunk 8192
```

The C# benchmark extends the Python benchmark's rectangle, 1 m grid, and
20 m margin to 33 identical post-union time slices at 15-minute intervals.
It checks every field value against the sequential result on every run.
It measures `BuildWithField` only, including planning and materialization;
it excludes projection, union, contours, masks, and Revit drawing. The Python
benchmark has four samples and cannot be directly compared to these times.

Example Linux cloud runner: Ubuntu 24.04.5, .NET 8.0.34, AMD EPYC 7763
virtual machine, four logical processors, no GPU/Revit tested. Ten repeated
runs per mode, sequential mode always first in the same process, nearest-rank
p95. First calls include different JIT/cache effects, so they are not a fair
cold-start comparison. The VM exhibited substantial timing variation.

| Rectangle m | Grid points | Sequential first / median / p95 ms | 4 workers first / median / p95 ms |
|---:|---:|---:|---:|
| 1 | 1,764 | 18.95 / 6.70 / 10.67 | 22.72 / 6.68 / 6.93 |
| 50 | 8,281 | 103.13 / 19.21 / 111.47 | 20.71 / 5.87 / 10.64 |
| 100 | 19,881 | 283.83 / 29.57 / 223.16 | 30.14 / 15.07 / 18.01 |
| 200 | 58,081 | 392.18 / 107.53 / 111.33 | 67.58 / 52.57 / 61.43 |

The tiny case shows no meaningful median benefit and a slower first parallel
call. These measurements do not establish end-to-end speedup, a 10x target,
performance at Player Standard/High resolution, or real-machine performance.
The C# suite passed 109 tests on each of .NET 8 and 10; the four targeted
Python parity files passed six tests. An initial full Python run reported two
bundle-layout failures after earlier commands created `runtime/__pycache__`;
after removing the generated cache, both layout tests passed with
`PYTHONDONTWRITEBYTECODE=1`. The full run was stopped before completion.
Future baseline runs must separately record extraction, projection, union,
duration, contours/masks, GPU upload/dispatch/readback, drawing/commit/redraw,
total elapsed time, memory, first/repeat timings, hardware, driver and Revit
build, with identical models and settings.

Next GPU boundary: adapt numeric, meter-based mesh vertices/indices, solar
vectors, measurement plane, common grid and time samples on the Revit main
thread; pass no Revit objects or transactions to the worker. Compare the GPU
per-slice binary masks and duration field to a CPU implementation on the same
mesh and grid, then quantify differences to the existing native post-union
fixture and formal projection. Clipping, holes, boundary rules, device loss,
memory/readback, distribution approval and Revit 2025/2026 hardware validation
remain open. The existing post-union snapshot is useful for downstream
parity, but is not a mesh or a substitute for native projection. No GPU backend
or production fallback is implemented by this experiment.
