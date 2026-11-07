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

        pure TrueBox(): BoolBox
          verify "true box" { () is { V: true } }
        { return BoolBox(Box<Boolean> { V: true }); }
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
