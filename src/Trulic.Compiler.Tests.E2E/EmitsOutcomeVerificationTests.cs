using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip proof for #501: an emitting function returns
/// <c>DomainOutcome&lt;T&gt;</c> (or <c>Result&lt;DomainOutcome&lt;T&gt;, E&gt;</c>),
/// and the emitted verify manifest must peel those wrappers before checking a
/// result. Before the fix the manifest was DomainOutcome-unaware: rows either
/// failed to compile (<c>(decimal)(__actual)</c> on a <c>DomainOutcome</c>) or
/// compiled and always failed (comparing the whole outcome to the bare
/// expected value). Here every verify row across the emit-only / return-only /
/// return+emit / rejects+emit kitchen-sink is compiled and <em>executed</em>,
/// and each must report <c>Pass</c> — not merely build.
/// </summary>
public class EmitsOutcomeVerificationTests
{
    // The same fixture the codegen + manifest snapshots pin; kept in sync via
    // GoldenFile.RepoRoot so there is a single source of truth for the shapes.
    private static string KitchenSinkSource() => File.ReadAllText(Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots",
        "emits-outcomes.trulic"));

    [Fact]
    public void EveryVerifyRow_OnEmittingFunctions_CompilesRunsAndPasses()
    {
        var entries = CompileManifest(KitchenSinkSource());

        // The fixture declares five verify-bearing functions; assert the full
        // row count so a dropped or duplicated entry is caught, not just that
        // "some" rows pass. Double(1) + Submit(2) + BuildReceipt(1)
        // + Confirm(3) + Reserve(1) = 8.
        Assert.Equal(8, entries.Count);

        var failures = new List<string>();
        foreach (var entry in entries)
        {
            var ctx = new RecordingRunContext();
            entry.Run(ctx);
            if (ctx.Outcome != VerifyOutcome.Pass)
                failures.Add($"{entry.Name}: {ctx.Outcome} (actual={ctx.Actual}, expected={ctx.Expected}, message={ctx.Message})");
        }

        Assert.True(failures.Count == 0,
            "Verify rows on emitting functions did not all pass:\n" + string.Join("\n", failures));

        // Belt-and-braces: every single row reported Pass, none Unverified
        // (which is what a throwing/uncompilable Run body would degrade to).
        Assert.Equal(entries.Count, entries.Count(e =>
        {
            var ctx = new RecordingRunContext();
            e.Run(ctx);
            return ctx.Outcome == VerifyOutcome.Pass;
        }));
    }

    [Fact]
    public void EmitsFieldMismatch_ReportsExpectedValue_NotFieldPath()
    {
        // A verify row whose emits clause asserts the WRONG field value. The
        // function actually emits Total = 10, but the row expects Total = 99.
        // Bug #501.3: the mismatch used to render `expected=events[0].Total`
        // (the field path) instead of `99`. The path now travels in the message.
        var entries = CompileManifest("""
            module Snapshot.FieldMismatch

            union OrderEvent {
              Submitted(OrderId: String, Total: Integer)
            }

            pure Submit(orderId: String, total: Integer): String
              verify "wrong expected total" {
                ("ORD-1", 10) == "ORD-1" emits [
                  OrderEvent.Submitted { OrderId: "ORD-1", Total: 99 }
                ]
              }
            {
              emit OrderEvent.Submitted { OrderId: orderId, Total: total };
              return orderId;
            }
            """);

        var entry = Assert.Single(entries);
        var ctx = new RecordingRunContext();
        entry.Run(ctx);

        Assert.Equal(VerifyOutcome.Fail, ctx.Outcome);
        // The actual emitted value and the expected asserted value are the two
        // numbers the user needs — not the field path.
        Assert.Equal("10", ctx.Actual);
        Assert.Equal("99", ctx.Expected);
        // The field path is the location, carried in the message.
        Assert.Equal("events[0].Total", ctx.Message);
    }

    // -------------------------------------------------------------------------

    private static IReadOnlyList<VerifyEntry> CompileManifest(string source)
    {
        var module = TrulicParser.Parse(source);

        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "VerifyExec_" + Guid.NewGuid().ToString("N"),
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
