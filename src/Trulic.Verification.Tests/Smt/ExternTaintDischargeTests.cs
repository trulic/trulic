using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// End-to-end (dispatcher-level) tests for proof taint across the extern
/// boundary (#280, deliverable B). A <c>verify … forall</c> claim on a function whose call
/// graph reaches an <c>extern</c> is reported as <c>Unverified</c> carrying
/// <c>Reason.ExternTaint</c> and TRULIC3013 — distinct from the <c>Refused</c>
/// outcome of a proof that merely calls an imported pure helper.
/// </summary>
public class ExternTaintDischargeTests
{
    private static ProofConjectureDispatcher.Output Run(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var paths = modules.Select((_, i) => $"m{i}.trulic").ToList();
        return ProofConjectureDispatcher.Run(modules, paths);
    }

    private const string CryptoLib = """
        extern module Lib.Crypto impl "Crypto.impl.cs"
        public extern Hash(data: Bytes): Bytes
        """;

    [Fact]
    public void ProofReachingExtern_IsUnverified_WithExternTaintReason_AndTRULIC3013()
    {
        var output = Run(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes
              verify "round trips through hash" forall (d) {
                (d) == d
              }
            {
              return Hash(d);
            }
            """);

        var result = Assert.Single(output.Results, r => r.TargetFunction == "App.Core.Digest");
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(VerificationFailureReason.ExternTaint, result.Reason);
        Assert.Contains("Hash", result.Message);

        var diag = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Hash", diag.Message);
    }

    [Fact]
    public void TheTaintDiagnostic_QuotesTheExternsJustification()
    {
        var output = Run("""
            extern module Lib.Crypto impl "Crypto.impl.cs"
            public extern Hash(data: Bytes): Bytes
              because "the BCL digest is deterministic"
            """, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes
              verify "round trips through hash" forall (d) {
                (d) == d
              }
            {
              return Hash(d);
            }
            """);

        var diag = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
        Assert.Equal(
            "Forall claim 'round trips through hash' on `App.Core.Digest` cannot be proven: call to `Hash` "
            + "transitively reaches extern `Lib.Crypto.Hash` (trusted because \"the BCL digest is deterministic\"), "
            + "whose body the SMT encoder cannot see through; use `verify` rows (they execute against the bundled "
            + "implementation)",
            diag.Message);
    }

    [Fact]
    public void TheTaintDiagnostic_WithoutAJustification_NamesTheExternAlone()
    {
        var output = Run(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes
              verify "round trips through hash" forall (d) {
                (d) == d
              }
            {
              return Hash(d);
            }
            """);

        var diag = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
        Assert.Equal(
            "Forall claim 'round trips through hash' on `App.Core.Digest` cannot be proven: call to `Hash` "
            + "transitively reaches extern `Lib.Crypto.Hash`, whose body the SMT encoder cannot see through; "
            + "use `verify` rows (they execute against the bundled implementation)",
            diag.Message);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    public void TheTaintDiagnostic_WithABlankJustification_NamesTheExternAlone(string because)
    {
        // A blank `because` states no reason (TRULIC3019), so the message
        // quotes none.
        var output = Run(CryptoLib + "\n  because " + because, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes
              verify "round trips through hash" forall (d) {
                (d) == d
              }
            {
              return Hash(d);
            }
            """);

        var diag = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
        Assert.Equal(
            "Forall claim 'round trips through hash' on `App.Core.Digest` cannot be proven: call to `Hash` "
            + "transitively reaches extern `Lib.Crypto.Hash`, whose body the SMT encoder cannot see through; "
            + "use `verify` rows (they execute against the bundled implementation)",
            diag.Message);
    }

