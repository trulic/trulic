using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The grep gate of #1246 (ADR-0038): after the widths left and
/// <c>DateTime</c> became <c>LocalDateTime</c>, the four retired spellings
/// survive only where a reason is written down. Each tracked file that still
/// spells one is pinned with its count, under the reason it may.
/// <para>
/// The pattern is word-bounded on both sides, so <c>Bytes</c>,
/// <c>LocalDateTime</c>, <c>DateTimeOffset</c> and <c>ToInt32</c> do not
/// match. A name read through a dot does not match either: the host type
/// <c>System.DateTime</c> is the host's own name for what
/// <c>LocalDateTime</c> lowers to, and <c>b.DateTime</c> is a field.
/// </para>
/// <para>
/// A file that gains a match, or a file not listed, fails: the retired
/// spelling crept back. A count that drops fails too, so the list stays the
/// list of what is left rather than a ceiling.
/// </para>
/// </summary>
[Collection(CitationIntegrityTests.TreeMutatingCollection)]
public class ForeignSpellingResidualTests
{
    private static readonly Regex Retired = new(
        @"(?<![\w.])(?:Int64|Int32|Byte|DateTime)(?!\w)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Why a file may still spell a retired name.</summary>
    private enum Reason
    {
        /// <summary>The pointing error's table, its owner, its message, its
        /// generated docs, the glossary entry and its tests (TRULIC2159).</summary>
        PointingError,

        /// <summary><c>compile fix</c> renames <c>DateTime</c>; the rename
        /// and its tests name the old spelling.</summary>
        Fix,

        /// <summary>A dated record: an ADR, a changelog entry, a plan.</summary>
        History,

        /// <summary>The usage guide's migration notes, which tell a reader of
        /// an older system what the old spelling became.</summary>
        Migration,

        /// <summary>A probe pinned at <c>rejected TRULIC2159</c>.</summary>
        RejectedProbe,

        /// <summary>The emitter's constant for the host type.</summary>
        HostTypeName,

        /// <summary>This gate, which spells the four names to find them.</summary>
        ThisGate,
    }

    private static readonly Dictionary<string, (Reason Why, int Count)> Allowed =
        new(StringComparer.Ordinal)
        {
            ["artifacts/ship-plan-1273/complexity-ceiling/build-report-before-integration.md"] = (Reason.History, 1),
            ["artifacts/ship-plan-1273/complexity-ceiling/build-report-before-round1.md"] = (Reason.History, 1),
            ["artifacts/ship-plan-1273/complexity-ceiling/review-round1.md"] = (Reason.History, 2),
            ["artifacts/ship-plan-1273/complexity-ceiling/review-round2.md"] = (Reason.History, 2),
            ["artifacts/ship-plan-1273/complexity-ceiling/round1-repair.md"] = (Reason.History, 1),
            ["artifacts/ship-plan-1273/complexity-ceiling/state-before-integration.md"] = (Reason.History, 1),
            ["artifacts/ship-plan-1273/complexity-ceiling/state-before-round1.md"] = (Reason.History, 2),
            ["CHANGELOG.md"] = (Reason.History, 165),
            ["CONTEXT.md"] = (Reason.PointingError, 1),
            ["docs/adr/0005-extern-host-implemented-not-host-callable.md"] = (Reason.History, 1),
            ["docs/adr/0008-bounded-runtime-integers-unbounded-verification.md"] = (Reason.History, 11),
            ["docs/adr/0022-host-instants-must-carry-their-own-offset.md"] = (Reason.History, 16),
            ["docs/adr/0029-replace-the-time-model-with-instant-and-zone.md"] = (Reason.History, 34),
            ["docs/adr/0038-one-spelling-per-built-in.md"] = (Reason.History, 22),
            ["docs/generated/Trulic.Compiler.Analysis.TypeSpellingPolicy.md"] = (Reason.PointingError, 11),
            ["docs/generated/docs.json"] = (Reason.PointingError, 11),
            ["docs/generated/index.html"] = (Reason.PointingError, 11),
            ["docs/language-reference.md"] = (Reason.PointingError, 5),
            ["docs/planning/first-public-release.md"] = (Reason.History, 1),
            ["docs/planning/issue-475-runtime-api-consistency.md"] = (Reason.History, 4),
            ["docs/planning/unknown-unknowns-audit-2026-09.md"] = (Reason.History, 5),
            ["docs/spec/parse-result.CHANGELOG.md"] = (Reason.History, 10),
            ["docs/spec/verification-result.CHANGELOG.md"] = (Reason.History, 3),
            ["docs/usage-guide.md"] = (Reason.Migration, 23),
            ["src/Trulic.Cli.Tests/CompileFixCommandTests.cs"] = (Reason.Fix, 27),
            ["src/Trulic.Cli/Commands/CompileFixCommand.cs"] = (Reason.Fix, 2),
            ["src/Trulic.Compiler.Tests.E2E/ForeignSpellingResidualTests.cs"] = (Reason.ThisGate, 10),
            ["src/Trulic.Compiler.Tests.E2E/probes/1036-a-count-over-a-string-at-an-int32-slot/Probe.trulic"] = (Reason.RejectedProbe, 3),
            ["src/Trulic.Compiler.Tests.E2E/probes/1147-an-option-of-integer-at-an-option-of-int32-slot/Probe.trulic"] = (Reason.RejectedProbe, 4),
            ["src/Trulic.Compiler.Tests.E2E/probes/1150-a-range-literal-inside-a-callback-over-an-entry-field/Probe.trulic"] = (Reason.RejectedProbe, 3),
            ["src/Trulic.Compiler.Tests.E2E/probes/1160-a-whole-number-constant-out-of-the-range-of-an-int32-slot/Probe.trulic"] = (Reason.RejectedProbe, 4),
            ["src/Trulic.Compiler.Tests.E2E/probes/1160-option-branches-report-every-out-of-range-literal/Probe.trulic"] = (Reason.RejectedProbe, 8),
            ["src/Trulic.Compiler.Tests/Analysis/ForeignTypeSpellingTests.cs"] = (Reason.PointingError, 34),
            ["src/Trulic.Compiler/Analysis/ForeignSpellingRewriter.cs"] = (Reason.Fix, 2),
            ["src/Trulic.Compiler/Analysis/TypeSpellingPolicy.trulic"] = (Reason.PointingError, 16),
            ["src/Trulic.Compiler/Analysis/UndefinedReferenceAnalyzer.cs"] = (Reason.PointingError, 1),
            ["src/Trulic.Compiler/CodeGen/EmittedFrameworkTypeNames.cs"] = (Reason.HostTypeName, 2),
            ["src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs"] = (Reason.PointingError, 3),
            ["src/Trulic.Compiler/Generated/Trulic.Compiler.Analysis.TypeSpellingPolicy.__TrulicVerificationManifest.g.cs"] = (Reason.PointingError, 6),
            ["src/Trulic.Compiler/Generated/TypeSpellingPolicyFunctions.g.cs"] = (Reason.PointingError, 10),
            ["vscode-extension/test/grammar.test.ts"] = (Reason.PointingError, 4),
        };

    [Fact]
    public void TheRetiredSpellings_SurviveOnlyWhereAReasonIsWritten()
    {
        var root = GoldenFile.RepoRoot();
        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in CitationIntegrityTests.TrackedFiles())
        {
            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (IOException)
            {
                continue;
            }
            if (text.Contains('\0'))
                continue;
            var count = Retired.Count(text);
            if (count > 0)
                actual[Path.GetRelativePath(root, path).Replace('\\', '/')] = count;
        }

        var drift = actual.Keys.Union(Allowed.Keys, StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => (File: k,
                Want: Allowed.TryGetValue(k, out var w) ? w.Count : 0,
                Got: actual.TryGetValue(k, out var g) ? g : 0))
            .Where(x => x.Want != x.Got)
            .Select(x => x.Want == 0
                ? $"{x.File}: spells a retired name {x.Got} time(s) and is not on the list"
                : $"{x.File}: pinned at {x.Want}, spells it {x.Got} time(s)")
            .ToList();

        Assert.True(drift.Count == 0,
            "A retired spelling (Int64, Int32, Byte, DateTime; ADR-0038) moved:\n  "
            + string.Join("\n  ", drift)
            + "\nWrite `Integer` with a `check` clause, or `LocalDateTime`. A file that must "
            + "keep the old name goes on the list with its reason.");
    }

    [Fact]
    public void NoCorpusModule_SpellsARetiredName()
    {
        var corpus = new[] { "examples/", "samples/", "stdlib/", "patterns/" };
        Assert.DoesNotContain(Allowed.Keys, k => corpus.Any(c => k.StartsWith(c, StringComparison.Ordinal)));
        Assert.All(Allowed, entry => Assert.True(entry.Value.Count > 0, entry.Key));
    }
}
