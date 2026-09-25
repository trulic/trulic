using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

public class AliasVerificationE2ETests
{
    [Fact]
    public void AliasRows_ProduceTheCompleteOutcomeMapping()
    {
        var entries = CompileManifest("""
            module Test.AliasRows

            error BoundaryError { TooSmall, TooLarge }
            type Bounded: Integer
              check value >= 1 rejects BoundaryError.TooSmall
              check value <= 10 rejects BoundaryError.TooLarge
              verify "success" { (1) == 1 }
              verify "correct rejection" { (0) rejects BoundaryError.TooSmall }
              verify "wrong rejection" { (0) rejects BoundaryError.TooLarge }
              verify "wrong value" { (2) == 3 }

            type Indexed: Integer
              check value > 0 rejects BoundaryError.TooSmall
              verify "unexpected exception" { ([1][2]) rejects BoundaryError.TooSmall }
            """);

        var outcomes = entries.Select(Run).ToList();
        Assert.Equal(5, entries.Count);
        Assert.Equal(2, outcomes.Count(x => x == VerifyOutcome.Pass));
        Assert.Equal(2, outcomes.Count(x => x == VerifyOutcome.Fail));
        Assert.Equal(1, outcomes.Count(x => x == VerifyOutcome.Unverified));
        Assert.Equal(0, outcomes.Count(x => x == VerifyOutcome.Refused));
        Assert.Equal(0, outcomes.Count(x => x == VerifyOutcome.None));
    }

    [Fact]
    public void AliasAndFunctionWithTheSameFqn_HaveDistinctEntries()
    {
        var entries = CompileManifest("""
            module Test.SharedOwner

            error Bad { Invalid }
            type Pick: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" { (1) == 1 }

            pure Pick(value: Integer): Integer
              verify "boundary" { (1) == 1 }
            { return value; }
            """);

        Assert.Equal(2, entries.Count);
        Assert.Equal(2, entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["Pick_boundary", "type_Pick_boundary"],
            entries.Select(e => e.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.All(entries, e => Assert.Equal("Test.SharedOwner.Pick", e.TargetFunction));
        Assert.All(entries, e => Assert.Equal(VerifyOutcome.Pass, Run(e)));
    }

    [Fact]
    public void DerivedAliasRows_ObserveBaseFailureBeforeDerivedChecks()
    {
        var entries = CompileManifest("""
            module Test.InheritedAlias

            error BoundaryError { NotPositive, TooLarge }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive

            type SmallPositive: Positive
              check value.Value <= 10 rejects BoundaryError.TooLarge
              verify "base failure" { (-1) rejects BoundaryError.NotPositive }
              verify "derived failure" { (11) rejects BoundaryError.TooLarge }
              verify "success" { (5) == 5 }
            """);

        Assert.Equal(3, entries.Count);
        Assert.All(entries, entry => Assert.Equal(VerifyOutcome.Pass, Run(entry)));
    }

    [Fact]
    public void RejectionOwnerCollision_FailsTheEmittedRowWhenAnalysisIsBypassed()
    {
        var entries = CompileManifestUnchecked("""
            module Test.AliasRejectionIdentity

            error Left { Invalid }
            error Right { Invalid }
            type Positive: Integer
              check value > 0 rejects Left.Invalid
              verify "wrong owner" { (0) rejects Right.Invalid }
            """);

        var entry = Assert.Single(entries);
        var context = new RecordingRunContext();
        entry.Run(context);
        Assert.Equal(VerifyOutcome.Fail, context.Outcome);
        Assert.Contains("Left.Invalid", context.Actual, StringComparison.Ordinal);
        Assert.Contains("Right.Invalid", context.Expected, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportAliasedMultiHopBase_ReusesItsBoundAliasPathAndRejectionIdentity()
    {
        var entries = CompileManifest(
            """
            module Lib.PositiveBase

            type Positive: Integer
              check value > 0 rejects NotPositive
            """,
            """
            module Lib.PositiveMiddle

            import Lib.PositiveBase as Base { Positive }

            type Middle: Positive
            """,
            """
            module Test.QualifiedAlias

            import Lib.PositiveMiddle as Mid { Middle }

            type SmallPositive: Middle
              verify "base" { (-1) rejects NotPositive }
            """);

        var entry = Assert.Single(entries);
        Assert.Equal(VerifyOutcome.Pass, Run(entry));
    }

    private static VerifyOutcome Run(VerifyEntry entry)
    {
        var context = new RecordingRunContext();
        entry.Run(context);
        return context.Outcome;
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));
        return CompileManifestUnchecked(modules);
    }

    private static IReadOnlyList<VerifyEntry> CompileManifestUnchecked(params string[] sources) =>
        CompileManifestUnchecked(sources.Select(TrulicParser.Parse).ToList());

    private static IReadOnlyList<VerifyEntry> CompileManifestUnchecked(
        IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules)
    {
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        emitted.AddRange(ManifestEmitter.Emit(modules[^1], modules));
        var compilation = CSharpCompilation.Create(
            "AliasVerify_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Emitted alias verification failed to compile");
        return EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()));
    }
}
