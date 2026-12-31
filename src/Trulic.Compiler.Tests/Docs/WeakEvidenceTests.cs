using Trulic.Compiler.Docs;
using Xunit;

namespace Trulic.Compiler.Tests.Docs;

public sealed class WeakEvidenceTests
{
    private const string Rule = "Shop.Fee";
    private const string Rows = "Add rows for more cases. The search cannot run this rule";
    private const string Host = "Move the calculation to a rule that calls no host code, or add rows";
    private const string Budget = ", or increase `verify.explore.budget`";

    private static DocSearch Search(string stop, int inputs, string? reason = null, int? assertion = null, bool control = false,
        bool failed = false, bool withheld = false) =>
        new(Rule, assertion is null ? 1 : 9, 3, assertion, control, "evaluator", "Routine", stop, reason, null, 50, inputs, 0,
            inputs, inputs, 0, 0, 0, inputs, 0, 0, 0, 0, 0, new Dictionary<string, int>(), 4, 42, withheld, failed ? "Defect" : null, failed, null, null);

    private static DocClaimCheck Claim(ClaimResult verdict) => new(Rule, 9, 3, verdict, null, null, null);

    private static DocWeakRule? Find(DocClaimCheck[] claims, params DocSearch[] searches) =>
        DocWeakEvidence.Find("Shop", new(claims, searches), [], _ => false).Rules.SingleOrDefault();

    [Theory]
    [InlineData("Unavailable", "no initial entry", "Declare `init`")]
    [InlineData("Unavailable", "no start value found", "Add an `example` in the state that `init` names")]
    [InlineData("Unavailable", "no valid value found for List<Code>", "Add a row with a valid value of that type")]
    [InlineData("Unavailable", "no budget", "Increase `verify.explore.budget`")]
    [InlineData("Unavailable", "the rule emits events", "Move the calculation to a rule that emits no events, or add rows")]
    [InlineData("Unavailable", "host call Shop.Host.Rate", Host)]
    [InlineData("Unavailable", "scope contains host code", Host)]
    [InlineData("Unavailable", "unsupported capabilities", Rows)]
    [InlineData("Unavailable", "no generator for Billable", Rows)]
    [InlineData("Incomplete", "resource limit", Rows)]
    [InlineData("Empty", null, "Correct the checks. They accept no input", "no input passes the checks")]
    [InlineData("Incomplete", null, Rows, "no completed input")]
    [InlineData("Unavailable", null, Rows, "reason withheld", true)]
    public void ASearchWithoutAnInputGivesItsReasonAndAStep(string stop, string? reason, string step, string? shown = null, bool withheld = false) =>
        Assert.Equal(new DocWeakRule("Shop", Rule, DocWeakness.NotChecked, "The search checked no input: " + (shown ?? reason), null, step, null)
        {
            Reason = (shown ?? reason)!,
        }, Find([], Search(stop, 0, reason, withheld: withheld)));

    [Fact]
    public void AProofOrAFullSearchCoversARule()
    {
        var (proven, refused) = (Claim(new ClaimResult.Proven(null)), Claim(new ClaimResult.Refused()));
        Assert.Null(Find([], Search("Exhausted", 2)));
        Assert.Null(Find([proven], Search("Budget", 5), Search("Budget", 5, assertion: 1, control: true)));
        Assert.Null(Find([proven], Search("Unavailable", 0, "no generator for Billable")));
        Assert.Null(Find([proven, refused with { Line = 12 }], Search("Budget", 5), Search("Budget", 5, assertion: 1) with { Line = 12 }));
        Assert.Null(Find([refused], Search("Budget", 5), Search("Exhausted", 2, assertion: 1), Search("Exhausted", 2, assertion: 2)));
    }

    /// <summary>No step of the list helps a search that a larger budget cannot extend.</summary>
    [Fact]
    public void ASearchThatStoppedForAnotherReasonIsNotOnTheList()
    {
        Assert.Null(Find([], Search("Incomplete", 4, "depth 4 of 4")));
        Assert.Null(Find([Claim(new ClaimResult.Refused())], Search("Incomplete", 15), Search("Incomplete", 15, assertion: 1)));
        Assert.Null(Find([Claim(new ClaimResult.Sampled(200))], Search("Unavailable", 0, "host call"), Search("Unavailable", 0, "host call", assertion: 1)));
    }

