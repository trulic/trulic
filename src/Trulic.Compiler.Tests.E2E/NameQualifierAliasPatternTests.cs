using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

public class NameQualifierAliasPatternTests
{
    private static AnalysisResult Analyze(params string[] sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList());

    private static List<CompilerDiagnostic> Errors(params string[] sources) =>
        Analyze(sources).Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static void AssertCompilesClean(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.Empty(errors);

        var paths = Enumerable.Range(0, modules.Count).Select(i => $"Module{i}.trulic").ToList();
        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        Assert.NotEmpty(emitted);
        var syntaxTrees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "TrulicNQAP_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        var assembly = System.Reflection.Assembly.Load(peStream.ToArray());
        var entries = EmittedManifest.EntriesIn(assembly);
        Assert.NotEmpty(entries);
        foreach (var entry in entries)
        {
            var result = Trulic.Verification.VerificationExecutor.RunSingle(entry);
            Assert.True(
                result.State == Trulic.Verification.VerificationState.Verified,
                $"Verify row '{entry.Name}' failed ({result.State}): {result.Message ?? $"expected {result.Expected}, actual {result.Actual}"}");
        }
    }

    // #1516 Form 2: import P.Lib as L { Status } beside local union L { Status  Other }, value L.Status.Empty
    [Fact]
    public void Form2_ImportedUnionCaseBesideLocalNamesakeUnion()
    {
        AssertCompilesClean(
            """
            module P.Lib

            union Status {
              Empty
              Ready
            }
            """,
            """
            module P.App

            import P.Lib as L { Status }

            union L {
              Status
              Other
            }

            pure F(): Status
            {
              return L.Status.Empty

              verify "ok" { () == L.Status.Empty }
            }
            """);
    }

    // #1516 Form 3: handling form where success union and error union share variant name Empty
    [Fact]
    public void Form3_HandlingForm_QualifiedSuccessCaseNamedLikeErrorKind()
    {
        AssertCompilesClean(
            """
            module P.Lib

            union Tone {
              Loud
              Soft
            }
            error Fault {
              Empty
            }
            union Status {
              Full(T: Tone)
              Empty
            }

            pure Risky(s: String): Status
              rejects Fault
            {
              if (s == "bad") { reject Fault.Empty }
              return Status.Empty

              verify "r" {
                ("ok") == Status.Empty
                ("bad") rejects Fault.Empty
              }
            }
            """,
            """
            module P.App

            import P.Lib as L { Status, Fault, Tone, Risky }

            pure Host(s: String): String
            {
              return match Risky(s) {
                Status.Empty => "empty-ok"
                L.Fault.Empty => "empty-err"
                Status.Full(_) => "full"
              }

              verify "h" {
                ("ok") == "empty-ok"
                ("bad") == "empty-err"
              }
            }
            """);
    }

    // #1516 Form 4: UFCS call on qualified enum value Color.Red.Describe()
    [Fact]
    public void Form4_UfcsCallOnQualifiedEnumMember()
    {
        AssertCompilesClean(
            """
            module P.Lib

            enum Color {
              Red
              Blue
            }
            type Hue: Color

            pure Describe(c: Color): String
            {
              return match c {
                Color.Red => "red"
                Color.Blue => "blue"
              }

              verify "d" { (Color.Red) == "red" }
            }

            pure Direct(): String
            {
              return Color.Red.Describe()

              verify "direct" { () == "red" }
            }

            pure ViaAlias(): String
            {
              return Hue.Red.Describe()

              verify "alias" { () == "red" }
            }
            """,
            """
            module P.App

            import P.Lib as L { Color, Describe }

            pure ViaModuleAlias(): String
            {
              return L.Color.Red.Describe()

              verify "mod" { () == "red" }
            }

            pure ViaSelective(): String
            {
              return Color.Red.Describe()

              verify "sel" { () == "red" }
            }
            """);
    }

    // #1516 Form 5: alias rejection .Message value
    [Fact]
    public void Form5_AliasRejectionMessageMember()
    {
        AssertCompilesClean(
            """
            module P.Lib

            type Code: Integer
              check value > 0 rejects Low("low")

            type LHolder: Integer
              check value > 0 rejects Under("under")
            """,
            """
            module P.App

            import P.Lib as L { Code, LHolder }

            pure LocalMsg(): String
            {
              let m = Code.Low.Message
              return m

              verify "m" { () == "low" }
            }

            pure QualifiedMsg(): String
            {
              let m = L.LHolder.Under.Message
              return m

              verify "q" { () == "under" }
            }
            """);
    }

