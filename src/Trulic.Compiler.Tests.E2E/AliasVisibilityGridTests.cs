namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The alias-visibility grid, crossed mechanically and asserted in CI (#602).
/// <para>
/// This grid was measured by hand during review rounds 11 and 12 and reported as
/// a table in the PR description. That is coverage written down rather than
/// committed: nobody re-runs a markdown table, and the ten cells that stayed
/// clean — the silence corpus for this work — had nothing watching them. The
/// axes are crossed here instead, so a new axis value crosses every existing one
/// automatically rather than being hand-added and forgotten, which is how rounds
/// 10 and 11 each tested the axis just fixed and missed its composition with an
/// axis fixed earlier.
/// </para>
/// <para>
/// CLEAN IS THE DEFAULT. Every cell must analyse cleanly and emit C# Roslyn
/// accepts unless it is named in <see cref="Exceptions"/> with the issue that
/// explains it — so a new axis crossing that turns out broken fails loudly
/// instead of being absorbed.
/// </para>
/// </summary>
public class AliasVisibilityGridTests
{
    /// <summary>
    /// Cells that are NOT clean, each with the issue that accounts for it. Two
    /// families, neither about this PR's fix:
    /// <list type="bullet">
    ///   <item><c>CS1503</c> — a value never converts into a two-hop alias chain
    ///   (#645). Present in the LOCAL row too, so it is orthogonal to
    ///   visibility; that row is what proves it.</item>
    ///   <item><c>TRULIC2003</c> — the consumer declares an alias whose simple
    ///   name its import also exposes. A genuine collision, correctly refused
    ///   before codegen, and the reason the poison branch in the alias index is
    ///   defensive rather than load-bearing.</item>
    /// </list>
    /// <para>
    /// The <c>index</c> route's 18 baselined cells reproduce the <c>member</c>
    /// row's exactly — same two families, same crossings — which is what says
    /// the element read fails where the member path fails and nowhere else. It
    /// does NOT pick up the <c>call</c>/<c>ufcs</c> rows' extra <c>CS0030</c>:
    /// those come from the helper those routes add, and the index route has
    /// none.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        // #645 — two-hop chain, no collision. The local row proves it is not a
        // visibility effect.
        ["local|chain|n/a|none|member"] = "invariant-violation CS1503",
        ["local|chain|n/a|none|let"] = "invariant-violation CS1503",
        ["local|chain|n/a|none|index"] = "invariant-violation CS1503",
        ["imported|chain|unfiltered|none|member"] = "invariant-violation CS1503",
        ["imported|chain|unfiltered|none|let"] = "invariant-violation CS1503",
        ["imported|chain|unfiltered|none|index"] = "invariant-violation CS1503",
        ["imported|chain|names-alias|none|member"] = "invariant-violation CS1503",
        ["imported|chain|names-alias|none|let"] = "invariant-violation CS1503",
        ["imported|chain|names-alias|none|index"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|none|member"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|none|let"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|none|index"] = "invariant-violation CS1503",
        // #645 again: the alias is HIDDEN, so the consumer's same-named alias is
        // not a collision at all and analysis has no objection — only the
        // two-hop conversion fails.
        ["imported|chain|hides-alias|diff|member"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|diff|let"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|diff|index"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|same|member"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|same|let"] = "invariant-violation CS1503",
        ["imported|chain|hides-alias|same|index"] = "invariant-violation CS1503",
        // #645 on the CALL routes. Same defect, one code wider: the helper the
        // call routes add returns the chain alias, so its own verify rows fail
        // the same two-hop conversion in the RETURN position (CS0030) as well as
        // the argument position (CS1503). Both codes are listed so a cell that
        // loses one drifts — the chain rows must stay pinned to #645's failure
        // mode, not merely to "some violation".
        ["local|chain|n/a|none|call"] = "invariant-violation CS1503 CS0030",
        ["local|chain|n/a|none|ufcs"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|unfiltered|none|call"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|unfiltered|none|ufcs"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|names-alias|none|call"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|names-alias|none|ufcs"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|hides-alias|none|call"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|hides-alias|none|ufcs"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|hides-alias|diff|call"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|hides-alias|diff|ufcs"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|hides-alias|same|call"] = "invariant-violation CS1503 CS0030",
        ["imported|chain|hides-alias|same|ufcs"] = "invariant-violation CS1503 CS0030",
        // TRULIC2003 — the name is BOTH imported and locally declared.
        ["imported|alias|unfiltered|diff|member"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|diff|let"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|diff|index"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|diff|call"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|diff|ufcs"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|same|member"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|same|let"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|same|index"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|same|call"] = "rejected TRULIC2003",
        ["imported|alias|unfiltered|same|ufcs"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|diff|member"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|diff|let"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|diff|index"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|diff|call"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|diff|ufcs"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|same|member"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|same|let"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|same|index"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|same|call"] = "rejected TRULIC2003",
        ["imported|alias|names-alias|same|ufcs"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|diff|member"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|diff|let"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|diff|index"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|diff|call"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|diff|ufcs"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|same|member"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|same|let"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|same|index"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|same|call"] = "rejected TRULIC2003",
        ["imported|chain|unfiltered|same|ufcs"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|diff|member"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|diff|let"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|diff|index"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|diff|call"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|diff|ufcs"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|same|member"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|same|let"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|same|index"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|same|call"] = "rejected TRULIC2003",
        ["imported|chain|names-alias|same|ufcs"] = "rejected TRULIC2003",
        // TRULIC2003 for the AGGREGATE hop (#602 round 15). Identical family:
        // the consumer declares `shape Info` while its import also exposes one.
        // The `hides-alias` rows are deliberately ABSENT — a hidden intermediate
        // is not a collision, and those twelve cells (every collision value ×
        // every route) are exactly what round 15 fixed, so they must be clean.
        ["imported|nested|unfiltered|diff|member"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|diff|let"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|diff|index"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|diff|call"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|diff|ufcs"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|same|member"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|same|let"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|same|index"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|same|call"] = "rejected TRULIC2003",
        ["imported|nested|unfiltered|same|ufcs"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|diff|member"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|diff|let"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|diff|index"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|diff|call"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|diff|ufcs"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|same|member"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|same|let"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|same|index"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|same|call"] = "rejected TRULIC2003",
        ["imported|nested|names-alias|same|ufcs"] = "rejected TRULIC2003",
    };

    /// <summary>
    /// The grid's own turnstile. Every exception must name a cell the grid
    /// actually generates: a renamed axis value would otherwise silently turn a
    /// baselined-broken cell into an unwatched clean-by-default one, which is
    /// the failure mode this whole class exists to prevent.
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

    public static TheoryData<string, string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var where in AliasVisibilityGrid.Where)
        foreach (var typing in AliasVisibilityGrid.Typing)
        {
            // The import and collision axes need a consumer to vary; a
            // single-module cell collapses them to one combination.
            var imports = where == "local" ? ["n/a"] : AliasVisibilityGrid.Import;
            var collisions = where == "local" ? ["none"] : AliasVisibilityGrid.Collision;
            foreach (var import in imports)
            foreach (var collision in collisions)
            foreach (var route in AliasVisibilityGrid.Route)
                data.Add(where, typing, import, collision, route);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_MatchesItsExpectedClassification(
        string where, string typing, string import, string collision, string route)
    {
        // The ROUTE the subject takes to the field's type is an axis because a
        // fix once turned on it: round 12 keyed field resolution on the subject
        // still being a direct member access, so `let e = s.Enabled; match e`
        // was the same defect one indirection away. A discriminator a fix
        // depends on has to be a dimension here, or the fix is conditional on
        // something the grid cannot see (#602 review round 13).
        var id = $"{where}|{typing}|{import}|{collision}|{route}";
        var expected = Exceptions.TryGetValue(id, out var e) ? e : "clean";

        var outcome = InvariantClassifier.ClassifySources(
            AliasVisibilityGrid.Build(where, typing, import, collision, route));

        var parts = expected.Split(' ');
        var status = parts[0];

        Assert.True(outcome.Status == status,
            $"Cell '{id}' is '{outcome.Render()}' but expected '{expected}'.\n"
            + "A cell not listed in Exceptions must analyse cleanly AND emit C# "
            + "Roslyn accepts. If this cell legitimately changed, move it in or "
            + "out of Exceptions with the issue that explains it — do not delete "
            + "the cell.\n" + outcome.Detail);

        foreach (var code in parts.Skip(1))
        {
            Assert.True(outcome.DiagnosticCodes.Contains(code),
                $"Cell '{id}' classified '{outcome.Render()}', missing expected "
                + $"code '{code}'.\n{outcome.Detail}");
        }
    }
}
