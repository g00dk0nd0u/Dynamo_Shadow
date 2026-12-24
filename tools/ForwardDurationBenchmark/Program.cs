using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ShadowCore;

if (args.Length != 3 || !int.TryParse(args[0], out var size) || size < 1 || size > 200 ||
    !int.TryParse(args[1], out var repetitions) || repetitions < 1 || repetitions > 100 ||
    !int.TryParse(args[2], out var workers) || workers < 2 || workers > 64)
{
    Console.Error.WriteLine("Usage: dotnet run -c Release --project tools/ForwardDurationBenchmark -- <size 1..200> <repetitions 1..100> <workers 2..64>");
    return 2;
}

// Same rectangle, resolution and margin as benchmark_forward_duration_v2a.py,
// extended to 33 samples; this is post-union accumulation, not projection.
var points = new[] { new Point2M(0, 0), new Point2M(size, 0),
    new Point2M(size, size), new Point2M(0, size) };
var polygon = new ForwardUnifiedShadowPolygonSnapshotV0 {
    Role = "outer", ComponentIndex = 0, Closed = true, PointCount = points.Length, PointsM = points
};
var snapshot = ForwardUnifiedShadowSliceSnapshotV0.Create(Enumerable.Range(0, 33).Select(i =>
    new ForwardUnifiedShadowTimeSliceSnapshotV0 {
        Complete = true, SliceIndex = i, SampleIndex = i, TrueSolarMinutes = i * 15, Polygons = new[] { polygon }
    }).ToArray());
var settings = new ForwardShadowDurationSettingsV0 {
    GridResolutionM = 1, AnalysisMarginM = 20, MaxGridPoints = (size + 41) * (size + 41)
};
ForwardShadowDurationBuildResultV0 Run(int count) => ForwardShadowDurationV0.BuildWithField(snapshot, settings,
    new ForwardShadowDurationExecutionOptionsV0 { ResearchParallelWorkers = count });

var measurements = new List<object>();
ForwardShadowDurationBuildResultV0? reference = null;
foreach (var count in new[] { 1, workers })
{
    var times = new List<double>();
    var watch = Stopwatch.StartNew();
    var cold = Run(count);
    watch.Stop();
    var coldMs = watch.Elapsed.TotalMilliseconds;
    if (!cold.Result.Complete || cold.Field is null)
        throw new InvalidOperationException(string.Join(", ", cold.Result.Blockers));
    reference ??= cold;
    if (!reference.Field!.Values.SequenceEqual(cold.Field.Values))
        throw new InvalidOperationException("Duration field parity failed.");
    for (var i = 0; i < repetitions; i++)
    {
        watch.Restart();
        var result = Run(count);
        watch.Stop();
        if (!result.Result.Complete || result.Field is null ||
            !reference.Field.Values.SequenceEqual(result.Field.Values))
            throw new InvalidOperationException("Duration field parity failed.");
        times.Add(watch.Elapsed.TotalMilliseconds);
    }
    times.Sort();
    var median = times.Count % 2 == 0 ? (times[times.Count / 2 - 1] + times[times.Count / 2]) / 2 : times[times.Count / 2];
    measurements.Add(new { workers = count, first_ms = coldMs, median_ms = median,
        p95_ms = times[(int)Math.Ceiling(times.Count * .95) - 1], runs_ms = times,
        cold_grid_points = cold.Result.GridPointCount, estimated_work = cold.Result.EngineDiagnostics!.EstimatedWork,
        estimated_working_memory_bytes = cold.Result.EngineDiagnostics.EstimatedWorkingMemoryBytes });
}
Console.WriteLine(JsonSerializer.Serialize(new {
    informational_only = true, scope = "post-union duration only; no Revit or GPU",
    os = RuntimeInformation.OSDescription, runtime = RuntimeInformation.FrameworkDescription,
    logical_processors = Environment.ProcessorCount, size_m = size, samples = 33,
    resolution_m = 1, margin_m = 20, repetitions, results = measurements
}, new JsonSerializerOptions { WriteIndented = true }));
return 0;
