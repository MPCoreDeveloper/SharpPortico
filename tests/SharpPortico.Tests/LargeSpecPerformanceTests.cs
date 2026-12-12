using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpPortico.Cli.Reporting;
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
    /// <summary>The option that selects the output format.</summary>
    private const string FormatOption = "--format";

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
    /// SC-005: the machine-readable mode costs no more than 10% over the human-readable mode on the large-spec
    /// fixture.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two things make this comparison about the paths instead of about the host. The runs are <em>paired</em> - one
    /// text run, then one JSON run, twenty times - so a slow period hits both halves of a pair and cancels in the
    /// difference, and the <see cref="Median"/> of those twenty differences is taken rather than their sum or their
    /// mean.
    /// The sum is the estimator this replaced, and it was measured failing on a CI host at 850 ms against 744 ms
    /// (+14.2%) while the paired median on the same machine sat between -4.7 and +2.8 ms across eight probes: a
    /// handful of +25 ms outliers in one column decide a sum, and a median discards them. The p90 of a pair is
    /// around 20 ms and the worst is over 50 ms, so what a single run says about a ~1 ms difference is nothing.
    /// </para>
    /// <para>
    /// The budget is a tenth of the <em>text</em> path, which is what the requirement says, and the difference is
    /// measured as JSON minus text so the sign is meaningful: the JSON mode may be cheaper and still pass, because
    /// the claim is an upper bound. A second assertion pins the report's own cost against the run, because that is
    /// the number this whole comparison is about: rendering the JSON document takes about 0.6 ms against a run of
    /// about 110 ms, and if it ever grew to a twentieth of a run the bound below would still hold while the mode had
    /// become expensive.
    /// </para>
    /// </remarks>
    [Fact]
    [Trait("Category", "Timing")]
    public async Task The_Json_Report_Costs_At_Most_Ten_Percent_Over_The_Text_Summary()
    {
        using var directory = new CliHarness.TempDirectory();
        var spec = directory.PathOf("large.yaml");
        var content = LargeSpecBuilder.Build(operations: 400, propertiesPerSchema: 5);
        await File.WriteAllTextAsync(spec, content);

        // One warm-up per path before anything is timed.
        await MeasureAsync(spec, FormatOption, "text");
        await MeasureAsync(spec, FormatOption, "json");

        var text = new List<double>(Samples);
        var differences = new List<double>(Samples);
        for (var i = 0; i < Samples; i++)
        {
            var textRun = await MeasureAsync(spec, FormatOption, "text");
            var jsonRun = await MeasureAsync(spec, FormatOption, "json");

            text.Add(textRun.TotalMilliseconds);
            differences.Add(jsonRun.TotalMilliseconds - textRun.TotalMilliseconds);
        }

        var textMedian = Median(text);
        var differenceMedian = Median(differences);

        _output.WriteLine(
            $"text median {textMedian:F1} ms, json-minus-text median {differenceMedian:F2} ms, " +
            $"budget {textMedian * 0.10:F1} ms (worst pair {differences.Max():F1} ms)");

        Assert.True(
            differenceMedian <= textMedian * 0.10,
            $"asking for JSON costs {differenceMedian:F1} ms more than asking for text on the median pair, " +
            $"more than the 10% budget of {textMedian * 0.10:F1} ms");

        // What the report itself costs, isolated from the mapping both modes share: two hundred renderings of one
        // model, so the measurement is far above the timer's resolution and far below a single run's noise.
        var (model, diagnostics) = GeneratorTestDriver.Model(content, serviceName: "LargeService");
        var report = MappingReport.From(spec, model, diagnostics);

        _ = TextSummaryWriter.Format(spec, model);
        _ = JsonReportWriter.Serialize(report);

        var renderJson = Stopwatch.StartNew();
        for (var i = 0; i < Renderings; i++) _ = JsonReportWriter.Serialize(report);
        renderJson.Stop();

        var perRun = renderJson.Elapsed.TotalMilliseconds / Renderings;
        _output.WriteLine($"rendering the JSON report {perRun:F2} ms per run against a run of {textMedian:F1} ms");

        Assert.True(
            perRun <= textMedian * 0.05,
            $"rendering the JSON report costs {perRun:F2} ms, more than a twentieth of the {textMedian:F1} ms run " +
            "it reports on");
    }

    /// <summary>The number of paired runs the end-to-end comparison uses.</summary>
    private const int Samples = 20;

    /// <summary>The number of renderings the report-cost comparison measures.</summary>
    private const int Renderings = 200;

    /// <summary>The median of <paramref name="values"/>, the estimator a noisy host cannot decide.</summary>
    /// <param name="values">One measurement per run or per pair.</param>
    /// <returns>The middle value, or the mean of the two middle values.</returns>
    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;

        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2;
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
