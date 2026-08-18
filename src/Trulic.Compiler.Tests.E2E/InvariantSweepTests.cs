using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.E2E.InvariantSweep;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The invariant sweep (#803). ONE property for each cell: <b>analysis-clean
/// implies Roslyn-clean</b>. A cell is one small generated module. The sweep
/// analyses it, emits it, and compiles the C# with Roslyn. It uses the one
/// <see cref="InvariantClassifier"/> that the probe corpus and the construct
/// matrix already share.
///
/// <para>A cell PASSES on <c>clean</c> and on <c>rejected TRULICnnnn</c>: the
/// language may refuse a program, and a refused program emits nothing. A cell
/// FAILS on <c>invariant-violation</c>, named with its axis values and its CS
/// ids. The answer for each cell is a boolean. So this gate fails with a
/// sentence, and it keeps NO golden of emitted text.</para>
///
/// <para>Known-red cells live in <c>InvariantSweep/sweep-baseline.txt</c>, each
/// linked to its issue, with <b>turnstile semantics in both directions</b>. A
/// new violation fails this test. A baseline entry whose cell now holds the
/// invariant also fails. So a fix is always recorded, and a silent skip is
/// impossible. Regenerate with <c>UPDATE_GOLDENS=1</c>, which preserves issue
/// links by cell id and marks new entries <c>#TODO</c>.</para>
///
/// <para>Every axis reads its owner. A new built-in name or intrinsic
/// therefore crosses the grid with no edit here. A new declaration kind is the
/// one axis that cannot cross silently. The gate cannot invent the syntax that
/// declares it. So
/// <see cref="DeclarationKindAxis_CoversEveryTypeDeclaringAstKind"/> fails and
/// names it.</para>
/// </summary>
public class InvariantSweepTests
{
    private static string SweepDir => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "InvariantSweep");

    private static string BaselinePath => Path.Combine(SweepDir, "sweep-baseline.txt");

    private static string DroppedPath => Path.Combine(SweepDir, "sweep-dropped.txt");

    [Fact]
    public void Sweep_CellIds_AreUnique()
    {
        var ids = SweepCells.All().Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Sweep_AnalysisClean_ImpliesRoslynClean_ExceptTheCommittedBaseline()
    {
        var violations = new List<(string Key, string Detail)>();
        foreach (var cell in SweepCells.All().OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (ParserRefuses(cell.Source))
                continue;
            var actual = InvariantClassifier.ClassifySources([(cell.Id.Replace('/', '-') + ".trulic", cell.Source)]);
            if (actual.Status == "invariant-violation")
                violations.Add(($"{cell.Id} | {actual.Render()}", actual.Detail));
        }

        var actualKeys = violations.Select(v => v.Key).ToList();
        var baseline = LoadBaseline();

        if (GoldenFile.UpdateGoldens)
        {
            var regenerated = new StringBuilder();
            regenerated.AppendLine("# Invariant-sweep baseline (#803): every cell that is analysis-clean and");
            regenerated.AppendLine("# Roslyn-red, with its Roslyn fingerprint and the issue tracking it.");
            regenerated.AppendLine("# Regenerate with UPDATE_GOLDENS=1 (issue links are preserved by cell id; new");
            regenerated.AppendLine("# entries get #TODO and must be filled in by hand). A fix retires its entries.");
            foreach (var key in actualKeys)
            {
                var id = key.Split(" | ")[0];
                var issue = baseline.TryGetValue(id, out var existing) ? existing.Issue : "#TODO";
                regenerated.AppendLine($"{key} | {issue}");
            }
            File.WriteAllText(BaselinePath, regenerated.ToString());
            return;
        }

        var report = new StringBuilder();
        foreach (var key in actualKeys)
        {
            var id = key.Split(" | ")[0];
            if (!baseline.TryGetValue(id, out var entry))
            {
                report.AppendLine($"NEW invariant violation, not in the baseline: {key}");
                report.AppendLine("  -> This cell analyses cleanly and its emitted C# does not compile.");
                report.AppendLine("     Fix it, or file the issue and add the line to sweep-baseline.txt with the");
                report.AppendLine("     issue number (or run with UPDATE_GOLDENS=1 and replace the generated #TODO).");
                var detail = violations.First(v => v.Key == key).Detail;
                if (detail.Length > 0)
                    report.AppendLine($"  Detail:\n{detail}");
            }
            else if (entry.Key != key)
            {
                report.AppendLine($"CHANGED failure mode: the baseline records '{entry.Key}' but the cell now yields '{key}'.");
                report.AppendLine("  -> The original defect may be fixed and a different one may have arrived.");
                report.AppendLine("     Read the new CS ids before you update the line.");
            }
        }

        foreach (var (id, entry) in baseline)
        {
            if (!actualKeys.Any(k => k.StartsWith(id + " ", StringComparison.Ordinal)))
            {
                report.AppendLine($"RETIRED: baseline entry '{entry.Key} | {entry.Issue}' now holds the invariant.");
                report.AppendLine("  Remove the line, and close the linked issue if this fixed it.");
            }
        }

        Assert.True(report.Length == 0, $"The invariant sweep drifted from its committed baseline:\n{report}");
    }

    [Fact]
    public void Baseline_EveryEntryNamesAnIssue()
    {
        foreach (var (id, entry) in LoadBaseline())
        {
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(entry.Issue, @"^#\d+$"),
                $"Baseline entry '{id}' must name a tracking issue (#NNN), not '{entry.Issue}'. " +
                "A known-failing cell without an issue is a silently skipped defect.");
        }
    }

    /// <summary>
    /// The cells the grid generates and cannot classify. A built-in generic
    /// name is a reserved word, so <c>shape List</c> is not a program.
    /// <see cref="InvariantClassifier"/> treats a parse failure as a harness
    /// bug. That is right for a hand-written probe. It cannot hold for a
    /// DERIVED grid. The parser owns that answer. So the sweep asks it first,
    /// and it commits the list rather than truncating in silence.
    /// </summary>
    [Fact]
    public void Sweep_DroppedCells_MatchTheCommittedList()
    {
        var dropped = SweepCells.All()
            .Where(c => ParserRefuses(c.Source))
            .Select(c => c.Id)
            .OrderBy(id => id, StringComparer.Ordinal);

        GoldenFile.AssertMatches(
            DroppedPath,
            string.Join("\n", dropped),
            "The set of cells the parser refuses drifted. A cell that LEFT this list is now " +
            "classifiable and must be swept; a cell that JOINED it is no longer a program. " +
            "Regenerate with UPDATE_GOLDENS=1 once you know which.");
    }

    /// <summary>
    /// The declaration-kind axis against the switch that owns it. ONE side is
    /// derived: the <c>*Decl</c> types that reflection finds in the AST
    /// assembly. The other comes from the subject. The sweep drives
    /// <c>VariantDomains.DeclaredTypeNames</c> through import binding, and it
    /// reads the answer. Deriving both sides would compare an accessor with
    /// itself.
    /// </summary>
    [Fact]
    public void DeclarationKindAxis_CoversEveryTypeDeclaringAstKind()
    {
        var covered = SweepAxes.DeclarationKinds.Select(k => k.AstType).ToHashSet();
        var excluded = DeclarationKindCorrespondence.NotTypeDeclaring.Keys.ToHashSet();

        var unclassified = SweepAxes.AstDeclarationTypes
            .Where(t => !covered.Contains(t) && !excluded.Contains(t))
            .Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(unclassified.Count == 0,
            "The AST gained declaration kinds the sweep neither crosses nor excludes:\n  "
            + string.Join("\n  ", unclassified)
            + "\nAdd a fixture template to SweepAxes.DeclarationKinds, or a reason to "
            + "DeclarationKindCorrespondence.NotTypeDeclaring.");

        var stale = excluded.Concat(covered)
            .Where(t => !SweepAxes.AstDeclarationTypes.Contains(t))
            .Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "The sweep names declaration kinds the AST no longer declares:\n  " + string.Join("\n  ", stale));
    }

    [Fact]
    public void DeclarationKindAxis_EveryCrossedKind_BindsATypeName()
    {
        foreach (var kind in SweepAxes.DeclarationKinds)
        {
            Assert.True(
                DeclarationKindCorrespondence.BindsAsTypeName(kind.Declare("Subject"), "Subject"),
                $"The sweep crosses '{kind.Name}' as a type-declaring kind, but "
                + "VariantDomains.DeclaredTypeNames does not yield its name. The axis and its "
                + "owner now answer different questions.");
        }
    }

    [Fact]
    public void DeclarationKindAxis_EveryExcludedKind_BindsNoTypeName()
    {
        foreach (var (type, (reason, probe, name)) in DeclarationKindCorrespondence.NotTypeDeclaring)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason));
            if (probe is null || name is null)
                continue;
            Assert.False(DeclarationKindCorrespondence.BindsAsTypeName(probe, name),
                $"'{type.Name}' is excluded from the declaration-kind axis because it {reason}, "
                + "but VariantDomains.DeclaredTypeNames now yields its name. The exclusion expired.");
        }
    }

    private static bool ParserRefuses(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        return module is null
            || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
    }

    private static Dictionary<string, (string Key, string Issue)> LoadBaseline()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        if (!File.Exists(BaselinePath))
            return result;
        foreach (var raw in File.ReadAllLines(BaselinePath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var lastSeparator = line.LastIndexOf(" | ", StringComparison.Ordinal);
            Assert.True(lastSeparator > 0, $"Malformed baseline line: '{line}'");
            var key = line[..lastSeparator];
            var issue = line[(lastSeparator + 3)..].Trim();
            var id = key.Split(" | ")[0];
            Assert.False(result.ContainsKey(id),
                $"Duplicate baseline entry for cell '{id}' — remove the stale line.");
            result.Add(id, (key, issue));
        }
        return result;
    }
}
