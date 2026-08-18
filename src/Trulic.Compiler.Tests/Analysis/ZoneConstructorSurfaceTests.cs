using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Ties the two tables the <c>Zone</c> surface rests on (#795, ADR-0029).
/// <para>
/// <c>ZoneConstructors</c> decides what <c>ZoneConstructorAnalyzer</c> ACCEPTS.
/// <c>ExpressionEmitter.IntrinsicConstructors</c> decides what actually LOWERS.
/// A constructor in the first and not the second passes analysis. It then emits
/// a call to a host member that may not exist. A constructor in the second and
/// not the first is refused on a program the emitter could lower.
/// </para>
/// <para>
/// The two sides are read from different files, so neither can drift without
/// this failing. <c>ScalarLiteralClaimCorrespondenceTests</c> is the same shape
/// for the literal spellings. The equivalent gap there was a shipped soundness
/// defect.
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
    /// The VALUE spelling has no entry in the emitter's constructor table. It
    /// lowers through the scalar ABI as an ordinary qualified name. So it must
    /// NOT appear there. Stating that keeps the sweep above honest.
    /// </summary>
    [Fact]
    public void TheValueSpelling_IsNotACompileTimeConstructor()
    {
        var values = ZoneConstructors.All.Where(c => c.IsValue).Select(c => c.Name).ToArray();

        Assert.Equal(["Utc"], values);
        Assert.DoesNotContain("Utc", EmitterLowered());
    }

    /// <summary>
    /// EVERY public member the runtime type carries, derived rather than
    /// listed. Emitted code lives in another assembly, so those members are
    /// public; the language offers three of them and refuses the rest.
    /// <para>
    /// Derived because a hand-written list probed with <c>GetMethod</c> could
    /// not see a PROPERTY at all. <c>Zone.Utc.Id</c> reached one, and the gate
    /// was blind to it by construction. A FIELD is the same blind spot one step
    /// over, so the filter names all three.
    /// </para>
    /// </summary>
    public static TheoryData<string> PublicRuntimeMembers()
    {
        var data = new TheoryData<string>();
        foreach (var name in typeof(Trulic.Runtime.Zone)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static
                | BindingFlags.DeclaredOnly)
            .Where(m => m.MemberType is MemberTypes.Method or MemberTypes.Property
                or MemberTypes.Field)
            .Select(m => m.Name)
            .Where(n => !n.StartsWith("get_", StringComparison.Ordinal)
                && !n.StartsWith("set_", StringComparison.Ordinal)
                && !n.StartsWith("op_", StringComparison.Ordinal)
                && n is not ("Equals" or "GetHashCode" or "ToString"))
            .Distinct(StringComparer.Ordinal))
        {
            data.Add(name);
        }
        return data;
    }

    /// <summary>
    /// Every public runtime member is either one the surface NAMES, or one the
    /// analyzer REFUSES. Asserted by running the analyzer rather than by
    /// reading the list, so the claim is about behaviour.
    /// </summary>
    [Theory]
    [MemberData(nameof(PublicRuntimeMembers))]
    public void APublicRuntimeMember_IsEitherNamedBySurface_OrRefused(string member)
    {
        var refusals = Refusals($"Zone.{member}");

        if (ZoneConstructors.Named(member) is not null)
        {
            // A constructor written in its own form is silent; the wrong form
            // has its own rows in ZoneConstructorAnalyzerTests.
            return;
        }

        var refusal = Assert.Single(refusals);
        Assert.Equal(DiagnosticCodes.InvalidZoneConstructor, refusal.Code);
        Assert.Contains(member, refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The host ABI is reached through a longer path too. `Zone.Utc.Id`
    /// compiled and answered, because the analyzer matched a two-part path
    /// only.
    /// </summary>
    [Theory]
    [InlineData("Zone.Utc.Id")]
    [InlineData("Zone.Utc.Whatever")]
    [InlineData("Zone.Of(\"UTC\").Id")]
    public void APathThroughAZone_IsRefused(string expression)
    {
        var refusal = Assert.Single(
            Refusals(expression), d => d.Message.Contains("carries none", StringComparison.Ordinal));

        Assert.Equal(DiagnosticCodes.InvalidZoneConstructor, refusal.Code);
    }

    /// <summary>
    /// Every declaration kind that can bind the name <c>Zone</c>, so a new one
    /// crosses this automatically.
    /// </summary>
    public static TheoryData<string> Declarations()
    {
        var data = new TheoryData<string>();
        data.Add("shape Zone {\n  Label: String\n}");
        data.Add("entity Zone {\n  Id: Uuid\n  Label: String\n}");
        data.Add("union Zone {\n  Utc\n  Local\n}");
        data.Add("error Zone {\n  Bad\n}");
        data.Add("type Zone: String");
        data.Add("pure Zone(t: String): String { return t; }");
        data.Add("extern Zone(t: String): String");
        return data;
    }

    /// <summary>
    /// WHO OWNS THE NAME has one answer, and the two halves must give it.
    /// <para>
    /// The emitter rebinds a TYPE declaration and registers what it rebound.
    /// The analyzer declines for the owner it reads. A function of the name
    /// silenced the analyzer while the emitter mapped every <c>Zone</c> path to
    /// <c>Trulic.Runtime.Zone</c>: the gate was off over code that reached the
    /// run-time entry point.
    /// </para>
    /// <para>
    /// The two sides come from different subjects. One is what EMISSION
    /// registered. The other is what the ANALYZER did on the same module. So
    /// neither can drift without this failing.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(Declarations))]
    public void TheTwoHalves_AgreeOnWhoOwnsTheName(string declaration)
    {
        var module = TrulicParser.Parse(
            $"module Test.OwnZone\n{declaration}\npure F(): Boolean {{ return Zone.Anything == 1; }}");

        var analyzerDeclined = ZoneConstructorAnalyzer.Analyze(module, [module]).Count == 0;

        CommonEmitter.SetReboundBuiltInNames(null);
        _ = CSharpEmitter.Emit(module).ToList();
        var emitterRebound = CommonEmitter.ReboundBuiltInNames?.Contains(Owner) == true;

        Assert.True(
            analyzerDeclined == emitterRebound,
            $"The analyzer {(analyzerDeclined ? "declined" : "refused")} and the emitter "
            + $"{(emitterRebound ? "rebound" : "did not rebind")} `{Owner}` for this "
            + "declaration. Analyzer silence with no rebind leaves every `Zone` path bound to "
            + "the runtime type with nothing watching it.");
    }

    private static List<Diagnostic> Refusals(string expression)
    {
        var module = TrulicParser.Parse(
            "module Test.Surface\n"
            + "pure Rule(): Boolean\n"
            + "{\n"
            + $"  return TrulicText.Of({expression}) == \"x\";\n"
            + "}");

        return ZoneConstructorAnalyzer.Analyze(module, [module]).ToList();
    }

    /// <summary>
    /// The derivation is not vacuous, and it reaches the two members that
    /// matter: <c>Named</c> throws at run time, and <c>Id</c> is a PROPERTY the
    /// old probe could not see.
    /// </summary>
    [Fact]
    public void TheDerivedMemberSet_ReachesTheHostAbi()
    {
        var members = PublicRuntimeMembers()
            .Cast<object[]>()
            .Select(row => (string)row[0])
            .ToArray();

        Assert.Contains("Named", members);
        Assert.Contains("Id", members);
        Assert.Contains("Project", members);
        Assert.Contains("OffsetAt", members);
    }
}
