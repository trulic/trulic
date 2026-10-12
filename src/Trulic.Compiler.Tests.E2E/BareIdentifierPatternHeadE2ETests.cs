using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A bare name at the top of a <c>match</c> arm or a <c>table</c> cell is a
/// variant reference: Trulic has no binding pattern (§4.7.6). Over a subject
/// whose type declares no variants, TRULIC2100 refuses it (#674).
/// <para>
/// <see cref="SilenceCells"/> are legal programs over the same constructs:
/// variant heads through every union route, <c>Some</c>/<c>None</c>,
/// literals, <c>true</c>/<c>false</c>, comparisons, the wildcard, and a bare
/// name in a payload position, which binds. Each cell must analyse with no
/// diagnostic, compile, and select the arm by execution.
/// <see cref="RefusalCells"/> write a bare name over a subject that types to no
/// union. Each must be refused with exactly one TRULIC2100 at the name.
/// </para>
/// </summary>
public class BareIdentifierPatternHeadE2ETests
{
    [AxisWithNoOwner(
        "the legal top-level arm forms over a subject, from §4.7.6's pattern grammar: variant "
        + "heads of a union reached directly, through an alias, by import and through an "
        + "imported alias; Some/None over Option, including a nested variant head and a payload "
        + "binding; literals, comparisons and true/false over a primitive or an alias over one")]
    public enum LegalHead
    {
        UnionPositional,
        UnionNamed,
        AliasOverUnion,
        ImportedUnion,
        ImportedAliasOverUnion,
        OptionOfInteger,
        OptionOfUnion,
        OptionOfShape,
        IntegerLiteral,
        IntegerComparison,
        Boolean,
        String,
        AliasOverPrimitive,
    }

    [AxisWithNoOwner(
        "the subject types that declare no variants and that a parameter can carry: each "
        + "built-in scalar, a declared shape and entity, an alias and an alias chain over a "
        + "primitive, Option and List over a scalar, a shape or a union, and the shape and the "
        + "alias reached by import")]
    public enum NoVariantType
    {
        Integer,
        Decimal,
        String,
        Boolean,
        Date,
        Shape,
        Entity,
        AliasOverPrimitive,
        AliasChainOverPrimitive,
        OptionOfInteger,
        OptionOfShape,
        OptionOfUnion,
        ListOfInteger,
        ImportedShape,
        ImportedAliasOverPrimitive,
    }

    [AxisWithNoOwner(
        "what a bare name can denote in the consuming scope: nothing, another parameter of "
        + "the function, or a variant of a union the subject is not")]
    public enum BareName { Fresh, Parameter, OtherUnionVariant }

    [AxisWithNoOwner(
        "the two constructs whose top-level patterns TRULIC2100 judges: a match arm and a "
        + "table row cell")]
    public enum PatternSite { Match, Table }

    [AxisWithNoOwner(
        "the binder routes a subject types through other than a parameter: a let, a member "
        + "path, a call that cannot reject (a function, a UFCS call, an intrinsic member and a "
        + "temporal member), a temporal member that rejects, the call form of a zero-argument "
        + "intrinsic, a lambda parameter and an arm "
        + "payload binding. A table column is a name, so only the let and the payload binding "
        + "reach a column")]
    public enum SubjectRoute
    {
        Let,
        MemberPath,
        TotalCall,
        UfcsCall,
        IntrinsicMemberCall,
        ZeroArgumentCallForm,
        TotalTemporalMemberCall,
        RejectingTemporalMemberCall,
        LambdaParameter,
        ArmPayload,
        TableLet,
        TableArmPayload,
    }

    private sealed record Family(
        string Decls, string Type, string Make, string[] Arms, long Hit, long Miss, string? Lib = null, string Imports = "");

    private const string ShapeDecl = "union Shape {\n  Circle(Radius: Integer)\n  Point\n}";

    private const string MakeShape = """
        pure Make(n: Integer): Shape
          verify "make" {
            (4) == Shape.Circle(4)
            (0) == Shape.Point
          }
        {
          if (n > 0) {
            return Shape.Circle(n);
          }
          return Shape.Point;
        }
        """;