    // #1516 Form 6: alias of owner names its rejections in handling arm
    [Fact]
    public void Form6_AliasOfOwnerNamesItsRejectionsInHandlingArm()
    {
        AssertCompilesClean(
            """
            module P.App

            type Code: Integer
              check value > 0 rejects Low("low")

            type MyCode: Code

            pure Parse(n: Integer): Code
              rejects Code.Low
            {
              return Code(n)

              verify "p" {
                (1) == Code(1)
                (0) rejects Code.Low
              }
            }

            pure HostDirect(n: Integer): Integer
            {
              return match Parse(n) {
                MyCode.Low => 0
                c => c.Value
              }

              verify "d" {
                (1) == 1
                (0) == 0
              }
            }
            """);
    }

    // #1516 Form 7: nested dotted path pattern inside nested generic union payload
    [Fact]
    public void Form7_NestedDottedPathInGenericUnionPayloadPattern()
    {
        AssertCompilesClean(
            """
            module P.App

            shape Inner { A: Integer }
            shape Box { In: Inner }
            union Gen<T> {
              Held(V: T)
              Gone
            }

            pure F(g: Gen<Gen<Box>>): Integer
            {
              return match g {
                Held { V: Held { V.In.A: 1 } } => 1
                _ => 0
              }

              verify "f" {
                (Gen.Held(Gen.Held(Box { In: Inner { A: 1 } }))) == 1
                (Gen.Gone) == 0
              }
            }
            """);
    }

    // #1516 Form 8: type case via alias of generic shape in brace pattern
    [Fact]
    public void Form8_TypeCaseAliasOfGenericShapeInPattern()
    {
        AssertCompilesClean(
            """
            module P.App

            shape Pair<T> { V: T }
            type TextPair: Pair<String>
            shape Other { Z: Integer }
            union AHold(TextPair, Other)

            pure F(x: AHold): Integer
            {
              return match x {
                TextPair { V: s } => s.Length
                Other { Z: z } => z
              }

              verify "f" {
                (Pair { V: "hi" }) == 2
                (Other { Z: 1 }) == 1
              }
            }
            """);
    }

    // #1516 Form 9: alias-qualified generic type case pattern HoldAlias.Pair<Integer> { V: 4 }
    [Fact]
    public void Form9_AliasQualifiedGenericTypeCasePattern()
    {
        AssertCompilesClean(
            """
            module P.App

            shape Pair<T> { V: T }
            shape Other { Z: Integer }
            union Hold(Pair<Integer>, Other)
            type HoldAlias: Hold

            pure F(x: Hold): Integer
            {
              return match x {
                HoldAlias.Pair<Integer> { V: 4 } => 1
                HoldAlias.Other { Z: 3 } => 2
                _ => 0
              }

              verify "f" {
                (Pair { V: 4 }) == 1
                (Other { Z: 3 }) == 2
              }
            }
            """);
    }

    // #1516 Form 10: generic type case brace pattern in transition arrow
    [Fact]
    public void Form10_GenericTypeCasePatternInTransition()
    {
        AssertCompilesClean(
            """
            module P.App

            shape Pair<T> { V: T }
            union Slot(Pair<Integer>, Pair<String>) {
              Empty
              transitions {
                Bump: Pair<Integer> { V: v } => Pair<Integer> { V: v + 1 }
                verify "bumps" {
                  Bump(Pair { V: 2 }) == Pair { V: 3 }
                }
              }
            }
            """);
    }

