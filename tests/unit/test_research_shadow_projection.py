import copy
import random

import pytest

import shadow_duration
import shadow_sun
from tools import benchmark_research_projection as benchmark
from tools import research_d3d11_client as client
from tools import research_shadow_projection as research


def snapshot(vertices, triangles, suns=((0, 0, 1), (0, 0, 1))):
    return {"vertices_m": vertices, "triangles": triangles, "plane_z_m": 0,
            "grid": {"origin_x_m": -3, "origin_y_m": -3, "spacing_m": 1,
                     "nx": 12, "ny": 12},
            "samples": [{"minute": m, "sun_to_source": sun}
                        for m, sun in zip((0, 20, 70), suns)]}


def evaluate(data):
    reference = research.run(data)
    candidate = research.run(data, candidate=True)
    assert reference["masks"] == candidate["masks"]
    assert reference["durations"] == candidate["durations"]
    return reference


def state(result, data, x, y, sample=0):
    grid = data["grid"]
    return result["masks"][sample][(y - grid["origin_y_m"]) * grid["nx"]
                                   + x - grid["origin_x_m"]]


def test_clip_crossing_plane_before_projection_and_grid_edges():
    data = snapshot([(0, 0, -1), (4, 0, 1), (0, 4, 1)], [(0, 1, 2)])
    result = evaluate(data)
    assert state(result, data, 1, 1) == 1
    assert state(result, data, 0, 0) == 0
    assert state(result, data, 2, 0) == 1
    assert result["durations"][(1 + 3) * 12 + 1 + 3] == 20


def test_hole_concavity_multiple_buildings_and_overlapping_or():
    # Four rectangles form a ring; the missing center remains a hole.
    rectangles = [(0, 0, 4, 1), (0, 3, 4, 4), (0, 1, 1, 3),
                  (3, 1, 4, 3), (6, 0, 7, 1), (0, 0, 4, 1)]
    vertices, triangles = [], []
    for x0, y0, x1, y1 in rectangles:
        start = len(vertices)
        vertices.extend([(x0, y0, 1), (x1, y0, 1),
                         (x1, y1, 1), (x0, y1, 1)])
        triangles.extend([(start, start + 1, start + 2),
                          (start, start + 2, start + 3)])
    data = snapshot(vertices, triangles)
    result = evaluate(data)
    assert state(result, data, 2, 2) == 0
    assert state(result, data, 2, 0) == 1
    assert state(result, data, 6, 1) == 1
    assert max(result["durations"]) == 20


def test_sloped_roof_true_north_resolved_direction_and_irregular_time():
    data = snapshot([(0, 0, 1), (4, 0, 2), (0, 4, 3)], [(0, 1, 2)],
                    ((1, 0, 1), (0, 1, 1), (-1, 0, 1)))
    result = evaluate(data)
    assert state(result, data, -1, 0, 0) == 1
    assert state(result, data, -1, 0, 1) == 0
    assert result["durations"][(0 + 3) * 12 + (-1 + 3)] == 10


def test_true_north_resolved_using_existing_contract_and_production_integration():
    _, direction = shadow_sun._model_direction_from_true_north_azimuth(0, 90)
    sun = (direction["x"], direction["y"], 1)
    data = snapshot([(0, 0, 1), (2, 0, 1), (0, 2, 1)],
                    [(0, 1, 2)], (sun, (0, 1, 1), sun))
    result = evaluate(data)
    assert state(result, data, -1, 0) == 1
    for i, duration in enumerate(result["durations"]):
        assert duration == shadow_duration.integrate_shadow_states_trapezoidal(
            [mask[i] for mask in result["masks"]], [0, 20, 70])


def test_low_sun_and_skinny_triangle_preserve_candidate_parity():
    data = snapshot([(0, 0, 1), (2, 0, 1), (2, 1e-10, 1)],
                    [(0, 1, 2)], ((1, 0, 0.001), (1, 0, 0.001)))
    data["grid"]["origin_x_m"] = -1001
    result = evaluate(data)
    assert state(result, data, -1000, 0) == 1


