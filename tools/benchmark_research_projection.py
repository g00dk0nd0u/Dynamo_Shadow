#!/usr/bin/env python3
"""Reproducible CPU-only numerical shadow research benchmark; not a GPU benchmark."""
import argparse
import json
import math
import platform
import statistics
import sys
import time
from pathlib import Path

if __package__:
    from . import research_shadow_projection as research
    from . import research_d3d11_client as d3d11
else:
    import research_shadow_projection as research
    import research_d3d11_client as d3d11

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "runtime"))
import shadow_contours


def make_snapshot(size):
    vertices = [(size * x, size * y, z) for x, y, z in
                ((.2, .2, 8), (.4, .2, 12), (.4, .4, 12), (.2, .4, 8),
                 (.6, .6, 10), (.75, .6, 10), (.75, .75, 10), (.6, .75, 10))]
    return {"vertices_m": vertices, "triangles": [(0, 1, 2), (0, 2, 3),
            (4, 5, 6), (4, 6, 7)], "plane_z_m": 0.0,
            "grid": {"origin_x_m": 0.0, "origin_y_m": 0.0, "spacing_m": 1.0,
                     "nx": size + 1, "ny": size + 1},
            "samples": [{"minute": m, "sun_to_source": sun} for m, sun in
                        ((0, (1, 1, 1)), (30, (0, .5, 1)), (60, (-1, 1, 1)))]}


def _contours(values, grid, level):
    duration = {"complete": True, "method": shadow_contours.SOURCE_METHOD,
                "grid_spec": {**grid, "x_count": grid["nx"], "y_count": grid["ny"],
                              "resolution_m": grid["spacing_m"],
                              "ordering": "row_major_y_then_x"},
                "duration_grid": [{"shadow_duration_minutes": v} for v in values],
                "maximum_shadow_duration_minutes": max(values)}
    return shadow_contours.build_equal_time_contours(duration, {
        "equal_time_contour_levels_minutes": [level]})


def _on_edge(point, projections):
    x, y = point
    for tri in projections:
        for i in range(3):
            a, b = tri[i], tri[(i + 1) % 3]
            dx, dy = b[0] - a[0], b[1] - a[1]
            length2 = dx * dx + dy * dy
            if not length2:
                continue
            t = max(0, min(1, ((x - a[0]) * dx + (y - a[1]) * dy) / length2))
            if math.hypot(x - (a[0] + t * dx), y - (a[1] + t * dy)) <= research.EDGE_TOLERANCE_M:
                return True
    return False


