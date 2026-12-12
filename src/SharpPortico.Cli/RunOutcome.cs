using System.Collections.Immutable;
using SharpPortico.Generator.Mapping;
using SharpPortico.Generator.Model;

namespace SharpPortico.Cli;

/// <summary>
/// What one run produced: a contract that mapped, or the refusal that stopped it.
/// </summary>
/// <remarks>
/// <para>
/// The generator's <see cref="ParseResult"/> says the same thing with a bool and a nullable model - two values that
/// can disagree - because it lives in the analyzer assembly, which targets netstandard2.0 and therefore cannot use
/// C# 15's union types: a union needs .NET 11's <c>UnionAttribute</c>, and an analyzer that shipped its own copy of
/// a framework type would be a worse problem than the one it solved. This CLI is net11.0, so the boundary between
/// the generator and the command is where the shape is tightened: one conversion decides, and every switch over an
/// outcome is exhaustive - "mapped" without a model cannot be written, and a third outcome cannot be forgotten in a
/// switch that was never updated.
/// </para>
/// <para>
/// The diagnostics are on both cases on purpose: a document that mapped can still have reported warnings (SP1002,
/// SP1003), so they are not a property of the refusal.
/// </para>
/// </remarks>
internal union RunOutcome(Mapped, Refused);

/// <summary>A contract that mapped, with the diagnostics the mapping reported along the way.</summary>
/// <param name="Model">The model the generator would emit from.</param>
/// <param name="Diagnostics">The diagnostics, in report order.</param>
internal sealed record Mapped(GrpcModel Model, ImmutableArray<GeneratorDiagnostic> Diagnostics);

/// <summary>A contract that did not map, with the diagnostics that say why.</summary>
/// <param name="Diagnostics">The diagnostics, in report order.</param>
internal sealed record Refused(ImmutableArray<GeneratorDiagnostic> Diagnostics);

/// <summary>The one place the generator's two-flag result is read as an outcome.</summary>
internal static class RunOutcomeExtensions
{
    /// <summary>Reads a <see cref="ParseResult"/> as an outcome.</summary>
    /// <remarks>
    /// The model decides, not the flag: the two can disagree in principle, and only one of them means "there is
    /// something to emit". The factories never build a disagreeing pair, which is why this is a conversion rather
    /// than a validation - and why the check lives here instead of in each of the three places that used to repeat
    /// it.
    /// </remarks>
    /// <param name="result">The generator's result.</param>
    /// <returns>The outcome.</returns>
    public static RunOutcome ToOutcome(this ParseResult result)
        => result.Model is { } model ? new Mapped(model, result.Diagnostics) : new Refused(result.Diagnostics);

    /// <summary>The diagnostics an outcome carries, whichever case it is.</summary>
    /// <param name="outcome">The outcome.</param>
    /// <returns>The diagnostics, in report order.</returns>
    public static ImmutableArray<GeneratorDiagnostic> Diagnostics(this RunOutcome outcome)
        => outcome switch
        {
            Mapped mapped => mapped.Diagnostics,
            Refused refused => refused.Diagnostics,
        };
}