def test_random_triangle_soups_match_every_grid_point():
    rng = random.Random(172)
    for _ in range(30):
        vertices = [(rng.uniform(-5, 5), rng.uniform(-5, 5), rng.uniform(-2, 4))
                    for _ in range(12)]
        data = snapshot(vertices, [(i, i + 1, i + 2) for i in range(0, 12, 3)],
                        ((1, -1, .2), (-.5, 1, 2), (0, 0, 1)))
        evaluate(data)


def test_comparison_reports_boundary_and_nonboundary_mismatches():
    data = snapshot([(0, 0, 1), (4, 0, 1), (0, 4, 1)], [(0, 1, 2)])
    reference = research.run(data)
    candidate = copy.deepcopy(reference)
    for x, y in ((0, 0), (1, 1), (6, 6)):
        index = (y + 3) * 12 + x + 3
        candidate["masks"][0][index] ^= 1
        candidate["durations"][index] += 10
    result = benchmark.compare(reference, candidate, data)
    assert result["boundary_mask_mismatches"] == 1
    assert result["other_mask_mismatches"] == 2
    assert result["max_duration_abs_difference_minutes"] == 10
    assert not result["contour_geometry_identical"]


def test_benchmark_reports_stage_times_and_unmeasured_gpu():
    report = benchmark.benchmark(4, 1)
    assert report["grid"]["nx"] == 5
    assert report["comparison"]["boundary_mask_mismatches"] == 0
    assert report["comparison"]["other_mask_mismatches"] == 0
    assert report["comparison"]["contour_geometry_identical"]
    assert set(report["cpu"]["bounded_cpu"]["timings_ms"]) == {
        "projection", "mask", "integration", "total"}
    assert report["gpu"]["dispatch_ms"] is None


def test_missing_gpu_runner_falls_back_without_changing_samples(monkeypatch):
    data = benchmark.make_snapshot(4)
    def unavailable(*args, **kwargs):
        raise FileNotFoundError("unavailable")
    monkeypatch.setattr(client.subprocess, "run", unavailable)
    result = client.run(data, "missing", "shader")
    reference = research.run(data)
    assert result["backend"] == "bounded_cpu_fallback"
    assert result["gpu_timings_ms"] is None
    assert result["masks"] == reference["masks"]
    assert result["durations"] == reference["durations"]


def test_gpu_protocol_mock_is_not_a_hardware_test(monkeypatch):
    data = snapshot([(0, 0, 1), (2, 0, 1), (0, 2, 1)], [(0, 1, 2)])
    reference = research.run(data)
    header = "OK 12 12 2"
    lines = [header] + [" ".join(map(str, mask)) for mask in reference["masks"]]
    lines.append(" ".join(map(str, reference["durations"])))
    class Response:
        returncode = 0
        stdout = "\n".join(lines)
        stderr = ('TIMING {"upload_setup_cpu_ms":1,'
                  '"dispatch_gpu_ms":null,"readback_cpu_ms":2}')
    monkeypatch.setattr(client.subprocess, "run", lambda *args, **kwargs: Response())
    result = client.run(data, "not-executed", "shader")
    assert result["backend"] == "d3d11_hardware_unverified"
    assert result["masks"] == reference["masks"]
    assert result["durations"] == reference["durations"]
    assert result["gpu_timings_ms"]["dispatch_gpu_ms"] is None


@pytest.mark.parametrize("change", ["horizon", "time", "indices", "grid", "nan"])
def test_invalid_inputs_are_rejected(change):
    data = snapshot([(0, 0, 1), (1, 0, 1), (0, 1, 1)], [(0, 1, 2)])
    data = copy.deepcopy(data)
    if change == "horizon":
        data["samples"][0]["sun_to_source"] = (1, 0, 0)
    elif change == "time":
        data["samples"][1]["minute"] = 0
    elif change == "indices":
        data["triangles"] = [(0, 1, 3)]
    elif change == "grid":
        data["grid"]["spacing_m"] = 0
    else:
        data["vertices_m"][0] = (float("nan"), 0, 0)
    with pytest.raises(ValueError):
        research.run(data)
