using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

public class ScalarAliasHeadPatternGridTests
{
    [AxisWithNoOwner("A base-chain head or no head is accepted; a sibling head is refused.")]
    public enum ScalarAliasHeadSpelling { Base, Alias, AliasOfAlias, Headless, Sibling }
    [AxisWithNoOwner("These are all scalar-pattern positions whose lowering consumes the typed meaning.")]
    public enum ScalarAliasPatternPosition { TopLevel, Payload, PositionalPayload, Some, ShapeField, DecisionTable }
    [AxisWithNoOwner("The scalar pattern either closes its position or constrains one member.")]
    public enum ScalarAliasPatternCompleteness { Total, Partial }
    [AxisWithNoOwner("A whole-value binder exercises alias lowering beside the scalar pattern.")]
    public enum ScalarAliasBinderArm { None, Binder }
    // The emitted grid omits DecisionTable x DeadTail: a table keeps a row
    // TRULIC2013 calls dead, so `(_, _) => 0` then `(_, _) => 80` fails in C#
    // with CS8510 whatever the head. The refusal theory below keeps those cells.
    [AxisWithNoOwner("A tail after the closing arm must be diagnosed and omitted from emission.")]
    public enum ScalarAliasDeadTail { None, DeadTail }

    private sealed record Cell(
        string Method, int Start, int End, long Expected, ScalarAliasHeadSpelling Spelling,
        ScalarAliasPatternPosition Position, ScalarAliasPatternCompleteness Completeness,
        ScalarAliasBinderArm Binder, ScalarAliasDeadTail DeadTail);

