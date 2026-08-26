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
/// <para><b>What it does not hold.</b> Every population it declines is counted
/// rather than described, by
/// <see cref="WhatThisGateDoesNotRead_IsRecordedAsANumber"/>. A mention whose
/// sentence carries no word from
/// <see cref="SeverityWords">this gate's vocabulary</see> asserts nothing here.
/// A mention a <see cref="Breakers">breaker</see> severs from its severity word
/// is declined. A code whose severity no <c>new Diagnostic(...)</c> site states
/// is skipped. The compiler's THIRD severity band — <c>Info</c>, which
/// <c>DiagnosticRenderer</c> spells <c>note</c> — is not in the vocabulary, so a
/// sentence stating that band is read as stating none. A fenced code sample is
/// not read. And prose in a C# comment, in a <c>.trulic</c> rationale, in an
/// ADR, in a CHANGELOG or in a Markdown fixture is not read at all.</para>
///
/// <para><b>Why there is no suppression list.</b> A mention is exempt only when
/// its own sentence puts a breaker word between the code and the severity word,
/// so the exemption is visible at the mention and belongs to no list kept
/// elsewhere.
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
    ///
    /// <para><c>Info</c> has no entry, and that is a DECLINE rather than a gap:
    /// the phrases this tree uses for that band — "advisory lint", "advisory
    /// <c>note</c> severity" — sit beside codes of two different declared bands,
    /// so a rule mapping them would redden correct prose. The band's absence is
    /// counted, not left implicit; see
    /// <see cref="WhatThisGateDoesNotRead_IsRecordedAsANumber"/>.</para>
    /// </summary>
    private static readonly (string Pattern, DiagnosticSeverity States)[] SeverityWords =
    [
        (@"errors?", DiagnosticSeverity.Error),
        (@"refus\w*", DiagnosticSeverity.Error),
        // The verb forms only. `rejection` is Trulic vocabulary — a declared
        // rejection kind, a rejection row — so "a function that declares no
        // rejection" states a contract, not a severity.
        (@"reject(?:s|ed|ing)?", DiagnosticSeverity.Error),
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
    /// negation is involved. The measured cost of that choice is one claim:
    /// "an advisory lint (<c>TRULIC6005</c>), not an error" is a true statement
    /// about a <c>Warning</c> that inverting would have checked and this reads
    /// as nothing.</para>
    /// </summary>
    private static readonly string[] Breakers = ["not", "unlike", "while"];

    /// <summary>
    /// Where one sentence ends for this gate's purposes. A Markdown table cell
    /// and an em-dash aside are their own sentences: both put an unrelated
    /// severity word within a few characters of a code.
    /// </summary>
    private static readonly Regex SentenceBoundary =
        new(@"(?<=[.;:!?])\s+|\s*\|\s*|\s+—\s+", RegexOptions.Compiled);

    /// <summary>
    /// A line that opens a new Markdown block rather than continuing the
    /// paragraph above it: a heading, a quote, a table row, a fence, a list
    /// item, a rule. Everything else is a WRAPPED continuation and is joined, so
    /// where a line broke stops deciding what this gate can see.
    /// </summary>
    private static readonly Regex BlockStart =
        new(@"^(?:#|>|\||[-*+]\s|\d+[.)]\s|-{3,}|\*{3,})", RegexOptions.Compiled);

    private readonly record struct ProseClaim(
        string Path, int Line, string Code, DiagnosticSeverity Claimed, string Word, string Sentence);

    /// <summary>
    /// Every code mention lands in exactly one of these, which
    /// <see cref="WhatThisGateDoesNotRead_IsRecordedAsANumber"/> asserts by
    /// arithmetic so a fourth route cannot be added without saying so.
    /// </summary>
    private sealed record Harvest(
        IReadOnlyList<ProseClaim> Claims,
        int Mentions,
        int MentionsWithoutASeverityWord,
        int MentionsSeveredByABreaker,
        int MentionsOfCodesWithNoDeclaredSeverity,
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
    /// the gate above with no work done. The set and both counts move together:
    /// a doc that stops naming a code fails the set, and a doc that stops making
    /// the claim fails the count even when the code is still named.
    /// </summary>
    [Fact]
    public void TheHarvestedClaims_AreExactlyTheProseThisTreeCarries()
    {
        string[] claimedCodes =
        [
            "TRULIC1006", "TRULIC1007", "TRULIC2003", "TRULIC2020", "TRULIC2026", "TRULIC2028",
            "TRULIC2029", "TRULIC2030", "TRULIC2038", "TRULIC2041", "TRULIC2043", "TRULIC2044",
            "TRULIC2045", "TRULIC2048", "TRULIC2049", "TRULIC2051", "TRULIC2052", "TRULIC2053",
            "TRULIC2064", "TRULIC2067", "TRULIC2071", "TRULIC2072", "TRULIC2073", "TRULIC2076",
            "TRULIC2077", "TRULIC2079", "TRULIC2082", "TRULIC2085", "TRULIC2086", "TRULIC2087",
            "TRULIC2089", "TRULIC2090", "TRULIC2092", "TRULIC2093", "TRULIC2095", "TRULIC2097",
            "TRULIC2098", "TRULIC2099", "TRULIC2100", "TRULIC2101", "TRULIC2102", "TRULIC2103",
            "TRULIC2105", "TRULIC2106", "TRULIC3002", "TRULIC3004", "TRULIC3014",
            "TRULIC3017",
        ];

        var harvest = HarvestProse(Breakers, DeclaredSeverities());

        Assert.Equal(
            claimedCodes,
            harvest.Claims.Select(c => c.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal));
        Assert.Equal(67, harvest.Claims.Count);
        Assert.Equal(9, harvest.Claims.Count(c => c.Claimed == DiagnosticSeverity.Warning));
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
    /// <para>Two things are pinned exactly rather than floored, because both are
    /// meant to move only on purpose: the arithmetic that says every mention is
    /// routed somewhere, and the codes prose states a severity for that no raise
    /// site declares.</para>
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
            harvest.Mentions,
            harvest.Claims.Count
            + harvest.MentionsWithoutASeverityWord
            + harvest.MentionsSeveredByABreaker
            + harvest.MentionsOfCodesWithNoDeclaredSeverity);

        Assert.Equal(
            ["TRULIC2091", "TRULIC3006", "TRULIC3007", "TRULIC3008",
             "TRULIC3016", "TRULIC5006", "TRULIC5007", "TRULIC6003", "TRULIC6004"],
            harvest.CodesWithNoDeclaredSeverity);

        Assert.True(
            harvest.MentionsWithoutASeverityWord >= 250,
            $"{harvest.MentionsWithoutASeverityWord} of {harvest.Mentions} code mentions in "
            + "authored Markdown carry no word from this gate's vocabulary, so it reads none of "
            + "them. That is the accepted limit. If this floor has fired, the corpus changed "
            + "shape enough to re-open it.");

        Assert.True(
            harvest.MentionsSeveredByABreaker > 0,
            $"{harvest.MentionsSeveredByABreaker} mentions are severed from a severity word by a "
            + "breaker, which is the exemption route. A zero means it carries no traffic and the "
            + "breakers are unreachable code.");

        Assert.True(
            UnreachableInfoSites() > 0,
            $"{UnreachableInfoSites()} `Info` raise sites cannot be attributed to a code. At zero, "
            + "every `Info` raise site names its code directly, so this gate's two-band "
            + "vocabulary is a decision rather than a consequence of what the reader reaches. "
            + "Re-open whether prose stating the `note` band should be read.");

        var unreadComments = CitationIntegrityTests.AuthoredCommentLines()
            .Sum(line => CodeMention.Count(line.Text));

        Assert.True(
            unreadComments >= 800,
            $"{unreadComments} code mentions sit in C# comments and `.trulic` rationale, which "
            + "this gate does not read at all: `error` and `reject` are Trulic KEYWORDS, "
            + "`Refused` is a verification outcome, and a sentence about a `trulic.json` override "
            + "states a CONFIGURED severity rather than a declared one. Widening it needs those "
            + "three told apart first.");

        var fixtures = CitationIntegrityTests.FixtureMarkdownLines()
            .Sum(line => CodeMention.Count(line.Text));

        Assert.True(
            fixtures > 0,
            $"{fixtures} code mentions sit in Markdown fixtures inside a test project — emitter "
            + "goldens regenerated under `UPDATE_GOLDENS`, which is the machine-rendered category "
            + "this gate does not read. A zero here means the split is empty and the exclusion is "
            + "buying nothing.");

        var datedRecords = CitationIntegrityTests.DatedRecordMarkdownLines()
            .Sum(line => CodeMention.Count(line.Text));

        Assert.True(
            datedRecords >= 90,
            $"{datedRecords} code mentions sit in `docs/adr/` and the CHANGELOGs, which say what "
            + "was true on one day and are out of scope here for the same reason "
            + $"{nameof(CitationIntegrityTests)} leaves them out.");
    }

    /// <summary>
    /// The resolver's own pin. Both bands the vocabulary states have to survive
    /// it: a resolver collapsed to <c>Error</c> would still pass the gate for
    /// every error claim, and the warning claims are the only thing that
    /// notices. Deliberately <c>Contains</c> and not an exact set — a third band
    /// reaching this map is a widening this file wants, not a regression.
    /// </summary>
    [Fact]
    public void TheDeclaredSeverities_ComeFromTheRaiseSitesAndKeepBothBands()
    {
        var declared = DeclaredSeverities();

        Assert.True(
            declared.Count >= 100,
            $"only {declared.Count} codes have a severity read off a raise site. The reader "
            + "stopped matching, and every claim it cannot resolve is skipped silently.");

        Assert.Contains(DiagnosticSeverity.Error, declared.Values);
        Assert.Contains(DiagnosticSeverity.Warning, declared.Values);
    }

    // -------------------------------------------------------------------------
    // The claim side: prose
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every severity claim this tree's authored Markdown makes about a code,
    /// read a PARAGRAPH at a time. One claim is one code mention paired with the
    /// NEAREST severity word in its sentence that no breaker severs it from.
    ///
    /// <para>Nearest is positional, not grammatical: it measures characters, so
    /// a severity word in an adjacent clause joined by "and" pairs with the code
    /// on the other side of the conjunction. The exposure is a false FAILURE —
    /// the gate invents a claim the sentence does not make — never a false pass,
    /// so the direction is the safe one. How many claims turn on that is a
    /// measurement, and the way to take it is the one
    /// <see cref="EveryBreaker_IsEarnedByAMentionThatWouldOtherwiseBeMisread"/>
    /// uses: add the conjunction to <see cref="Breakers"/> and diff the
    /// population.</para>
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
        var severed = 0;
        var unresolvedMentions = 0;
        var unresolved = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var paragraph in AuthoredParagraphs())
        {
            var offset = 0;
            foreach (var sentence in SentenceBoundary.Split(paragraph.Text))
            {
                var at = paragraph.Text.IndexOf(sentence, offset, StringComparison.Ordinal);
                offset = at < 0 ? offset : at + sentence.Length;

                foreach (Match mention in CodeMention.Matches(sentence))
                {
                    mentions++;
                    var line = paragraph.LineAt(at < 0 ? 0 : at + mention.Index);
                    var nearest = NearestSeverityWord(sentence, mention, severityWord, breaker);

                    if (nearest is null)
                    {
                        if (severityWord.IsMatch(sentence))
                        {
                            severed++;
                        }
                        else
                        {
                            withoutWord++;
                        }

                        continue;
                    }

                    if (!declared.ContainsKey(mention.Value))
                    {
                        unresolvedMentions++;
                        unresolved.Add(mention.Value);
                        continue;
                    }

                    claims.Add(new ProseClaim(
                        paragraph.Path, line, mention.Value, SeverityStatedBy(nearest, words),
                        nearest.Value, sentence.Trim()));
                }
            }
        }

        return new Harvest(
            claims, mentions, withoutWord, severed, unresolvedMentions, [.. unresolved]);
    }

    private readonly record struct MarkdownParagraph(
        string Path, string Text, IReadOnlyList<(int Offset, int Line)> Starts)
    {
        internal int LineAt(int index)
        {
            var line = Starts[0].Line;
            foreach (var (offset, at) in Starts)
            {
                if (offset <= index)
                {
                    line = at;
                }
            }

            return line;
        }
    }

    /// <summary>
    /// The authored Markdown as paragraphs, each carrying the source line every
    /// piece of it came from. Reading a physical LINE instead lets where a line
    /// wrapped decide what the gate can see, and a re-flow of one document then
    /// moves the population with nothing reporting it.
    ///
    /// <para>A fenced block is skipped entirely. A code sample is not prose
    /// making a claim: <c>// Compile error (TRULIC2076)</c> inside an example is
    /// a label on the sample, and AGENTS.md asks that examples not be read for
    /// absolute correctness. Reading them manufactures claims rather than
    /// finding them.</para>
    /// </summary>
    private static IEnumerable<MarkdownParagraph> AuthoredParagraphs()
    {
        foreach (var path in CitationIntegrityTests.AuthoredMarkdown())
        {
            var text = new StringBuilder();
            var starts = new List<(int Offset, int Line)>();
            var fenced = false;

            MarkdownParagraph? Flush()
            {
                if (starts.Count == 0)
                {
                    return null;
                }

                var paragraph = new MarkdownParagraph(path, text.ToString(), [.. starts]);
                text.Clear();
                starts.Clear();
                return paragraph;
            }

            var lines = File.ReadAllText(path).Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();

                if (trimmed.StartsWith("```", StringComparison.Ordinal)
                    || trimmed.StartsWith("~~~", StringComparison.Ordinal))
                {
                    if (Flush() is { } beforeTheFence)
                    {
                        yield return beforeTheFence;
                    }

                    fenced = !fenced;
                    continue;
                }

                if (fenced)
                {
                    continue;
                }

                if (trimmed.Length == 0 || BlockStart.IsMatch(trimmed))
                {
                    if (Flush() is { } finished)
                    {
                        yield return finished;
                    }

                    if (trimmed.Length == 0)
                    {
                        continue;
                    }
                }
                else if (text.Length > 0)
                {
                    text.Append(' ');
                }

                starts.Add((text.Length, i + 1));
                text.Append(trimmed);
            }

            if (Flush() is { } last)
            {
                yield return last;
            }
        }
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

    // -------------------------------------------------------------------------
    // The declared side: the raise sites
    // -------------------------------------------------------------------------

    /// <summary>
    /// Each diagnostic code with the severity its raise sites declare, read from
    /// the shipping projects' syntax trees.
    ///
    /// <para>A site counts when one <c>new Diagnostic(...)</c> names exactly one
    /// <c>DiagnosticCodes</c> member and exactly one <c>DiagnosticSeverity</c>
    /// member. A code that reaches its site some other way is absent here rather
    /// than guessed at, and
    /// <see cref="WhatThisGateDoesNotRead_IsRecordedAsANumber"/> pins the ones
    /// prose asks about. Those ten arrive by three different routes, and only
    /// two of the routes are a widening away: a helper that takes the code as a
    /// parameter, a severity computed by the dogfooded verification policy — and
    /// <c>TRULIC5006</c>/<c>TRULIC5007</c>, which are <c>RenameRefusal</c>
    /// records carrying no severity at all, so no reader of
    /// <c>new Diagnostic(...)</c> can ever reach them.</para>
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
        if (_declaredSeverities is not null)
        {
            return _declaredSeverities;
        }

        var found = new Dictionary<string, HashSet<DiagnosticSeverity>>(StringComparer.Ordinal);

        foreach (var (code, severity) in RaiseSites())
        {
            if (code is null)
            {
                continue;
            }

            if (!found.TryGetValue(code, out var carried))
            {
                found[code] = carried = [];
            }

            carried.Add(severity);
        }

        return _declaredSeverities = found
            .Where(entry => entry.Value.Count == 1)
            .ToDictionary(entry => entry.Key, entry => entry.Value.Single(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Read once per test process. Every fact in this class needs the map, and
    /// building it parses every shipping <c>.cs</c> file; the tree does not
    /// change under a run.
    /// </summary>
    private static Dictionary<string, DiagnosticSeverity>? _declaredSeverities;

    /// <summary>
    /// <c>Info</c> raise sites this reader cannot attribute to a code. The
    /// compiler has three severity bands and this gate's vocabulary states two;
    /// that holds because every <c>Info</c> site hands its code in as a variable,
    /// not because the band is unused. A number keeps the difference between
    /// those two statements from going quiet.
    /// </summary>
    private static int UnreachableInfoSites() =>
        RaiseSites().Count(site => site.Code is null && site.Severity == DiagnosticSeverity.Info);

    private static IEnumerable<(string? Code, DiagnosticSeverity Severity)> RaiseSites()
    {
        var codeOf = typeof(DiagnosticCodes)
            .GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);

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

                if (severities.Count != 1)
                {
                    continue;
                }

                yield return (codes.Count == 1 ? codeOf[codes[0]] : null, severities[0]);
            }
        }
    }

    /// <summary>
    /// Every C# file that SHIPS. A test project builds fabricated diagnostics as
    /// fixtures — a <c>Warning</c> stood up to prove an override moves it — and
    /// those are not declarations of anything. The split is each project's own
    /// <c>IsTestProject</c>, read once by
    /// <see cref="CitationIntegrityTests.TestProjectTrees"/>, so a new test
    /// project is excluded without an edit here and a fixture project nested
    /// inside one is excluded with it.
    /// </summary>
    private static IEnumerable<string> ShippingSources()
    {
        var src = Path.Combine(GoldenFile.RepoRoot(), "src");
        var testTrees = CitationIntegrityTests.TestProjectTrees();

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