    private static Family Legal(LegalHead head) => head switch
    {
        LegalHead.UnionPositional => new(ShapeDecl + "\n\n" + MakeShape, "Shape", "", ["Circle(r) => r", "Point => 0"], 4, 0),
        LegalHead.UnionNamed => new(ShapeDecl + "\n\n" + MakeShape, "Shape", "", ["Circle { Radius: r } => r", "Point => 0"], 4, 0),
        LegalHead.AliasOverUnion => new(
            ShapeDecl + "\n\ntype SA: Shape\n\n" + MakeShape.Replace("): Shape", "): SA", StringComparison.Ordinal),
            "SA", "", ["Circle(r) => r", "Point => 0"], 4, 0),
        LegalHead.ImportedUnion => new(
            "", "Shape", "", ["Circle(r) => r", "Point => 0"], 4, 0,
            Lib: "module Probe.Lib\n\n" + ShapeDecl + "\n\n" + MakeShape, Imports: "import Probe.Lib { Shape, Make }"),
        LegalHead.ImportedAliasOverUnion => new(
            "", "SA", "", ["Circle(r) => r", "Point => 0"], 4, 0,
            Lib: "module Probe.Lib\n\n" + ShapeDecl + "\n\ntype SA: Shape\n\n"
                 + MakeShape.Replace("): Shape", "): SA", StringComparison.Ordinal),
            Imports: "import Probe.Lib { SA, Make }"),
        LegalHead.OptionOfInteger => new(
            MakeOf("Option<Integer>", "Some(n)", "None", "Some(4)", "None"),
            "Option<Integer>", "", ["Some(v) => v", "None => 0"], 4, 0),
        LegalHead.OptionOfUnion => new(
            ShapeDecl + "\n\n" + MakeOf("Option<Shape>", "Some(Shape.Circle(n))", "None", "Some(Shape.Circle(4))", "None"),
            "Option<Shape>", "", ["Some(Circle(r)) => r", "_ => 0"], 4, 0),
        LegalHead.OptionOfShape => new(
            "shape Box {\n  Width: Integer\n}\n\n"
            + MakeOf("Option<Box>", "Some(Box { Width: n })", "None", "Some(Box { Width: 4 })", "None"),
            "Option<Box>", "", ["Some(b) => b.Width", "None => 0"], 4, 0),
        LegalHead.IntegerLiteral => new(
            MakeOf("Integer", "n", "0", "4", "0"), "Integer", "", ["4 => 4", "_ => 0"], 4, 0),
        LegalHead.IntegerComparison => new(
            MakeOf("Integer", "n", "0", "4", "0"), "Integer", "", [">= 1 => 4", "_ => 0"], 4, 0),
        LegalHead.Boolean => new(
            MakeOf("Boolean", "true", "false", "true", "false"), "Boolean", "", ["true => 4", "false => 0"], 4, 0),
        LegalHead.String => new(
            MakeOf("String", "\"a\"", "\"b\"", "\"a\"", "\"b\""), "String", "", ["\"a\" => 4", "_ => 0"], 4, 0),
        _ => new(
            "type Money: Decimal\n\n" + MakeOf("Money", "20.0", "1.0", "Money(20.0)", "Money(1.0)"),
            "Money", "", [">= 10.0 => 4", "_ => 0"], 4, 0),
    };

    /// <summary>A <c>Make(n)</c> that returns <paramref name="hit"/> for a
    /// positive <c>n</c> and <paramref name="miss"/> otherwise.</summary>
    private static string MakeOf(string type, string hit, string miss, string hitRow, string missRow) => $$"""
        pure Make(n: Integer): {{type}}
          verify "make" {
            (4) == {{hitRow}}
            (0) == {{missRow}}
          }
        {
          if (n > 0) {
            return {{hit}};
          }
          return {{miss}};
        }
        """;

