using Trulic.Verification.ChangePolicy;
using static Trulic.Verification.ChangePolicy.ChangePolicyFunctions;

namespace Trulic.Verification;

internal sealed record PolicyCase(RevisionCase Replay, Condition? Condition, ReplayAnswer? Expected, string Finding, string? Reason);

internal sealed record PolicyAssessment(List<PolicyCase> Cases, List<SkippedCase> Skipped, List<SearchCoverage> Coverage, List<string> Gaps)
{
    public int Completed => Cases.Count;
    public int Changed => Cases.Count(c => c.Replay.Changed);
    public int Required => Cases.Count(c => c.Condition == Condition.Required);
    public int Permitted => Cases.Count(c => c.Condition == Condition.Permitted);
    public Verdict Verdict => Conclude(Cases.Any(c => c.Finding == "violation"),
        Gaps.Count == 0 && Skipped.Count == 0 && Cases.All(c => c.Reason is null));

    internal static PolicyAssessment Check(RevisionRule baseline, RevisionRule candidate, RevisionRule required,
        RevisionRule expected, RevisionRule? permitted, CancellationToken token)
    {
        baseline.CheckSignature(expected);
        RevisionRule[] conditions = permitted is null ? [required] : [required, permitted];
        foreach (var predicate in conditions) baseline.CheckSignature(predicate, predicate: true);

        var cases = new List<PolicyCase>();
        var replay = RevisionReplay.Compare(baseline, candidate, token, conditions, pair => cases.Add(Judge(pair)));
        var report = new PolicyAssessment(cases, replay.Skipped, replay.Coverage, []);
        foreach (var coverage in replay.Coverage.Where(c => !c.Exhaustive))
            report.Gaps.Add($"The search for {coverage.Source} did not cover every input.");
        if (report.Required == 0) report.Gaps.Add("No common input reached Required.");
        if (permitted is not null && report.Permitted == 0)
            report.Gaps.Add("No common input reached Permitted outside Required.");
        return report;

        PolicyCase Judge(Observation pair)
        {
            var item = pair.Replay;
            RuleAnswer? Call(RevisionRule rule)
            {
                if (rule.Hidden(item.Input)) throw new InvalidDataException(RevisionRule.Withheld);
                if (!baseline.SameFields(rule, pair.Inputs) || rule.Admit(pair.Inputs, token) is not { } args) return null;
                var result = rule.Run(args, token);
                if (rule.Hidden(item.Input, result.Answer) || baseline.Hidden(item.Input, result.Answer) ||
                    candidate.Hidden(item.Input, result.Answer)) throw new InvalidDataException(RevisionRule.Withheld);
                return result.Answer.Kind == "returns" ? result : null;
            }

            Condition? condition = null;
            PolicyCase Gap(string name) => new(item, condition, null, "unresolved", $"{name} could not give a result on this input.");
            var running = required.Name;
            try
            {
                if (Call(required)?.Value is not bool must) return Gap(running);
                var may = false;
                if (!must && permitted is not null)
                {
                    running = permitted.Name;
                    if (Call(permitted)?.Value is not bool allowed) return Gap(running);
                    may = allowed;
                }
                condition = Applies(must, may);
                RuleAnswer? answer = null;
                if (condition == Condition.Required)
                {
                    running = expected.Name;
                    answer = Call(expected);
                    if (answer is null) return Gap(running);
                }
                var satisfies = ChangePolicyFunctions.Satisfies(condition.Value, answer?.Identity == pair.After.Identity, !item.Changed,
                    item.Baseline.Kind == "returns" && item.Candidate.Kind == "returns");
                return new(item, condition, answer?.Answer, satisfies ? "holds" : "violation", null);
            }
            catch (Exception ex) when (RevisionRule.Unavailable(ex)) { return Gap(running); }
        }
    }
}
