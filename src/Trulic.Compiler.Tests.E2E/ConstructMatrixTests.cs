using System.Text;
using Trulic.Compiler.Tests.E2E.ConstructMatrix;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The construct matrix (#615): generated modules placing variant references
/// across subject-kind × spelling × scope × position × environment axes, each
/// with an intent classification (<see cref="MatrixCell.ExpectLegal"/>), all
/// run through the one <see cref="InvariantClassifier"/> (parse must succeed;
/// analyse; emit; Roslyn-compile).
///
/// <para>A cell whose behaviour disagrees with its intent is a defect — but
/// several are open, known bugs. Those live in the committed baseline
/// (<c>ConstructMatrix/matrix-baseline.txt</c>), each linked to its issue,
/// with <b>turnstile semantics in both directions</b>: a new mismatch fails
/// this test (a regression or a newly-uncovered cell — file the issue, then
/// baseline it), and a baseline entry whose cell now matches its intent also
/// fails (the fix must retire the entry, so a fix is always recorded and a
/// silent skip is impossible). Regenerate with <c>UPDATE_GOLDENS=1</c>, which
/// preserves existing issue links and marks new entries <c>#TODO</c> —
/// committed <c>#TODO</c>s fail <see cref="Baseline_EveryEntryNamesAnIssue"/>.</para>
/// </summary>
public class ConstructMatrixTests
{
    private static string BaselinePath => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "ConstructMatrix", "matrix-baseline.txt");

    [Fact]
    public void Matrix_CellIds_AreUnique()
    {
        var ids = MatrixCells.All().Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Matrix_RequiredWarningCodes_AreDeclaredAndOnlyOnLegalIntent()
    {
        foreach (var cell in MatrixCells.All().Where(c => c.RequiredWarningCode is not null))
        {
            Assert.True(cell.ExpectLegal,
                $"Cell '{cell.Id}' pins a warning code but is classified rejected — " +
                "a warning leaves the program legal, so the two claims contradict.");
            Assert.Null(cell.RequiredCode);
            Assert.True(ProbeManifest.KnownDiagnosticCodes.Value.Contains(cell.RequiredWarningCode!),
                $"Cell '{cell.Id}' pins '{cell.RequiredWarningCode}', which is not a code " +
                "DiagnosticCodes declares — a typo here could never match and would " +
                "read as a product regression.");
        }
    }

    [Fact]
    public void Matrix_RequiredCodes_AreDeclaredAndOnlyOnRejectedIntent()
    {
        foreach (var cell in MatrixCells.All().Where(c => c.RequiredCode is not null))
        {
            Assert.False(cell.ExpectLegal,
                $"Cell '{cell.Id}' pins a diagnostic code but is classified legal — " +
                "a required code is only meaningful on a rejected-intent cell.");
            Assert.True(ProbeManifest.KnownDiagnosticCodes.Value.Contains(cell.RequiredCode!),
                $"Cell '{cell.Id}' pins '{cell.RequiredCode}', which is not a code " +
                "DiagnosticCodes declares — a typo here could never match and would " +
                "read as a product regression.");
        }
    }

    [Fact]
    public void Matrix_MismatchesMatchCommittedBaseline()
    {
        var mismatches = new List<(string Key, string Detail)>();
        foreach (var cell in MatrixCells.All().OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            var actual = InvariantClassifier.ClassifySources(cell.Sources);
            // A rejected-intent cell is satisfied ONLY by its pinned
            // diagnostic. A null-code cell (refusal not implemented yet) can
            // never match intent — otherwise any unrelated analyzer error
            // would "fix" it, its baseline entry would retire, and the
            // construct-specific refusal would still not exist (Codex review,
            // PR #623, rounds 1 and 5). Retiring such an entry therefore
            // mechanically requires pinning the code of the diagnostic that
            // closed it.
            // A legal-intent cell may additionally pin a WARNING code. That is
            // the only way the matrix can express an advisory rule: the program
            // stays legal (TRULIC2102 is band-2 overridable, #599), so
            // `expectLegal: false` would be a false claim about the language,
            // and `expectLegal: true` alone would assert nothing about the rule.
            var matchesIntent = cell.ExpectLegal
                ? actual.Status == "clean"
                  && (cell.RequiredWarningCode is null
                      || actual.WarningCodes.Contains(cell.RequiredWarningCode))
                : actual.Status == "rejected"
                  && cell.RequiredCode is not null
                  && actual.DiagnosticCodes.Contains(cell.RequiredCode);
            if (!matchesIntent)
            {
                var expected = cell.ExpectLegal
                    ? cell.RequiredWarningCode is null ? "legal" : $"legal+warn[{cell.RequiredWarningCode}]"
                    : cell.RequiredCode is null ? "rejected" : $"rejected[{cell.RequiredCode}]";
                var rendered = cell.RequiredWarningCode is null
                    ? actual.Render()
                    : actual.RenderWithWarnings();
                mismatches.Add(($"{cell.Id} | expected={expected} actual={rendered}", actual.Detail));
            }
        }

        var actualKeys = mismatches.Select(m => m.Key).ToList();
        var baseline = LoadBaseline();

        if (GoldenFile.UpdateGoldens)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Construct-matrix baseline (#615): every cell whose behaviour currently");
            sb.AppendLine("# disagrees with its intent, linked to the issue tracking it. Regenerate with");
            sb.AppendLine("# UPDATE_GOLDENS=1 (issue links are preserved by cell id; new entries get #TODO");
            sb.AppendLine("# and must be filled in by hand). Fixing a bug retires its entries here.");
            foreach (var key in actualKeys)
            {
                var id = key.Split(" | ")[0];
                var issue = baseline.TryGetValue(id, out var existing) ? existing.Issue : "#TODO";
                sb.AppendLine($"{key} | {issue}");
            }
            File.WriteAllText(BaselinePath, sb.ToString());
            return;
        }

        var report = new StringBuilder();

        foreach (var key in actualKeys)
        {
            var id = key.Split(" | ")[0];
            if (!baseline.TryGetValue(id, out var entry))
            {
                report.AppendLine($"NEW mismatch not in the baseline: {key}");
                report.AppendLine("  -> A cell's behaviour disagrees with its intent and no issue tracks it.");
                report.AppendLine("     File the issue, then add the line to matrix-baseline.txt with the issue number");
                report.AppendLine("     (or run with UPDATE_GOLDENS=1 and replace the generated #TODO).");
                var detail = mismatches.First(m => m.Key == key).Detail;
                if (detail.Length > 0)
                    report.AppendLine($"  Detail:\n{detail}");
            }
            else if (entry.Key != key)
            {
                report.AppendLine($"CHANGED mismatch: baseline records '{entry.Key}' but the cell now yields '{key}'.");
                report.AppendLine("  -> The failure mode moved (e.g. a new diagnostic now fires, or a different");
                report.AppendLine("     compile error surfaces). Update the baseline line to the new outcome.");
            }
        }

        foreach (var (id, entry) in baseline)
        {
            if (!actualKeys.Any(k => k.StartsWith(id + " ", StringComparison.Ordinal)))
            {
                report.AppendLine($"RETIRED: baseline entry '{entry.Key} | {entry.Issue}' no longer mismatches — the cell");
                report.AppendLine("  now behaves as intended. Remove the line (and close the linked issue if this fixed it).");
            }
        }

        Assert.True(report.Length == 0,
            $"Construct matrix drifted from its committed baseline:\n{report}");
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
            var lastSep = line.LastIndexOf(" | ", StringComparison.Ordinal);
            Assert.True(lastSep > 0, $"Malformed baseline line: '{line}'");
            var key = line[..lastSep];
            var issue = line[(lastSep + 3)..].Trim();
            var id = key.Split(" | ")[0];
            // Duplicates must fail, not last-win (Codex review, PR #623): a
            // bad merge resolution leaving two lines for one cell would
            // otherwise let a stale or conflicting entry sit committed while
            // every check inspects only the survivor.
            Assert.False(result.ContainsKey(id),
                $"Duplicate baseline entry for cell '{id}' — remove the stale line.");
            result.Add(id, (key, issue));
        }
        return result;
    }
}
