using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ShadowCore;

// Research-only numerical inputs: coordinates and plane share one local metre origin.
public readonly struct ResearchPoint3M
{
    public ResearchPoint3M(double x, double y, double z) { X = x; Y = y; Z = z; }
    public double X { get; }
    public double Y { get; }
    public double Z { get; }
}

public readonly struct ResearchTriangleIndex
{
    public ResearchTriangleIndex(int a, int b, int c) { A = a; B = b; C = c; }
    public int A { get; }
    public int B { get; }
    public int C { get; }
}

public readonly struct ResearchSunSample
{
    public ResearchSunSample(double minute, ResearchPoint3M toSun) { Minute = minute; ToSun = toSun; }
    public double Minute { get; }
    public ResearchPoint3M ToSun { get; }
}

public sealed class ResearchTriangleProjectionInputV0
{
    public IReadOnlyList<ResearchPoint3M> VerticesM { get; set; } = Array.Empty<ResearchPoint3M>();
    public IReadOnlyList<ResearchTriangleIndex> Triangles { get; set; } = Array.Empty<ResearchTriangleIndex>();
    public IReadOnlyList<ResearchSunSample> Samples { get; set; } = Array.Empty<ResearchSunSample>();
    public double PlaneZM { get; set; }
    public GridSpecV0 Grid { get; set; } = new();
}

public sealed class ResearchTriangleProjectionOptionsV0
{
    public bool PointFirstReference { get; set; }
    public bool CaptureMasks { get; set; }
    public long MaxWork { get; set; } = 5_000_000_000;
    public long MaxMemoryBytes { get; set; } = 256L * 1024 * 1024;
}

public sealed class ResearchTriangleProjectionResultV0
{
    public string? Blocker { get; internal set; }
    public bool Complete => Blocker is null && Field is not null;
    public ForwardShadowDurationResultV0? Duration { get; internal set; }
    public ForwardShadowDurationFieldV0? Field { get; internal set; }
    public IReadOnlyList<byte[]> Masks { get; internal set; } = Array.Empty<byte[]>();
    public long EstimatedWork { get; internal set; }
    public long EstimatedMemoryBytes { get; internal set; }
    public double ProjectionMilliseconds { get; internal set; }
    public double MaskMilliseconds { get; internal set; }
    public double IntegrationMilliseconds { get; internal set; }
}

/// <summary>Opt-in triangle soup experiment, not a native or certified shadow calculation.</summary>
public static class ResearchTriangleProjectionV0
{
    public const double EdgeToleranceM = 1e-9;
    // Restrict magnitude so every cross product and grid-relative coordinate is finite.
    private const double CoordinateLimit = 1e50;
    private const int PointLimit = 2_000_000;
    private readonly struct P2
    {
        internal P2(double x, double y) { X = x; Y = y; }
        internal double X { get; }
        internal double Y { get; }
    }
    private readonly struct Tri
    {
        internal Tri(P2 a, P2 b, P2 c)
        {
            A = a; B = b; C = c;
            Area = Cross(a, b, c);
            L0 = Length(a, b); L1 = Length(b, c); L2 = Length(c, a);
        }
        internal P2 A { get; }
        internal P2 B { get; }
        internal P2 C { get; }
        internal double Area { get; }
        internal double L0 { get; }
        internal double L1 { get; }
        internal double L2 { get; }
    }

