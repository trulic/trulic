using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Trulic.Compiler.Docs.ReachabilityPolicy;

namespace Trulic.Compiler.Docs;

[JsonConverter(typeof(DocEnumConverter<DocReachSearch>))]
public enum DocReachSearch
{
    [Description("The search took no step. The reason says why.")]
    NotRun,
    [Description("The search left out an input or a command. The reason names it.")]
    Sampled,
    [Description("The search took every history up to `completeSteps` and then stopped at its limit.")]
    Bounded,
    [Description("The search took every command and fact from every start until no new state appeared.")]
    Complete,
}

[JsonConverter(typeof(DocEnumConverter<DocReachAnswer>))]
public enum DocReachAnswer
{
    [Description("A history enters the state. The build replayed it.")]
    Occurs,
    [Description("A complete search found no history that enters the state.")]
    CannotOccur,
    [Description("The search did not reach the state, and it did not cover every history.")]
    NotReached,
}

[Description("Which states of one machine can occur, by a search from every legal start.")]
public sealed record DocReach(
    DocReachSearch Search,
    [property: DocOptional]
    [property: Description("Why the search does not cover every history. Absent for a complete search and for a protected one.")]
    string? Reason,
    [property: DocOptional]
    [property: Description("How many distinct states the search visited. Two records with one status and different fields count as two. Absent for a protected search.")]
    int? Visited,
    [property: DocOptional]
    [property: Description("How many commands and facts the search took. Absent for a protected search.")]
    int? Steps,
    [property: DocOptional]
    [property: Description("The search took every history of at most this many steps. Present only when it stopped at its limit and is not protected.")]
    int? CompleteSteps,
    [property: Description("One entry for each declared state, in declaration order.")]
    IReadOnlyList<DocReachedState> States)
{
    [DocOptional]
    [Description("Inputs that no rule read in the histories of the search, which counts all values of each as one. Absent for a sample.")]
    public IReadOnlyList<string> StoredInputs { get; init; } = [];

    internal static DocReach NotRun(string? reason, IEnumerable<string> states) =>
        new(DocReachSearch.NotRun, reason, null, null, null, [.. states.Select(state => new DocReachedState(state, Answer(DocReachSearch.NotRun, false)))]);

    internal static DocReachSearch Extent(bool started, bool finished, bool gap, int depth) =>
        ReachabilityPolicyFunctions.Extent(started, finished, gap, depth) switch
        {
            ReachSearch.NotRun => DocReachSearch.NotRun,
            ReachSearch.Sampled => DocReachSearch.Sampled,
            ReachSearch.Bounded => DocReachSearch.Bounded,
            _ => DocReachSearch.Complete,
        };

    internal static DocReachAnswer Answer(DocReachSearch search, bool reached) =>
        ReachabilityPolicyFunctions.Answer(search switch
        {
            DocReachSearch.NotRun => ReachSearch.NotRun,
            DocReachSearch.Sampled => ReachSearch.Sampled,
            DocReachSearch.Bounded => ReachSearch.Bounded,
            _ => ReachSearch.Complete,
        }, reached) switch
        {
            ReachAnswer.Occurs => DocReachAnswer.Occurs,
            ReachAnswer.CannotOccur => DocReachAnswer.CannotOccur,
            _ => DocReachAnswer.NotReached,
        };

    /// <summary>The parts of a sentence for a terminal.</summary>
    internal static string Plain(IEnumerable<(string Text, bool Code)> parts) => string.Concat(parts.Select(part => part.Text));

    internal DocReachAnswer? Of(string state) => States.FirstOrDefault(s => s.State == state)?.Answer;

    /// <summary>What the search covers. A part is code when its flag is set.</summary>
    internal IEnumerable<(string Text, bool Code)> Summary() =>
        Sentences().Split('`').Select((part, i) => (part, i % 2 == 1)).Where(part => part.Item1.Length > 0);

    private string Sentences()
    {
        static string Count(int n, string one) =>
            n.ToString("N0", CultureInfo.InvariantCulture) + " " + (n == 1 ? one : one + "s");
        var reason = Reason is null ? "" : $": {Reason}";
        var text = Search switch
        {
            DocReachSearch.Complete => "Trulic took every command and fact from every start until no new state appeared."
                + (Visited is { } visited && Steps is { } steps ? $" It visited {Count(visited, "distinct state")} in {Count(steps, "step")}." : ""),
            DocReachSearch.Bounded => $"Trulic took every history of up to {(CompleteSteps is { } depth ? Count(depth, "step") : "a limit")}. Longer histories are open{reason}.",
            DocReachSearch.Sampled => $"Trulic took only some histories{reason}.",
            _ => $"Trulic did not look for the states that can occur{reason}.",
        };
        return StoredInputs.Count == 0 ? text
            : text + $" No rule read {string.Join(", ", StoredInputs.Select(input => $"`{input}`"))} in these histories, so all values of "
                + (StoredInputs.Count == 1 ? "it count as one." : "each count as one.");
    }
}

public sealed record DocReachedState(
    string State,
    DocReachAnswer Answer)
{
    [DocOptional]
    [Description("How many steps the shortest history that the build found takes. Zero for a start. Absent for a state that the search did not reach and for a protected machine.")]
    public int? Steps { get; init; }

    [DocOptional]
    [Description("Where that history starts, when the machine has more than one start.")]
    public string? Start { get; init; }

    [DocOptional]
    [Description("The steps of that history. Absent for a long history and for a protected machine.")]
    public IReadOnlyList<DocExplorationStep> Route { get; init; } = [];

    // A longer history shows this many steps at each end.
    private const int Shown = 6;

    /// <summary>The answer with its history. A part is code when its flag is set.</summary>
    internal IEnumerable<(string Text, bool Code)> Phrase()
    {
        yield return (Answer switch
        {
            DocReachAnswer.CannotOccur => "Cannot occur",
            DocReachAnswer.NotReached => "Not reached",
            _ when Steps is null => "Occurs",
            _ when Steps == 0 => "At the start",
            _ => Steps == 1 ? "After 1 step" : $"After {Steps.Value.ToString(CultureInfo.InvariantCulture)} steps",
        }, false);
        if (Start is not null)
        {
            yield return (Steps is > 0 ? " from " : ", ", false);
            yield return (Start, true);
        }
        for (var i = 0; i < Route.Count; i++)
        {
            if (Route.Count > 2 * Shown && i == Shown)
            {
                yield return (" → …", false);
                i = Route.Count - Shown;
            }
            yield return (i == 0 ? ": " : " → ", false);
            yield return (Route[i].Input, true);
        }
    }
}