    [Fact]
    public void AliasWrittenScalarHeads_AgreeAcrossEveryGridDimension()
    {
        var source = new StringBuilder("""
            module Test.AliasScalarHeads

            type Name: String
            type DisplayName: Name
            type SiblingName: String
            union Holder {
              Holds(Value: DisplayName)
              Empty
            }
            shape Wrapper { Value: DisplayName }

            """.ReplaceLineEndings("\n"));
        var cells = new List<Cell>();
        foreach (var spelling in Enum.GetValues<ScalarAliasHeadSpelling>()
                     .Where(value => value != ScalarAliasHeadSpelling.Sibling))
        foreach (var position in Enum.GetValues<ScalarAliasPatternPosition>())
        foreach (var completeness in Enum.GetValues<ScalarAliasPatternCompleteness>())
        foreach (var binder in Enum.GetValues<ScalarAliasBinderArm>())
        foreach (var deadTail in Enum.GetValues<ScalarAliasDeadTail>()
                     .Where(value => position != ScalarAliasPatternPosition.DecisionTable
                                     || value == ScalarAliasDeadTail.None))
        {
            var head = spelling switch
            {
                ScalarAliasHeadSpelling.Base => "String",
                ScalarAliasHeadSpelling.Alias => "Name",
                ScalarAliasHeadSpelling.AliasOfAlias => "DisplayName",
                ScalarAliasHeadSpelling.Headless => "",
                _ => "SiblingName",
            };
            var method = $"Cell{spelling}{position}{completeness}{binder}{deadTail}";
            var total = completeness == ScalarAliasPatternCompleteness.Total;
            var principal = total ? $"{head} {{ Length: n }} => n" : $"{head} {{ Length: 3 }} => 3";
            var (parameter, first, second, third, arms) = position switch
            {
                ScalarAliasPatternPosition.TopLevel => ("value: DisplayName", "\"abc\"", "\"x\"", null, principal),
                ScalarAliasPatternPosition.Payload => ("value: Holder", "Holder.Holds(\"abc\")", "Holder.Holds(\"x\")", "Empty",
                    total ? $"Holds {{ Value: {head} {{ Length: n }} }} => n\n    Empty => 0" : $"Holds {{ Value: {head} {{ Length: 3 }} }} => 3"),
                ScalarAliasPatternPosition.PositionalPayload => ("value: Holder", "Holder.Holds(\"abc\")", "Holder.Holds(\"x\")", "Empty",
                    total ? $"Holds({head} {{ Length: n }}) => n\n    Empty => 0" : $"Holds({head} {{ Length: 3 }}) => 3"),
                ScalarAliasPatternPosition.Some => ("value: Option<DisplayName>", "Some(\"abc\")", "Some(\"x\")", "None",
                    total ? $"Some({head} {{ Length: n }}) => n\n    None => 0" : $"Some({head} {{ Length: 3 }}) => 3"),
                ScalarAliasPatternPosition.ShapeField => ("value: Wrapper", "Wrapper { Value: \"abc\" }", "Wrapper { Value: \"x\" }", null,
                    total ? $"Wrapper {{ Value: {head} {{ Length: n }} }} => n" : $"Wrapper {{ Value: {head} {{ Length: 3 }} }} => 3"),
                _ => ("value: DisplayName, flag: Boolean", "\"abc\", true", "\"x\", true", null,
                    total ? $"({head} {{ Length: n }}, _) => n" : $"({head} {{ Length: 3 }}, true) => 3"),
            };
            arms += TailArms(position, completeness, binder, deadTail);
            var start = source.ToString().Count(ch => ch == '\n') + 1;
            source.Append($$"""
                pure Pick{{method}}({{parameter}}): Integer {
                  return {{Subject(position)}} {
                    {{arms}}
                  };
                }
                pure {{method}}(): Integer {
                  return Pick{{method}}({{first}}) + Pick{{method}}({{second}}){{(third is null ? "" : $" + Pick{method}({third})")}};
                }

                """.ReplaceLineEndings("\n"));
            var end = source.ToString().Count(ch => ch == '\n') + 1;
            cells.Add(new Cell(method, start, end, total ? 4 : 3,
                spelling, position, completeness, binder, deadTail));
        }

        var module = TrulicParser.Parse(source.ToString());
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic =>
            diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
            && diagnostic.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Code is
            DiagnosticCodes.NonExhaustiveVariantMatch or DiagnosticCodes.GuardedArmCannotCloseMatch
                or DiagnosticCodes.NonExhaustiveValueMatch or DiagnosticCodes.DeclaredTypeMismatch);
        int DeadCount(Cell cell) => analysis.Diagnostics.Count(diagnostic =>
            diagnostic.Code is DiagnosticCodes.UnreachableMatchArm or DiagnosticCodes.UnreachableTableRow
            && diagnostic.Location.Line >= cell.Start && diagnostic.Location.Line < cell.End);

        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, ["AliasScalarHeads.trulic"], null, out var branchTables);
        var compilation = CSharpCompilation.Create(
            "ScalarAliasHeadPatternGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        // A table emits as a switch with no fallback arm, so C# cannot see a
        // cover only Trulic judges (a total scalar row, or every union case).
        bool TableCover(Microsoft.CodeAnalysis.Diagnostic diagnostic) =>
            diagnostic.Id is "CS8509" or "CS8846"
            && diagnostic.Location.GetMappedLineSpan().StartLinePosition.Line + 1 is var line
            && cells.Any(cell => cell.Position == ScalarAliasPatternPosition.DecisionTable
                                 && line >= cell.Start && line < cell.End);
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic =>
            diagnostic.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Warning
                or Microsoft.CodeAnalysis.DiagnosticSeverity.Error
            && !TableCover(diagnostic));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "alias-written scalar-pattern grid");
        var functions = Assembly.Load(pe.ToArray()).GetType(
            "Test.AliasScalarHeads.AliasScalarHeadsFunctions", throwOnError: true)!;
        foreach (var cell in cells)
            Assert.Equal(cell.Expected, functions.GetMethod(cell.Method)!.Invoke(null, []));

        foreach (var group in cells.GroupBy(cell =>
                     (cell.Position, cell.Completeness, cell.Binder, cell.DeadTail)))
        {
            IReadOnlyList<int>? baseline = null;
            int? baseDead = null;
            foreach (var cell in group.OrderBy(cell => cell.Spelling))
            {
                var outcomes = Assert.Single(branchTables[$"Test.AliasScalarHeads.Pick{cell.Method}"])
                    .Outcomes.Select(outcome => outcome.OutcomeId).ToList();
                baseline ??= outcomes;
                Assert.Equal(baseline, outcomes);
                baseDead ??= DeadCount(cell);
                Assert.Equal(baseDead, DeadCount(cell));
            }
            if (group.Key.Position == ScalarAliasPatternPosition.TopLevel)
            {
                var expected = (group.Key.Completeness == ScalarAliasPatternCompleteness.Total
                        && group.Key.Binder == ScalarAliasBinderArm.Binder ? 1 : 0)
                    + (group.Key.DeadTail == ScalarAliasDeadTail.DeadTail ? 1 : 0);
                Assert.Equal(expected, baseDead);
            }
        }
        Assert.Equal(4 * (5 * 2 * 2 * 2 + 2 * 2), cells.Count);
    }

    /// <summary>The arms after the scalar pattern: a closer when it is
    /// partial, a whole-value binder, and a dead tail. A table cell writes
    /// each as a row over both columns.</summary>
    private static string TailArms(
        ScalarAliasPatternPosition position, ScalarAliasPatternCompleteness completeness,
        ScalarAliasBinderArm binder, ScalarAliasDeadTail deadTail)
    {
        string Row(string pattern, int result) => position == ScalarAliasPatternPosition.DecisionTable
            ? $"\n    ({pattern}, _) => {result}"
            : $"\n    {pattern} => {result}";
        var arms = completeness == ScalarAliasPatternCompleteness.Partial
            ? Row(binder == ScalarAliasBinderArm.Binder ? "other" : "_", 0)
            : binder == ScalarAliasBinderArm.Binder ? Row("other", 90) : "";
        return deadTail == ScalarAliasDeadTail.DeadTail ? arms + Row("_", 80) : arms;
    }

    private static string Subject(ScalarAliasPatternPosition position) =>
        position == ScalarAliasPatternPosition.DecisionTable ? "table (value, flag)" : "match value";

    [Fact]
    public void AliasWrittenIntegerHead_ReadsTheScalarTextMember()
    {
        var assembly = AliasLandingE2ETests.CompileAndLoad("""
            module Test.AliasIntegerHead
            type Qty: Integer
            type Amount: Qty
            pure Pick(q: Amount): Integer
              verify "text pattern" {
                (3) == 3
                (12) == 0
              }
            {
              return match q {
                Amount { Text: "3" } => 3
                _ => 0
              };
            }
            pure Run(): Integer
              verify "both values" { () == 3 }
            { return Pick(3) + Pick(12); }
            """);

        var run = assembly.GetType("Test.AliasIntegerHead.AliasIntegerHeadFunctions", true)!
            .GetMethod("Run")!;
        Assert.Equal(3L, run.Invoke(null, []));
    }

    public static IEnumerable<object[]> ScalarFamilies()
    {
        yield return ["String", "Length", "3", "\"abc\""];
        yield return ["Integer", "Text", "\"3\"", "3"];
        yield return ["Decimal", "Text", "\"3.5\"", "3.5"];
        yield return ["Date", "Year", "2026", "Date(\"2026-01-01\")"];
    }

    [Theory]
    [MemberData(nameof(ScalarFamilies))]
    public void AliasWrittenHeads_EmitAcrossScalarFamilies(
        string scalar, string member, string pattern, string input)
    {
        var assembly = AliasLandingE2ETests.CompileAndLoad($$"""
            module Test.Alias{{scalar}}Head
            type Leaf: {{scalar}}
            type Deep: Leaf
            pure Pick(value: Deep): Integer
              verify "member pattern" { ({{input}}) == 1 }
            {
              return match value {
                Deep { {{member}}: {{pattern}} } => 1
                other => 0
              };
            }
            pure Run(): Integer verify "runs" { () == 1 } { return Pick({{input}}); }
            """);

        var run = assembly.GetType($"Test.Alias{scalar}Head.Alias{scalar}HeadFunctions", true)!
            .GetMethod("Run")!;
        Assert.Equal(1L, run.Invoke(null, []));
    }

    public static IEnumerable<object[]> SiblingCells()
    {
        foreach (var position in Enum.GetValues<ScalarAliasPatternPosition>())
        foreach (var completeness in Enum.GetValues<ScalarAliasPatternCompleteness>())
        foreach (var binder in Enum.GetValues<ScalarAliasBinderArm>())
        foreach (var deadTail in Enum.GetValues<ScalarAliasDeadTail>())
            yield return [position, completeness, binder, deadTail];
    }

    [Theory]
    [MemberData(nameof(SiblingCells))]
    public void SiblingAliasHeads_AreRefusedAcrossEveryGridDimension(
        ScalarAliasPatternPosition position,
        ScalarAliasPatternCompleteness completeness,
        ScalarAliasBinderArm binder,
        ScalarAliasDeadTail deadTail)
    {
        var total = completeness == ScalarAliasPatternCompleteness.Total;
        var principal = total
            ? "SiblingName { Length: n } => n"
            : "SiblingName { Length: 3 } => 3";
        var (parameter, arms) = position switch
        {
            ScalarAliasPatternPosition.TopLevel => ("value: DisplayName", principal),
            ScalarAliasPatternPosition.Payload => ("value: Holder",
                total
                    ? "Holds { Value: SiblingName { Length: n } } => n\n    Empty => 0"
                    : "Holds { Value: SiblingName { Length: 3 } } => 3"),
            ScalarAliasPatternPosition.PositionalPayload => ("value: Holder",
                total
                    ? "Holds(SiblingName { Length: n }) => n\n    Empty => 0"
                    : "Holds(SiblingName { Length: 3 }) => 3"),
            ScalarAliasPatternPosition.Some => ("value: Option<DisplayName>",
                total
                    ? "Some(SiblingName { Length: n }) => n\n    None => 0"
                    : "Some(SiblingName { Length: 3 }) => 3"),
            ScalarAliasPatternPosition.ShapeField => ("value: Wrapper",
                total
                    ? "Wrapper { Value: SiblingName { Length: n } } => n"
                    : "Wrapper { Value: SiblingName { Length: 3 } } => 3"),
            _ => ("value: DisplayName, flag: Boolean",
                total
                    ? "(SiblingName { Length: n }, _) => n"
                    : "(SiblingName { Length: 3 }, true) => 3"),
        };
        arms += TailArms(position, completeness, binder, deadTail);

        var module = TrulicParser.Parse($$"""
            module Test.SiblingAliasHead
            type Name: String
            type DisplayName: Name
            type SiblingName: String
            union Holder {
              Holds(Value: DisplayName)
              Empty
            }
            shape Wrapper { Value: DisplayName }
            pure Pick({{parameter}}): Integer {
              return {{Subject(position)}} {
                {{arms}}
              };
            }
            """);

        var head = DescendantsAndSelf(module.Declarations.OfType<FunctionDecl>().Single().Body!)
            .OfType<ConstructExpr>()
            .Single(pattern => pattern.Type.Name == "SiblingName");
        var mismatch = TheOnlyCause(module);
        Assert.Equal(head.Type.Location, mismatch.Location);
        Assert.Contains("SiblingName", mismatch.Message, StringComparison.Ordinal);
        Assert.Contains("DisplayName", mismatch.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("String", "Name", "\n    _ => 0")]
    [InlineData("String", "Name", "")]
    [InlineData("Name", "DisplayName", "")]
    public void NarrowerAliasHead_IsRefused(string position, string head, string closer)
    {
        var module = TrulicParser.Parse($$"""
            module Test.NarrowerAliasHead
            type Name: String
            type DisplayName: Name
            pure Pick(value: {{position}}): Integer {
              return match value {
                {{head}} { Length: n } => n{{closer}}
              };
            }
            """);
        var written = DescendantsAndSelf(module.Declarations.OfType<FunctionDecl>().Single().Body!)
            .OfType<ConstructExpr>()
            .Single(pattern => pattern.Type.Name == head);

        var mismatch = TheOnlyCause(module);
        Assert.Equal(written.Type.Location, mismatch.Location);
        Assert.Contains($"`{head}`", mismatch.Message, StringComparison.Ordinal);
        Assert.Contains($"`{position}`", mismatch.Message, StringComparison.Ordinal);
    }

    /// <summary>The refused head is the one cause in the module: no
    /// non-exhaustive warning or other follow-on stands beside it. A dead
    /// tail's shadowing (an arm or a table row) and the missing verification
    /// are causes of their own.</summary>
    private static Trulic.Compiler.Diagnostics.Diagnostic TheOnlyCause(ModuleDecl module)
    {
        var reported = Reported(module);
        Assert.Equal([DiagnosticCodes.DeclaredTypeMismatch], reported.Select(diagnostic => diagnostic.Code));
        return reported[0];
    }

    private static List<Trulic.Compiler.Diagnostics.Diagnostic> Reported(ModuleDecl module) =>
        SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Code is not
                (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.UnreachableMatchArm
                    or DiagnosticCodes.UnreachableTableRow))
            .OrderBy(diagnostic => diagnostic.Code, StringComparer.Ordinal)
            .ToList();

    /// <summary>A refused head covers only the case its arm names: a case no
    /// arm names is still reported.</summary>
    [Fact]
    public void RefusedHead_KeepsTheWarningForACaseNoArmNames()
    {
        var module = TrulicParser.Parse("""
            module Test.RefusedHeadOtherCase
            type Name: String
            type DisplayName: Name
            type SiblingName: String
            union Holder {
              Holds(Value: DisplayName)
              Empty
              Other
            }
            pure Pick(value: Holder): Integer {
              return match value {
                Holds(SiblingName { Length: n }) => n
                Empty => 0
              };
            }
            """);

        var reported = Reported(module);
        Assert.Equal(
            [DiagnosticCodes.NonExhaustiveVariantMatch, DiagnosticCodes.DeclaredTypeMismatch],
            reported.Select(diagnostic => diagnostic.Code));
        Assert.Equal("Match on 'Holder' does not cover variant 'Other'", reported[0].Message);
    }

    /// <summary>A head that names no type is reported once, as an undefined
    /// type: it is not a refused alias head.</summary>
    [Theory]
    [InlineData("\n    _ => 0")]
    [InlineData("")]
    public void UnknownHead_ReportsOnlyTheUndefinedType(string closer)
    {
        var module = TrulicParser.Parse($$"""
            module Test.UnknownScalarHead
            type Name: String
            pure Pick(value: Name): Integer {
              return match value {
                Nope { Length: 3 } => 3{{closer}}
              };
            }
            """);

        var undefined = Assert.Single(Reported(module));
        Assert.Equal(DiagnosticCodes.UndefinedType, undefined.Code);
        Assert.Contains("Nope", undefined.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeadTailAfterAllBindingScalarHead_HasOnlyTheShadowingDiagnostic()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasScalarDeadTail
            type Name: String
            pure Base(value: String): Integer verify "base" { ("abc") == 3 } {
              return match value {
                String { Length: n } => n
                _ => 0
              };
            }
            pure Alias(value: Name): Integer verify "alias" { ("abc") == 3 } {
              return match value {
                Name { Length: n } => n
                _ => 0
              };
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);

        var shadowing = analysis.Diagnostics
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.UnreachableMatchArm).ToList();
        Assert.Equal(2, shadowing.Count);
        Assert.DoesNotContain(DeadOutcomeRule.Run(analysis.Modules).Findings, finding =>
            finding.Diagnostic.Code == DiagnosticCodes.UnreachableOutcome);
    }

    [Fact]
    public void IncompatibleAliasHead_IsRefusedBeforeScalarClassification()
    {
        var module = TrulicParser.Parse("""
            module Test.IncompatibleAliasHead
            type Name: String
            type Qty: Integer
            pure Bad(n: Name): Integer {
              return match n {
                Qty { Text: "3" } => 1
                _ => 0
              };
            }
            """);

        var mismatch = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.DeclaredTypeMismatch);
        Assert.Contains("Qty", mismatch.Message, StringComparison.Ordinal);
        Assert.Contains("Name", mismatch.Message, StringComparison.Ordinal);
    }

    private static IEnumerable<AstNode> DescendantsAndSelf(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
        foreach (var descendant in DescendantsAndSelf(child))
            yield return descendant;
    }
}
