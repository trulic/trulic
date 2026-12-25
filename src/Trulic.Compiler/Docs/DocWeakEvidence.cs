using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Trulic.Compiler.Docs.WeakEvidencePolicy;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

[JsonConverter(typeof(DocEnumConverter<DocWeakness>))]
public enum DocWeakness
{
    [Description("A claim or a search checked no input.")]
    NotChecked,
    [Description("A deliberate change to the rule passes every example and claim.")]
    Survivor,
    [Description("The search stopped at its budget, and the rule has no proof.")]
    Unfinished,
}

public sealed record DocWeakRule(
    string Module,
    [property: Description("The fully qualified rule, constrained type or owner of transitions.")]
    string Rule,
    DocWeakness Cause,
    [property: Description("What the checks leave open.")]
    string Detail,
    [property: DocOptional]
    [property: Description("One surviving change. Absent for another cause, and when the guide withholds the change.")]
    string? Edit,
    [property: Description("One step that helps, with code between backticks.")]
    string NextStep,
    [property: DocOptional]
    [property: Description("An example that tells the surviving change from the rule. The author replaces the blank with the required result.")]
    string? Row)
{
    [JsonIgnore] internal string Reason { get; init; } = "";
    [JsonIgnore] internal int Inputs { get; init; }
}

[Description("The rules that the build checked least, weakest first. A proof or a full search takes a rule off the list, and a surviving change puts it back.")]
public sealed record DocWeakEvidence(
    IReadOnlyList<DocWeakRule> Rules,
    [property: Description("How many protected rules the list leaves out.")]
    int Protected)
{
    internal static readonly DocWeakEvidence None = new([], 0);

    internal static DocWeakEvidence? Of(IEnumerable<DocWeakEvidence> modules)
    {
        var all = modules.ToArray();
        var merged = new DocWeakEvidence(
            [
                .. all.SelectMany(m => m.Rules).OrderBy(r => r.Cause).ThenBy(r => r.Inputs)
                    .ThenBy(r => r.Rule, StringComparer.Ordinal),
            ],
            all.Sum(m => m.Protected));
        return merged.Rules.Count + merged.Protected == 0 ? null : merged;
    }

    /// <summary>The weak rules of <paramref name="module"/>. Pass the evidence before the guide withholds any of it, so
    /// that the protected rules count.</summary>
    internal static DocWeakEvidence Find(string module, DocVerificationWork? work, IEnumerable<DocMutationVariant>? variants,
        Func<string, bool> isProtected)
    {
        var claims = (work?.Claims ?? []).ToLookup(c => c.Target, StringComparer.Ordinal);
        var searches = (work?.Searches ?? []).Where(s => !s.ProofControl).ToLookup(s => s.Target, StringComparer.Ordinal);
        var survivors = (variants ?? []).Where(v => v.Verdict == DocMutationVerdict.Indistinguishable)
            .ToLookup(v => v.Subject, StringComparer.Ordinal);
        var weak = claims.Select(c => c.Key).Concat(searches.Select(s => s.Key)).Concat(survivors.Select(v => v.Key))
            .Distinct(StringComparer.Ordinal)
            .Select(rule => Weakest(module, rule, [.. claims[rule]], [.. searches[rule]], [.. survivors[rule]]))
            .OfType<DocWeakRule>().ToLookup(rule => isProtected(rule.Rule));
        return new([.. weak[false]], weak[true].Count());
    }

    private static DocWeakRule? Weakest(string module, string rule, DocClaimCheck[] claims, DocSearch[] searches,
        DocMutationVariant[] survivors)
    {
        DocSearch[] Own(DocClaimCheck claim) =>
            [.. searches.Where(s => s.Assertion is not null && (s.Line, s.Column) == (claim.Line, claim.Column))];
        // One assertion without an input leaves the whole claim unchecked.
        int Checked(DocClaimCheck claim) => Own(claim).Select(s => s.Checked)
            .Concat(searches.SelectMany(s => s.ClaimInputs).Where(c => (c.Line, c.Column) == (claim.Line, claim.Column)).Select(c => c.Checked))
            .DefaultIfEmpty(0).Min();
        bool Proven(DocClaimCheck claim) => claim.Verdict is ClaimResult.Proven
            || Own(claim) is { Length: > 0 } own && own.All(s => s.Stop == "Exhausted");

        var open = claims.FirstOrDefault(c => c.Verdict is ClaimResult.Refused or ClaimResult.Unverified && Checked(c) == 0);
        var arguments = searches.FirstOrDefault(s => s.Assertion is null);
        var stopped = searches.Where(s => s.Stop == "Budget" && s.Checked > 0).ToArray();
        return WeakEvidencePolicyFunctions.Weakest(
            failed: claims.Any(c => c.Verdict is ClaimResult.Failed) || searches.Any(s => s.Failed),
            uncheckedClaim: open is not null,
            checkedInput: arguments is null || arguments.Checked > 0 || claims.Any(c => c.Verdict is ClaimResult.Sampled || Checked(c) > 0),
            survives: survivors.Length > 0,
            proven: claims.Any(Proven),
            atBudget: stopped.Length > 0) switch
        {
            Weakness.NotChecked when open is not null =>
                new(module, rule, DocWeakness.NotChecked, $"The claim at {open.Line}:{open.Column} has no answer", null,
                    "Simplify the claim, or add rows for its cases", null)
                {
                    Reason = $"no answer to the claim at {open.Line}:{open.Column}",
                },
            Weakness.NotChecked => Unchecked(module, rule, arguments!),
            Weakness.Survivor => Survivor(module, rule, survivors),
            Weakness.Unfinished => Unfinished(module, rule, stopped.Min(s => s.Checked), claims.Length > 0),
            _ => null,
        };
    }

    private static DocWeakRule Unfinished(string module, string rule, int inputs, bool hasClaim) =>
        new(module, rule, DocWeakness.Unfinished,
            $"No proof. The search checked {inputs.ToString(CultureInfo.InvariantCulture)} {(inputs == 1 ? "input" : "inputs")}", null,
            (hasClaim ? "Simplify the claim so that the solver can prove it" : "Add a `forall` claim")
                + ", or increase `verify.explore.budget`", null) { Inputs = inputs };

    private static DocWeakRule Unchecked(string module, string rule, DocSearch search)
    {
        var reason = search.Reason ?? (search.Withheld ? "reason withheld" : search.Stop == "Empty" ? "no input passes the checks" : "no completed input");
        // These reasons end with the name of the type or the function.
        var kind = reason.StartsWith("no valid value found", StringComparison.Ordinal) ? "no valid value found"
            : reason.StartsWith("host call", StringComparison.Ordinal) || reason == "scope contains host code" ? "host call" : reason;
        return new(module, rule, DocWeakness.NotChecked, $"The search checked no input: {reason}", null,
            WeakEvidencePolicyFunctions.AfterNoInput(kind), null) { Reason = reason };
    }

    private static DocWeakRule Survivor(string module, string rule, DocMutationVariant[] survivors)
    {
        static bool Shown(string? text) => text is not null && !text.Contains(DocRedaction.Placeholder);
        var shown = survivors.FirstOrDefault(v => Shown(v.Row)) ?? survivors.FirstOrDefault(v => Shown(v.Edit)) ?? survivors[0];
        var row = Shown(shown.Row) ? RowDraft.Of(shown.Row!) : null;
        return new(module, rule, DocWeakness.Survivor,
            "Every example and claim accepts " + (survivors.Length == 1 ? "a change to the rule"
                : survivors.Length.ToString(CultureInfo.InvariantCulture) + " changes to the rule, one at a time"),
            Shown(shown.Edit) ? shown.Edit : null,
            row is null ? "Add a row that tells the change from the rule" : "Add this row, and state the result that the rule requires", row);
    }
}