def compare(reference, candidate, snapshot):
    grid = snapshot["grid"]
    boundary = interior = 0
    for time_index, (a, b) in enumerate(zip(reference["masks"], candidate["masks"])):
        for i, (left, right) in enumerate(zip(a, b)):
            if left != right:
                point = (grid["origin_x_m"] + (i % grid["nx"]) * grid["spacing_m"],
                         grid["origin_y_m"] + (i // grid["nx"]) * grid["spacing_m"])
                if _on_edge(point, reference["projections"][time_index]):
                    boundary += 1
                else:
                    interior += 1
    a, b = reference["durations"], candidate["durations"]
    maximum_a, maximum_b = max(a), max(b)
    positions_a = {i for i, value in enumerate(a) if value == maximum_a}
    positions_b = {i for i, value in enumerate(b) if value == maximum_b}
    level = (snapshot["samples"][-1]["minute"] - snapshot["samples"][0]["minute"]) / 2
    contours_a, contours_b = _contours(a, grid, level), _contours(b, grid, level)
    if not contours_a["complete"] or not contours_b["complete"]:
        raise ValueError("contour generation failed")
    ca, cb = contours_a["contours"], contours_b["contours"]
    lengths_a, lengths_b = sum(c["length_m"] for c in ca), sum(c["length_m"] for c in cb)
    return {"boundary_mask_mismatches": boundary, "other_mask_mismatches": interior,
            "max_duration_abs_difference_minutes": max(abs(x - y) for x, y in zip(a, b)),
            "maximum_difference_minutes": maximum_b - maximum_a,
            "maximum_position_symmetric_difference_count": len(positions_a ^ positions_b),
            "contour_level_minutes": level, "contour_count_difference": len(cb) - len(ca),
            "contour_total_length_difference_m": lengths_b - lengths_a,
            "contour_geometry_identical": ca == cb}


def _size(value, seen=None):
    seen = set() if seen is None else seen
    if id(value) in seen:
        return 0
    seen.add(id(value))
    result = sys.getsizeof(value)
    if isinstance(value, dict):
        result += sum(_size(k, seen) + _size(v, seen) for k, v in value.items())
    elif isinstance(value, (list, tuple)):
        result += sum(_size(item, seen) for item in value)
    return result


def _stats(values):
    values = sorted(values)
    return {"median": statistics.median(values), "p95": values[math.ceil(.95 * len(values)) - 1]}


def benchmark(size, repeats, executable=None, shader=None):
    snapshots = []
    for _ in range(repeats):
        start = time.perf_counter()
        snapshot = make_snapshot(size)
        research.validate(snapshot)
        snapshots.append((time.perf_counter() - start) * 1000)
    runs = {}
    outputs = {}
    for name, candidate in (("reference", False), ("bounded_cpu", True)):
        results = [research.run(snapshot, candidate=candidate) for _ in range(repeats)]
        outputs[name] = results[-1]
        runs[name] = {"timings_ms": {stage: _stats([r["timings_ms"][stage] for r in results])
                      for stage in ("projection", "mask", "integration", "total")},
                      "retained_bytes_estimate": _size(results[-1])}
    gpu = {"status": "not_requested", "transfer_ms": None,
           "dispatch_ms": None, "readback_ms": None}
    if executable:
        gpu_runs = [d3d11.run(snapshot, executable, shader) for _ in range(repeats)]
        failed = next((r for r in gpu_runs if r["backend"] != "d3d11_hardware_unverified"), None)
        if failed:
            gpu = {"status": "bounded_cpu_fallback", "reason": failed["reason"],
                   "transfer_ms": None, "dispatch_ms": None, "readback_ms": None,
                   "comparison": compare(outputs["reference"], failed, snapshot)}
        else:
            def timing(key):
                values = [r["gpu_timings_ms"][key] for r in gpu_runs]
                return _stats(values) if all(value is not None for value in values) else None
            gpu = {"status": "hardware_execution_unverified", "upload_setup_cpu_ms":
                   timing("upload_setup_cpu_ms"), "dispatch_gpu_ms": timing("dispatch_gpu_ms"),
                   "readback_cpu_ms": timing("readback_cpu_ms"),
                   "comparison": compare(outputs["reference"], gpu_runs[-1], snapshot)}
    return {"size_m": size, "grid": snapshot["grid"], "sample_count": len(snapshot["samples"]),
            "snapshot_ms": _stats(snapshots), "snapshot_retained_bytes_estimate": _size(snapshot),
            "cpu": runs, "comparison": compare(outputs["reference"], outputs["bounded_cpu"], snapshot),
            "gpu": gpu}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sizes", nargs="+", type=int, default=[50, 100, 200])
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--gpu-executable")
    parser.add_argument("--gpu-shader")
    args = parser.parse_args()
    if args.repeats < 1 or any(size < 2 for size in args.sizes):
        parser.error("repeats must be positive and sizes at least 2")
    if bool(args.gpu_executable) != bool(args.gpu_shader):
        parser.error("--gpu-executable and --gpu-shader must be supplied together")
    print(json.dumps({"research_only": True, "platform": platform.platform(),
                      "python": platform.python_version(), "repeats": args.repeats,
                      "cases": [benchmark(size, args.repeats, args.gpu_executable, args.gpu_shader)
                                for size in args.sizes]}, indent=2))


if __name__ == "__main__":
    main()
