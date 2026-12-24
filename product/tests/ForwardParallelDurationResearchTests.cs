using ShadowCore;
using Xunit;

namespace ShadowCore.Tests;

public sealed class ForwardParallelDurationResearchTests
{
    private static ForwardUnifiedShadowPolygonSnapshotV0 Rectangle(double x, double y, double size,
        string role, int component) => new() {
        ComponentIndex = component, Role = role, Closed = true, PointCount = 4,
        PointsM = new[] { new Point2M(x, y), new Point2M(x + size, y),
            new Point2M(x + size, y + size), new Point2M(x, y + size) }
    };

    private static ForwardUnifiedShadowSliceSnapshotV0 Snapshot(double size) =>
        ForwardUnifiedShadowSliceSnapshotV0.Create(new[] {
            new ForwardUnifiedShadowTimeSliceSnapshotV0 { Complete = true, TrueSolarMinutes = 0,
                Polygons = new[] { Rectangle(0, 0, size, "outer", 0),
                    Rectangle(size / 4, size / 4, size / 2, "inner", 0),
                    Rectangle(size / 2, 0, size / 2, "outer", 1) } },
            new ForwardUnifiedShadowTimeSliceSnapshotV0 { Complete = true, TrueSolarMinutes = 13,
                Polygons = new[] { Rectangle(1, 0, size, "outer", 0) } },
            new ForwardUnifiedShadowTimeSliceSnapshotV0 { Complete = true, TrueSolarMinutes = 37,
                Polygons = new[] { Rectangle(2, 1, size, "outer", 0) } }
        });

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ParallelTilesMatchAllValuesAndCounters(bool sparse, bool pruning)
    {
        var snapshot = Snapshot(40);
        var settings = new ForwardShadowDurationSettingsV0 {
            GridResolutionM = 1, AnalysisMarginM = 3, MaxGridPoints = 10000 };
        ForwardShadowDurationBuildResultV0 Build(int workers) => ForwardShadowDurationV0.BuildWithField(snapshot,
            settings, new ForwardShadowDurationExecutionOptionsV0 { ResearchParallelWorkers = workers,
                TileSizeCells = 7, SparseTiles = sparse, BboxPruning = pruning });
        var serial = Build(1);
        Assert.True(serial.Result.Complete);
        foreach (var workers in new[] { 2, 3, 8 })
        for (var repeat = 0; repeat < 3; repeat++)
        {
            var actual = Build(workers);
            Assert.True(actual.Result.Complete);
            Assert.Equal(serial.Field!.Values, actual.Field!.Values);
            Assert.Equal(serial.Result.MaximumShadowDurationMinutes, actual.Result.MaximumShadowDurationMinutes);
            Assert.Equal(serial.Result.ShadowedPointCount, actual.Result.ShadowedPointCount);
            Assert.Equal(serial.Result.EngineDiagnostics!.BboxRejectCount, actual.Result.EngineDiagnostics!.BboxRejectCount);
            Assert.Equal(serial.Result.EngineDiagnostics.ContainmentEvaluationCount, actual.Result.EngineDiagnostics.ContainmentEvaluationCount);
            var contourSettings = new ForwardEqualTimeContourSettingsV0 { EqualTimeContourLevelsMinutes = new[] { 5.0, 20.0 } };
            var expectedContours = ForwardEqualTimeContourV0.Build(serial.Result, contourSettings, durationField: serial.Field);
            var actualContours = ForwardEqualTimeContourV0.Build(actual.Result, contourSettings, durationField: actual.Field);
            Assert.True(expectedContours.Complete);
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expectedContours),
                System.Text.Json.JsonSerializer.Serialize(actualContours));
        }
        var grid = serial.Field!.GridSpec;
        double At(int x, int y) => serial.Field.Values[(y - (int)grid.OriginYM) * grid.XCount + x - (int)grid.OriginXM];
        Assert.Equal(6.5, At(0, 0));
        Assert.Equal(30.5, At(10, 10));
        Assert.Equal(25, At(20, 0));
    }

    [Fact]
    public void EachSampleMatchesBoundaryInclusiveContainmentOnEveryGridPoint()
    {
        var source = Snapshot(40);
        var settings = new ForwardShadowDurationSettingsV0 {
            GridResolutionM = 1, AnalysisMarginM = 3, MaxGridPoints = 10000 };
        foreach (var slice in source.Slices)
        {
            var repeated = ForwardUnifiedShadowSliceSnapshotV0.Create(new[] {
                new ForwardUnifiedShadowTimeSliceSnapshotV0 { Complete = true, TrueSolarMinutes = 0, Polygons = slice.Polygons },
                new ForwardUnifiedShadowTimeSliceSnapshotV0 { Complete = true, TrueSolarMinutes = 1, Polygons = slice.Polygons }
            });
            var result = ForwardShadowDurationV0.BuildWithField(repeated, settings,
                new ForwardShadowDurationExecutionOptionsV0 { ResearchParallelWorkers = 4, TileSizeCells = 7 });
            Assert.True(result.Result.Complete);
            var grid = result.Field!.GridSpec;
            for (var y = 0; y < grid.YCount; y++)
            for (var x = 0; x < grid.XCount; x++)
            {
                var expected = ForwardShadowDurationV0.ContainsShadowPoint(slice.Polygons,
                    grid.OriginXM + x * grid.ResolutionM, grid.OriginYM + y * grid.ResolutionM) ? 1.0 : 0.0;
                Assert.Equal(expected, result.Field.Values[y * grid.XCount + x]);
            }
        }
    }

    [Fact]
    public void ParallelPreflightBlocksBeforeEvaluationAndRejectsInvalidWorkers()
    {
        var snapshot = Snapshot(600);
        var settings = new ForwardShadowDurationSettingsV0 {
            GridResolutionM = 1, AnalysisMarginM = 0, MaxGridPoints = 1000000 };
        var blocked = ForwardShadowDurationV0.BuildWithField(snapshot, settings,
            new ForwardShadowDurationExecutionOptionsV0 { ResearchParallelWorkers = 4, AvailablePhysicalMemoryBytes = 1 });
        Assert.False(blocked.Result.Complete);
        Assert.Contains("large_grid_memory_budget_exceeded", blocked.Result.Blockers);
        Assert.Equal(0, blocked.Result.EngineDiagnostics!.ContainmentEvaluationCount);
        var manySlices = ForwardUnifiedShadowSliceSnapshotV0.Create(Enumerable.Range(0, 300).Select(i =>
            new ForwardUnifiedShadowTimeSliceSnapshotV0 {
                Complete = true, TrueSolarMinutes = i, Polygons = snapshot.Slices[0].Polygons
            }).ToArray());
        var workBlocked = ForwardShadowDurationV0.BuildWithField(manySlices, settings,
            new ForwardShadowDurationExecutionOptionsV0 { ResearchParallelWorkers = 4 });
        Assert.Contains("large_grid_work_budget_exceeded", workBlocked.Result.Blockers);
        Assert.Equal(0, workBlocked.Result.EngineDiagnostics!.ContainmentEvaluationCount);
        foreach (var workers in new[] { 0, 65 })
        {
            var invalid = ForwardShadowDurationV0.BuildWithField(snapshot, settings,
                new ForwardShadowDurationExecutionOptionsV0 { ResearchParallelWorkers = workers });
            Assert.Contains("invalid_duration_input_or_settings", invalid.Result.Blockers);
        }
    }
}