    public static ResearchTriangleProjectionResultV0 Run(ResearchTriangleProjectionInputV0? input,
        ResearchTriangleProjectionOptionsV0? options = null)
    {
        var result = new ResearchTriangleProjectionResultV0();
        options ??= new ResearchTriangleProjectionOptionsV0();
        if (!Validate(input, options, result)) return result;
        var source = input!;
        var grid = source.Grid;
        var count = grid.XCount * grid.YCount;
        var values = new double[count];
        var previous = new byte[count];
        var current = new byte[count];
        var masks = new List<byte[]>();
        var clock = new Stopwatch();
        for (var sampleIndex = 0; sampleIndex < source.Samples.Count; sampleIndex++)
        {
            clock.Restart();
            var triangles = Project(source, source.Samples[sampleIndex].ToSun);
            result.ProjectionMilliseconds += clock.Elapsed.TotalMilliseconds;
            if (triangles is null) { result.Blocker = "projection_out_of_range"; return result; }
            Array.Clear(current, 0, current.Length);
            clock.Restart();
            if (options.PointFirstReference) RasterReference(triangles, grid, current);
            else RasterBounded(triangles, grid, current);
            result.MaskMilliseconds += clock.Elapsed.TotalMilliseconds;
            if (options.CaptureMasks) masks.Add((byte[])current.Clone());
            if (sampleIndex > 0)
            {
                clock.Restart();
                var half = (source.Samples[sampleIndex].Minute - source.Samples[sampleIndex - 1].Minute) / 2;
                for (var i = 0; i < count; i++) values[i] += half * (previous[i] + current[i]);
                result.IntegrationMilliseconds += clock.Elapsed.TotalMilliseconds;
            }
            var swap = previous; previous = current; current = swap;
        }
        double maximum = 0;
        var shadowed = 0;
        foreach (var value in values) { maximum = Math.Max(maximum, value); if (value > 0) shadowed++; }
        var outputGrid = new GridSpecV0 { OriginXM = grid.OriginXM, OriginYM = grid.OriginYM,
            ResolutionM = grid.ResolutionM, XCount = grid.XCount, YCount = grid.YCount,
            MaxXM = grid.OriginXM + (grid.XCount - 1) * grid.ResolutionM,
            MaxYM = grid.OriginYM + (grid.YCount - 1) * grid.ResolutionM };
        result.Field = new ForwardShadowDurationFieldV0 { GridSpec = outputGrid, LogicalPointCount = count, Values = values };
        var firstStep = source.Samples[1].Minute - source.Samples[0].Minute;
        var uniform = true;
        for (var i = 2; i < source.Samples.Count; i++)
            if (Math.Abs(source.Samples[i].Minute - source.Samples[i-1].Minute - firstStep) > 1e-9) uniform = false;
        result.Duration = new ForwardShadowDurationResultV0 {
            Available = true, Complete = true, GridSpec = outputGrid, GridPointCount = count,
            RequestedGridPointCount = count, SpatialResolutionM = grid.ResolutionM,
            TemporalStepMinutes = uniform ? firstStep : (double?)null,
            MaximumShadowDurationMinutes = maximum, ShadowedPointCount = shadowed,
            StorageMode = ForwardShadowDurationV0.CompactLargeStorageMode,
            ReadyForEqualTimeContourGeneration = true,
            Warnings = new[] { ForwardShadowDurationV0.NumericalApproximationWarning,
                "Research triangle projection is not a formal native union or permit result." }
        };
        result.Masks = masks;
        return result;
    }

    private static bool Validate(ResearchTriangleProjectionInputV0? input, ResearchTriangleProjectionOptionsV0 options,
        ResearchTriangleProjectionResultV0 result)
    {
        if (input is null || input.Grid is null || input.VerticesM is null || input.Triangles is null || input.Samples is null ||
            input.Samples.Count < 2 || options.MaxMemoryBytes <= 0 || options.MaxWork <= 0) return Fail(result, "invalid_input");
        var g = input.Grid;
        if (!Bounded(input.PlaneZM) || !Bounded(g.OriginXM) || !Bounded(g.OriginYM) ||
            !ForwardGeometryV0.Finite(g.ResolutionM) || g.ResolutionM <= 0 || g.XCount < 1 || g.YCount < 1 ||
            !Bounded(g.OriginXM + (g.XCount - 1) * g.ResolutionM) ||
            !Bounded(g.OriginYM + (g.YCount - 1) * g.ResolutionM)) return Fail(result, "invalid_grid_or_plane");
        var points = (long)g.XCount * g.YCount;
        if (points > PointLimit) return Fail(result, "grid_point_limit_exceeded");
        try
        {
            checked
            {
                result.EstimatedWork = points * Math.Max(1L, 2L * input.Triangles.Count) * input.Samples.Count;
                result.EstimatedMemoryBytes = points * (10L + (options.CaptureMasks ? input.Samples.Count : 0L))
                    + 2L * input.Triangles.Count * 320L + 24L * input.VerticesM.Count
                    + 32L * input.Samples.Count + 65536;
            }
        }
        catch (OverflowException) { return Fail(result, "resource_estimate_overflow"); }
        if (result.EstimatedWork > options.MaxWork) return Fail(result, "work_budget_exceeded");
        if (result.EstimatedMemoryBytes > options.MaxMemoryBytes) return Fail(result, "memory_budget_exceeded");
        foreach (var v in input.VerticesM)
            if (!Bounded(v.X) || !Bounded(v.Y) || !Bounded(v.Z)) return Fail(result, "invalid_vertex");
        foreach (var t in input.Triangles)
            if (t.A < 0 || t.B < 0 || t.C < 0 || t.A >= input.VerticesM.Count ||
                t.B >= input.VerticesM.Count || t.C >= input.VerticesM.Count) return Fail(result, "invalid_triangle");
        for (var i = 0; i < input.Samples.Count; i++)
        {
            var s = input.Samples[i];
            if (!Bounded(s.Minute) || !ForwardGeometryV0.Finite(s.ToSun.X) ||
                !ForwardGeometryV0.Finite(s.ToSun.Y) || !ForwardGeometryV0.Finite(s.ToSun.Z) ||
                s.ToSun.Z <= 0 || (i > 0 && s.Minute <= input.Samples[i-1].Minute))
                return Fail(result, "invalid_sun_sample");
        }
        return true;
    }
    private static bool Fail(ResearchTriangleProjectionResultV0 result, string reason) { result.Blocker = reason; return false; }
    private static bool Bounded(double value) => ForwardGeometryV0.Finite(value) && Math.Abs(value) <= CoordinateLimit;
    private static double Cross(P2 a, P2 b, P2 p) => (b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);
    private static double Length(P2 a, P2 b) => Math.Sqrt((b.X-a.X)*(b.X-a.X)+(b.Y-a.Y)*(b.Y-a.Y));

