using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Trulic.Verification.VerificationPolicy;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using VerificationState = Trulic.Verification.VerificationState;

namespace Trulic.Lsp.Verification;

public static class VerifyDiagnosticsConverter
{
    public static CompilerDiagnostic? Convert(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Line <= 0) return null;

        if (ModuleVcGenerator.DecisionCoverageDiagnostic(result) is { } coverage)
            return coverage;

        if (result.Claim == ModuleVcClaim.AliasLanding)
            return LandingProofGenerator.DiagnosticFor(result, new SourceLocation(result.Line, result.Column));

        var choice = ProofConjectureDispatcher.ChoiceFor(result);
        if (choice is not DiagnosticChoice.Variants.Emit emit) return null;

        return new CompilerDiagnostic(
            Code: emit.Code,
            Message: MessageFor(result),
            Severity: VerificationDischargePolicy.FromPolicy(emit.Severity),
            Location: ProofConjectureDispatcher.DiagnosticLocation(result));
    }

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

    private static string MessageFor(VerificationResult result)
    {
        if (result.CrossCheck?.Kind == CrossCheckKind.Disputed)
            return $"Forall claim {ProofConjectureDispatcher.DisagreementText(result)}";
        if (result.CrossCheck?.Kind == CrossCheckKind.EmptyDomain)
            return $"Forall claim {ProofConjectureDispatcher.EmptyDomainText(result)}";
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
