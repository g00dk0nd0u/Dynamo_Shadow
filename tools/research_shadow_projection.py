"""Host-independent triangle projection experiment; not a formal Revit result."""
import math
import time


EDGE_TOLERANCE_M = 1e-9


def validate(snapshot):
    """Validate a local-metre triangle soup, grid, plane and resolved sun samples."""
    def finite(values):
        return all(isinstance(v, (int, float)) and not isinstance(v, bool)
                   and math.isfinite(v) for v in values)

    vertices = snapshot["vertices_m"]
    triangles = snapshot["triangles"]
    if any(len(v) != 3 or not finite(v) for v in vertices):
        raise ValueError("vertices must be finite local-metre XYZ triples")
    if any(len(t) != 3 or any(not isinstance(i, int) or isinstance(i, bool)
            or i < 0 or i >= len(vertices) for i in t) for t in triangles):
        raise ValueError("invalid triangle indices")
    plane = snapshot["plane_z_m"]
    grid = snapshot["grid"]
    if not finite([plane, grid["origin_x_m"], grid["origin_y_m"], grid["spacing_m"]]) \
            or grid["spacing_m"] <= 0:
        raise ValueError("invalid plane or grid")
    if any(not isinstance(grid[k], int) or isinstance(grid[k], bool) or grid[k] < 1
           for k in ("nx", "ny")):
        raise ValueError("invalid grid dimensions")
    if not finite([grid["origin_x_m"] + (grid["nx"] - 1) * grid["spacing_m"],
                   grid["origin_y_m"] + (grid["ny"] - 1) * grid["spacing_m"]]):
        raise ValueError("grid extent overflow")
    samples = snapshot["samples"]
    if len(samples) < 2:
        raise ValueError("at least two sun samples required")
    previous = None
    for sample in samples:
        minute, sun = sample["minute"], sample["sun_to_source"]
        if len(sun) != 3 or not finite([minute] + list(sun)) or sun[2] <= 0:
            raise ValueError("sun must be finite and above the plane")
        if previous is not None and minute <= previous:
            raise ValueError("sample minutes must increase")
        previous = minute


def _clip(triangle, plane):
    result = []
    previous = triangle[-1]
    for current in triangle:
        a, b = previous[2] - plane, current[2] - plane
        if (a >= 0) != (b >= 0):
            ratio = a / (a - b)
            result.append(tuple(previous[i] + ratio * (current[i] - previous[i])
                                for i in range(3)))
        if b >= 0:
            result.append(current)
        previous = current
    return result


def _cross(a, b, p):
    return (b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0])


def project(snapshot, sun):
    """Clip first, then project against the direction to the sun."""
    plane = snapshot["plane_z_m"]
    vertices = snapshot["vertices_m"]
    projected = []
    for indices in snapshot["triangles"]:
        polygon = _clip([vertices[i] for i in indices], plane)
        points = [(p[0] - (p[2] - plane) * sun[0] / sun[2],
                   p[1] - (p[2] - plane) * sun[1] / sun[2]) for p in polygon]
        for i in range(1, len(points) - 1):
            tri = (points[0], points[i], points[i + 1])
            if not all(math.isfinite(v) for p in tri for v in p):
                raise ValueError("projection overflow")
            area = _cross(*tri)
            if not math.isfinite(area):
                raise ValueError("projected area overflow")
            if area != 0:
                projected.append(tri)
    return projected


def _contains(tri, x, y):
    p = (x, y)
    crosses = [_cross(tri[i], tri[(i + 1) % 3], p) for i in range(3)]
    tolerances = [EDGE_TOLERANCE_M * math.hypot(
        tri[(i + 1) % 3][0] - tri[i][0], tri[(i + 1) % 3][1] - tri[i][1])
        for i in range(3)]
    return (all(c >= -e for c, e in zip(crosses, tolerances))
            or all(c <= e for c, e in zip(crosses, tolerances)))


def masks_reference(triangles, grid):
    nx, ny = grid["nx"], grid["ny"]
    ox, oy, spacing = grid["origin_x_m"], grid["origin_y_m"], grid["spacing_m"]
    return bytearray(any(_contains(t, ox + x * spacing, oy + y * spacing)
                         for t in triangles) for y in range(ny) for x in range(nx))


def masks_bounded(triangles, grid):
    """Triangle-first raster candidate, ORing every triangle into one time mask."""
    nx, ny = grid["nx"], grid["ny"]
    ox, oy, spacing = grid["origin_x_m"], grid["origin_y_m"], grid["spacing_m"]
    mask = bytearray(nx * ny)
    for tri in triangles:
        # A near-degenerate triangle can admit points far outside its AABB under
        # the edge-distance rule; conservatively use the full grid in that case.
        area = abs(_cross(*tri))
        lengths = [math.hypot(tri[(i + 1) % 3][0] - tri[i][0],
                              tri[(i + 1) % 3][1] - tri[i][1]) for i in range(3)]
        pad = EDGE_TOLERANCE_M * (1 + 2 * max(lengths) * max(lengths) / area)
        if not math.isfinite(pad):
            x0, x1, y0, y1 = 0, nx - 1, 0, ny - 1
        else:
            x0 = max(0, math.ceil((min(p[0] for p in tri) - pad - ox) / spacing))
            x1 = min(nx - 1, math.floor((max(p[0] for p in tri) + pad - ox) / spacing))
            y0 = max(0, math.ceil((min(p[1] for p in tri) - pad - oy) / spacing))
            y1 = min(ny - 1, math.floor((max(p[1] for p in tri) + pad - oy) / spacing))
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                index = y * nx + x
                if not mask[index] and _contains(tri, ox + x * spacing, oy + y * spacing):
                    mask[index] = 1
    return mask


def integrate(masks, samples):
    count = len(masks[0])
    durations = [0.0] * count
    for i in range(len(samples) - 1):
        half = (samples[i + 1]["minute"] - samples[i]["minute"]) / 2.0
        for j in range(count):
            durations[j] += half * (masks[i][j] + masks[i + 1][j])
    return durations


def run(snapshot, candidate=False):
    total_start = time.perf_counter()
    validate(snapshot)
    start = time.perf_counter()
    projections = [project(snapshot, sample["sun_to_source"]) for sample in snapshot["samples"]]
    projection_ms = (time.perf_counter() - start) * 1000
    start = time.perf_counter()
    raster = masks_bounded if candidate else masks_reference
    masks = [raster(triangles, snapshot["grid"]) for triangles in projections]
    mask_ms = (time.perf_counter() - start) * 1000
    start = time.perf_counter()
    durations = integrate(masks, snapshot["samples"])
    integration_ms = (time.perf_counter() - start) * 1000
    return {"masks": masks, "durations": durations, "projections": projections,
            "timings_ms": {"projection": projection_ms, "mask": mask_ms,
                           "integration": integration_ms,
                           "total": (time.perf_counter() - total_start) * 1000}}