    /// <summary>The build reports a confirmed failure on its own.</summary>
    [Fact]
    public void ARuleWithAConfirmedFailureIsNotOnTheList()
    {
        Assert.Null(Find([], Search("Budget", 5, failed: true)));
        Assert.Null(Find([Claim(new ClaimResult.Refused())], Search("Exhausted", 2), Search("Exhausted", 2, assertion: 1, failed: true)));
        Assert.Null(Find([Claim(new ClaimResult.Failed())], Search("Unavailable", 0, "no budget")));
    }

    private const string Unanswered = "The claim at 9:3 has no answer";
    private const string Shorter = "Simplify the claim, or add rows for its cases";
    private const string Simplify = "Simplify the claim so that the solver can prove it" + Budget;

    [Theory]
    [InlineData(false, 0, 0, DocWeakness.NotChecked, Unanswered, Shorter)]
    [InlineData(false, 5, 0, DocWeakness.NotChecked, Unanswered, Shorter)]
    [InlineData(false, 5, 1, DocWeakness.Unfinished, "No proof. The search checked 1 input", Simplify)]
    [InlineData(false, 0, 3, DocWeakness.Unfinished, "No proof. The search checked 3 inputs", Simplify)]
    [InlineData(true, 5, 7, DocWeakness.Unfinished, "No proof. The search checked 5 inputs", Simplify)]
    [InlineData(true, 5, 0, DocWeakness.Unfinished, "No proof. The search checked 5 inputs", Simplify)]
    public void AClaimCountsWhatItsOwnSearchChecked(bool sampled, int arguments, int bindings, DocWeakness cause, string detail, string step)
    {
        var claim = Claim(sampled ? new ClaimResult.Sampled(200) : new ClaimResult.Refused());
        var rule = Find([claim], Search("Budget", arguments), Search("Budget", bindings, assertion: 1))!;
        Assert.Equal((cause, detail, step), (rule.Cause, rule.Detail, rule.NextStep));
    }

    [Fact]
    public void AClaimWithAnUncheckedAssertionIsUnchecked()
    {
        var refused = Claim(new ClaimResult.Refused());
        Assert.Equal(DocWeakness.NotChecked, Find([refused],
            Search("Budget", 5), Search("Budget", 5, assertion: 1), Search("Empty", 0, assertion: 2))!.Cause);
        Assert.Equal(DocWeakness.NotChecked, Find([refused], Search("Budget", 5) with { ClaimInputs = [(9, 3, 5), (9, 3, 0)] })!.Cause);
        Assert.Equal(DocWeakness.Unfinished, Find([refused], Search("Budget", 5) with { ClaimInputs = [(9, 3, 5), (12, 3, 0)] })!.Cause);
    }

    [Fact]
    public void ASurvivorOnARuleWithAProofGivesABlankRow()
    {
        DocMutationVariant Variant(string edit, string? row, DocMutationVerdict verdict = DocMutationVerdict.Indistinguishable) =>
            new(Rule, [Rule], "RelationalSwap", edit, 1, verdict, null, null, null, null, row, null);
        DocWeakRule Of(params DocMutationVariant[] variants) =>
            Assert.Single(DocWeakEvidence.Find("Shop", new([Claim(new ClaimResult.Proven(null))], []), variants, _ => false).Rules);

        Assert.Equal(new("Shop", Rule, DocWeakness.Survivor, "Every example and claim accepts a change to the rule", "> -> >=",
            "Add this row, and state the result that the rule requires", "(20, \"a) == 1\") == ___"),
            Of(Variant("> -> >=", "(20, \"a) == 1\") == 5"), Variant("< -> <=", null, DocMutationVerdict.EquivalentProved)));
        Assert.Equal(new("Shop", Rule, DocWeakness.Survivor, "Every example and claim accepts 2 changes to the rule, one at a time", "+ -> -",
            "Add a row that tells the change from the rule", null),
            Of(Variant(DocRedaction.Placeholder, DocRedaction.Placeholder), Variant("+ -> -", null)));
    }
}