    [Fact]
    public void ProofCallingImportedPureFunction_IsNotExternTainted()
    {
        // The control: reaching an imported *pure* helper must not taint —
        // the cross-module resolution is what avoids over-tainting.
        var output = Run("""
            module Lib.Util
            pure Inc(x: Integer): Integer { return x + 1; }
            """, """
            module App.Core
            import Lib.Util
            pure Bump(x: Integer): Integer
              verify "monotone-ish" forall (x) {
                (x) == x
              }
            {
              return Inc(x);
            }
            """);

        var result = Assert.Single(output.Results, r => r.TargetFunction == "App.Core.Bump");
        Assert.NotEqual(VerificationFailureReason.ExternTaint, result.Reason);
        Assert.DoesNotContain(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
    }

    [Fact]
    public void ProofCallingFunction_WhoseVerifyBlockUsesExtern_IsNotExternTainted()
    {
        // Verify blocks are test fixtures the SMT encoder never sees: a
        // callee whose *verify block* calls an extern (but whose body is
        // pure) must not flip its callers' proofs to ExternTaint — the
        // encoder can still see through the callee's body.
        var output = Run(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Inc(x: Integer): Integer
              verify "fixture built by calling the extern" {
                (Hash(Bytes.Empty)) == Hash(Bytes.Empty)
              }
            {
              return x + 1;
            }
            pure Bump(x: Integer): Integer
              verify "increments by one" forall (x) {
                (x) == x + 1
              }
            {
              return Inc(x);
            }
            """);

        var result = Assert.Single(output.Results, r => r.TargetFunction == "App.Core.Bump");
        Assert.NotEqual(VerificationFailureReason.ExternTaint, result.Reason);
        Assert.DoesNotContain(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
    }

    [Fact]
    public void ProofWithBothDecimalAndExternBlockers_ReportsExternTaint()
    {
        // Cross-module variant of extern-taint precedence: even when a
        // widenable Decimal refusal appears earlier in the walk, the proof is
        // classified Unverified/ExternTaint/TRULIC3013, not Refused/TRULIC3006.
        var output = Run(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Mixed(d: Bytes, x: Decimal): Decimal
              verify "both blockers" forall (d, x) {
                (d, x) == x
              }
            {
              let y = x / 3.0;
              let h = Hash(d);
              return y;
            }
            """);

        var result = Assert.Single(output.Results, r => r.TargetFunction == "App.Core.Mixed");
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(VerificationFailureReason.ExternTaint, result.Reason);
        Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
        Assert.DoesNotContain(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation);
    }

    [Fact]
    public void ForallOnExtern_IsUnverified_AndNeverSampled()
    {
        // A `verify … forall` claim on an extern is TRULIC2043 at analysis, so
        // the build stops before this row matters. The dispatcher still must
        // not hand it to the sampler: Z3 cannot read an extern body, which is
        // Unverified rather than a refusal, and only a refusal is sampled
        // (#922). Before #922 a `conjecture` here was legal and was refused.
        var output = Run("""
            extern module Lib.Math impl "Math.impl.cs"
            public extern Twice(n: Integer): Integer
              verify "doubles" forall (n) {
                (n) == n + n
              }
            """);

        var result = Assert.Single(output.Results, r => r.EntryName == "forall_Twice_doubles");
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Null(result.SampledCases);
    }

    [Fact]
    public void TransitiveReachToExtern_TaintsTheCallingProof()
    {
        var output = Run(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Inner(d: Bytes): Bytes { return Hash(d); }
            pure Outer(d: Bytes): Bytes
              verify "outer" forall (d) {
                (d) == d
              }
            {
              return Inner(d);
            }
            """);

        var result = Assert.Single(output.Results, r => r.TargetFunction == "App.Core.Outer");
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(VerificationFailureReason.ExternTaint, result.Reason);
    }

    [Fact]
    public void ExternCallInOwnCheckClause_TaintsTheProof()
    {
        // The extern is reached only through the function's own `check`
        // clause — never its body. The proof verdict must agree with the
        // taint analysis (which flows over body+check edges) and with the
        // docs' `reachesExtern`: ExternTaint / TRULIC3013, not a dispatched
        // (and possibly Verified) proof.
        var output = Run(CryptoLib, """
            module App.Core
            import Lib.Crypto

            error CoreError {
              BadDigest(Reason: String)
            }

            pure StoreDigest(d: Bytes): Bytes
              rejects CoreError
              check Hash(d) != Bytes.Empty rejects CoreError.BadDigest("empty hash")
              verify "identity" forall (d) {
                (d) == d
              }
            {
              return d;
            }
            """);

        var result = Assert.Single(output.Results, r => r.TargetFunction == "App.Core.StoreDigest");
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(VerificationFailureReason.ExternTaint, result.Reason);
        Assert.Contains("Lib.Crypto.Hash", result.Message);

        var diag = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofTaintedByExtern);
        Assert.Contains("Lib.Crypto.Hash", diag.Message);
    }
}