    private static List<Tri>? Project(ResearchTriangleProjectionInputV0 input, ResearchPoint3M sun)
    {
        var output = new List<Tri>();
        foreach (var index in input.Triangles)
        {
            var points = new[] { input.VerticesM[index.A], input.VerticesM[index.B], input.VerticesM[index.C] };
            var clipped = new List<ResearchPoint3M>(4);
            var prev = points[2];
            foreach (var point in points)
            {
                var a = prev.Z - input.PlaneZM; var b = point.Z - input.PlaneZM;
                if ((a >= 0) != (b >= 0))
                {
                    var t = a / (a - b);
                    clipped.Add(new ResearchPoint3M(prev.X + t * (point.X - prev.X),
                        prev.Y + t * (point.Y - prev.Y), prev.Z + t * (point.Z - prev.Z)));
                }
                if (b >= 0) clipped.Add(point);
                prev = point;
            }
            var projected = new List<P2>(4);
            foreach (var p in clipped)
            {
                var height = p.Z - input.PlaneZM;
                var x = p.X - Offset(height, sun.X, sun.Z);
                var y = p.Y - Offset(height, sun.Y, sun.Z);
                if (!Bounded(x) || !Bounded(y)) return null;
                projected.Add(new P2(x, y));
            }
            for (var i = 1; i + 1 < projected.Count; i++)
            {
                var tri = new Tri(projected[0], projected[i], projected[i+1]);
                if (tri.Area != 0) output.Add(tri);
            }
        }
        return output;
    }
    private static double Offset(double height, double component, double sunZ)
    {
        var product = height * component;
        return ForwardGeometryV0.Finite(product) ? product / sunZ : height * (component / sunZ);
    }
    private static bool Contains(Tri t, double x, double y)
    {
        var p = new P2(x, y); var a = Cross(t.A, t.B, p); var b = Cross(t.B, t.C, p); var c = Cross(t.C, t.A, p);
        var e0 = EdgeToleranceM*t.L0; var e1 = EdgeToleranceM*t.L1; var e2 = EdgeToleranceM*t.L2;
        return (a >= -e0 && b >= -e1 && c >= -e2) || (a <= e0 && b <= e1 && c <= e2);
    }
    private static void RasterReference(List<Tri> triangles, GridSpecV0 grid, byte[] mask)
    {
        for (var y = 0; y < grid.YCount; y++) for (var x = 0; x < grid.XCount; x++)
            foreach (var t in triangles)
                if (Contains(t, grid.OriginXM + x*grid.ResolutionM, grid.OriginYM + y*grid.ResolutionM))
                { mask[y*grid.XCount+x] = 1; break; }
    }
    private static void RasterBounded(List<Tri> triangles, GridSpecV0 grid, byte[] mask)
    {
        foreach (var t in triangles)
        {
            var maxLength = Math.Max(t.L0, Math.Max(t.L1, t.L2));
            var pad = EdgeToleranceM * (1 + 2 * maxLength * maxLength / Math.Abs(t.Area));
            var x0 = 0; var x1 = grid.XCount - 1; var y0 = 0; var y1 = grid.YCount - 1;
            if (ForwardGeometryV0.Finite(pad))
            {
                x0 = Lower((Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)) - pad - grid.OriginXM) / grid.ResolutionM, grid.XCount);
                x1 = Upper((Math.Max(t.A.X, Math.Max(t.B.X, t.C.X)) + pad - grid.OriginXM) / grid.ResolutionM, grid.XCount);
                y0 = Lower((Math.Min(t.A.Y, Math.Min(t.B.Y, t.C.Y)) - pad - grid.OriginYM) / grid.ResolutionM, grid.YCount);
                y1 = Upper((Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y)) + pad - grid.OriginYM) / grid.ResolutionM, grid.YCount);
            }
            for (var y = y0; y <= y1; y++) for (var x = x0; x <= x1; x++)
            {
                var i = y*grid.XCount+x;
                if (mask[i] == 0 && Contains(t, grid.OriginXM+x*grid.ResolutionM, grid.OriginYM+y*grid.ResolutionM)) mask[i] = 1;
            }
        }
    }
    // Expand by a cell to avoid floating-point rounding excluding a boundary candidate.
    private static int Lower(double value, int count) => value <= 1 ? 0 : value >= count + 1.0 ? count : (int)Math.Floor(value) - 1;
    private static int Upper(double value, int count) => value < -1 ? -1 : value >= count - 2.0 ? count - 1 : (int)Math.Ceiling(value) + 1;
}
