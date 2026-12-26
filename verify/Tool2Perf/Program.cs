using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Tools;

internal static class Program
{
    static void Measure(string name, int expected, Func<int> run)
    {
        if (run() != expected) throw new InvalidOperationException(name);
        var times = new double[9];
        for (int i = 0; i < times.Length; i++)
        {
            var sw = Stopwatch.StartNew();
            int result = run();
            sw.Stop();
            if (result != expected) throw new InvalidOperationException(name);
            times[i] = sw.Elapsed.TotalMilliseconds;
        }
        Array.Sort(times);
        Console.WriteLine($"{name}: median={times[4]:F3} ms; count={expected}; sorted_ms={string.Join(",", times.Select(t => t.ToString("F3")))}");
    }

    static void Main()
    {
        Console.WriteLine($"Core MVID={typeof(Tool2Controller).Module.ModuleVersionId}; CLR={Environment.Version}; x64={Environment.Is64BitProcess}");
        var models = new[] { new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Default", Kind = DgnModelKind.Design, Is3D = true } };
        foreach (int n in new[] { 250, 2500, 5000 })
        {
            var lines = Enumerable.Range(0, n).Reverse().Select(i => new LineCandidate
            {
                TargetModel = "Default", TargetModelId = 1, SourceElementId = i + 1,
                SubElements = new List<List<double[]>> { new List<double[]> { new[] { (double)i, 0, 0 }, new[] { (double)i, 10, 0 } } }
            }).ToList();
            var ctrl = new Tool2Controller(new FakeHost()) { BaseMode = BaseMode.MinPerLine };
            ctrl.Start(ConvertModeKind.BySelection, models, lines);
            Measure("F07", n, () => Tool2Controller.SortByF07(lines).Count);
            Measure("S4 per-line", n, () => ctrl.GetBaseCrossMarkerPoints("Default").Count);
            ctrl.BaseMode = BaseMode.MinGroup;
            Measure("S4 group n=" + n, 1, () => ctrl.GetBaseCrossMarkerPoints("Default").Count);
        }
    }
}