    private static Family NoVariants(NoVariantType type) => type switch
    {
        NoVariantType.Integer => new(MakeOf("Integer", "n", "0", "4", "0"), "Integer", "", [], 0, 0),
        NoVariantType.Decimal => new(MakeOf("Decimal", "1.5", "2.5", "1.5", "2.5"), "Decimal", "", [], 0, 0),
        NoVariantType.String => new(MakeOf("String", "\"a\"", "\"b\"", "\"a\"", "\"b\""), "String", "", [], 0, 0),
        NoVariantType.Boolean => new(MakeOf("Boolean", "true", "false", "true", "false"), "Boolean", "", [], 0, 0),
        NoVariantType.Date => new(
            MakeOf("Date", "Date(\"2026-01-01\")", "Date(\"2026-01-02\")", "Date(\"2026-01-01\")", "Date(\"2026-01-02\")"),
            "Date", "", [], 0, 0),
        NoVariantType.Shape => new(
            "shape Box {\n  Width: Integer\n}\n\n" + MakeOf("Box", "Box { Width: n }", "Box { Width: 0 }", "Box { Width: 4 }", "Box { Width: 0 }"),
            "Box", "", [], 0, 0),
        NoVariantType.Entity => new(
            "entity Acc {\n  Id: Integer\n  Name: String\n}\n\n"
            + MakeOf("Acc", "Acc { Id: n, Name: \"a\" }", "Acc { Id: 0, Name: \"b\" }",
                "Acc { Id: 4, Name: \"a\" }", "Acc { Id: 0, Name: \"b\" }"),
            "Acc", "", [], 0, 0),
        NoVariantType.AliasOverPrimitive => new(
            "type Money: Decimal\n\n" + MakeOf("Money", "20.0", "1.0", "Money(20.0)", "Money(1.0)"), "Money", "", [], 0, 0),
        NoVariantType.AliasChainOverPrimitive => new(
            "type Count: Integer\n\ntype Small: Count\n\n" + MakeOf("Small", "n", "0", "Small(4)", "Small(0)"), "Small", "", [], 0, 0),
        NoVariantType.OptionOfInteger => new(
            MakeOf("Option<Integer>", "Some(n)", "None", "Some(4)", "None"), "Option<Integer>", "", [], 0, 0),
        NoVariantType.OptionOfShape => new(
            "shape Box {\n  Width: Integer\n}\n\n"
            + MakeOf("Option<Box>", "Some(Box { Width: n })", "None", "Some(Box { Width: 4 })", "None"),
            "Option<Box>", "", [], 0, 0),
        NoVariantType.OptionOfUnion => new(
            ShapeDecl + "\n\n" + MakeOf("Option<Shape>", "Some(Shape.Circle(n))", "None", "Some(Shape.Circle(4))", "None"),
            "Option<Shape>", "", [], 0, 0),
        NoVariantType.ListOfInteger => new(
            MakeOf("List<Integer>", "[n]", "[]", "[4]", "[]"), "List<Integer>", "", [], 0, 0),
        NoVariantType.ImportedShape => new(
            "", "Box", "", [], 0, 0,
            Lib: "module Probe.Lib\n\nshape Box {\n  Width: Integer\n}\n\n"
                 + MakeOf("Box", "Box { Width: n }", "Box { Width: 0 }", "Box { Width: 4 }", "Box { Width: 0 }"),
            Imports: "import Probe.Lib { Box, Make }"),
        _ => new(
            "", "Money", "", [], 0, 0,
            Lib: "module Probe.Lib\n\ntype Money: Decimal\n\n" + MakeOf("Money", "20.0", "1.0", "Money(20.0)", "Money(1.0)"),
            Imports: "import Probe.Lib { Money, Make }"),
    };

    public static TheoryData<LegalHead, PatternSite> SilenceCells()
    {
        var data = new TheoryData<LegalHead, PatternSite>();
        foreach (var head in Enum.GetValues<LegalHead>())
            foreach (var site in Enum.GetValues<PatternSite>())
                data.Add(head, site);
        return data;
    }

