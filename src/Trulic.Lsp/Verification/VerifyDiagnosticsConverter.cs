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

        var severity = result.State switch
        {
            VerificationState.Failed => DiagnosticSeverity.Error,
            VerificationState.Unverified => DiagnosticSeverity.Error,
            VerificationState.Refused => DiagnosticSeverity.Warning,
            _ => DiagnosticSeverity.Error,
        };

        var code = CodeFor(result);
        var message = MessageFor(result);

        return new CompilerDiagnostic(
            Code: code,
            Message: message,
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

    private static string CodeFor(VerificationResult result)
    {
        // Verify-row failures use the existing TRULIC3001 code path
        // VerifyRunner produces today; proof / conjecture / module-VC
        // rows ride their dedicated codes from the runtime.
        if (result.EntryName.StartsWith("proof_", StringComparison.Ordinal))
            return "TRULIC3006";
        if (result.EntryName.StartsWith("conjecture_", StringComparison.Ordinal))
            return "TRULIC3007";
        if (result.Claim != ModuleVcClaim.None)
            return "TRULIC3008";
        return "TRULIC3001";
    }

    private static string MessageFor(VerificationResult result)
    {
        var message = result.Message ?? $"verification {result.State}";
        if (result.State == VerificationState.Failed &&
            (result.Actual is not null || result.Expected is not null))
        {
            var summary = WitnessPrettyPrinter.FormatActualExpected(result.Expected, result.Actual)
                .Replace("\n", " — ", StringComparison.Ordinal);
            return $"{message}: {summary}";
        }
        return message;
    }
}
