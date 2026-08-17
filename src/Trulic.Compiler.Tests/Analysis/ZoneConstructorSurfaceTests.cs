using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Ties the two tables the <c>Zone</c> surface rests on (#795, ADR-0029).
/// <para>
/// <c>ZoneConstructors</c> decides what <c>ZoneConstructorAnalyzer</c> ACCEPTS.
/// <c>ExpressionEmitter.IntrinsicConstructors</c> decides what actually LOWERS.
/// A constructor in the first and not the second passes analysis and emits a
/// call to a host member that may not exist. A constructor in the second and
/// not the first is refused on a program the emitter could lower.
/// </para>
/// <para>
/// The two sides are read from different files, so neither can drift without
/// this failing. <c>ScalarLiteralClaimCorrespondenceTests</c> is the same shape
/// for the literal spellings, and it exists because the equivalent gap was a
/// shipped soundness defect.
/// </para>
/// </summary>
public class ZoneConstructorSurfaceTests
{
    private const string Owner = "Zone";

    private static string[] EmitterLowered() =>
        ExpressionEmitter.IntrinsicConstructorNames
            .Where(pair => pair.Head == Owner)
            .Select(pair => pair.Member)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static string[] AnalyzerAccepted() =>
        ZoneConstructors.CallNames.OrderBy(name => name, StringComparer.Ordinal).ToArray();

    [Fact]
    public void EveryConstructorTheAnalyzerAccepts_IsOneTheEmitterLowers()
    {
        var accepted = AnalyzerAccepted();

        // A derivation that returned nothing would make the sweep vacuous.
        Assert.NotEmpty(accepted);

        Assert.Equal(EmitterLowered(), accepted);
    }

    /// <summary>
    /// The VALUE spelling has no entry in the emitter's constructor table — it
    /// lowers through the scalar ABI as an ordinary qualified name. So it must
    /// NOT appear there, and stating that keeps the sweep above honest about
    /// what it covers.
    /// </summary>
    [Fact]
    public void TheValueSpelling_IsNotACompileTimeConstructor()
    {
        var values = ZoneConstructors.All.Where(c => c.IsValue).Select(c => c.Name).ToArray();

        Assert.Equal(["Utc"], values);
        Assert.DoesNotContain("Utc", EmitterLowered());
    }

    /// <summary>
    /// The runtime type carries public members the language does not offer,
    /// because emitted code lives in another assembly and calls them. Naming
    /// them here states which members the analyzer must keep refusing — and
    /// <c>Named</c> is the one that reaches a run-time throw rather than a
    /// Roslyn error.
    /// </summary>
    [Theory]
    [InlineData("Named")]
    [InlineData("Project")]
    [InlineData("OffsetAt")]
    public void APublicRuntimeMember_IsNotPartOfTheLanguageSurface(string member)
    {
        Assert.NotNull(typeof(Trulic.Runtime.Zone).GetMethod(member));
        Assert.Null(ZoneConstructors.Named(member));
    }
}
