using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class PatternQualificationCorrectionTests
{
    private const string GenericAliasLibrary = """
        module Corrections.Library

        shape Box<T> { V: T }
        type BoolBox: Box<Boolean>
        type DateBox: Box<Date>

        union Signal { On, Off }
        type SignalBox: Box<Signal>

        pure TrueBox(): BoolBox
          verify "true box" { () is { V: true } }
        { return BoolBox(Box<Boolean> { V: true }); }

        pure SaturdayBox(): DateBox
          verify "Saturday" { () == DateBox(Box<Date> { V: Date("2026-02-07") }) }
        { return DateBox(Box<Date> { V: Date("2026-02-07") }); }

        pure SundayBox(): DateBox
          verify "Sunday" { () == DateBox(Box<Date> { V: Date("2026-02-08") }) }
        { return DateBox(Box<Date> { V: Date("2026-02-08") }); }

        pure OnBox(): SignalBox
          verify "on" { () == SignalBox(Box<Signal> { V: Signal.On }) }
        { return SignalBox(Box<Signal> { V: Signal.On }); }

        pure OffBox(): SignalBox
          verify "off" { () == SignalBox(Box<Signal> { V: Signal.Off }) }
        { return SignalBox(Box<Signal> { V: Signal.Off }); }
        """;

    public static TheoryData<string> ForeignAliasHeadConsumers => new()
    {
        {
            """
            module Corrections.Hidden

            import Corrections.Library { BoolBox, TrueBox }

            pure Pick(value: BoolBox): Integer
              verify "hidden base" { (TrueBox()) == 1 }
            { return match value { BoolBox { V: true } => 1, _ => 0 }; }
            """
        },
        {
            """
            module Corrections.Shadowed

            import Corrections.Library { BoolBox, TrueBox }

            shape Box<T> { Other: T }

            pure Pick(value: BoolBox): Integer
              verify "foreign base wins" { (TrueBox()) == 1 }
            { return match value { BoolBox { V: true } => 1, _ => 0 }; }
            """
        },
    };

    [Theory]
    [MemberData(nameof(ForeignAliasHeadConsumers))]
    public void ForeignGenericAliasHeads_KeepTheDeclaringModuleIdentity(string consumer) =>
        Compile(GenericAliasLibrary, consumer);

    public static TheoryData<string, string, string> ForeignAliasPatternCells
    {
        get
        {
            var cells = new TheoryData<string, string, string>();
            foreach (var head in new[] { "Named", "Headless", "NestedHeadless" })
            foreach (var nestedCase in new[] { "DayOfWeek", "Variant" })
            foreach (var importShape in new[] { "HiddenBase", "LocalCollision" })
                cells.Add(head, nestedCase, importShape);
            return cells;
        }
    }

    [Theory]
    [MemberData(nameof(ForeignAliasPatternCells))]
    public void ForeignAliasPatterns_QualifyEveryHeadCaseAndImportShape(
        string head,
        string nestedCase,
        string importShape)
    {
        var alias = nestedCase == "DayOfWeek" ? "DateBox" : "SignalBox";
        var matchingFactory = nestedCase == "DayOfWeek" ? "SaturdayBox" : "OnBox";
        var missingFactory = nestedCase == "DayOfWeek" ? "SundayBox" : "OffBox";
        var nestedPattern = nestedCase == "DayOfWeek"
            ? "Date { DayOfWeek: Saturday }"
            : "On";
        var subjectType = head == "NestedHeadless" ? $"Option<{alias}>" : alias;
        var pattern = head switch
        {
            "Named" => $"{alias} {{ V: {nestedPattern} }}",
            "Headless" => $"{{ V: {nestedPattern} }}",
            _ => $"Some({{ V: {nestedPattern} }})",
        };
        var matchingValue = head == "NestedHeadless" ? $"Some({matchingFactory}())" : $"{matchingFactory}()";
        var missingValue = head == "NestedHeadless" ? $"Some({missingFactory}())" : $"{missingFactory}()";
        var localCollision = importShape == "LocalCollision"
            ? "shape Box<T> { Other: T }"
            : "";
        var moduleName = $"Corrections.Extension.{head}{nestedCase}{importShape}";
        var assembly = Compile(GenericAliasLibrary, $$"""
            module {{moduleName}}

            import Corrections.Library { {{alias}}, {{matchingFactory}}, {{missingFactory}} }

            {{localCollision}}

            pure Pick(value: {{subjectType}}): Integer
              verify "matching" { ({{matchingValue}}) == 1 }
              verify "missing" { ({{missingValue}}) == 0 }
            { return match value { {{pattern}} => 1, _ => 0 }; }

            pure Run(): Integer
              verify "foreign alias pattern" { () == 10 }
            { return Pick({{matchingValue}}) * 10 + Pick({{missingValue}}); }
            """);

        var functions = assembly.GetType($"{moduleName}.{head}{nestedCase}{importShape}Functions", throwOnError: true)!;
        Assert.Equal(10L, functions.GetMethod("Run")!.Invoke(null, []));
    }

    public static TheoryData<string, string> ScalarMemberCasePositions => new()
    {
        {
            "OptionPayload",
            """
            let saturday: Option<Date> = Some(Date("2026-02-07"));
            let sunday: Option<Date> = Some(Date("2026-02-08"));
            let first: Integer = match saturday { Some(Date { DayOfWeek: Saturday }) => 1, _ => 0 };
            let second: Integer = match sunday { Some(Date { DayOfWeek: Saturday }) => 1, _ => 0 };
            return first * 10 + second;
            """
        },
        {
            "UnionPayload",
            """
            let saturday: Slot = Slot.Full(Date("2026-02-07"));
            let sunday: Slot = Slot.Full(Date("2026-02-08"));
            let first: Integer = match saturday { Full { Value: Date { DayOfWeek: Saturday } } => 1, _ => 0 };
            let second: Integer = match sunday { Full { Value: Date { DayOfWeek: Saturday } } => 1, _ => 0 };
            return first * 10 + second;
            """
        },
        {
            "ShapeField",
            """
            let saturday: Holder = Holder { Value: Date("2026-02-07") };
            let sunday: Holder = Holder { Value: Date("2026-02-08") };
            let first: Integer = match saturday { Holder { Value: Date { DayOfWeek: Saturday } } => 1, _ => 0 };
            let second: Integer = match sunday { Holder { Value: Date { DayOfWeek: Saturday } } => 1, _ => 0 };
            return first * 10 + second;
            """
        },
    };

    [Theory]
    [MemberData(nameof(ScalarMemberCasePositions))]
    public void ScalarMemberCases_QualifyInsideOptionUnionAndShapePositions(string position, string body)
    {
        var builtInUnionMembers = TemporalMembers.All
            .Where(member => member.Arity == 0
                && ScalarMemberPatterns.Scalars.Contains(member.Receiver, StringComparer.Ordinal)
                && VariantDomains.IsBuiltInUnionName(member.Result))
            .Select(member => $"{member.Receiver}.{member.Name}:{member.Result}")
            .OrderBy(member => member, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(["Date.DayOfWeek:DayOfWeek"], builtInUnionMembers);

        var moduleName = "Corrections." + position;
        var assembly = Compile($$"""
            module {{moduleName}}

            union Slot { Full(Value: Date), Empty }
            shape Holder { Value: Date }

            pure Run(): Integer
              verify "member case" { () == 10 }
            {
            {{body.ReplaceLineEndings("\n")}}
            }
            """);

        var functions = assembly.GetType($"{moduleName}.{position}Functions", throwOnError: true)!;
        Assert.Equal(10L, functions.GetMethod("Run")!.Invoke(null, []));
    }

    private static Assembly Compile(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(diagnostic => diagnostic.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(diagnostic => $"  {diagnostic.Code}: {diagnostic.Message}")));

        var paths = Enumerable.Range(0, modules.Count).Select(index => $"Module{index}.trulic").ToList();
        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "PatternQualificationCorrections_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "pattern qualification corrections");
        return Assembly.Load(pe.ToArray());
    }
}
