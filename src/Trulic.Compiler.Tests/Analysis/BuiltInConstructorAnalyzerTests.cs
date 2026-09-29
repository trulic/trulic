using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Every refusal branch of <c>TRULIC2110</c>, and the silence around them
/// (#795, #798, ADR-0029).
/// <para>
/// <c>Zone</c> and <c>CalendarDuration</c> are built-in type names, so no other
/// diagnostic reports a member of either. Each branch below is therefore the
/// only thing between a wrong spelling and the emitter, and a band-2 error
/// cannot be suppressed — so an over-fire costs a legal program outright.
/// </para>
/// </summary>
public class BuiltInConstructorAnalyzerTests
{
    // -------------------------------------------------------------------------
    // The refusal branches, each asserting the code, the offending symbol, and
    // an accurate location
    // -------------------------------------------------------------------------

    [Theory]
    // A constructor written as a value.
    [InlineData("Zone.FixedOffset", "'Zone.FixedOffset' is a constructor, not a value")]
    [InlineData("Zone.Of", "'Zone.Of' is a constructor, not a value")]
    // A value written as a call.
    [InlineData("Zone.Utc()", "'Zone.Utc' is a value, not a function")]
    // The wrong argument count.
    [InlineData("Zone.FixedOffset(1)", "'Zone.FixedOffset' takes 2 arguments, and this call gives 1 argument")]
    [InlineData("Zone.FixedOffset(1, 2, 3)", "'Zone.FixedOffset' takes 2 arguments, and this call gives 3 arguments")]
    [InlineData("Zone.Of()", "'Zone.Of' takes 1 argument, and this call gives 0 arguments")]
    [InlineData("Zone.Of(\"a\", \"b\")", "'Zone.Of' takes 1 argument, and this call gives 2 arguments")]
    // A computed argument, which names a run-time parse.
    [InlineData("Zone.Of(id)", "requires a string literal argument")]
    // A zone the release does not carry.
    [InlineData("Zone.Of(\"Mars/Olympus\")", "names no zone of the bundled time zone database")]
    // A member the surface does not offer.
    [InlineData("Zone.Named(\"UTC\")", "'Zone.Named' is not part of the `Zone` surface")]
    [InlineData("Zone.Project(1)", "'Zone.Project' is not part of the `Zone` surface")]
    [InlineData("Zone.Anything", "'Zone.Anything' is not part of the `Zone` surface")]
    public void AWrongSpelling_IsRefused_NamingTheSymbolAndItsPlace(string expression, string fragment)
    {
        var refusal = Assert.Single(Refusals(expression));

        Assert.Equal(DiagnosticCodes.InvalidBuiltInConstructor, refusal.Code);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        Assert.Contains(fragment, refusal.Message, StringComparison.Ordinal);
        // The subject sits on line 4 of the fixture below, after the `{`.
        Assert.Equal(4, refusal.Location.Line);
        Assert.True(refusal.Location.Column > 0, "the column is not populated");
    }

