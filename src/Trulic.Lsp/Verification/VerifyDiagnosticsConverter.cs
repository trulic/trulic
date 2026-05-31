using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Project failed / refused / unverified <see cref="VerificationResult"/>s
/// into compiler <see cref="CompilerDiagnostic"/>s so the existing
/// <c>DiagnosticsPublisher</c> can render them to the Problems panel
/// with the same TRULIC3xxx codes <c>compile verify</c> emits in CI.
/// Verified results produce no diagnostic — they're communicated through
/// the live-decoration channel only (ADR-0004 §LSP wire surface).
/// </summary>
public static class VerifyDiagnosticsConverter
{
    /// <summary>
    /// Convert one result. Returns null when the state is
    /// <see cref="VerificationState.Verified"/> or when the result lacks
    /// the source location needed to attach a diagnostic.
    /// </summary>
    public static CompilerDiagnostic? Convert(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.State == VerificationState.Verified) return null;
        if (result.Line <= 0) return null;

        var (code, severity) = ClassifyOrNull(result);
        if (code is null) return null;

        return new CompilerDiagnostic(
            Code: code,
            Message: MessageFor(result),
            Severity: severity,
            Location: new SourceLocation(result.Line, result.Column));
    }

    /// <summary>
    /// Convert a batch of results, dropping the Verified ones.
    /// </summary>
    public static IReadOnlyList<CompilerDiagnostic> Convert(IEnumerable<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var list = new List<CompilerDiagnostic>();
        foreach (var result in results)
        {
            var diag = Convert(result);
            if (diag is not null) list.Add(diag);
        }
        return list;
    }

    /// <summary>
    /// Pick the diagnostic code + severity for a non-Verified result, or
    /// <c>(null, _)</c> when the row should not surface a TRULIC30xx
    /// diagnostic through this path. The proof / conjecture mapping mirrors
    /// <c>ProofConjectureDispatcher.DiagnosticFor</c> exactly (refused →
    /// proof <c>TRULIC3006</c> / conjecture <c>TRULIC3008</c> as a warning,
    /// undischarged → <c>TRULIC3007</c> as an error, failed → no diagnostic,
    /// rendered via the result/decoration). Module-VC rows surface as
    /// decorations; their diagnostics (encoder failures → <c>TRULIC8001</c>)
    /// are owned by <c>ModuleVcGenerator</c>, not this converter — so they
    /// must not be remapped onto <c>TRULIC3008</c> (ConjectureRefusedDomain).
    /// </summary>
    private static (string? Code, DiagnosticSeverity Severity) ClassifyOrNull(VerificationResult result)
    {
        var isProof = result.EntryName.StartsWith("proof_", StringComparison.Ordinal);
        var isConjecture = result.EntryName.StartsWith("conjecture_", StringComparison.Ordinal);

        if (isProof || isConjecture)
        {
            return result.State switch
            {
                VerificationState.Refused => (
                    isConjecture
                        ? DiagnosticCodes.ConjectureRefusedDomain
                        : DiagnosticCodes.ProofRefusedNonExactOperation,
                    DiagnosticSeverity.Warning),
                VerificationState.Unverified => (DiagnosticCodes.ProofUndischarged, DiagnosticSeverity.Error),
                _ => (null, DiagnosticSeverity.Error),
            };
        }

        if (result.Claim != ModuleVcClaim.None)
            return (null, DiagnosticSeverity.Error);

        // Hand-written verify rows that didn't pass. TRULIC3010 (VerifyFailed)
        // reports the executed outcome — not TRULIC3001 (MissingHappyPath),
        // which is the static-analysis "this function has no happy-path verify"
        // finding and would make the two indistinguishable in the Problems
        // panel and in trulic.json severity overrides.
        return (DiagnosticCodes.VerifyFailed, DiagnosticSeverity.Error);
    }

    private static string MessageFor(VerificationResult result)
    {
        var message = result.Message ?? $"verification {result.State}";
        if (result.State == VerificationState.Failed &&
            (result.Actual is not null || result.Expected is not null))
        {
            var summary = WitnessPrettyPrinter.FormatActualExpected(result.Expected, result.Actual)
                .ReplaceLineEndings(" — ");
            return $"{message}: {summary}";
        }
        return message;
    }
}