    public static TheoryData<NoVariantType, BareName, PatternSite> RefusalCells()
    {
        var data = new TheoryData<NoVariantType, BareName, PatternSite>();
        foreach (var type in Enum.GetValues<NoVariantType>())
            foreach (var name in Enum.GetValues<BareName>())
                foreach (var site in Enum.GetValues<PatternSite>())
                    data.Add(type, name, site);
        return data;
    }

    public static TheoryData<SubjectRoute> RouteCells()
    {
        var data = new TheoryData<SubjectRoute>();
        foreach (var route in Enum.GetValues<SubjectRoute>())
            data.Add(route);
        return data;
    }

    [Fact]
    public void TheGrids_AreTheFullCrosses()
    {
        Assert.Equal(13 * 2, SilenceCells().Count);
        Assert.Equal(15 * 3 * 2, RefusalCells().Count);
        Assert.Equal(12, RouteCells().Count);
    }

    // -----------------------------------------------------------------------
    // Silence: every legal top-level form, and a payload binding
    // -----------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(SilenceCells))]
    public void LegalArm_IsSilent_AndSelectsTheArm(LegalHead head, PatternSite site)
    {
        var family = Legal(head);
        var app = App(family, family.Arms, site, extraParam: "k: Integer", rowsSuffix: ", 1");
        var sources = family.Lib is null ? new[] { app } : [family.Lib, app];

        var diagnostics = Analyze(sources);
        Assert.True(diagnostics.Count == 0,
            "A legal arm must be silent:\n" + Render(diagnostics) + "\n" + app);

        var assembly = Compile(sources);
        var ns = family.Lib is null ? "Probe.App" : "Probe.Lib";
        Assert.Equal(family.Hit, Classify(assembly, Make(assembly, ns, 4L)));
        Assert.Equal(family.Miss, Classify(assembly, Make(assembly, ns, 0L)));
    }

    // -----------------------------------------------------------------------
    // Refusal: a bare name over a subject with no variants
    // -----------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(RefusalCells))]
    public void BareName_OverASubjectWithNoVariants_IsRefused(NoVariantType type, BareName bare, PatternSite site)
    {
        var family = NoVariants(type);
        var name = bare switch
        {
            BareName.Fresh => "m",
            BareName.Parameter => "k",
            _ => "Ping",
        };
        var decls = family.Decls + "\n\nunion Signal {\n  Ping\n  Pong\n}";
        var app = App(family with { Decls = decls }, [$"{name} => 1", "_ => 0"], site,
            extraParam: "k: Integer", rowsSuffix: ", 1", expectHit: 0, expectMiss: 0);
        var sources = family.Lib is null ? new[] { app } : [family.Lib, app];

        AssertSoleRefusal(Analyze(sources), app, name,
            site == PatternSite.Match ? "match subject" : "table input", "s", family.Type, site);
    }