    /// <summary>
    /// The refusal that names an unknown member also names every spelling the
    /// language DOES offer, because an author reaching it has no other way to
    /// learn the surface.
    /// </summary>
    [Fact]
    public void TheUnknownMemberRefusal_NamesTheWholeSurface()
    {
        var message = Assert.Single(Refusals("Zone.Named(\"UTC\")")).Message;

        foreach (var constructor in BuiltInConstructors.Of("Zone")!.Value.Constructors)
            Assert.Contains($"'Zone.{constructor.Name}'", message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // The suggestion — an EVIDENCED one, or none
    // -------------------------------------------------------------------------

    [Theory]
    // Case alone.
    [InlineData("europe/stockholm", "Europe/Stockholm")]
    [InlineData("UtC", "UTC")]
    // A separator alone.
    [InlineData("America/New York", "America/New_York")]
    [InlineData("America/New-York", "America/New_York")]
    // The last segment alone, in either direction.
    [InlineData("Stockholm", "Europe/Stockholm")]
    [InlineData("Europe/Stockholmm", "Europe/Stockholm")]
    [InlineData("Europe/Stockhol", "Europe/Stockholm")]
    public void AMistypedZone_IsOfferedTheOneItEvidences(string written, string expected)
    {
        var message = Assert.Single(Refusals($"Zone.Of(\"{written}\")")).Message;

        Assert.Contains($"Did you mean '{expected}'?", message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A guess with no evidence is worse than no suggestion, so a text that
    /// names nothing in particular gets the bare refusal.
    /// </summary>
    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("")]
    [InlineData("Not a zone at all")]
    // `Eastern` is the last segment of two bundled zones, so nothing
    // determines which the author meant — and the one-character rule is not
    // reached, because no area was stated.
    [InlineData("Eastern")]
    // `Central` is the same shape, and `Easter` alone names a real zone's leaf
    // one character away, which is not evidence for `Eastern`.
    [InlineData("Central")]
    public void AZoneThatEvidencesNothing_IsOfferedNoSuggestion(string written)
    {
        var message = Assert.Single(Refusals($"Zone.Of(\"{written}\")")).Message;

        Assert.DoesNotContain("Did you mean", message, StringComparison.Ordinal);
        Assert.Contains(
            Trulic.Runtime.Tzdb.ZoneDatabase.Version, message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // Silence
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every legal spelling stays silent. Derived from the owner, so a
    /// constructor added later is covered with no edit here.
    /// </summary>
    [Fact]
    public void EveryLegalSpelling_IsSilent()
    {
        var legal = BuiltInConstructors.Of("Zone")!.Value.Constructors
            .Select(c => c.IsValue
                ? $"Zone.{c.Name}"
                : c.Name == "Of"
                    ? "Zone.Of(\"Europe/Stockholm\")"
                    : $"Zone.{c.Name}({string.Join(", ", Enumerable.Repeat("1", c.Arity))})")
            .ToArray();

        Assert.Equal(BuiltInConstructors.Of("Zone")!.Value.Constructors.Count, legal.Length);
        foreach (var expression in legal)
            Assert.Empty(Refusals(expression));
    }

    /// <summary>
    /// A module that DECLARES a TYPE named <c>Zone</c> owns the name, in every
    /// type-declaration kind. Refusing its members would refuse a legal program
    /// through a non-overridable error — the tier-1 defect (#794) arriving
    /// here.
    /// </summary>
    [Theory]
    [InlineData("shape Zone {\n  Label: String\n}")]
    [InlineData("union Zone {\n  Utc\n  Local\n}")]
    [InlineData("type Zone: String")]
    public void ATypeDeclarationOfTheName_OwnsIt(string declaration)
    {
        var module = TrulicParser.Parse(
            $"module Test.OwnZone\n{declaration}\npure F(): Boolean {{ return Zone.Anything == 1; }}");

        Assert.Empty(BuiltInConstructorAnalyzer.Analyze(module, [module]));
    }

    /// <summary>
    /// A FUNCTION named <c>Zone</c> does NOT own the name. That difference is
    /// what matters. A function declares no type, so nothing in the emitted C#
    /// answers to <c>Zone</c>. The emitter maps every <c>Zone</c> path here to
    /// the runtime type, and silence would leave it un-gated.
    /// <para>
    /// <c>ZoneSurfaceRefusalTests.AFunctionNamedZone_DoesNotOwnTheName</c>
    /// takes the same module to emission and asserts what the emitter binds.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("pure Zone(t: String): String { return t; }")]
    [InlineData("extern Zone(t: String): String")]
    public void AFunctionOfTheName_DoesNotOwnIt(string declaration)
    {
        var module = TrulicParser.Parse(
            $"module Test.FnZone\n{declaration}\npure F(): Boolean {{ return Zone.Anything == 1; }}");

        var refusal = Assert.Single(BuiltInConstructorAnalyzer.Analyze(module, [module]));

        Assert.Equal(DiagnosticCodes.InvalidBuiltInConstructor, refusal.Code);
        Assert.Contains("Zone.Anything", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A VALUE named <c>Zone</c> does not own the head either. The refusal
    /// names the COLLISION rather than the zone surface. Emission preserves the
    /// binder's value-headed reading; it does not reinterpret the name through
    /// the scalar ABI.
    /// </summary>
    [Theory]
    // A parameter, which is the spelling an author reaches first.
    [InlineData("pure F(Zone: String): Boolean { return Zone.Anything == 1; }")]
    // A FIELD, which roots a path in a `check` with no parameter anywhere.
    [InlineData("shape Holder {\n  Zone: String\n\n"
        + "  check Zone.Anything == 1 rejects HolderError.Bad\n}")]
    public void AValueOfTheName_IsRefusedAsACollision(string declaration)
    {
        var module = TrulicParser.Parse(
            $"module Test.BoundZone\nerror HolderError {{\n  Bad\n}}\n{declaration}");

        var refusal = Assert.Single(BuiltInConstructorAnalyzer.Analyze(module, [module]));

        Assert.Equal(DiagnosticCodes.InvalidBuiltInConstructor, refusal.Code);
        Assert.Contains("built-in type name", refusal.Message, StringComparison.Ordinal);
        // The zone-surface remedy would send the author to the wrong place.
        Assert.DoesNotContain("carries none", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The RENDERING §3.12 gives every value stays legal on a <c>Zone.</c>
    /// path. It is the only member name that stays legal there.
    /// <para>
    /// <c>ZoneSurfaceRefusalTests.EveryIntrinsicOnAZone_IsSilentOrRefused</c>
    /// crosses the whole intrinsic vocabulary against emitted C# that Roslyn
    /// compiles. That is the axis, and this row states the one member the
    /// language names in its own diagnostics.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Zone.Utc.text")]
    [InlineData("Zone.Of(\"Europe/Stockholm\").text")]
    public void TheRenderingOfAZone_IsSilent(string expression)
    {
        Assert.Equal(["text"], IntrinsicMemberCalls.UniversalProjectionNames);
        Assert.Empty(Refusals(expression));
    }

    /// <summary>
    /// The RECEIVER SHAPE a member hangs off, crossed with three tails. The
    /// verdict turns on the shape, so the shape is an axis.
    /// <para>
    /// This gate reads the HEAD of the path and owns the <c>Zone.</c> spelling.
    /// <see cref="MemberSurfaceAnalyzer"/> owns a <c>Zone</c>-typed VALUE and
    /// reports <c>TRULIC2123</c> for a member outside the language surface.
    /// <c>probes/739-zone-value-receiver-reads-the-host</c> pins that boundary.
    /// </para>
    /// <para>
    /// The emitter lowers the last segment of a qualified name alone, so
    /// <c>Zone.Utc.text.length</c> reads <c>.text</c> as a host member. A CALL
    /// keeps its receiver, so the same tail lowers over the rendered text and
    /// stays legal.
    /// </para>
    /// </summary>
    private static readonly string[] ReceiverShapes =
    [
        "Zone.Utc",
        "Zone.Of(\"UTC\")",
        "Zone.FixedOffset(1, 0)",
        "z",
    ];

    /// <summary>
    /// The shapes above are hand-written, so a fourth constructor would miss
    /// the grid without failing anything. <c>BuiltInConstructors.Of("Zone")!.Value.Constructors</c> owns the
    /// spellings, and this crosses the list against it. The VALUE receiver has
    /// no owner and stays listed, so the count carries one more.
    /// </summary>
    [Fact]
    public void TheReceiverShapes_CoverEveryConstructor()
    {
        var heads = ReceiverShapes
            .Select(shape => shape.Split('(')[0])
            .ToList();

        Assert.All(
            BuiltInConstructors.Of("Zone")!.Value.Constructors,
            constructor => Assert.Contains($"Zone.{constructor.Name}", heads));

        Assert.Equal(BuiltInConstructors.Of("Zone")!.Value.Constructors.Count + 1, ReceiverShapes.Length);
    }

    private static readonly string[] MemberTails = [".Id", ".Id.text", ".text.length"];

    /// <summary>
    /// The full cross. A new receiver shape crosses every tail without an edit
    /// below. Every refused cell is listed. A cell that stops firing then shows
    /// up as a failure rather than as one fewer row.
    /// </summary>
    public static TheoryData<string, string, bool> EveryReceiverAndTail()
    {
        var refused = new HashSet<string>(StringComparer.Ordinal)
        {
            "Zone.Utc.Id",
            "Zone.Utc.Id.text",
            "Zone.Utc.text.length",
            "Zone.Of(\"UTC\").Id",
            "Zone.Of(\"UTC\").Id.text",
            "Zone.FixedOffset(1, 0).Id",
            "Zone.FixedOffset(1, 0).Id.text",
        };

        var data = new TheoryData<string, string, bool>();
        foreach (var receiver in ReceiverShapes)
            foreach (var tail in MemberTails)
                data.Add(receiver, tail, refused.Contains(receiver + tail));

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryReceiverAndTail))]
    public void AMemberPastAZone_IsSilentOrRefused(string receiver, string tail, bool refused)
    {
        var expression = receiver + tail;

        if (refused) Assert.Single(Refusals(expression));
        else Assert.Empty(Refusals(expression));
    }

    /// <summary>
    /// <c>Zone.Named</c> in a match-arm PATTERN reaches TRULIC2110. The binder
    /// visits an arm's subject, its guard and its body, and never its pattern.
    /// So the enclosing <c>match</c> carries the scope the pattern is read in.
    /// <para>
    /// The binder DOES visit a table row's patterns, so a path written in one
    /// is a site of its own. The two rows reach the walk by different routes.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("return match s {\n    Zone.Named(\"x\") => true\n    _ => false\n  };")]
    [InlineData("return table (s) {\n    (Zone.Utc.Id) => true\n    (_) => false\n  };")]
    public void ARefusedPathInAPattern_IsRefused(string body)
    {
        var module = Scoped(body);

        var refusal = Assert.Single(BuiltInConstructorAnalyzer.Analyze(module, [module]));
        Assert.Equal(DiagnosticCodes.InvalidBuiltInConstructor, refusal.Code);
    }

    /// <summary>
    /// A binder in one match arm does not reach the sibling arm. A binder in
    /// one table row does not reach the sibling row. A lambda parameter does
    /// not reach the expression around the lambda. The verdict turns on the
    /// answer, so it is asked PER SITE.
    /// <para>
    /// Every program below compiles and runs. A root-wide "is the name bound
    /// anywhere under here" refuses each one with a non-overridable error.
    /// </para>
    /// <para>
    /// <c>(Zone) =&gt; …</c> and <c>let Zone = …</c> do not parse, so
    /// <c>Zone =&gt; …</c> is the whole lambda axis.
    /// </para>
    /// </summary>
    [Theory]
    // A SIBLING match arm binds the name. This arm does not.
    [InlineData("return match s {\n    Ready(Zone) => false\n"
        + "    Idle => Zone.Utc.text == \"UTC\"\n  };")]
    // A SIBLING table row binds the name. This row does not.
    [InlineData("return table (s) {\n    (Ready(Zone)) => false\n"
        + "    (Idle) => Zone.Utc.text == \"UTC\"\n  };")]
    // A lambda parameter binds the name inside the lambda alone.
    [InlineData("return [1].map(Zone => Zone + 1).length == 1 && Zone.Utc.text == \"UTC\";")]
    public void ABinderOutOfScope_DoesNotRefuseThePath(string body)
    {
        Assert.Empty(BuiltInConstructorAnalyzer.Analyze(Scoped(body), [Scoped(body)]));
    }

    /// <summary>
    /// The binder IS read where it is in scope, so the per-site answer keeps
    /// the collision refusal on. An arm, a table row and a lambda body each
    /// bind their own name, and each is a row here.
    /// </summary>
    [Theory]
    // The arm that binds the name.
    [InlineData("return match s {\n    Ready(Zone) => Zone.Utc.text == \"UTC\"\n"
        + "    Idle => false\n  };")]
    // The table row that binds the name.
    [InlineData("return table (s) {\n    (Ready(Zone)) => Zone.Utc.text == \"UTC\"\n"
        + "    (Idle) => false\n  };")]
    // The lambda body.
    [InlineData("return [1].map(Zone => Zone.Utc.text == \"UTC\").length == 1;")]
    public void ABinderInScope_RefusesThePathAsACollision(string body)
    {
        var module = Scoped(body);

        var refusal = Assert.Single(BuiltInConstructorAnalyzer.Analyze(module, [module]));
        Assert.Contains("built-in type name", refusal.Message, StringComparison.Ordinal);
    }

    private static ModuleDecl Scoped(string body) =>
        TrulicParser.Parse(
            "module Test.Scoped\n"
            + "union Status {\n  Ready(Label: String)\n  Idle\n}\n"
            + "pure Rule(s: Status): Boolean\n"
            + "{\n"
            + $"  {body}\n"
            + "}");

    /// <summary>
    /// A member path on an unrelated receiver is untouched, so the analyzer
    /// keys on the built-in name rather than on the segment shape.
    /// </summary>
    [Theory]
    [InlineData("Other.Named(\"x\")")]
    [InlineData("Other.Anything")]
    public void AnUnrelatedOwner_IsUntouched(string expression)
    {
        Assert.Empty(Refusals(expression));
    }

    /// <summary>
    /// An import spelled <c>Zone</c> whose module declares the member owns
    /// the call, so the head is an import qualifier and not the built-in
    /// (#976).
    /// </summary>
    [Fact]
    public void AnImportNamedZoneThatDeclaresTheFunction_OwnsTheCall()
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib
            pure Named(s: String): Integer {
              return 7;
            }
            """);
        var app = TrulicParser.Parse("""
            module Test.App
            import Test.Lib as Zone
            pure F(s: String): Integer {
              return Zone.Named(s);
            }
            """);

        Assert.Empty(BuiltInConstructorAnalyzer.Analyze(app, [app, lib]));
    }

    /// <summary>
    /// A value whose declared type is <c>Zone</c> keeps the static reading
    /// (Color Color), so the path is judged as the built-in and not as a
    /// collision. A value of any other type stays a collision.
    /// </summary>
    [Fact]
    public void AValueOfTypeZoneNamedZone_IsJudgedAsTheBuiltIn()
    {
        var legal = TrulicParser.Parse("""
            module Test.App
            pure F(Zone: Zone): Boolean {
              return Zone.Of("UTC") == Zone.Utc;
            }
            """);
        Assert.Empty(BuiltInConstructorAnalyzer.Analyze(legal, [legal]));

        var unknown = TrulicParser.Parse("""
            module Test.App
            pure F(Zone: Zone): Zone {
              return Zone.Named("UTC");
            }
            """);
        var refusal = Assert.Single(BuiltInConstructorAnalyzer.Analyze(unknown, [unknown]));
        Assert.Contains("'Zone.Named' is not part of the `Zone` surface", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(3, refusal.Location.Line);

        var other = TrulicParser.Parse("""
            module Test.App
            pure F(Zone: String): Boolean {
              return Zone.Utc.text == "UTC";
            }
            """);
        var collision = Assert.Single(BuiltInConstructorAnalyzer.Analyze(other, [other]));
        Assert.Contains("starts at a value named `Zone`", collision.Message, StringComparison.Ordinal);
    }

    private static List<Diagnostic> Refusals(string expression)
    {
        var module = TrulicParser.Parse(
            "module Test.Zones\n"
            // `z` carries the Zone-typed VALUE receiver the grid above crosses.
            + "pure Rule(id: String, z: Zone): Boolean\n"
            + "{\n"
            + $"  return TrulicText.Of({expression}) == \"x\";\n"
            + "}");

        return BuiltInConstructorAnalyzer.Analyze(module, [module]).ToList();
    }
}
