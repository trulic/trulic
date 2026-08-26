using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One token class of prose made falsifiable (#865): a <c>TRULICNNNN</c> code
/// named in a sentence that also says what that code DOES to a build.
///
/// <para><b>What this gate holds.</b> Exactly one property, over exactly one
/// token class. Where a sentence in this repository's authored Markdown names a
/// diagnostic code and a severity word, the severity the word states must be the
/// severity the compiler declares at that code's own raise site. Nothing else
/// about the sentence is read, and no other token class — a member spelling, a
/// count, a type name, a consumer set — is read at all.</para>
///
/// <para><b>Both sides are derived, and from different places.</b> The claim
/// comes from the prose. The declared severity comes from the
/// <c>new Diagnostic(...)</c> sites in the shipping projects, read out of the
/// syntax tree. Neither side can move the other, which is what
/// <c>AGENTS.md</c>'s derive-one-side rule asks for.</para>
///
/// <para><b>What it does not hold.</b> A mention whose sentence carries no
/// severity word asserts nothing here. A code whose severity no
/// <c>new Diagnostic(...)</c> site states — it is raised through a helper that
/// takes the code as a parameter — is skipped. Prose in a C# comment, in a
/// <c>.trulic</c> rationale, in an ADR or in the CHANGELOG is not read. Each of
/// those populations is counted, not described, by
/// <see cref="WhatThisGateDoesNotRead_IsRecordedAsANumber"/>.</para>
///
/// <para><b>Why there is no suppression list.</b> A mention is exempt only when
/// its own sentence puts a <see cref="Breakers">breaker word</see> between the
/// code and the severity word, so the exemption is visible at the mention and
/// belongs to no list kept elsewhere.
/// <see cref="EveryBreaker_IsEarnedByAMentionThatWouldOtherwiseBeMisread"/>
/// requires each breaker to be paid for by a sentence in this tree that the gate
/// would otherwise misread, so the set cannot grow on speculation — which is the
/// hand-kept-list failure #846 names.</para>
/// </summary>
public class ProseSeverityClaimTests
{
    private static readonly Regex CodeMention = new(@"TRULIC\d{4}", RegexOptions.Compiled);

    /// <summary>
    /// The severity words this tree's prose actually uses about a diagnostic
    /// code, each with the severity it states. A phrasing not listed here is
    /// unread rather than misread, and
    /// <see cref="EverySeverityWord_IsSpokenByThisTreesProse"/> holds the list to
    /// what the corpus pays for.
    /// </summary>
    private static readonly (string Pattern, DiagnosticSeverity States)[] SeverityWords =
    [
        (@"errors?", DiagnosticSeverity.Error),
        (@"refus\w*", DiagnosticSeverity.Error),
        (@"reject\w*", DiagnosticSeverity.Error),
        (@"fails the build|build fails", DiagnosticSeverity.Error),
        (@"warn\w*", DiagnosticSeverity.Warning),
    ];

    /// <summary>
    /// A word that severs a severity word from a code mention. Each one appears
    /// in a sentence of this tree that states a severity for something OTHER
    /// than the code beside it — a contrast ("a host error, not a
    /// <c>TRULIC2115</c>"), an exception ("warnings by default, unlike
    /// <c>TRULIC2097</c>"), or a second clause ("a hard error while
    /// <c>TRULIC2077</c> stays a warning").
    ///
    /// <para>Severing DROPS the pairing rather than inverting it. The gate reads
    /// what a sentence asserts, never what it denies, so no reading of English
    /// negation is involved.</para>
    /// </summary>
    private static readonly string[] Breakers = ["not", "unlike", "while"];

    /// <summary>
    /// Where one sentence ends for this gate's purposes. A Markdown table cell
    /// and an em-dash aside are their own sentences: both put an unrelated
    /// severity word within a few characters of a code.
    /// </summary>
    private static readonly Regex SentenceBoundary =
        new(@"(?<=[.;:!?])\s+|\s*\|\s*|\s+—\s+", RegexOptions.Compiled);

    private readonly record struct ProseClaim(
        string Path, int Line, string Code, DiagnosticSeverity Claimed, string Word, string Sentence);

    private sealed record Harvest(
        IReadOnlyList<ProseClaim> Claims,
        int Mentions,
        int MentionsWithoutASeverityWord,
        IReadOnlyList<string> CodesWithNoDeclaredSeverity);

    // -------------------------------------------------------------------------
    // The gate
    // -------------------------------------------------------------------------

    [Fact]
    public void EveryProseSeverityClaim_MatchesTheDeclaredSeverity()
    {
        var declared = DeclaredSeverities();
        var report = new StringBuilder();

        foreach (var claim in HarvestProse(Breakers, declared).Claims)
        {
            if (declared[claim.Code] != claim.Claimed)
            {
                report.AppendLine(
                    $"{Show(claim.Path)}:{claim.Line} says '{claim.Word}' of {claim.Code}, which "
                    + $"states {claim.Claimed}. {claim.Code} is declared "
                    + $"{declared[claim.Code]}.\n    {claim.Sentence}");
            }
        }

        Assert.True(
            report.Length == 0,
            "A sentence states a severity the diagnostic does not carry. Correct the prose, or "
            + $"the raise site, whichever is wrong:\n{report}");
    }

    /// <summary>
    /// The population, pinned exactly. A harvester that matches nothing passes
    /// the gate above with no work done, which is the defect
    /// <c>TheZoneRemedies_NameConversionsThatRun</c> carried before #862 round 2.
    /// The set and both counts move together: a doc that stops naming a code
    /// fails on the set, and a doc that stops making the claim fails on the
    /// count even when the code is still named.
    /// </summary>
    [Fact]
    public void TheHarvestedClaims_AreExactlyTheProseThisTreeCarries()
    {
        string[] claimedCodes =
        [
            "TRULIC1006", "TRULIC1007", "TRULIC2003", "TRULIC2014", "TRULIC2020", "TRULIC2026",
            "TRULIC2028", "TRULIC2029", "TRULIC2030", "TRULIC2038", "TRULIC2041", "TRULIC2043",
            "TRULIC2044", "TRULIC2045", "TRULIC2048", "TRULIC2049", "TRULIC2051", "TRULIC2052",
            "TRULIC2053", "TRULIC2064", "TRULIC2071", "TRULIC2072", "TRULIC2076", "TRULIC2077",
            "TRULIC2079", "TRULIC2082", "TRULIC2085", "TRULIC2086", "TRULIC2087", "TRULIC2089",
            "TRULIC2090", "TRULIC2092", "TRULIC2093", "TRULIC2095", "TRULIC2097", "TRULIC2098",
            "TRULIC2099", "TRULIC2100", "TRULIC2101", "TRULIC2102", "TRULIC2103", "TRULIC2105",
            "TRULIC3002", "TRULIC3004", "TRULIC3014", "TRULIC3017",
        ];

        var harvest = HarvestProse(Breakers, DeclaredSeverities());

        Assert.Equal(
            claimedCodes,
            harvest.Claims.Select(c => c.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal));
        Assert.Equal(67, harvest.Claims.Count);
        Assert.Equal(10, harvest.Claims.Count(c => c.Claimed == DiagnosticSeverity.Warning));
    }

    /// <summary>
    /// A breaker is a sentence this gate declines to read, so an unearned one is
    /// a silent hole. Each must be paid for by a mention that the gate would
    /// MISREAD without it — not merely by one it would read differently.
    /// </summary>
    [Fact]
    public void EveryBreaker_IsEarnedByAMentionThatWouldOtherwiseBeMisread()
    {
        var declared = DeclaredSeverities();
        var kept = HarvestProse(Breakers, declared).Claims.ToHashSet();

        foreach (var breaker in Breakers)
        {
            var admitted = HarvestProse(Breakers.Where(b => b != breaker).ToArray(), declared)
                .Claims
                .Where(c => !kept.Contains(c))
                .ToList();

            var misread = admitted.Where(c => declared[c.Code] != c.Claimed).ToList();

            Assert.True(
                misread.Count > 0,
                $"'{breaker}' severs no sentence this tree would otherwise misread "
                + $"({admitted.Count} claims turn on it, none of them false). It is an entry in a "
                + "list nothing pays for. Delete it, or commit the prose that needs it.");
        }
    }

    /// <summary>
    /// The same rule for the vocabulary: a phrasing this tree never uses about a
    /// diagnostic code is a guess about English, and a guess in this list is what
    /// decides which sentences the gate reads.
    /// </summary>
    [Fact]
    public void EverySeverityWord_IsSpokenByThisTreesProse()
    {
        var declared = DeclaredSeverities();
        var kept = HarvestProse(Breakers, declared).Claims.Count;

        foreach (var (pattern, _) in SeverityWords)
        {
            var without = HarvestProse(
                Breakers, declared, SeverityWords.Where(w => w.Pattern != pattern).ToArray());

            Assert.True(
                without.Claims.Count < kept,
                $"no sentence in this tree states a severity with '{pattern}'. The entry reads "
                + "nothing, so it is a guess about how someone might phrase it. Delete it.");
        }
    }

    /// <summary>
    /// What this PR accepts as ungated, as numbers rather than as a paragraph
    /// (the shape of <see cref="CitationIntegrityTests.Citation_LimitIsRecordedNotHidden"/>).
    /// A floor fires when the population it names collapses, at which point the
    /// acceptance is worth re-opening; the figure a reader wants is recomputed
    /// into the message on every run.
    ///
    /// <para>The codes are pinned as a SET rather than a floor, because that
    /// population is meant to shrink: each entry is a code no
    /// <c>new Diagnostic(...)</c> site states a severity for, so a prose claim
    /// about it is skipped. Widen the resolver and this list is what tells you
    /// what you bought.</para>
    ///
    /// <para>It guards nothing else. The floor under the harvest itself lives in
    /// <see cref="TheHarvestedClaims_AreExactlyTheProseThisTreeCarries"/>, which
    /// is an exact population and not an aggregate — reading this test as a
    /// health check on the extractor would be the aggregate-vacuity error #815
    /// already found once.</para>
    /// </summary>
    [Fact]
    public void WhatThisGateDoesNotRead_IsRecordedAsANumber()
    {
        var declared = DeclaredSeverities();
        var harvest = HarvestProse(Breakers, declared);

        Assert.Equal(
            ["TRULIC1001", "TRULIC2091", "TRULIC3006", "TRULIC3007", "TRULIC3008",
             "TRULIC3016", "TRULIC5006", "TRULIC5007", "TRULIC6003", "TRULIC6004"],
            harvest.CodesWithNoDeclaredSeverity);

        Assert.True(
            harvest.MentionsWithoutASeverityWord >= 250,
            $"{harvest.MentionsWithoutASeverityWord} of {harvest.Mentions} code mentions in "
            + "authored Markdown say nothing about severity, so this gate reads none of them. "
            + "That is the accepted limit. If this floor has fired, the corpus changed shape "
            + "enough to re-open it.");

        var unreadComments = CitationIntegrityTests.AuthoredCommentLines()
            .Sum(line => CodeMention.Count(line.Text));

        Assert.True(
            unreadComments >= 800,
            $"{unreadComments} code mentions sit in C# comments and `.trulic` rationale, which "
            + "this gate does not read at all: `error` and `reject` are Trulic KEYWORDS and "
            + "`Refused` is a verification outcome, so the same extractor measured ten false "
            + "claims there against zero in Markdown. Widening it needs that solved first.");

        var datedRecords = DatedRecordLines().Sum(CodeMention.Count);

        Assert.True(
            datedRecords >= 30,
            $"{datedRecords} code mentions sit in `docs/adr/` and the CHANGELOG, which say what "
            + "was true on one day and are out of scope here for the same reason "
            + $"{nameof(CitationIntegrityTests)} leaves them out.");
    }

    /// <summary>
    /// The resolver's own pin. Two severities have to survive it: a resolver that
    /// collapsed to <c>Error</c> would still pass the gate for the 57 error
    /// claims, and the nine warning claims are the only thing that notices.
    /// </summary>
    [Fact]
    public void TheDeclaredSeverities_ComeFromTheRaiseSitesAndKeepBothBands()
    {
        var declared = DeclaredSeverities();

        Assert.True(
            declared.Count >= 100,
            $"only {declared.Count} codes have a severity read off a raise site. The reader "
            + "stopped matching, and every claim it cannot resolve is skipped silently.");

        Assert.Equal(
            [DiagnosticSeverity.Error, DiagnosticSeverity.Warning],
            declared.Values.Distinct().OrderBy(s => s));
    }

    // -------------------------------------------------------------------------
    // The claim side: prose
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every severity claim this tree's authored Markdown makes about a code.
    /// One claim is one code mention paired with the NEAREST severity word in its
    /// sentence that no breaker severs it from. Nearest, because a sentence that
    /// contrasts two codes states a severity for each and the further word
    /// belongs to the other one.
    /// </summary>
    private static Harvest HarvestProse(
        IReadOnlyCollection<string> breakers,
        Dictionary<string, DiagnosticSeverity> declared,
        (string Pattern, DiagnosticSeverity States)[]? vocabulary = null)
    {
        var words = vocabulary ?? SeverityWords;
        var severityWord = Vocabulary(words);
        var breaker = BreakerPattern(breakers);

        var claims = new List<ProseClaim>();
        var mentions = 0;
        var withoutWord = 0;
        var unresolved = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var (path, line, text) in CitationIntegrityTests.AuthoredMarkdownLines())
        {
            if (!text.Contains("TRULIC", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var sentence in SentenceBoundary.Split(text))
            {
                foreach (Match mention in CodeMention.Matches(sentence))
                {
                    mentions++;
                    var nearest = NearestSeverityWord(sentence, mention, severityWord, breaker);
                    if (nearest is null)
                    {
                        withoutWord++;
                        continue;
                    }

                    if (!declared.ContainsKey(mention.Value))
                    {
                        unresolved.Add(mention.Value);
                        continue;
                    }

                    claims.Add(new ProseClaim(
                        path, line, mention.Value, SeverityStatedBy(nearest, words),
                        nearest.Value, sentence.Trim()));
                }
            }
        }

        return new Harvest(claims, mentions, withoutWord, [.. unresolved]);
    }

    private static Match? NearestSeverityWord(
        string sentence, Match mention, Regex severityWord, Regex breaker)
    {
        Match? best = null;
        var bestDistance = int.MaxValue;

        foreach (Match word in severityWord.Matches(sentence))
        {
            if (word.Index < mention.Index + mention.Length && word.Index + word.Length > mention.Index)
            {
                continue;
            }

            var before = word.Index + word.Length <= mention.Index;
            var start = before ? word.Index + word.Length : mention.Index + mention.Length;
            var end = before ? mention.Index : word.Index;

            if (breaker.IsMatch(sentence[start..end]))
            {
                continue;
            }

            if (end - start < bestDistance)
            {
                bestDistance = end - start;
                best = word;
            }
        }

        return best;
    }

    private static DiagnosticSeverity SeverityStatedBy(
        Match word, (string Pattern, DiagnosticSeverity States)[] vocabulary)
    {
        foreach (var (pattern, states) in vocabulary)
        {
            if (Regex.IsMatch(word.Value, "^(?:" + pattern + ")$", RegexOptions.IgnoreCase))
            {
                return states;
            }
        }

        throw new Xunit.Sdk.XunitException(
            $"'{word.Value}' was matched by the vocabulary and then belonged to no entry in it.");
    }

    private static Regex Vocabulary((string Pattern, DiagnosticSeverity States)[] words) =>
        new(@"\b(?:" + string.Join('|', words.Select(w => w.Pattern)) + @")\b",
            RegexOptions.IgnoreCase);

    private static Regex BreakerPattern(IReadOnlyCollection<string> breakers) =>
        breakers.Count == 0
            ? new Regex("(?!)", RegexOptions.None)
            : new Regex(@"\b(?:" + string.Join('|', breakers) + @")\b", RegexOptions.IgnoreCase);

    private static IEnumerable<string> DatedRecordLines()
    {
        var root = GoldenFile.RepoRoot();
        var paths = Directory
            .EnumerateFiles(Path.Combine(root, "docs", "adr"), "*.md", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(root, "CHANGELOG.md", SearchOption.AllDirectories)
                .Where(p => !p.Replace('\\', '/').Contains("/node_modules/", StringComparison.Ordinal)));

        return paths.SelectMany(File.ReadLines);
    }

    // -------------------------------------------------------------------------
    // The declared side: the raise sites
    // -------------------------------------------------------------------------

    /// <summary>
    /// Each diagnostic code with the severity its raise sites declare, read from
    /// the shipping projects' syntax trees.
    ///
    /// <para>A site counts when one <c>new Diagnostic(...)</c> names exactly one
    /// <c>DiagnosticCodes</c> member and exactly one <c>DiagnosticSeverity</c>
    /// member. A code raised through a helper that takes the code as a parameter
    /// names no constant at its own severity, so it is absent here rather than
    /// guessed at, and
    /// <see cref="WhatThisGateDoesNotRead_IsRecordedAsANumber"/> lists the ones
    /// prose asks about.</para>
    ///
    /// <para>A code whose sites disagree is dropped: the prose would then be
    /// right about one site and wrong about another, and this gate has no way to
    /// say which site a sentence means.</para>
    ///
    /// <para>This is the DEFAULT severity, which is what prose describes.
    /// <c>trulic.json</c> can move a band-3-and-up code
    /// (<c>ConfigSeverityPolicy.trulic</c> owns which); a sentence about a
    /// configured severity is a different claim and is not read here.</para>
    /// </summary>
    private static Dictionary<string, DiagnosticSeverity> DeclaredSeverities()
    {
        var codeOf = typeof(DiagnosticCodes)
            .GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);

        var found = new Dictionary<string, HashSet<DiagnosticSeverity>>(StringComparer.Ordinal);

        foreach (var path in ShippingSources())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();

            foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            {
                if (creation.Type is not IdentifierNameSyntax { Identifier.ValueText: "Diagnostic" }
                    || creation.ArgumentList is null)
                {
                    continue;
                }

                var names = creation.ArgumentList.DescendantNodes()
                    .OfType<MemberAccessExpressionSyntax>()
                    .Where(m => m.Expression is IdentifierNameSyntax)
                    .ToList();

                var codes = names
                    .Where(m => ((IdentifierNameSyntax)m.Expression).Identifier.ValueText == nameof(DiagnosticCodes))
                    .Select(m => m.Name.Identifier.ValueText)
                    .Where(codeOf.ContainsKey)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                var severities = names
                    .Where(m => ((IdentifierNameSyntax)m.Expression).Identifier.ValueText == nameof(DiagnosticSeverity))
                    .Select(m => Enum.Parse<DiagnosticSeverity>(m.Name.Identifier.ValueText))
                    .Distinct()
                    .ToList();

                if (codes.Count != 1 || severities.Count != 1)
                {
                    continue;
                }

                if (!found.TryGetValue(codeOf[codes[0]], out var carried))
                {
                    found[codeOf[codes[0]]] = carried = [];
                }

                carried.Add(severities[0]);
            }
        }

        return found
            .Where(entry => entry.Value.Count == 1)
            .ToDictionary(entry => entry.Key, entry => entry.Value.Single(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Every C# file that SHIPS. A test project builds fabricated diagnostics as
    /// fixtures — a <c>Warning</c> stood up to prove an override moves it — and
    /// those are not declarations of anything. The split is each project's own
    /// <c>IsTestProject</c>, so a new test project is excluded without an edit
    /// here, and a fixture project nested inside one is excluded with it.
    /// </summary>
    private static IEnumerable<string> ShippingSources()
    {
        var src = Path.Combine(GoldenFile.RepoRoot(), "src");

        var testTrees = Directory
            .EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories)
            .Where(p => File.ReadAllText(p)
                .Contains("<IsTestProject>true</IsTestProject>", StringComparison.OrdinalIgnoreCase))
            .Select(p => Path.GetDirectoryName(p)! + Path.DirectorySeparatorChar)
            .ToList();

        Assert.NotEmpty(testTrees);

        foreach (var path in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var normalized = path.Replace('\\', '/');
            if (normalized.Contains("/bin/", StringComparison.Ordinal)
                || normalized.Contains("/obj/", StringComparison.Ordinal)
                || testTrees.Any(tree => path.StartsWith(tree, StringComparison.Ordinal)))
            {
                continue;
            }

            yield return path;
        }
    }

    private static string Show(string path) =>
        Path.GetRelativePath(GoldenFile.RepoRoot(), path).Replace('\\', '/');
}
