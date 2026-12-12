using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using SharpPortico.Tests.Infrastructure;
using Xunit;

namespace SharpPortico.Tests;

/// <summary>
/// The collection the timing tests belong to, which runs on its own.
/// </summary>
/// <remarks>
/// A timing test that runs beside the rest of the suite measures the suite. The paths compared here are a few
/// hundred milliseconds of work, so a neighbouring test's garbage collection or a core busy with another test lands
/// squarely in the measurement: under coverage instrumentation the JSON path has been seen at twice its isolated
/// time while the text path barely moved. The claim is unchanged; what changes is that nothing else runs while it
/// is measured.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public static class MeasuredAlone
{
    /// <summary>The name the timing tests join.</summary>
    public const string Name = "measured-alone";
}

/// <summary>
/// Verifies the generator stays fast on very large OpenAPI specifications (~10,000 lines / hundreds of operations),
/// and that the CLI's machine-readable path does not pay for itself.
/// </summary>
[Collection(MeasuredAlone.Name)]
public class LargeSpecPerformanceTests
{
    private static readonly TimeSpan GeneratorBudget = TimeSpan.FromSeconds(10);

    private readonly ITestOutputHelper _output;

    public LargeSpecPerformanceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Generator_Handles_10000_Line_Spec_Under_10_Seconds()
    {
        var spec = LargeSpecBuilder.Build(operations: 400, propertiesPerSchema: 5);

        var sw = Stopwatch.StartNew();
        var result = GeneratorTestDriver.Run(spec, serviceName: "LargeService");
        sw.Stop();

        _output.WriteLine($"Ran in {sw.Elapsed.TotalSeconds:F2}s; {result.GeneratedSource.Split('\n').Length} generated lines");
        Assert.Empty(result.Diagnostics);
        // .g.cs (C#) plus .proto.cs (proto descriptor) are emitted.
        Assert.Equal(2, result.Sources.Count);
        Assert.True(sw.Elapsed < GeneratorBudget, $"generator took {sw.Elapsed.TotalSeconds:F2}s");
    }

    /// <summary>
    /// SC-005: the report costs no more than 10% over the summary it sits beside. The two paths are measured
    /// alternately and compared by their <em>totals</em> over ten runs each, after one warm-up.
    /// </summary>
    /// <remarks>
    /// Alternating is what makes the comparison about the paths: measuring all of one path and then all of the
    /// other lets a slow period - a GC, another test's build, a profiler - land on one side only, and then a fast
    /// period is compared with a slow one. Interleaved, both see the same sequence of machine states.
    /// <para>
    /// Summing rather than taking the fastest of each side is the other half, and it was measured rather than
    /// assumed: across repeated probes the minimum of five runs swung between 0.90 and 1.48 of the other path -
    /// below 1.0, which the report cannot be, because it does strictly more work than the summary. The minimum is
    /// decided by whichever run caught the quietest slice of the machine, and that noise is larger than the 10% this
    /// test is about. The total over ten alternating runs converged on 0.96, 0.98 and 1.07 in the same probes: a
    /// mean averages the noise away, and pairing the runs makes what is left symmetric.
    /// </para>
    /// </remarks>
    [Fact]
    [Trait("Category", "Timing")]
    public async Task The_Json_Report_Costs_At_Most_Ten_Percent_Over_The_Text_Summary()
    {
        using var directory = new CliHarness.TempDirectory();
        var spec = directory.PathOf("large.yaml");
        await File.WriteAllTextAsync(spec, LargeSpecBuilder.Build(operations: 400, propertiesPerSchema: 5));

        // One warm-up per path before anything is timed.
        await MeasureAsync(spec, "--format", "text");
        await MeasureAsync(spec, "--format", "json");

        var (text, json) = await InterleavedTotalsAsync(spec);

        _output.WriteLine($"text total of ten {text.TotalMilliseconds:F0} ms, json total of ten {json.TotalMilliseconds:F0} ms");
        Assert.True(
            json <= text * 1.10,
            $"the JSON path took {json.TotalMilliseconds:F0} ms against {text.TotalMilliseconds:F0} ms of text, more than the 10% budget");
    }

    /// <summary>
    /// The total time of ten runs of each path, taken alternately so both see the same machine.
    /// </summary>
    /// <param name="spec">The specification both paths run over.</param>
    /// <returns>The total time of the text summary and of the JSON report.</returns>
    private static async Task<(TimeSpan Text, TimeSpan Json)> InterleavedTotalsAsync(string spec)
    {
        var text = TimeSpan.Zero;
        var json = TimeSpan.Zero;

        for (var i = 0; i < 10; i++)
        {
            text += await MeasureAsync(spec, "--format", "text");
            json += await MeasureAsync(spec, "--format", "json");
        }

        return (text, json);
    }

    private static async Task<TimeSpan> MeasureAsync(string spec, params string[] options)
    {
        var sw = Stopwatch.StartNew();
        var (_, stderr, exit) = await CliHarness.GenerateAsync([spec, .. options]);
        sw.Stop();

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, stderr);
        return sw.Elapsed;
    }
}
