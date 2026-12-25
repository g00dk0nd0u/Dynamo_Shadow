"""Optional D3D11 subprocess bridge; failure explicitly falls back to CPU."""
import json
import math
import subprocess

if __package__:
    from . import research_shadow_projection as research
else:
    import research_shadow_projection as research


def _input(snapshot):
    grid = snapshot["grid"]
    vertices, triangles, samples = (snapshot["vertices_m"], snapshot["triangles"],
                                    snapshot["samples"])
    lines = ["{} {} {} {} {}".format(len(vertices), len(triangles), len(samples),
                                      grid["nx"], grid["ny"]),
             "{} {} {} {}".format(snapshot["plane_z_m"], grid["origin_x_m"],
                                   grid["origin_y_m"], grid["spacing_m"])]
    lines.extend(" ".join(map(str, v)) for v in vertices)
    lines.extend(" ".join(map(str, triangle)) for triangle in triangles)
    lines.extend(" ".join(map(str, [sample["minute"]] + list(sample["sun_to_source"])))
                 for sample in samples)
    return "\n".join(lines) + "\n"


def run(snapshot, executable, shader, timeout=120):
    research.validate(snapshot)
    try:
        process = subprocess.run([str(executable), str(shader)], input=_input(snapshot),
                                 text=True, capture_output=True, timeout=timeout, check=False)
        if process.returncode:
            raise ValueError("runner failed (exit {})".format(process.returncode))
        lines = process.stdout.splitlines()
        grid, samples = snapshot["grid"], snapshot["samples"]
        header = "OK {} {} {}".format(grid["nx"], grid["ny"], len(samples))
        if len(lines) != len(samples) + 2 or lines[0].strip() != header:
            raise ValueError("invalid GPU output header or length")
        count = grid["nx"] * grid["ny"]
        masks = []
        for line in lines[1:-1]:
            states = line.split()
            if len(states) != count or any(state not in ("0", "1") for state in states):
                raise ValueError("invalid GPU mask")
            masks.append(bytearray(map(int, states)))
        durations = [float(value) for value in lines[-1].split()]
        if len(durations) != count or not all(math.isfinite(value) for value in durations):
            raise ValueError("invalid GPU durations")
        timing_lines = [line[7:] for line in process.stderr.splitlines() if line.startswith("TIMING ")]
        if len(timing_lines) != 1:
            raise ValueError("missing GPU timing")
        timings = json.loads(timing_lines[0])
        for key in ("upload_setup_cpu_ms", "dispatch_gpu_ms", "readback_cpu_ms"):
            value = timings[key]
            if value is not None and (isinstance(value, bool) or not isinstance(value, (int, float))
                                      or not math.isfinite(value) or value < 0):
                raise ValueError("invalid GPU timing")
        return {"backend": "d3d11_hardware_unverified", "masks": masks,
                "durations": durations, "gpu_timings_ms": timings}
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError) as error:
        result = research.run(snapshot, candidate=True)
        result.update({"backend": "bounded_cpu_fallback", "reason": str(error),
                       "gpu_timings_ms": None})
        return result
