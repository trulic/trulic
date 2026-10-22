using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Cancellation behaviour of <see cref="ProofConjectureDispatcher"/> (#425):
/// the token is observed between individual claims, not only between
/// functions/modules, and a non-cancelled run discharges every claim.
/// </summary>
public sealed class ProofConjectureDispatcherCancellationTests
{
    private static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module!;
    }

    // A single function carrying several proofs: enough claims that a
    // per-claim cancellation check is observable as an early unwind.
    private const string ManyProofs = """
        module Test.Cancel

        pure Double(n: Integer): Integer
          verify "p1" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
          verify "p2" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
          verify "p3" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
        {
          return n * 2;
        }
        """;

    [Fact]
    public void Run_AlreadyCancelledToken_Throws_WithoutProducingResults()
    {
        var module = Parse(ManyProofs);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<System.OperationCanceledException>(() =>
            ProofConjectureDispatcher.Run(
                new[] { module },
                new[] { "cancel.trulic" },
                cache: null,
                targetHashes: null,
                limitToModules: null,
                cancellationToken: cts.Token));
    }

    [Fact]
    public void Run_NotCancelled_DischargesEveryClaim()
    {
        var module = Parse(ManyProofs);

        var output = ProofConjectureDispatcher.Run(
            new[] { module },
            new[] { "ok.trulic" },
            cache: null,
            targetHashes: null,
            limitToModules: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(3, output.Results.Count);
        Assert.All(output.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
