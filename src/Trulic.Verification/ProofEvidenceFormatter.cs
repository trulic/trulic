using System.Linq;

namespace Trulic.Verification;

internal static class ProofEvidenceFormatter
{
    public static bool HasReportableEvidence(ProofEvidenceReport? evidence) =>
        evidence is not null && (evidence.Availability == ProofEvidenceAvailability.Unavailable
            || evidence.Obligations.Any(e => e.IsVacuous || e.UnusedAssumptions.Count > 0));

    public static string Format(
        string blockName,
        string targetFunction,
        ProofEvidenceReport evidence)
    {
        if (evidence.Availability == ProofEvidenceAvailability.Unavailable)
            return $"Proof '{blockName}' on `{targetFunction}` has no assumption evidence because the evidence solve returned unknown.";

        var vacuous = evidence.Obligations.Where(e => e.IsVacuous).ToList();
        if (vacuous.Count > 0)
        {
            return $"Proof '{blockName}' on `{targetFunction}` is vacuously verified: "
                + string.Join("; ", vacuous.Select(e =>
                    $"obligation at line {e.Line} has contradictory assumptions ({Names(e.CoreAssumptions)})"));
        }

        var unused = evidence.Obligations.Where(e => e.UnusedAssumptions.Count > 0).ToList();
        return $"Proof '{blockName}' on `{targetFunction}` has assumptions absent from an obligation's unsat core: "
            + string.Join("; ", unused.Select(e =>
                $"obligation at line {e.Line}: {Names(e.UnusedAssumptions)}"));
    }

    private static string Names(IReadOnlyList<ProofAssumption> assumptions) =>
        assumptions.Count == 0
            ? "no authored assumption"
            : string.Join(", ", assumptions.Select(a => $"{a.Name} at line {a.Line}"));
}