    // #1516 Form 11: positional pattern over generic type case gets TRULIC2096
    [Fact]
    public void Form11_PositionalPatternOverGenericTypeCase_GetsTRULIC2096()
    {
        var errors = Errors("""
            module P.App

            shape Pair<T> { A: T }
            union Hold(Pair<Integer>, String)

            pure F(x: Hold): Integer {
              return match x {
                Pair<Integer>(k) => k.A
                _ => 0
              }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal("TRULIC2096", error.Code);
    }

    // #1516 Form 12: Status.Empty.Nope gives one diagnostic in both match arm and table row
    [Fact]
    public void Form12_BadMemberAfterCasePath_SameDiagnosticInMatchAndTable()
    {
        var matchErrors = Errors("""
            module P.App

            union Status {
              Empty
              Ready
            }

            pure F(s: Status): Integer {
              return match s {
                Status.Empty.Nope => 1
                _ => 0
              }
            }
            """);
        var tableErrors = Errors("""
            module P.App

            union Status {
              Empty
              Ready
            }

            pure F(s: Status): Integer {
              return table (s) {
                (Status.Empty.Nope) => 1
                (_) => 0
              }
            }
            """);
        var matchErr = Assert.Single(matchErrors);
        var tableErr = Assert.Single(tableErrors);
        Assert.Equal(DiagnosticCodes.UndeclaredMember, matchErr.Code);
        Assert.Equal(DiagnosticCodes.UndeclaredMember, tableErr.Code);
        Assert.Contains("Nope", matchErr.Message, StringComparison.Ordinal);
        Assert.Contains("Nope", tableErr.Message, StringComparison.Ordinal);
    }

    // #1516 Comment 1: Full(Some(Tone.Loud)) over Box<Option<Tone>>
    [Fact]
    public void Comment1_NestedOptionCaseInsideGenericUnionPayload()
    {
        AssertCompilesClean(
            """
            module Gq.Lib

            union Tone {
              Loud
              Soft
            }

            union Box<T> {
              Full(V: T)
              Empty
            }

            pure Make(s: String): Box<Option<Tone>>
            {
              if (s == "") {
                return Box.Empty
              }
              return Box.Full(Some(Tone.Loud))

              verify "makes" {
                ("") == Box.Empty
                ("l") == Box.Full(Some(Tone.Loud))
              }
            }
            """,
            """
            module Gq.App

            import Gq.Lib as L { Box, Tone, Make }

            pure Host(s: String): String
            {
              return match Make(s) {
                Full(Some(Tone.Loud)) => "loud"
                _ => "other"
              }

              verify "v" {
                ("l") == "loud"
                ("") == "other"
              }
            }
            """);
    }

    // #1582 Form A: bare record arm over an error alias in handling form
    [Fact]
    public void Issue1582_BareRecordArmOverErrorAlias()
    {
        AssertCompilesClean(
            """
            module Gq.Lib

            union Tone {
              Loud
              Soft
            }
            error Fault {
              Full(T: Tone)
              Empty
            }
            type Alias: Fault

            pure Make(s: String): Alias
            {
              if (s == "l") { return Alias(Fault.Full(Tone.Loud)) }
              return Alias(Fault.Empty)

              verify "make" {
                ("l") == Alias(Fault.Full(Tone.Loud))
                ("") == Alias(Fault.Empty)
              }
            }
            """,
            """
            module Gq.App

            import Gq.Lib as L { Alias, Tone, Make }

            error Fault { Bad }

            pure Risky(s: String): Alias
              rejects Fault
              check s != "x" rejects Fault.Bad
            {
              return Make(s)

              verify "risky" {
                ("") == Make("")
                ("x") rejects Fault.Bad
              }
            }

            pure Host(s: String): String
            {
              return match Risky(s) {
                Full { T: Tone.Loud } => "loud"
                Fault.Bad => "bad"
                _ => "other"
              }

              verify "match" {
                ("l") == "loud"
                ("") == "other"
                ("x") == "bad"
              }
            }
            """);
    }

    // #1582 Form B: whole-record binding over a shape alias
    [Fact]
    public void Issue1582_WholeRecordBindingOverShapeAlias()
    {
        AssertCompilesClean(
            """
            module NumericPattern.Lib

            shape Pair {
              A: Integer
              B: String
            }

            type Copy: Pair
            """,
            """
            module NumericPattern.App

            import NumericPattern.Lib as L { Pair, Copy }

            pure Describe(p: Copy): String
            {
              return match p {
                L.Pair whole { A: 2, B: b } => whole.Value.B
                _ => "other"
              }

              verify "half" {
                (Pair { A: 2, B: "hit" }) == "hit"
                (Pair { A: 3, B: "miss" }) == "other"
              }
            }
            """);
    }

    // Copilot review #1644: suffix-named module must not collide with shorter module name in emitted error matching.
    [Fact]
    public void Copilot1644_SuffixNamedModuleSuccessCase_DoesNotCollideWithErrorOwner()
    {
        AssertCompilesClean(
            """
            module Lib.App

            union Tone {
              Loud
              Soft
            }
            error Fault {
              Full(T: Tone)
              Empty
            }
            type Alias: Fault

            pure Make(s: String): Alias
            {
              if (s == "l") { return Alias(Fault.Full(Tone.Loud)) }
              return Alias(Fault.Empty)

              verify "make" {
                ("l") == Alias(Fault.Full(Tone.Loud))
                ("") == Alias(Fault.Empty)
              }
            }
            """,
            """
            module App

            import Lib.App as L { Alias, Tone, Make }

            error Fault { Bad }

            pure Risky(s: String): Alias
              rejects Fault
              check s != "x" rejects Fault.Bad
            {
              return Make(s)

              verify "risky" {
                ("") == Make("")
                ("x") rejects Fault.Bad
              }
            }

            pure Host(s: String): String
            {
              return match Risky(s) {
                Full { T: Tone.Loud } => "loud"
                Fault.Bad => "bad"
                _ => "other"
              }

              verify "match" {
                ("l") == "loud"
                ("") == "other"
                ("x") == "bad"
              }
            }
            """);
    }

    // Copilot review #1644: union-alias case binding narrows inside .Value rather than binding the outer alias.
    [Fact]
    public void Copilot1644_WholeCaseBindingOverUnionAlias_CompilesAndRuns()
    {
        AssertCompilesClean(
            """
            module UnionAliasBind

            union Status {
              Active(Level: Integer)
              Idle
            }

            type StatusAlias: Status

            pure ReadCase(s: StatusAlias): Integer
            {
              return match s {
                Active whole { Level: level } => whole.Level
                Idle => 0
              }

              verify "match" {
                (StatusAlias(Status.Active(7))) == 7
                (StatusAlias(Status.Idle)) == 0
              }
            }

            pure ReadMixed(s: StatusAlias): Integer
            {
              return match s {
                Active whole { Level: level } => whole.Level
                _ => -1
              }

              verify "mixed" {
                (StatusAlias(Status.Active(7))) == 7
                (StatusAlias(Status.Idle)) == -1
              }
            }
            """);
    }

    // Copilot review #1644: alias with its own rejection still qualifies inherited rejections along the alias chain.
    [Fact]
    public void Copilot1644_AliasWithOwnRejection_QualifiesInheritedRejection()
    {
        AssertCompilesClean(
            """
            module AliasChain

            type Code: Integer
              check value > 0 rejects Low("low")

            type MyCode: Code
              check value < 100 rejects High("high")

            pure Risky(n: Integer): Integer
              rejects Code.Low
            {
              if (n <= 0) { reject Code.Low }
              return n

              verify "r" {
                (1) == 1
                (0) rejects Code.Low
              }
            }

            pure Handle(n: Integer): Integer
            {
              return match Risky(n) {
                MyCode.Low => -1
                v => v
              }

              verify "h" {
                (1) == 1
                (0) == -1
              }
            }
            """);

        var unknown = Errors(
            """
            module AliasChainUnknown

            type Code: Integer
              check value > 0 rejects Low("low")

            type MyCode: Code
              check value < 100 rejects High("high")

            pure Risky(n: Integer): Integer
              rejects Code.Low
            {
              if (n <= 0) { reject Code.Low }
              return n

              verify "r" {
                (1) == 1
                (0) rejects Code.Low
              }
            }

            pure Handle(n: Integer): Integer
            {
              return match Risky(n) {
                MyCode.Nope => -1
                v => v
              }

              verify "h" {
                (1) == 1
              }
            }
            """);
        Assert.Contains(unknown, d => d.Code == DiagnosticCodes.UnknownVariantPattern);
    }

    // Opus review #1644: whole-record binding over a shape alias in a handling match.
    [Fact]
    public void Opus1644_WholeRecordBindingOverShapeAlias_InHandlingMatch_CompilesAndRuns()
    {
        AssertCompilesClean(
            """
            module HandlingAliasBind

            error Fault { Bad }

            shape Pair {
              A: Integer
              B: String
            }

            type Copy: Pair

            pure MakeCopy(n: Integer): Copy
              rejects Fault
            {
              if (n == 0) { reject Fault.Bad }
              if (n == 2) { return Copy(Pair { A: 2, B: "hit" }) }
              return Copy(Pair { A: 3, B: "miss" })

              verify "make" {
                (2) == Copy(Pair { A: 2, B: "hit" })
                (3) == Copy(Pair { A: 3, B: "miss" })
                (0) rejects Fault.Bad
              }
            }

            pure Describe(n: Integer): String
            {
              return match MakeCopy(n) {
                Fault.Bad => "bad"
                Pair whole { A: 2 } => whole.Value.B
                _ => "other"
              }

              verify "describe" {
                (2) == "hit"
                (3) == "other"
                (0) == "bad"
              }
            }
            """);
    }
}
