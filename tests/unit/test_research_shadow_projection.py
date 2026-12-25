import copy

import pytest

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


def test_low_sun_and_skinny_triangle_preserve_candidate_parity():
    data = snapshot([(0, 0, 1), (2, 0, 1), (2, 1e-10, 1)],
                    [(0, 1, 2)], ((1, 0, 0.001), (1, 0, 0.001)))
    data["grid"]["origin_x_m"] = -1001
    result = evaluate(data)
    assert state(result, data, -1000, 0) == 1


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
