using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

[Description("Work on one forall claim. A proof can have an independent sample. Its verdict stays with the claim.")]
public sealed record DocClaimCheck(string Target, int Line, int Column, ClaimResult Verdict,
    [property: DocOptional] string? IndependentCheck,
    [property: DocOptional] string? Reason,
    [property: DocOptional] DocSample? Sample,
    [property: DocOptional] string? Limitation = null,
    [property: DocOptional, Description("One-based assertion numbers for which the evaluator confirmed a solver input.")]
    IReadOnlyList<int>? SolverInputs = null, bool Withheld = false);

[Description("The original sample, including retained evidence. Accepted counts follow assertion order. One execution can serve several assertions.")]
public sealed record DocSample(int Attempts, int Excluded, int Lost, int Executions, int Reused,
    IReadOnlyList<int> Accepted);

[Description("One rule call domain or one assertion's bindings. Population counts possible tuples before admission. Only Exhausted covers the nonempty domain in full.")]
public sealed record DocSearch(string Target, int Line, int Column,
    [property: DocOptional] int? Assertion, bool ProofControl, string Engines, string Focus,
    string Stop, [property: DocOptional] string? Reason,
    [property: DocOptional] long? Population, int Budget, int Spent, int Independent,
    int Inputs, int Checked, int Excluded, int Lost, int FilterDefects,
    int Evaluations, int Emitted, int Reused, int Agreements, int SharedDefects, int Disagreements,
    [property: Description("An input can come from several sources.")] IReadOnlyDictionary<string, int> Sources,
    int Generator, [property: DocOptional] ulong? Seed, bool Withheld,
    [property: DocOptional] string? Finding, bool Failed,
    [property: DocOptional] string? Failure,
    [property: DocOptional] string? Input)
{
    [DocOptional, Description("The original exploration history up to its failure. Absent for a protected search.")]
    public IReadOnlyList<DocExplorationStep> OriginalHistory { get; init; } = [];

    internal IReadOnlyCollection<(RouteSite Site, bool Rejected)> Routes { get; init; } = [];

    internal bool Unchecked => !Failed && Checked == 0;

    /// <summary>A search of histories checks the claims of a machine itself. One entry for each assertion.</summary>
    [JsonIgnore] internal IReadOnlyList<(int Line, int Column, int Checked)> ClaimInputs { get; init; } = [];

    /// <summary>The states that a search of histories reached. The graph of the machine shows them.</summary>
    [JsonIgnore] internal DocReach? Reach { get; init; }

    public bool Unresolved => !Failed && (Finding is not null || Checked == 0 || Stop is "Incomplete" or "Unavailable"
        || !ProofControl && Stop == "Budget");
}

public sealed record DocVerificationWork(IReadOnlyList<DocClaimCheck> Claims, IReadOnlyList<DocSearch> Searches)
{
    public int HiddenSearches { get; init; }
    public int HiddenFailures { get; init; }
    public int HiddenUnresolved { get; init; }
    public int HiddenUnchecked { get; init; }
    public DocWorkTotals Totals => DocWorkTotals.Of([this])!;

    /// <summary>The histories of protected machines. Their counts can tell a protected limit, so the guide counts each
    /// machine as one protected question.</summary>
    [JsonIgnore] internal IReadOnlyList<DocSearch> ProtectedHistories { get; init; } = [];

    internal DocVerificationWork WithoutProtectedHistories() =>
        Hiding(IsProtectedHistory) with { ProtectedHistories = [.. Searches.Where(IsProtectedHistory)] };

    internal DocVerificationWork Hiding(Func<DocSearch, bool> hidden)
    {
        var gone = Searches.Where(hidden).ToArray();
        return this with
        {
            Searches = [.. Searches.Where(s => !hidden(s))],
            HiddenSearches = HiddenSearches + gone.Length,
            HiddenFailures = HiddenFailures + gone.Count(s => s.Failed),
            HiddenUnchecked = HiddenUnchecked + gone.Count(s => s.Unchecked),
            HiddenUnresolved = HiddenUnresolved + gone.Count(s => s.Unresolved),
        };
    }

    private static bool IsProtectedHistory(DocSearch search) => search is { Withheld: true, Focus: "History" };
}

[Description("Totals over recorded questions only. Executions exclude fresh confirmation, reduction and draft comparisons.")]
public sealed record DocWorkTotals(int Modules, int Claims, int Unanswered, int MissingChecks,
    int Samples, long SampleExecutions, long SampleReuses,
    int Searches, int HiddenSearches, int Failures, int Unresolved,
    [property: Description("The unresolved questions for which the search checked no input.")] int Unchecked, long Spent, long Evaluations, long Emitted, long Reused,
    long Agreements, long SharedDefects, long Disagreements, long Lost)
{
    internal static DocWorkTotals? Of(IEnumerable<DocVerificationWork?> modules)
    {
        var work = modules.OfType<DocVerificationWork>().ToArray();
        if (work.Length == 0) return null;
        var claims = work.SelectMany(w => w.Claims).ToArray();
        var samples = claims.Select(c => c.Sample).OfType<DocSample>().ToArray();
        var searches = work.SelectMany(w => w.Searches).ToArray();
        return new(work.Length, claims.Length, claims.Count(c => c.Verdict is ClaimResult.Refused or ClaimResult.Unverified),
            claims.Count(c => c.IndependentCheck is "NotRun" or "EmptyDomain"),
            samples.Length, samples.Sum(s => (long)s.Executions), samples.Sum(s => (long)s.Reused),
            searches.Length + work.Sum(w => w.HiddenSearches), work.Sum(w => w.HiddenSearches),
            searches.Count(s => s.Failed) + work.Sum(w => w.HiddenFailures), searches.Count(s => s.Unresolved) + work.Sum(w => w.HiddenUnresolved),
            searches.Count(s => s.Unchecked) + work.Sum(w => w.HiddenUnchecked),
            searches.Sum(s => (long)s.Spent), searches.Sum(s => (long)s.Evaluations), searches.Sum(s => (long)s.Emitted),
            searches.Sum(s => (long)s.Reused), searches.Sum(s => (long)s.Agreements), searches.Sum(s => (long)s.SharedDefects),
            searches.Sum(s => (long)s.Disagreements), searches.Sum(s => (long)s.Lost));
    }
}
