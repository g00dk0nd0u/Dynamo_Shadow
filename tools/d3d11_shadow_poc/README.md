# D3D11 shadow research prototype

Independent experimental triangle-soup projection, **not** a legal calculation,
validated Revit result, or replacement for the existing runtime. No integration
with the rest of the repository is provided.

## Build and run

On Windows, use an x64 Visual Studio Developer Command Prompt with the Windows
SDK installed, from this directory:

```bat
cl /nologo /EHsc /std:c++17 /W4 main.cpp /Fe:d3d11_shadow_poc.exe /link d3d11.lib d3dcompiler.lib
d3d11_shadow_poc.exe shadow.hlsl < example.txt
cl /nologo /EHsc /std:c++17 /W4 test_input.cpp /Fe:test_input.exe
test_input.exe
```

The shader path is the sole command-line argument, relative to the process
working directory or absolute. The default hardware adapter must support D3D11
feature level 11_0 and shader model 5.0. There is **no WARP or CPU fallback**.
Adapters marked software by DXGI are rejected.
Device, shader, input, and execution failures return nonzero and report `ERROR`
on stderr. A caller should discard all stdout on any nonzero exit; in particular
a broken output pipe can leave partial output. GPU execution can fail or time
out on large workloads or drivers; limits below do not guarantee completion.
On success, stderr also contains one structured line, for example:

```
TIMING {"upload_setup_cpu_ms":1.2,"dispatch_gpu_ms":0.3,"readback_cpu_ms":0.7}
```

Times are milliseconds. Upload/setup is CPU elapsed time for resource creation,
initial data submission, staging/query setup, and bindings; it is **not**
isolated GPU transfer time. Dispatch is GPU elapsed time from D3D11 timestamp
queries around `Dispatch`; `null` means unavailable, disjoint, or not ready.
Readback is CPU elapsed time for unbinding, copy submission, and blocking maps;
it includes any GPU synchronization and can overlap work submitted earlier,
so these measurements are not necessarily additive. Shader compilation, device
creation, input parsing, output formatting, and query retrieval are excluded.

## Text protocol

ASCII, whitespace-delimited tokens; lines below describe the canonical layout.
No comments or trailing tokens. Decimal numbers use the C locale.

```
vertex_count triangle_count sample_count nx ny
plane_z origin_x origin_y spacing
x y z                              # repeated vertex_count times
i j k                              # repeated triangle_count times; zero-based
minute sun_x sun_y sun_z           # repeated sample_count times
```

Coordinates, plane, and spacing are in a consistent local coordinate system
(typically metres). Samples are minutes in strictly increasing order, including
after conversion to float. Sun vectors point **towards** the sun; each
component must be in [-1, 1], and sun_z must be at least 0.0001. Normalization
is not required. Spacing must be positive. All other real inputs and both grid
endpoints must have absolute value at most 1,000,000. Values must be finite.
Input counts and indices are unsigned decimal integers; tokens have at most 64
characters.

To bound allocations and GPU work, vertices and triangles are each limited to
200,000, samples to 256, grid points to 262,144, sample-grid values to
16,000,000, triangles times samples to 8,192, and grid points times triangles
times samples to 50,000,000. At least one vertex and triangle, two samples,
and one point in each grid dimension are required. Invalid input is rejected.

On success stdout contains:

```
OK nx ny sample_count
mask-values-for-sample-0
... one mask line per sample ...
duration-values
```

Each data line has `nx * ny` space-separated values in row-major order
(`index = y * nx + x`). Grid coordinates are `origin + (x,y) * spacing`.
Masks are 0 or 1. Durations are in minutes, using the trapezoidal rule between
the supplied samples, with no extrapolation. For `example.txt`, the expected
output is:

```
OK 2 2 2
1 1 1 1
1 1 1 0
60 60 60 30
```

Each GPU thread clips each triangle against `z >= plane_z`, projects the
result along `-sun` onto the plane, ORs coverage across triangles per sample,
and accumulates duration. Triangle winding does not matter; degenerate projected
triangles are ignored and exact edges are included. Input triangles should
represent the geometry intended to cast shadows; this tool does not extract,
repair, union, or validate solids.

**Numerical limitation:** All GPU calculations and stored inputs use 32-bit
floating point, including clipping, edge tests, minute differences, and
duration accumulation. Large coordinates, small features, nearly horizontal
sun, near-plane vertices, or grid points near polygon edges can change masks
or durations substantially. No geometric tolerance is applied, and shader
compiler/driver rounding can differ. This is not a parity claim with the
Python reference or any Revit calculation; independently validate results.
Use a local origin and well-conditioned test geometry.
