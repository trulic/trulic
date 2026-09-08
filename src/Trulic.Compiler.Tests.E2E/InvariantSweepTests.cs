using System.Text;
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
/// <para>A cell PASSES on <c>clean</c> and on <c>rejected TRULICnnnn</c>. The
/// language may refuse a program, and a refused program emits nothing. A cell
/// FAILS on <c>invariant-violation</c>, named with its axis values and its CS
/// ids. The answer for each cell is a boolean. So this gate fails with a
/// sentence, and it keeps NO golden of emitted text.</para>
///
/// <para>THREE COMMITTED FILES, three jobs. <c>sweep-baseline.txt</c> holds the
/// known-red cells with their issue links, and it is the turnstile.
/// <c>sweep-classification.txt</c> holds every classified cell with its
/// outcome. It pins the CLEAN side, so the grid cannot narrow in silence.
/// <c>sweep-dropped.txt</c> holds the cells the parser refuses. No golden here
/// can carry a comment, because <see cref="GoldenFile.AssertMatches"/> compares
/// the whole text. The reason for each lives on the test that writes it.</para>
///
/// <para>The baseline asserts in <b>both directions</b>. A new violation fails
/// this test. A baseline entry whose cell now holds the invariant also fails.
/// So a fix is always recorded, and a silent skip is impossible. Regenerate
/// with <c>UPDATE_GOLDENS=1</c>, which preserves issue links by cell id and
/// marks new entries <c>#TODO</c>.</para>
///
/// <para>WHAT THE GATE CANNOT SEE: whether a linked issue is still open. That
/// needs the network, and a test must not reach for it. A row therefore
/// survives its issue being closed for an unrelated reason. The mechanism
/// legend is the mitigation. It forces each issue to state what its fix
/// retires. A wrong pin is then visible when read.</para>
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
    /// <summary>
    /// What a fix for each linked issue retires. Declared here, not in the
    /// baseline file. <c>UPDATE_GOLDENS=1</c> rewrites that file whole, and it
    /// would delete a legend written into it. The cell-id patterns are NOT
    /// declared. The regenerated header counts the rows for each issue, so the
    /// legend cannot claim a coverage the rows lack.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> BaselineMechanisms =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["#629"] = "an alias-qualified variant value emits no member",
            ["#653"] = "a declaration shadows a built-in type name",
            ["#661"] = "an alias shadows a built-in type name",
            ["#711"] = "a trait-typed position emits an undefined C# type",
            ["#810"] = "an intrinsic lowers on a receiver that has no such member",
            ["#822"] = "a tag names no C# type and stands in a type position",
            ["#823"] = "a zero-arity intrinsic does not lower when the receiver path's root "
                       + "is a declaration name",
            // The only row family whose emitted C# fails the PARSER, not the
            // semantic pass. Nothing downstream of it compiles either.
            ["#830"] = "the emitter writes a member name that is a C# keyword, so the file "
                       + "does not parse",
        };

    /// <summary>
    /// The prose header of the committed baseline, and the ONLY source of it.
    /// Its footnotes record why a row is red for a reason the issue's own
    /// evidence does not state.
    /// <see cref="RenderBaseline"/> writes every <c>#</c> line from here, and
    /// <c>UPDATE_GOLDENS=1</c> rewrites the file whole — so a note added to the
    /// file by hand is not read back and does not survive the next
    /// regeneration. A fact about the rows belongs in this array.
    /// <see cref="TheBaselineHeader_IsRenderedFromTheseNotes"/> is what makes
    /// that checkable instead of a convention.
    /// </summary>
    private static readonly string[] BaselineNotes =
    [
        "TRULIC2120 (#810) retired 39 rows: a member the receiver's type does not carry",
        "is refused in Trulic vocabulary now. What is left under #810 is one axis and",
        "one spelling. The axis is member/*/constructor-path — a path rooted in a",
        "declaration name, which the binder does not type, so the rule declines and the",
        "emitter's fallthrough answers (#810's own second comment names that root as the",
        "discriminator). The spelling is the parenless form of an argument-taking member",
        "on a receiver that DOES carry it, which is #834's; the rows below say which.",
        "",
        "The 2 member/{take,drop}/constructor-path rows are red because this grid writes",
        "every member parenless. #810 lists both as compiling, and they do — with an",
        "argument.",
        "",
        "The member/{contains,split,toLower,toUpper}/* rows are a String receiver's own",
        "members, red in the parenless spelling only (#834): each takes an argument, so",
        "parenless it names no complete operation and reaches the emitter's fallthrough.",
        "",
        "The 3 member/daysUntil/* rows are red in the parenless spelling only.",
        "TRULIC2111 refuses the call spelling on a String receiver. So only the",
        "parenless spelling reaches the emitter. #834 tracks that spelling, and it",
        "covers the take and drop rows above.",
        "",
        "The 9 member/{at,atEarlier,atLater}/* rows are the same case one tier on",
        "(#797). Each takes a `Zone`, so TRULIC2111 refuses the call spelling on a",
        "String receiver and only the parenless one reaches the emitter.",
        "",
        "The 9 member/{plus,plusClamping,calendarDurationUntil}/* rows are the same",
        "case one tier on (#798). Each takes an argument, so TRULIC2111 refuses the",
        "call spelling on a String receiver and only the parenless one reaches the",
        "emitter.",
    ];

    private static string SweepDir => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "InvariantSweep");

    private static string BaselinePath => Path.Combine(SweepDir, "sweep-baseline.txt");

    private static string ClassificationPath => Path.Combine(SweepDir, "sweep-classification.txt");

    private static string DroppedPath => Path.Combine(SweepDir, "sweep-dropped.txt");

    [Fact]
    public void Sweep_CellIds_AreUnique()
    {
        var ids = SweepCells.All().Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// Each family must hold the product of its own axis lengths. Without this
    /// the grid can NARROW in silence. Drop a declaration kind, and its clean
    /// cells vanish. Every baseline row still matches. The sweep then stays
    /// green over a smaller cube. That is the #801 widening failure run
    /// backwards, and it is the mode #802 exists to prevent.
    /// <para>One side is the axis lengths. The other is what the generator
    /// actually produced. Neither reads the other, so this is a comparison and
    /// not a restatement.</para>
    /// </summary>
    [Fact]
    public void Sweep_EachFamily_CrossesItsWholeAxes()
    {
        var produced = SweepCells.All()
            .GroupBy(c => c.Id.Split('/')[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        foreach (var (family, expected) in SweepCells.FamilySizes())
        {
            Assert.True(produced.TryGetValue(family, out var actual),
                $"Family '{family}' generated no cells at all.");
            Assert.True(expected == actual,
                $"Family '{family}' generated {actual} cells; the product of its axis lengths "
                + $"is {expected}. An axis or a template stopped crossing.");
        }

        var unexpected = produced.Keys
            .Except(SweepCells.FamilySizes().Select(f => f.Family), StringComparer.Ordinal)
            .OrderBy(f => f, StringComparer.Ordinal).ToList();
        Assert.True(unexpected.Count == 0,
            "The generator produced families with no declared size:\n  " + string.Join("\n  ", unexpected));

        var disagreements = SweepCells.ValueLessKindDisagreements()
            .OrderBy(d => d, StringComparer.Ordinal).ToList();
        Assert.True(disagreements.Count == 0,
            "The receiver family's value-less exclusion no longer matches the templates:\n  "
            + string.Join("\n  ", disagreements));
    }

    [Fact]
    public void Sweep_AnalysisClean_ImpliesRoslynClean_ExceptTheCommittedBaseline()
    {
        var violations = new List<(string Key, string Detail, string Source)>();
        foreach (var cell in SweepCells.All().OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (ParserRefuses(cell.Source))
                continue;
            var actual = Classify(cell);
            if (actual.Status == "invariant-violation")
                violations.Add(($"{cell.Id} | {actual.Render()}", actual.Detail, cell.Source));
        }

        var actualKeys = violations.Select(v => v.Key).ToList();
        var baseline = LoadBaseline();

        if (GoldenFile.UpdateGoldens)
        {
            File.WriteAllText(BaselinePath, RenderBaseline(actualKeys, baseline));
            return;
        }

        var report = new StringBuilder();
        foreach (var key in actualKeys)
        {
            var id = key.Split(" | ")[0];
            if (!baseline.TryGetValue(id, out var entry))
            {
                var violation = violations.First(v => v.Key == key);
                report.AppendLine($"NEW invariant violation, not in the baseline: {key}");
                report.AppendLine("  -> This cell analyses cleanly and its emitted C# does not compile.");
                report.AppendLine("     Fix it, or file the issue and add the line to sweep-baseline.txt with the");
                report.AppendLine("     issue number (or run with UPDATE_GOLDENS=1 and replace the generated #TODO).");
                if (violation.Detail.Length > 0)
                    report.AppendLine($"  Detail:\n{violation.Detail}");
                // The module is generated, so a reader has no file to open.
                // Printing it is the difference between a named cell and a
                // reproducible one.
                report.AppendLine("  Module:");
                foreach (var line in violation.Source.TrimEnd().Split('\n'))
                    report.AppendLine($"    {line}");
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
                report.AppendLine("  Regenerate with UPDATE_GOLDENS=1 so the legend's counts follow, and");
                report.AppendLine("  close the linked issue if this fixed it.");
            }
        }

        Assert.True(report.Length == 0, $"The invariant sweep drifted from its committed baseline:\n{report}");
    }

    /// <summary>
    /// The committed header is what <see cref="BaselineNotes"/> renders.
    /// <para>
    /// Nothing else reads it. The drift test above parses ROWS and skips every
    /// <c>#</c> line, so a note written into the file by hand is invisible to
    /// the gate and is silently dropped the next time
    /// <c>UPDATE_GOLDENS=1</c> runs — which is how a note explaining nine rows
    /// left while the rows stayed. This asserts the header, so the file and the
    /// array cannot disagree in either direction.
    /// </para>
    /// </summary>
    [Fact]
    public void TheBaselineHeader_IsRenderedFromTheseNotes()
    {
        var committed = File.ReadAllLines(BaselinePath)
            .TakeWhile(l => l.StartsWith('#'))
            .ToList();

        var actualKeys = SweepCells.All().OrderBy(c => c.Id, StringComparer.Ordinal)
            .Where(c => !ParserRefuses(c.Source))
            .Where(c => Classify(c).Status == "invariant-violation")
            .Select(c => $"{c.Id} | {Classify(c).Render()}")
            .ToList();
        var rendered = RenderBaseline(actualKeys, LoadBaseline())
            .Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .TakeWhile(l => l.StartsWith('#'))
            .ToList();

        Assert.True(committed.SequenceEqual(rendered, StringComparer.Ordinal),
            "The committed baseline's header is not what BaselineNotes renders. A note written "
            + "into sweep-baseline.txt by hand is dropped the next time UPDATE_GOLDENS=1 runs, "
            + "because nothing reads it back — put it in BaselineNotes instead.\n  committed:\n    "
            + string.Join("\n    ", committed)
            + "\n  rendered:\n    " + string.Join("\n    ", rendered));
    }

    /// <summary>
    /// Every classified cell and its outcome. The baseline records only the RED
    /// cells. On its own it lets a clean cell disappear unnoticed. A clean cell
    /// is the silence corpus for the fix that is coming, so this pins that
    /// side. It also makes a <c>rejected</c> cell visible. Such a cell never
    /// reaches the emitter, and it proves nothing about the invariant.
    /// </summary>
    [Fact]
    public void Sweep_Classification_MatchesCommittedList()
    {
        var rendered = SweepCells.All()
            .Where(c => !ParserRefuses(c.Source))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => $"{c.Id} | {Classify(c).Render()}");

        GoldenFile.AssertMatches(
            ClassificationPath,
            string.Join("\n", rendered),
            "A cell's outcome changed, or the grid gained or lost a cell. A cell that LEFT this "
            + "list no longer exists — check that an axis did not narrow. A cell whose outcome "
            + "moved from clean is a regression unless the baseline explains it.");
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
    /// The legend is load-bearing, in both directions. An issue with no stated
    /// mechanism cannot be reviewed. A mechanism whose rows have all retired is
    /// a claim about nothing. Deleting it is part of landing the fix.
    /// </summary>
    [Fact]
    public void Baseline_EveryIssue_StatesWhatItsFixRetires()
    {
        var linked = LoadBaseline().Values.Select(e => e.Issue).ToHashSet(StringComparer.Ordinal);

        var unexplained = linked.Where(i => !BaselineMechanisms.ContainsKey(i))
            .OrderBy(i => i, StringComparer.Ordinal).ToList();
        Assert.True(unexplained.Count == 0,
            "Baselined issues with no stated mechanism:\n  " + string.Join("\n  ", unexplained)
            + "\nAdd one to BaselineMechanisms, naming what a fix for it retires.");

        var unused = BaselineMechanisms.Keys.Where(i => !linked.Contains(i))
            .OrderBy(i => i, StringComparer.Ordinal).ToList();
        Assert.True(unused.Count == 0,
            "Stated mechanisms with no baselined rows left:\n  " + string.Join("\n  ", unused)
            + "\nThe fix landed. Delete the entry.");

        // The COMMITTED header, not just the regenerated one. A maintainer who
        // removes rows by hand leaves the header claiming a stale count.
        var claimed = LoadLegendCounts();
        var actual = LoadBaseline().Values
            .GroupBy(e => e.Issue, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var wrong = claimed.Keys.Union(actual.Keys, StringComparer.Ordinal)
            .Where(i => !claimed.TryGetValue(i, out var c)
                        || !actual.TryGetValue(i, out var a)
                        || c != a)
            .OrderBy(i => i, StringComparer.Ordinal)
            .Select(i =>
                $"{i}: header says {(claimed.TryGetValue(i, out var c2) ? c2.ToString(System.Globalization.CultureInfo.InvariantCulture) : "no line")}, "
                + $"rows hold {(actual.TryGetValue(i, out var a2) ? a2.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none")}")
            .ToList();
        Assert.True(wrong.Count == 0,
            "The committed legend disagrees with the rows it summarises:\n  "
            + string.Join("\n  ", wrong)
            + "\nRemoving rows by hand leaves the header stale. Regenerate with UPDATE_GOLDENS=1.");
    }

    /// <summary>
    /// The per-issue counts the committed header claims, read back from the
    /// file. Regeneration derives these from the rows, so they agree by
    /// construction; a hand-edited baseline is what this catches.
    /// </summary>
    private static Dictionary<string, int> LoadLegendCounts()
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!File.Exists(BaselinePath))
            return result;
        foreach (var raw in File.ReadAllLines(BaselinePath))
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                raw, @"^#\s+(#\d+)\s+(\d+) cells\b");
            if (match.Success)
            {
                result[match.Groups[1].Value] = int.Parse(
                    match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        return result;
    }

    /// <summary>
    /// The cells the grid generates and cannot classify. A built-in generic
    /// name is a reserved word, so <c>shape List</c> is not a program.
    /// <see cref="InvariantClassifier"/> treats a parse failure as a harness
    /// bug. That is right for a hand-written probe. It cannot hold for a
    /// DERIVED grid. The parser owns that answer. So the sweep asks it first,
    /// and it commits the list rather than truncating in silence.
    /// <para><see cref="ParserRefuses"/> is STRICTER than the classifier. It
    /// drops on any error diagnostic. The classifier only fails on a thrown
    /// <c>ParseException</c>. Every cell dropped today is a hard parse failure,
    /// so the two agree. A recoverable parse error would be dropped here and
    /// classified there.</para>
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

    /// <summary>
    /// One pass over the grid, shared by every test that needs an outcome.
    /// Classifying a cell parses, analyses, emits and Roslyn-compiles it. A
    /// second pass would double the gate's wall-clock for no new information.
    /// </summary>
    private static readonly Lazy<IReadOnlyDictionary<string, InvariantOutcome>> Outcomes =
        new(() => SweepCells.All()
            .Where(c => !ParserRefuses(c.Source))
            .ToDictionary(
                c => c.Id,
                c => InvariantClassifier.ClassifySources(
                    [(c.Id.Replace('/', '-') + ".trulic", c.Source)]),
                StringComparer.Ordinal));

    private static InvariantOutcome Classify(SweepCell cell) => Outcomes.Value[cell.Id];

    private static string RenderBaseline(
        IReadOnlyList<string> keys, IReadOnlyDictionary<string, (string Key, string Issue)> previous)
    {
        var rows = keys
            .Select(key => (Key: key, Issue: IssueFor(key.Split(" | ")[0], previous)))
            .ToList();

        var text = new StringBuilder();
        text.AppendLine("# Invariant-sweep baseline (#803): every cell that is analysis-clean and");
        text.AppendLine("# Roslyn-red, with its Roslyn fingerprint and the issue tracking it.");
        text.AppendLine("# Regenerate with UPDATE_GOLDENS=1. Issue links are preserved by cell id.");
        text.AppendLine("# A new entry gets #TODO, to be filled in by hand. A fix retires its entries.");
        text.AppendLine("#");
        text.AppendLine("# What a fix for each issue retires. Counts are derived from the rows below,");
        text.AppendLine("# so this legend cannot claim a coverage the rows do not have.");
        foreach (var group in rows.GroupBy(r => r.Issue, StringComparer.Ordinal)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var mechanism = BaselineMechanisms.TryGetValue(group.Key, out var m) ? m : "(mechanism not stated)";
            text.AppendLine($"#   {group.Key}  {group.Count(),3} cells  {mechanism}");
        }
        text.AppendLine("#");
        foreach (var note in BaselineNotes)
            text.AppendLine($"#{(note.Length > 0 ? " " + note : string.Empty)}");
        foreach (var (key, issue) in rows)
            text.AppendLine($"{key} | {issue}");
        return text.ToString();

        static string IssueFor(string id, IReadOnlyDictionary<string, (string Key, string Issue)> previous) =>
            previous.TryGetValue(id, out var existing) ? existing.Issue : "#TODO";
    }

    private static bool ParserRefuses(string source)
    {
        // TryParse OWNS this question, and it answers by returning null. It
        // nulls the module on any lex diagnostic, and on any parse error. A
        // scan beside it could never disagree, so there is nothing to re-derive.
        var (module, _) = TrulicParser.TryParse(source);
        return module is null;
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
