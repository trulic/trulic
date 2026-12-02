using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A rejection HEAD names an error member, and it keeps that meaning through
/// every stage that rewrites calls: <c>UfcsRewriter</c>, then
/// <c>SiblingCallQualifier</c>, then <c>ManifestEmitter</c>. The exemption is
/// by POSITION, so a member whose name a visible function shares is still the
/// member.
/// <para>
/// The VERDICTS are the property, which is why this executes rather than
/// reading emitted text: a head rewritten to a function's emitted class still
/// produces a manifest that COMPILES, and the row simply reports the wrong
/// answer — a classification a probe cannot see.
/// </para>
/// <para>
/// It takes two modules because only a CROSS-MODULE call is qualified this
/// early; a local function of the same name is left for the emitter's own pass,
/// and the single-module spelling therefore cannot go red on this.
/// </para>
/// </summary>
public class RejectionHeadResolutionE2ETests
{
    private const string LibSource = """
        module Probe.HeadLib

        pure Bad(x: Integer): Integer
          verify "doubles" { (2) == 4 }
        {
          return x * 2;
        }
        """;

    private const string ConsumerSource = """
        module Probe.HeadConsumer

        import Probe.HeadLib

        error E {
          Bad(X: Integer)
          Other(Y: Integer)
        }

        pure F(n: Integer): Integer
          rejects E
          verify "the head is a member, not the imported function" {
            (0) == 0
            (9) == 9
            (1) rejects Bad(1)
            (1) rejects Other(1)
            (2) rejects Other(2)
          }
        {
          if (n == 1) { reject E.Bad { X: 1 }; }
          if (n == 2) { reject E.Other { Y: 2 }; }
          return n;
        }
        """;

    /// <summary>
    /// The differential: the row naming the member the call produces PASSES,
    /// and the row naming a sibling member FAILS with both members named. The
    /// second half is what a fix that simply stopped resolving heads could not
    /// satisfy.
    /// </summary>
    [Fact]
    public void AHeadWhoseNameAnImportedFunctionShares_ResolvesAsTheMember()
    {
        var entries = CompileManifest(LibSource, ConsumerSource);

        Assert.Equal(5, entries.Count);

        var right = new RecordingRunContext();
        entries[2].Run(right);
        Assert.Equal(VerifyOutcome.Pass, right.Outcome);

        var wrong = new RecordingRunContext();
        entries[3].Run(wrong);
        Assert.Equal(VerifyOutcome.Fail, wrong.Outcome);
        Assert.Equal("Bad", wrong.Actual);
        Assert.Equal("Other", wrong.Expected);
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(params string[] sources)
    {
        IReadOnlyList<ModuleDecl> modules = [.. sources.Select(TrulicParser.Parse)];

        var analysisErrors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        // Every module's C#, but only the LAST module's manifest: two manifest
        // classes in one assembly leave `EntriesIn` no single entry point, and
        // the rows under test are the consumer's.
        var emitted = new List<(string HintName, string SourceText)>();
        foreach (var module in modules)
            emitted.AddRange(CSharpEmitter.Emit(module, modules));
        emitted.AddRange(ManifestEmitter.Emit(modules[^1], modules));

        var compilation = CSharpCompilation.Create(
            "RejectionHeads_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return EmittedManifest.EntriesIn(Assembly.Load(peStream.ToArray()));
    }
}
