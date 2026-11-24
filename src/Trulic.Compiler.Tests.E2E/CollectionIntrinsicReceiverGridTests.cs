namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The #728 measured-scope table, crossed mechanically and asserted in CI.
/// <para>
/// The issue reported its measurement as a markdown table. That is coverage
/// written down rather than committed: the four passing rows are the silence
/// corpus for the fix — they are what a repair to <c>Length</c> could break —
/// and nothing was watching them. The axes are crossed here instead, so a new
/// §3.12 member or a new list-producing intrinsic crosses every existing
/// receiver automatically.
/// </para>
/// <para>
/// CLEAN IS THE DEFAULT. Every cell must analyse cleanly AND emit C# Roslyn
/// accepts unless it is named in <see cref="Exceptions"/> with the issue that
/// explains it.
/// </para>
/// </summary>
public class CollectionIntrinsicReceiverGridTests
{
    /// <summary>
    /// Cells that are NOT clean, each with the issue that accounts for it.
    /// <para>
    /// EMPTY, and that is the claim #728 asks for. The twelve
    /// <c>Length</c>/<c>get</c>/<c>set</c> cells over a
    /// <c>filter</c>/<c>map</c>/<c>sort</c>/<c>chain</c> receiver would sit
    /// here if the list-producing intrinsics emitted <c>ImmutableList</c>:
    /// <c>TrulicString.Length</c> would lose its <c>TrulicList</c> overload to
    /// generic inference (CS1503) and the runtime instance members
    /// <c>Get</c>/<c>Set</c> would be absent altogether (CS1061). One list type
    /// in the emitted surface closes all twelve.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> Exceptions =
        new(StringComparer.Ordinal);

    /// <summary>
    /// The grid's own turnstile. Every exception must name a cell the grid
    /// actually generates: a renamed axis value would otherwise silently turn a
    /// baselined-broken cell into an unwatched clean-by-default one.
    /// </summary>
    [Fact]
    public void EveryException_NamesACellTheGridGenerates()
    {
        var ids = Cells().Select(row => string.Join("|", row.Select(v => (string)v!)))
            .ToHashSet(StringComparer.Ordinal);

        var orphans = Exceptions.Keys.Where(k => !ids.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.True(orphans.Count == 0,
            "Exceptions names cells the grid does not generate — an axis value was "
            + "renamed or removed and the baseline was not updated:\n  "
            + string.Join("\n  ", orphans));
    }

    /// <summary>
    /// Every §3.12 intrinsic a <c>List</c> receiver accepts must appear on this
    /// grid — as an operation applied to a receiver, or as a source that
    /// produces one. The requirement is read off
    /// <see cref="Trulic.Compiler.Analysis.IntrinsicMemberCalls"/>, so a newly
    /// added intrinsic cannot reintroduce the list-type split unnoticed
    /// (#728's fourth acceptance criterion). The two sides come from different
    /// subjects: the axes are hand-authored, the requirement is derived.
    /// </summary>
    [Fact]
    public void Grid_CoversEveryListIntrinsic()
    {
        // `split` / `toLower` / `toUpper` take a String receiver, and
        // `containsKey` / `Keys` / `Values` take a Map. Every call-spelled time
        // member takes a time receiver. So none of them is applicable to this
        // grid's List receiver. Everything else is. CollectionMapIntrinsicsE2ETests
        // crosses the Map read-back members against a Map receiver (#729).
        // ProjectionReceiverTests crosses EVERY call-spelled time member against
        // the whole built-in vocabulary (compiler tests, #795), so the exclusion
        // here is covered name by name. Both sides read the table that owns
        // those names, so a row added there needs no edit in either place.
        var notListMembers = new HashSet<string>(
            new[]
            {
                "split", "slice", "startsWith", "endsWith", "toLower", "toUpper",
                "Trim", "replace", "equalsIgnoringCase",
                "containsKey", "Keys", "Values", "remove",
            }
                .Concat(Trulic.Compiler.Analysis.TemporalMembers.CallNames)
                .Concat(Trulic.Compiler.Analysis.IntrinsicMemberCalls.All.Where(member =>
                    Trulic.Compiler.Analysis.IntrinsicCallSignatures.Named(member)
                        .Any(signature => signature.ReceiverKind == Trulic.Compiler.Analysis.IntrinsicReceiverKind.Numeric
                            || (signature.ReceiverKind == Trulic.Compiler.Analysis.IntrinsicReceiverKind.Exact
                                && signature.ReceiverType == "Integer")))),
            StringComparer.Ordinal);
        // Each alias lowers through the identical emitter branch as the member
        // the axes already carry, so one representative of each family is the
        // whole coverage that branch has.
        var aliases = new HashSet<string>(StringComparer.Ordinal)
        {
            "exists", "some", "all", "forall", "every", "reduce",
        };

        var required = Trulic.Compiler.Analysis.IntrinsicMemberCalls.All
            .Where(n => !notListMembers.Contains(n) && !aliases.Contains(n))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var covered = CollectionIntrinsicReceiverGrid.Operation
            .Concat(CollectionIntrinsicReceiverGrid.Source)
            .ToHashSet(StringComparer.Ordinal);
        var missing = required.Where(n => !covered.Contains(n)).ToList();

        Assert.True(missing.Count == 0,
            "A §3.12 intrinsic applicable to a List receiver has no cell on this grid: "
            + string.Join(", ", missing)
            + ".\nAdd it to CollectionIntrinsicReceiverGrid.Operation (applied to every "
            + "receiver) or to .Source (a receiver every operation is applied to) — "
            + "#728's acceptance criterion is that a newly added intrinsic cannot "
            + "reintroduce the list-type split.");
    }

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var source in CollectionIntrinsicReceiverGrid.Source)
        foreach (var binding in CollectionIntrinsicReceiverGrid.Binding)
        foreach (var operation in CollectionIntrinsicReceiverGrid.Operation)
            data.Add(source, binding, operation);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_MatchesItsExpectedClassification(
        string source, string binding, string operation)
    {
        var id = $"{source}|{binding}|{operation}";
        var expected = Exceptions.TryGetValue(id, out var e) ? e : "clean";

        var outcome = InvariantClassifier.ClassifySources(
            CollectionIntrinsicReceiverGrid.Build(source, binding, operation));

        var parts = expected.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"Cell '{id}' is '{outcome.Render()}' but expected '{expected}'.\n"
            + "A cell not listed in Exceptions must analyse cleanly AND emit C# "
            + "Roslyn accepts. If this cell legitimately changed, move it in or out "
            + "of Exceptions with the issue that explains it — do not delete the "
            + "cell.\n" + outcome.Detail);

        var expectedCodes = parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var actualCodes = outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(expectedCodes.SequenceEqual(actualCodes, StringComparer.Ordinal),
            $"Cell '{id}' produced [{string.Join(", ", actualCodes)}] but its entry declares "
            + $"[{string.Join(", ", expectedCodes)}]. Update the entry with the issue that "
            + $"explains the change — do not widen it to a containment check.\n{outcome.Detail}");
    }
}
