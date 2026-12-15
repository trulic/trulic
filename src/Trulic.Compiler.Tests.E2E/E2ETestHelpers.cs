using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

internal static class ListSlotElementGridTests
{
    internal static List<string> RunRows(IReadOnlyList<string> sources, bool withActual = false, bool fullNames = false,
        TrulicProjectConfig? config = null, Action<Assembly>? host = null)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)], config);
        var errors = TrulicProjectConfigLoader.ApplyOverrides(analysis.Diagnostics, config ?? TrulicProjectConfig.Empty)
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the cell:\n" + string.Join("\n", errors));

        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config)
            .ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The cell did not compile");

        return RoslynReferences.RunInCollectible(peStream, assembly =>
        {
            host?.Invoke(assembly);
            return EmittedManifest.EntriesIn(assembly)
                .Select(entry =>
                {
                    var result = Trulic.Verification.VerificationExecutor.RunSingle(entry);
                    var row = fullNames ? entry.Name : entry.Name.Split('_')[^1];
                    return result.State switch
                    {
                        Trulic.Verification.VerificationState.Verified => $"{row}: Pass",
                        Trulic.Verification.VerificationState.Failed when withActual => $"{row}: Fail {result.Actual}",
                        Trulic.Verification.VerificationState.Failed => $"{row}: Fail",
                        _ => $"{row}: {result.State} {result.Message}",
                    };
                })
                .ToList();
        });
    }
}

internal static class TimeTextJsonBoundaryGridTests
{
    internal static Assembly Compile(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d =>
            d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
            && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["JsonBoundary.trulic"], config: null, EmitMode.Production).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)), nrtStrict: true);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "JSON boundary fixture failed to compile");
        return Assembly.Load(pe.ToArray());
    }
}

internal static class VerifyPredicateEmitGridTests
{
    internal sealed record RowResult(string Name, VerifyOutcome Outcome, RecordingRunContext Context);

    internal static List<RowResult> RunVerifyRows(string source, TrulicProjectConfig? config = null)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)], config);
        var analysisErrors = TrulicProjectConfigLoader.ApplyOverrides(analysis.Diagnostics, config ?? TrulicProjectConfig.Empty)
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n"
            + string.Join(Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Probe.trulic"], config).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emitted project did not compile");

        return RoslynReferences.RunInCollectible(peStream, assembly =>
        {
            var entries = EmittedManifest.EntriesIn(assembly);
            Assert.True(entries.Count > 0, "The emitted manifest carries no verify row.");
            return entries.Select(entry =>
            {
                var result = Trulic.Verification.VerificationExecutor.RunSingle(entry);
                var ctx = new RecordingRunContext();
                if (result.State == Trulic.Verification.VerificationState.Verified)
                    ctx.Pass();
                else if (result.State == Trulic.Verification.VerificationState.Failed)
                    ctx.Fail(result.Actual ?? "", result.Expected ?? "");
                else
                    ctx.Unverified(result.Message ?? result.State.ToString());
                return new RowResult(entry.Name, ctx.Outcome, ctx);
            }).ToList();
        });
    }
}

internal static class BuiltInHeadE2ETests
{
    internal static void AssertEveryRowPasses(int rows, string main, params string[] imports)
    {
        var parsed = new[] { main }.Concat(imports).Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(parsed).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Semantic analysis reported errors:\n" + string.Join("\n", errors));

        var emitted = parsed.SelectMany(module => CSharpEmitter.Emit(module, parsed))
            .Concat(ManifestEmitter.Emit(parsed[0], parsed))
            .ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "the emitted C# does not compile");

        RoslynReferences.RunInCollectible(peStream, assembly =>
        {
            var entries = EmittedManifest.EntriesIn(assembly);
            Assert.Equal(rows, entries.Count);
            foreach (var entry in entries)
            {
                var result = Trulic.Verification.VerificationExecutor.RunSingle(entry);
                Assert.True(result.State == Trulic.Verification.VerificationState.Verified,
                    $"'{entry.Name}': {result.State}, actual {result.Actual}, expected {result.Expected}, message {result.Message}");
            }
        });
    }
}