    /// <summary>
    /// The subject's own shape or entity name lowered to a host type pattern,
    /// which compiled and matched every value. Trulic has no type pattern, so it
    /// is refused, with a message that does not claim the arm never matches.
    /// </summary>
    [Theory]
    [InlineData(NoVariantType.Shape, "Box", PatternSite.Match)]
    [InlineData(NoVariantType.Shape, "Box", PatternSite.Table)]
    [InlineData(NoVariantType.Entity, "Acc", PatternSite.Match)]
    [InlineData(NoVariantType.Entity, "Acc", PatternSite.Table)]
    [InlineData(NoVariantType.ImportedShape, "Box", PatternSite.Match)]
    public void TheSubjectsOwnTypeName_IsRefused_AsNoTypePattern(NoVariantType type, string name, PatternSite site)
    {
        var family = NoVariants(type);
        var app = App(family, [$"{name} => 1", "_ => 0"], site,
            extraParam: "k: Integer", rowsSuffix: ", 1", expectHit: 0, expectMiss: 0);
        var sources = family.Lib is null ? new[] { app } : [family.Lib, app];

        var diagnostics = Analyze(sources);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diagnostic.Code);
        var noun = site == PatternSite.Match ? "match subject" : "table input";
        Assert.Equal(
            $"Pattern '{name}' names the type of the {noun}, not a variant: {noun} 's' has type '{name}', "
            + "and Trulic has no type pattern. Write `_` to match every value.",
            diagnostic.Message);
        var marker = site == PatternSite.Match ? $"{name} =>" : $"({name},";
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.TrimStart().StartsWith(marker, StringComparison.Ordinal));
        Assert.Equal((line + 1, lines[line].IndexOf(marker, StringComparison.Ordinal) + (site == PatternSite.Match ? 1 : 2)),
            (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>
    /// The subject routes other than a parameter. The binder types every one,
    /// so each is refused at the name, with two exceptions. Over a member call
    /// that rejects, the match is the handling form (#860): a bare name that
    /// names no kind binds the success value, and an unread binding gets the
    /// handling form's own TRULIC2100. The
    /// call form <c>[s.Width].length()</c> is typed as its parenless form
    /// (#1105, <c>probes/1105-a-bare-name-over-a-zero-argument-call-form</c>).
    /// </summary>
    [Theory]
    [MemberData(nameof(RouteCells))]
    public void BareName_ReachedThroughEachRoute_IsRefused_UnlessTheCallRejects(SubjectRoute route)
    {
        string Over(string subject) => $"return match {subject} {{\n    m => 1\n    _ => 0\n  }};";
        var type = "Integer";
        var (body, subject, subjectNoun, site) = route switch
        {
            SubjectRoute.Let => ("let t = s.Width;\n  return match t {\n    m => 1\n    _ => 0\n  };", "t", "match subject", PatternSite.Match),
            SubjectRoute.MemberPath => (Over("s.Width"), "s.Width", "match subject", PatternSite.Match),
            SubjectRoute.TotalCall => (Over("Twice(s.Width)"), "Twice(s.Width)", "match subject", PatternSite.Match),
            SubjectRoute.UfcsCall => (Over("s.Width.Twice()"), "Twice(s.Width)", "match subject", PatternSite.Match),
            SubjectRoute.IntrinsicMemberCall => (Over("[s.Width].count(x => x > 0)"), "[s.Width].count(x => x > 0)", "match subject", PatternSite.Match),
            SubjectRoute.ZeroArgumentCallForm => (Over("[s.Width].length()"), "[s.Width].length()", "match subject", PatternSite.Match),
            SubjectRoute.TotalTemporalMemberCall => (Over("day.plusClamping(span)"), "day.plusClamping(span)", "match subject", PatternSite.Match),
            SubjectRoute.RejectingTemporalMemberCall => (Over("day.plus(span)"), "", "match subject", PatternSite.Match),
            SubjectRoute.LambdaParameter => (
                "let hit = [s.Width].any(x => match x {\n    m => true\n    _ => false\n  });\n  if (hit) {\n    return 1;\n  }\n  return 0;",
                "x", "match subject", PatternSite.Match),
            SubjectRoute.ArmPayload => (
                "return match Wrap(s.Width) {\n    Held(w) => match w {\n      m => 1\n      _ => 0\n    }\n    Empty => 0\n  };",
                "w", "match subject", PatternSite.Match),
            SubjectRoute.TableLet => (
                "let t = s.Width;\n  return table (t, k) {\n    (m, _) => 1\n    (_, _) => 0\n  };",
                "t", "table input", PatternSite.Table),
            _ => (
                "return match Wrap(s.Width) {\n    Held(w) => table (w, k) {\n      (m, _) => 1\n      (_, _) => 0\n    }\n    Empty => 0\n  };",
                "w", "table input", PatternSite.Table),
        };
        var app = $$"""
            module Probe.App

            shape Box {
              Width: Integer
            }

            union Slot {
              Held(Value: Integer)
              Empty
            }

            pure Twice(n: Integer): Integer
              verify "twice" {
                (2) == 4
              }
            {
              return n * 2;
            }

            pure Wrap(n: Integer): Slot
              verify "wrap" {
                (4) == Slot.Held(4)
                (0) == Slot.Empty
              }
            {
              if (n > 0) {
                return Slot.Held(n);
              }
              return Slot.Empty;
            }

            pure Classify(s: Box, k: Integer, day: Date, span: CalendarDuration): Integer
              verify "rows" {
                (Box { Width: 4 }, 1, Date("2026-01-31"), CalendarDuration.Months(1)) == 0
                (Box { Width: 0 }, 1, Date("2026-01-31"), CalendarDuration.Months(1)) == 0
              }
            {
              {{body}}
            }
            """;

        var diagnostics = Analyze([app]);
        if (route is SubjectRoute.RejectingTemporalMemberCall)
        {
            // The handling form reads `m` as a binding of the success value, not
            // as a variant the subject cannot have. The arm never reads it, so
            // it is the handling form's own refusal.
            var refusal = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnknownVariantPattern);
            Assert.Equal(
                "Pattern 'm' names no kind of 'CalendarShiftFault', and as a binding the arm never reads it; "
                + "check the spelling, or write `_`",
                refusal.Message);
            return;
        }
        if (route == SubjectRoute.TotalTemporalMemberCall) type = "Date";
        AssertSoleRefusal(diagnostics, app, "m", subjectNoun, subject, type, site);
    }

    // -----------------------------------------------------------------------
    // Fixture
    // -----------------------------------------------------------------------

    private static void AssertSoleRefusal(
        List<Diagnostic> diagnostics, string app, string name, string subjectNoun, string subject, string type,
        PatternSite site)
    {
        var diagnostic = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(diagnostics.Count == 1, "Only the refusal is expected:\n" + Render(diagnostics) + "\n" + app);
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diagnostic.Code);
        var tail = site == PatternSite.Match
            ? "The arm can never match; write `_`, a literal or a comparison, and read the subject in a guard."
            : "The row can never match; write `_`, a literal or a comparison, and read the input in the result.";
        Assert.Equal(
            $"Pattern '{name}' names no variant: {subjectNoun} '{subject}' has type '{type}', which declares "
            + $"no variants, and Trulic has no binding pattern. {tail}",
            diagnostic.Message);

        var marker = site == PatternSite.Match ? $"{name} =>" : $"({name},";
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.TrimStart().StartsWith(marker, StringComparison.Ordinal));
        Assert.Equal(line + 1, diagnostic.Location.Line);
        Assert.Equal(lines[line].IndexOf(name, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
    }

    private static string App(
        Family family, string[] arms, PatternSite site, string extraParam, string rowsSuffix,
        long? expectHit = null, long? expectMiss = null)
    {
        var body = site == PatternSite.Match
            ? "return match s {\n" + string.Concat(arms.Select(a => $"    {a}\n")) + "  };"
            : "return table (s, k) {\n" + string.Concat(arms.Select(TableRow)) + "  };";
        return $$"""
            module Probe.App

            {{family.Imports}}

            {{family.Decls}}

            pure Classify(s: {{family.Type}}, {{extraParam}}): Integer
              verify "rows" {
                (Make(4){{rowsSuffix}}) == {{expectHit ?? family.Hit}}
                (Make(0){{rowsSuffix}}) == {{expectMiss ?? family.Miss}}
              }
            {
              {{body}}
            }
            """;
    }

    private static string TableRow(string arm)
    {
        var split = arm.IndexOf(" => ", StringComparison.Ordinal);
        return $"    ({arm[..split]}, _) => {arm[(split + 4)..]}\n";
    }

    private static string Render(IEnumerable<Diagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => $"  {d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));

    private static List<Diagnostic> Analyze(IEnumerable<string> sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics.ToList();

    private static Assembly Compile(IEnumerable<string> sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "BareHead_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A legal top-level pattern emitted C# that does not compile");
        return Assembly.Load(pe.ToArray());
    }

    private static object Make(Assembly assembly, string ns, long n)
    {
        var owner = ns == "Probe.App" ? "Probe.App.AppFunctions" : "Probe.Lib.LibFunctions";
        return assembly.GetType(owner)!
            .GetMethod("Make", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [n])!;
    }

    private static object Classify(Assembly assembly, object subject) =>
        assembly.GetType("Probe.App.AppFunctions")!
            .GetMethod("Classify", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [subject, 1L])!;
}
