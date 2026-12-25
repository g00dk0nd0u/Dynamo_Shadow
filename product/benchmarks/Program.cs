using System.Diagnostics;
using System.Globalization;
using ShadowCore;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var repeats = args.Length == 0 ? 3 : int.Parse(args[0], CultureInfo.InvariantCulture);
if (repeats < 1) throw new ArgumentOutOfRangeException(nameof(repeats));
Console.WriteLine($"runtime={Environment.Version}, os={Environment.OSVersion}, cpus={Environment.ProcessorCount}, repeats={repeats}");
Console.WriteLine("size_m,subdivisions,triangles,points,samples,path,stage,median_ms,p95_ms,single_run_estimated_bytes");
foreach (var size in new[] { 50, 100, 200 })
foreach (var subdivision in new[] { 1, 2 })
{
    var observations = new Dictionary<string,List<double>>();
    var timer = Stopwatch.StartNew();
    var input = Scene(size, subdivision);
    timer.Stop();
    var snapshotTimes = new List<double> { timer.Elapsed.TotalMilliseconds };
    var paths = new[] { "reference", "bounded" };
    var peakEstimate = 0L;
    for (var repeat=0; repeat<repeats; repeat++)
    {
        if (repeat>0) { timer.Restart(); input=Scene(size,subdivision); snapshotTimes.Add(timer.Elapsed.TotalMilliseconds); }
        ResearchTriangleProjectionResultV0? reference=null, bounded=null;
        // Reverse ordering to reduce systematic first-run bias.
        foreach (var path in repeat%2==0 ? paths : paths.Reverse())
        {
            timer.Restart();
            var result=ResearchTriangleProjectionV0.Run(input,new() { PointFirstReference=path=="reference", CaptureMasks=true });
            timer.Stop();
            if (!result.Complete) throw new InvalidOperationException($"{path}: {result.Blocker}, estimated work {result.EstimatedWork}");
            Add(path,"total",timer.Elapsed.TotalMilliseconds);
            Add(path,"projection",result.ProjectionMilliseconds);
            Add(path,"mask",result.MaskMilliseconds);
            Add(path,"duration",result.IntegrationMilliseconds);
            peakEstimate=Math.Max(peakEstimate,result.EstimatedMemoryBytes);
            timer.Restart();
            var contours=ForwardEqualTimeContourV0.Build(result.Duration,
                new ForwardEqualTimeContourSettingsV0 { EqualTimeContourLevelsMinutes=new[] { 120d,240d } },durationField:result.Field);
            timer.Stop();
            if (!contours.Complete) throw new InvalidOperationException(string.Join(",",contours.Blockers));
            Add(path,"contours",timer.Elapsed.TotalMilliseconds);
            if (path=="reference") reference=result; else bounded=result;
        }
        if (!reference!.Field!.Values.SequenceEqual(bounded!.Field!.Values) ||
            !reference.Masks.Zip(bounded.Masks).All(pair=>pair.First.SequenceEqual(pair.Second)))
            throw new InvalidOperationException("per-sample mask or duration mismatch");
    }
    Write("shared","snapshot",snapshotTimes);
    foreach(var item in observations) {
        var split=item.Key.Split(':'); Write(split[0],split[1],item.Value);
    }
    void Add(string path,string stage,double ms) {
        var key=$"{path}:{stage}"; if(!observations.ContainsKey(key)) observations[key]=new();
        observations[key].Add(ms);
    }
    void Write(string path,string stage,List<double> values) {
        values.Sort(); var mid=values.Count/2;
        var median=values.Count%2==0 ? (values[mid-1]+values[mid])/2 : values[mid];
        var p95=values[(int)Math.Ceiling(values.Count*.95)-1];
        Console.WriteLine($"{size},{subdivision},{input.Triangles.Count},{input.Grid.XCount*input.Grid.YCount},{input.Samples.Count},{path},{stage},{median:F3},{p95:F3},{peakEstimate}");
    }
}

static ResearchTriangleProjectionInputV0 Scene(double size,int subdivisions)
{
    var vertices=new List<ResearchPoint3M>(); var triangles=new List<ResearchTriangleIndex>();
    foreach(var center in new[] { (.25,.25),(.7,.25),(.25,.7),(.7,.7) })
    {
        var x=center.Item1*size; var y=center.Item2*size; var w=.08*size;
        var z=8+center.Item1*12;
        // Six independently tessellated faces, preserving all building surfaces.
        Face((u,v)=>new(x+u*w,y+v*w,0));
        Face((u,v)=>new(x+u*w,y+v*w,z));
        Face((u,v)=>new(x+u*w,y,v*z));
        Face((u,v)=>new(x+u*w,y+w,v*z));
        Face((u,v)=>new(x,y+u*w,v*z));
        Face((u,v)=>new(x+w,y+u*w,v*z));
        void Face(Func<double,double,ResearchPoint3M> point) {
            var start=vertices.Count;
            for(var j=0;j<=subdivisions;j++) for(var i=0;i<=subdivisions;i++)
                vertices.Add(point((double)i/subdivisions,(double)j/subdivisions));
            for(var j=0;j<subdivisions;j++) for(var i=0;i<subdivisions;i++) {
                var a=start+j*(subdivisions+1)+i; var b=a+1; var c=a+subdivisions+2; var d=a+subdivisions+1;
                triangles.Add(new(a,b,c)); triangles.Add(new(a,c,d));
            }
        }
    }
    return new ResearchTriangleProjectionInputV0 {
        VerticesM=vertices, Triangles=triangles, PlaneZM=0,
        Grid=new GridSpecV0 { OriginXM=0,OriginYM=0,ResolutionM=size/387, XCount=388,YCount=388 },
        Samples=Enumerable.Range(0,33).Select(i=>new ResearchSunSample(i*15,
            new ResearchPoint3M((i-16)/12.0, .7, 1))).ToArray()
    };
}
