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
/// <para><b>What it does not hold, and how far that is held to.</b> Every
/// decline is a member of <see cref="Decline"/>, and every <c>TRULICNNNN</c>
/// occurrence in the Markdown this repository TRACKS gets exactly one member.
/// <see cref="EveryCodeMentionInTheTree_IsClassified"/> compares those members
/// against a count GIT takes. Four altitudes are covered by that comparison:
/// which files this assembly walks, which of them it declines, fence handling,
/// and sentence pairing. A narrowing at one of them that DROPS a mention fails
/// the comparison until it is a member with a name. One that MOVES a mention
/// between two members keeps the total, so <see cref="Floor"/> is what catches
/// that and the comparison is not. A fifth altitude — whether a code's severity
/// is resolvable at all — is covered by the exact pins rather than by either.
/// The counts are recomputed into that assertion's message, so no figure here
/// is hand-taken.</para>
///
/// <para>Where it stops. The two sides are two git questions, and the census
/// sees a narrowing of either. What it does not see: a person who narrows BOTH
/// to match; anyone who edits the classifier and the git pathspec together; and
/// a statement in either of the two helpers both questions still call —
/// <see cref="CitationIntegrityTests.PinRepository"/>, which can set the
/// variables it removes; <see cref="CitationIntegrityTests.Drain"/>, which can
/// filter the answer; and <c>GoldenFile.RepoRoot()</c>, which supplies the
/// <c>-C</c> argument to both. Arguments cannot reach both by any other route.
/// Read it as a convention with a cost, not as a guarantee; the reach of each
/// and the figures are in
/// <see cref="EveryCodeMentionInTheTree_IsClassified"/>.</para>
///
/// <para><see cref="Decline.Untracked"/> is the sink a hidden mention lands
/// in, and it is floored at zero because it grows with whatever has been built.
/// <see cref="Floor"/> and the exact pins bound the SIZE of what can be hidden
/// there; they did not catch any of the three demonstrated escapes.
/// <see cref="EveryCodeMentionInTheTree_IsClassified"/> states what each shared
/// thing reaches, with the figures.</para>
///
/// <para>The corpus boundary is Markdown, and it is a boundary rather than a
/// decline. A C# comment, a <c>.trulic</c> rationale and a workflow carry code
/// mentions too, and this gate reads none of them — <c>error</c> and
/// <c>reject</c> are Trulic KEYWORDS there, <c>Refused</c> is a verification
/// outcome, and a sentence about a <c>trulic.json</c> override states a
/// CONFIGURED severity rather than a declared one. Telling those three apart is
/// what widening onto that corpus needs.
/// <see cref="TheCorpusThisGateDoesNotRead_IsRecordedAsANumber"/> keeps its size
/// as a recomputed floor: the largest thing a gate declines should not be the
/// one thing it states only in prose.</para>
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
[Collection(CitationIntegrityTests.TreeMutatingCollection)]
public class ProseSeverityClaimTests
{
    private static readonly Regex CodeMention = new(@"TRULIC[0-9]{4}", RegexOptions.Compiled);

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
    /// so a rule mapping them would redden correct prose. That the band is
    /// missing by DECISION rather than by accident of the reader is itself
    /// asserted; see <see cref="WhatThisGateDoesNotRead_IsRecordedAsANumber"/>.</para>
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
    /// What happened to one code mention. ORDERED and TOTAL: the first member
    /// that applies wins, and <see cref="Claim"/> is the fallthrough, so every
    /// mention in the tree has exactly one and a mention cannot be dropped
    /// without a member to drop it into.
    ///
    /// <para>The members span four altitudes, and a decline at any of them is a
    /// member here: whether the repository tracks the file at all, which file it
    /// is (<see cref="CitationIntegrityTests.ScopeOf"/>), where in the file the
    /// mention sits (a fence), and where in the paragraph (the pairing). A
    /// narrowing that DROPS a mention has to get past the sum in
    /// <see cref="EveryCodeMentionInTheTree_IsClassified"/>; one that MOVES a
    /// mention between members keeps the total and has to get past
    /// <see cref="Floor"/> instead.</para>
    /// </summary>
    [AxisWithNoOwner(
        "these are this classifier's own reasons for not reading a mention, so the classifier is "
        + "the only thing that could be asked and asking it would put both sides of the comparison "
        + "in one hand. What holds the set instead is arithmetic outside it: "
        + "EveryCodeMentionInTheTree_IsClassified sorts every mention git counts into a member and "
        + "fails if the members do not sum, so a member that went missing is caught by the total "
        + "rather than by this list")]
    internal enum Decline
    {
        /// <summary>
        /// The repository does not track this file: build output under
        /// <c>bin/</c> or <c>obj/</c>, a vendored package, a scratch note. Not
        /// prose the repository has, so it is subtracted before the census
        /// rather than compared against it.
        /// </summary>
        Untracked,

        /// <summary>
        /// The repository tracks this file and the working tree does not hold
        /// it. Prose the census counts and the classifier could not read, so it
        /// is a member with a row rather than a <c>File.Exists</c> filter — and
        /// <see cref="EveryCodeMentionInTheTree_IsClassified"/> requires the row
        /// to be empty, because a gate reading an incomplete tree cannot say
        /// what it covered.
        /// </summary>
        Missing,

        /// <summary>Machine-rendered or vendored Markdown: not ours to repair.</summary>
        Derived,

        /// <summary>An ADR or a CHANGELOG: true on the day it was written.</summary>
        DatedRecord,

        /// <summary>Markdown inside a test project: a golden, not a design surface.</summary>
        Fixture,

        /// <summary>
        /// Inside a fenced block, or on the fence's own info string. A code
        /// sample is not prose making a claim, and AGENTS.md asks that examples
        /// not be read for absolute correctness.
        /// </summary>
        InFence,

        /// <summary>No word from <see cref="SeverityWords"/> in the sentence.</summary>
        NoVocabularyWord,

        /// <summary>A <see cref="Breakers">breaker</see> stands between the two.</summary>
        SeveredByABreaker,

        /// <summary>No <c>new Diagnostic(...)</c> site states this code's severity.</summary>
        NoDeclaredSeverity,

        /// <summary>Read, resolved, and checked.</summary>
        Claim,
    }

    private readonly record struct ClassifiedMention(Decline Kind, ProseClaim Claim);

    private sealed record Harvest(
        IReadOnlyList<ClassifiedMention> Mentions,
        IReadOnlyList<string> CodesWithNoDeclaredSeverity)
    {
        internal IEnumerable<ProseClaim> Claims =>
            Mentions.Where(m => m.Kind == Decline.Claim).Select(m => m.Claim);

        internal int CountOf(Decline kind) => Mentions.Count(m => m.Kind == kind);
    }

    private readonly Lazy<IReadOnlyList<ProseDocument>> _corpus;

    public ProseSeverityClaimTests()
        : this(() => CaptureProse(
            CitationIntegrityTests.AllMarkdown(),
            CitationIntegrityTests.TrackedMarkdown(),
            CitationIntegrityTests.TrackedCodeMentions()))
    {
    }

    private ProseSeverityClaimTests(Func<IEnumerable<ProseDocument>> capture) =>
        _corpus = new(() => capture().ToArray());

    private sealed record ProseDocument(
        string Path,
        IReadOnlyList<ClassifiedMention> Mentions,
        IReadOnlyList<MarkdownParagraph> Paragraphs);

    [Fact]
    public void CounterfactualHarvest_ReadsEachDocumentOnce()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-prose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var authored = Path.Combine(root, "rules.md");
            var untracked = Path.Combine(root, "untracked.md");
            var missing = Path.Combine(root, "missing.md");
            File.WriteAllText(authored,
                "TRULIC1006 is an error.\n\nTRULIC1006 is not an error.\n\n"
                + "TRULIC1006 alone.\n\nTRULIC9999 is a warning.\n\n"
                + "```trulic TRULIC1006\nTRULIC1006 error\n```\n");
            File.WriteAllText(untracked, "TRULIC1006 TRULIC9999\n");
            var tracked = new HashSet<string>([authored, missing], StringComparer.Ordinal);
            var counted = new Dictionary<string, int>(StringComparer.Ordinal) { [missing] = 2 };
            var reads = new Dictionary<string, int>(StringComparer.Ordinal);
            var captures = 0;
            var subject = new ProseSeverityClaimTests(() =>
            {
                captures++;
                return CaptureProse([authored, untracked], tracked, counted, path =>
                {
                    reads[path] = reads.GetValueOrDefault(path) + 1;
                    return File.ReadAllText(path);
                });
            });
            var declared = new Dictionary<string, DiagnosticSeverity>(StringComparer.Ordinal)
            {
                ["TRULIC1006"] = DiagnosticSeverity.Error,
            };
            var baseline = subject.HarvestProse(Breakers, declared);
            Assert.Equal(10, baseline.Mentions.Count);
            Assert.Equal(
                new[] { 2, 2, 0, 0, 0, 2, 1, 1, 1, 1 },
                Enum.GetValues<Decline>().Select(baseline.CountOf));
            Assert.Equal(new[] { "TRULIC9999" }, baseline.CodesWithNoDeclaredSeverity);
            foreach (var omitted in Breakers)
            {
                subject.HarvestProse(Breakers.Where(word => word != omitted).ToArray(), declared);
            }

            foreach (var (omitted, _) in SeverityWords)
            {
                subject.HarvestProse(Breakers, declared,
                    SeverityWords.Where(word => word.Pattern != omitted).ToArray());
            }

            Assert.Equal(baseline.Mentions, subject.HarvestProse(Breakers, declared).Mentions);
            Assert.Equal(1, captures);
            Assert.Equal(new[] { authored, untracked }, reads.Keys.Order(StringComparer.Ordinal));
            Assert.All(reads.Values, count => Assert.Equal(1, count));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CorpusSnapshot_IsFrozenWithinAFactAndFreshForTheNextFact()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-prose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "rules.md");
            File.WriteAllText(path, "TRULIC1006 is an error.\n");
            var tracked = new HashSet<string>([path], StringComparer.Ordinal);
            ProseSeverityClaimTests NewSubject() => new(() => CaptureProse(
                Directory.EnumerateFiles(root, "*.md"), tracked, new Dictionary<string, int>()));
            var declared = new Dictionary<string, DiagnosticSeverity>(StringComparer.Ordinal)
            {
                ["TRULIC1006"] = DiagnosticSeverity.Error,
            };
            var subject = NewSubject();
            var before = subject.HarvestProse(Breakers, declared);
            Assert.Equal(new[]
            {
                new ClassifiedMention(Decline.Claim, new ProseClaim(
                    path, 1, "TRULIC1006", DiagnosticSeverity.Error, "error", "TRULIC1006 is an error.")),
            }, before.Mentions);

            File.WriteAllText(path, "TRULIC1006 is a warning.\n");
            var added = Path.Combine(root, "added.md");
            File.WriteAllText(added, "TRULIC9999\n");
            Assert.Equal(before.Mentions, subject.HarvestProse(Breakers, declared).Mentions);
            Assert.Equal(new[]
            {
                new ClassifiedMention(Decline.Untracked, new ProseClaim(
                    added, 1, "TRULIC9999", default, string.Empty, "TRULIC9999")),
                new ClassifiedMention(Decline.Claim, new ProseClaim(
                    path, 1, "TRULIC1006", DiagnosticSeverity.Warning, "warning", "TRULIC1006 is a warning.")),
            }, NewSubject().HarvestProse(Breakers, declared).Mentions.OrderBy(mention => mention.Claim.Path,
                StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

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
            "TRULIC1006", "TRULIC1007", "TRULIC2002", "TRULIC2003", "TRULIC2020", "TRULIC2025", "TRULIC2026",
            "TRULIC2027", "TRULIC2029", "TRULIC2030", "TRULIC2038", "TRULIC2041", "TRULIC2042",
            "TRULIC2043", "TRULIC2044", "TRULIC2045", "TRULIC2048", "TRULIC2049", "TRULIC2051",
            "TRULIC2052", "TRULIC2053", "TRULIC2064", "TRULIC2067", "TRULIC2070", "TRULIC2071",
            "TRULIC2072", "TRULIC2073", "TRULIC2076", "TRULIC2077", "TRULIC2079", "TRULIC2082",
            "TRULIC2085", "TRULIC2086", "TRULIC2087", "TRULIC2089", "TRULIC2090", "TRULIC2092",
            "TRULIC2093", "TRULIC2094", "TRULIC2095", "TRULIC2097", "TRULIC2098", "TRULIC2099", "TRULIC2100",
            "TRULIC2101", "TRULIC2102", "TRULIC2103", "TRULIC2105", "TRULIC2106", "TRULIC2118",
            "TRULIC2119", "TRULIC2120", "TRULIC2122", "TRULIC2123", "TRULIC2124", "TRULIC2127", "TRULIC2128", "TRULIC2130", "TRULIC2131", "TRULIC2132", "TRULIC2133", "TRULIC2139", "TRULIC2141", "TRULIC2142", "TRULIC2143", "TRULIC2146", "TRULIC2147", "TRULIC2155", "TRULIC2156", "TRULIC2157", "TRULIC2166", "TRULIC2167", "TRULIC2169", "TRULIC2171", "TRULIC2172", "TRULIC2173", "TRULIC2175", "TRULIC3001", "TRULIC3002", "TRULIC3003", "TRULIC3004", "TRULIC3014",
            "TRULIC3017", "TRULIC3019", "TRULIC3020", "TRULIC4001", "TRULIC4003", "TRULIC4007", "TRULIC4010", "TRULIC4011", "TRULIC4012", "TRULIC4013",
            "TRULIC4014",
        ];

        var harvest = HarvestProse(Breakers, DeclaredSeverities());

        Assert.Equal(
            claimedCodes,
            harvest.Claims.Select(c => c.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal));
        // The exact number of severity sentences the harvest reads, so a
        // sentence the harvester stops reading fails here even when its code
        // stays named by another sentence.
        // 104 until §3.1 stated that a `Some` payload against an alias element
        // is refused as `a == 0` over an `Age` is (#970). The 105th claim is
        // TRULIC2094's error severity. 106 and 107 are TRULIC2139's error
        // severity, stated in §4.3 and in the callee-`check` paragraph, and
        // 108 and 109 are TRULIC2140's and TRULIC2141's in §4.3 (#694). 110 is
        // TRULIC2077's warning severity for the handling form in §4.2 (#860).
        // 111 is TRULIC2027's error severity for a match over a callee that
        // both rejects and emits, which is not the handling form (§4.2).
        // 112 is the branch-result and list-builder TRULIC2116 claim in §6.1.
        // 113 is TRULIC2143's error severity for an out-of-range `Some` payload (§3.1).
        // 114 is TRULIC2146's error severity for another instantiation's slot (#700).
        // 115 is TRULIC2147's error severity for another declaration's slot (#1198).
        // 116 is TRULIC2099's error severity for a qualified variant at a
        // union, enum or error slot, stated beside it in §3.6.
        // 117 to 119 are §6.8's TRULIC2025 warning, TRULIC4003 config error and
        // TRULIC4007 warning for `fulfills` and its tracker links.
        // 120 is TRULIC2155's error severity for a whole-number rounding that
        // changes nothing, listed in §4.8.5 (#749).
        // 121 is TRULIC2156's error severity for a verify label one
        // declaration carries twice, stated in §6.9.1 (#922).
        // 122 and 123 are TRULIC2102's and TRULIC2077's warning severity for a
        // guarded match left to the guard-cover proof, and 124 is TRULIC2097's
        // error severity in the audit row of `GuardCoverAgreementTests` (#605).
        // 125 and 126 are getting-started's TRULIC4010 and TRULIC4013 config
        // errors for an exclude glob that matches nothing and a nested root
        // (#922). 127 to 131 come with `trulic compile` as the build (#922),
        // whose prose states the severities of TRULIC4001 (`verify.failOn`),
        // TRULIC4011 (its raise site now declares one), TRULIC4014 and
        // TRULIC3017; §6.12's TRULIC3017 claim moved from warning to error.
        // 132 and 133 are TRULIC4012's warning severity, stated in
        // getting-started and at its code (#922).
        // 134 and 135 are TRULIC3019's warning severity for a `public extern`
        // without a `because` clause, stated in §4.1's extern rules and in ADR-0005 (#1046).
        // 136 is TRULIC2142's error severity, stated with the one range left
        // once the widths went (#1246). 137 is TRULIC2157's error severity for
        // a value the typing pass cannot type, stated in §3.15.2 (#1241).
        // 137 -> 136 in #744: §3.6.1 states TRULIC2020 and TRULIC2026 as
        // errors in one item (2026 was a warning), and the benefits list whose
        // guardrail item restated TRULIC2092 left with the retired keyword;
        // item 12 still states it.
        // +3 come with the pattern grammar read by case (#1241, D16): §4.2's
        // rule for a PascalCase name over a rejecting call's success type
        // states TRULIC2100's and TRULIC2098's error severity, and §4.7.6's
        // rule for a name its position does not declare states them in one
        // sentence where two stated one. +2 are §3.5.3's TRULIC2166 and
        // TRULIC2167 error severities for a union's type cases (#1241, D8).
        // +1 is §3.5.3's TRULIC2169 error severity for an inline case named
        // after a member of the struct a union with type cases emits as
        // (#1241, review N4). +1 is §2.3's TRULIC2169 error severity for a
        // declaration named after a member of the type it emits as (#1241).
        // +4 with #744's guarded arrows: §3.6.1 states TRULIC2097's
        // error for an open chain and TRULIC2049's warning for a dead arrow,
        // and its rows bullet puts TRULIC3001 and TRULIC3002 beside `rejects`.
        // +2 with #744's claims about a transition: §6.9.6 states
        // TRULIC2002's and TRULIC2128's error for a claim row.
        // +3 with #744's facts (PR 4): §3.6.1 states TRULIC2095 for a
        // `check` in a group without `rejects`, and its obligations rule puts
        // TRULIC3001 and TRULIC3002 beside a fact's `rejects` row.
        // -2 with the projection's retirement (#744 PR 4, D5): §3.6's
        // projection prose leaves, and with it TRULIC2002's claim for `state`
        // in `init`, TRULIC2095's for a handler and for the `init` block, and
        // TRULIC2028's for a callee of another union (a fact calls no
        // rejecting function, TRULIC2141); TRULIC2140's §4.3 claim is
        // TRULIC2141's now. The read model's closed-set sentence states
        // TRULIC3004's error and TRULIC3003's warning.
        // +2 with #744 PR 4's review: §3.6.1's graph rule states
        // TRULIC2049's warning for a fact arrow never taken, and the retired
        // projection's `compile fix` paragraph states TRULIC3001 and
        // TRULIC2141 beside "rejects" for a merge that would not compile; the
        // obligations rule's TRULIC3001 sentence no longer carries a severity
        // word.
        // +1 with facts as a group headed by the union's name (#744
        // PR 4): §3.6.1's coverage rule states TRULIC2029 beside "refused",
        // and its rejection rule states TRULIC3004 beside "reject" where it
        // stated TRULIC2095 beside "rejects"; the error channel's sentence
        // still states TRULIC2095.
        // +6 with alias landings (#751, merged from main): the reference,
        // ADR-0041 and the changelog state TRULIC2171's and TRULIC2172's
        // error, §6.6.3 TRULIC3003's warning for a declared rejection no
        // landing or callee raises, and §4.2 TRULIC2100's error for a
        // handling-form arm that names a member the call never rejects with.
        // + 7 from #1241 (union and naming rules) on main: 155. 155 -> 156
        // with the landing gate (#751): §3.3 states TRULIC2173's error for a
        // constant that fails its alias. +4 from #744 (transition handles).
        // 160 -> 163 with #1249: §3.12 states TRULIC2175's error for a value
        // written as a call, and the scalar field-pattern rule (§4.7.6)
        // states TRULIC2102's and TRULIC2049's warnings.
        // 163 -> 167 with the transition arrow's proof (#751, S6b): the Z3
        // tier now names TRULIC3020 beside its severity at a raise site this
        // reader scans, so four sentences that state its error are claims.
        Assert.Equal(167, harvest.Claims.Count());
        // 19 -> 18 warnings in #744: TRULIC2026 is an error now. 18 -> 19
        // with the guarded arrows: TRULIC2049's warning for a dead arrow.
        // 19 -> 20 with the read model's closed set: TRULIC3003's warning.
        // 20 -> 21 with TRULIC2049's warning for a fact arrow never taken.
        // 21 -> 22 with alias landings (#751): §6.6.3 states TRULIC3003's warning.
        // 22 -> 24 with #1249: the scalar field-pattern rule states
        // TRULIC2102's and TRULIC2049's warnings.
        Assert.Equal(24, harvest.Claims.Count(c => c.Claimed == DiagnosticSeverity.Warning));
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
        var kept = HarvestProse(Breakers, declared).Claims.Count();

        foreach (var (pattern, _) in SeverityWords)
        {
            var without = HarvestProse(
                Breakers, declared, SeverityWords.Where(w => w.Pattern != pattern).ToArray());

            Assert.True(
                without.Claims.Count() < kept,
                $"no sentence in this tree states a severity with '{pattern}'. The entry reads "
                + "nothing, so it is a guess about how someone might phrase it. Delete it.");
        }
    }

    /// <summary>
    /// The census. Git counts the occurrences; this assembly classifies them;
    /// the two are compared.
    ///
    /// <para>The two sides are given DIFFERENT QUESTIONS rather than a shared
    /// list. <see cref="CitationIntegrityTests.TrackedCodeMentions"/> asks git
    /// for a count and yields no paths to the classifier;
    /// <see cref="CitationIntegrityTests.TrackedMarkdown"/> asks git for paths
    /// and feeds no number to the census. So a narrowing applied to the walk
    /// leaves the count alone and this sum reddens, and a narrowing applied to
    /// the count's pathspec leaves the walk alone and this sum reddens.</para>
    ///
    /// <para>What holds the ARGUMENTS apart is that the two accessors build
    /// their own <c>ProcessStartInfo</c>: no pathspec, no subcommand and no
    /// <c>-C</c> can reach both, and a statement adding one from a shared place
    /// does not compile. Both invocations also call
    /// <see cref="CitationIntegrityTests.PinRepository"/>, which removes the
    /// environment variables that would point git at another repository.</para>
    ///
    /// <para>What it is not: a proof that no narrowing exists. Two helpers are
    /// still common to both questions —
    /// <see cref="CitationIntegrityTests.PinRepository"/> can SET the variables
    /// it removes, and <see cref="CitationIntegrityTests.Drain"/> can filter the
    /// answer — and one statement in either moves both sides, so the census
    /// re-balances at a smaller population and says nothing. Someone editing
    /// both questions, or the C# walk and the git pathspec together, does the
    /// same. The census sees a narrowing of ONE side; <see cref="Floor"/> and
    /// the exact pins are what bound the rest, and
    /// <see cref="Decline.Untracked"/> is the member an escape lands in.</para>
    ///
    /// <para><see cref="Decline.Untracked"/> is subtracted rather than compared:
    /// a file git does not track is not prose the repository has.
    /// <see cref="Decline.Missing"/> is the opposite case and must be EMPTY —
    /// the count includes a tracked file the working tree no longer holds, and a
    /// gate reading an incomplete tree cannot say what it covered.</para>
    ///
    /// <para>Derived, not enumerated (AGENTS.md:82): the rows come from
    /// <see cref="Decline"/>, so a narrowing at one of the four altitudes above
    /// that DROPS a mention fails this sum until it is a member with a name, and
    /// <see cref="Floor"/> gives that member a size.</para>
    ///
    /// <para><b>What both questions share, and what each shared thing reaches.
    /// Stated here; every other surface cites this one.</b> Three things are
    /// common to both.</para>
    ///
    /// <para><c>GoldenFile.RepoRoot()</c> supplies the <c>-C</c> argument to
    /// both accessors, so a subdirectory return narrows both at once —
    /// <c>-C &lt;repo&gt;/docs</c> gives 473 mentions over 76 files where the
    /// root gives 584 over 205. It is bounded rather than silent:
    /// <see cref="CitationIntegrityTests.TestProjectTrees"/> throws on a tree
    /// with no <c>src/</c>, and the member floors fire far below that.</para>
    ///
    /// <para><see cref="CitationIntegrityTests.PinRepository"/> clears the
    /// environment and could set it instead. Of the five variables it removes,
    /// two move both sides SILENTLY — the census re-balances at 575 — and the
    /// other three do not hide anything: one moves neither side, and two make
    /// git exit non-zero, which is loud. That method says which is which.</para>
    ///
    /// <para><see cref="CitationIntegrityTests.Drain"/> holds the ANSWER, and a
    /// statement filtering it narrows both — demonstrated, with the census
    /// re-balancing at 575. Adding to the started process's argument list there
    /// compiles and does NOTHING: git is already running, and the census stays
    /// at 584.</para>
    ///
    /// <para>No ARGUMENT reaches both by any other route: each accessor owns its
    /// own <c>ProcessStartInfo</c>, subcommand and pathspec. Inside
    /// <see cref="CitationIntegrityTests.PinRepository"/> a statement adding one
    /// does not compile, because that method never sees an invocation — a claim
    /// about that one helper and not about the arrangement.</para>
    ///
    /// <para><see cref="Floor"/> and the exact pins do not CATCH any of this: in
    /// all three demonstrated escapes neither fired. They bound the SIZE of what
    /// can be hidden. <see cref="Decline.Untracked"/> is where a hidden mention
    /// lands, and it fills when GIT STOPS LISTING a file the walk still sees.
    /// The reverse reddens instead — a <c>.Where</c> in
    /// <see cref="CitationIntegrityTests.AllMarkdown"/> leaves
    /// <see cref="Decline.Untracked"/> at zero and the census at 584 against
    /// 419.</para>
    /// </summary>
    [Fact]
    public void EveryCodeMentionInTheTree_IsClassified()
    {
        var harvest = HarvestProse(Breakers, DeclaredSeverities());
        var counted = CitationIntegrityTests.TrackedCodeMentions().Values.Sum();
        var classified = harvest.Mentions.Count - harvest.CountOf(Decline.Untracked);

        var table = string.Join(
            "\n",
            Enum.GetValues<Decline>()
                .Select(kind => $"  {kind,-18} {harvest.CountOf(kind),5}   floor {Floor(kind)}"));

        var absent = CitationIntegrityTests.TrackedMarkdown()
            .Where(path => !File.Exists(path))
            .Select(Show)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            absent.Count == 0,
            $"the repository tracks {absent.Count} Markdown file(s) the working tree does not "
            + $"hold, "
            + $"carrying {harvest.CountOf(Decline.Missing)} code mentions this gate could not "
            + $"read. Restore them before trusting anything below.\n  "
            + string.Join("\n  ", absent));

        Assert.True(
            classified == counted,
            $"git counts {counted} code mentions in the Markdown it tracks, and the classifier "
            + $"accounted for {classified}.\n\nMost likely: an UNCOMMITTED Markdown edit that "
            + "adds or removes a code mention. git counts the INDEX, so commit or stash and run "
            + "again.\n\nOtherwise: a mention no member of `Decline` claims is prose this gate "
            + $"silently drops.\n{table}");

        foreach (var kind in Enum.GetValues<Decline>())
        {
            Assert.True(
                harvest.CountOf(kind) >= Floor(kind),
                $"`{kind}` holds {harvest.CountOf(kind)} mentions, below its floor of "
                + $"{Floor(kind)}. Either the population it names has shrunk, or another member "
                + $"has taken mentions from it — a migration between two declined members is "
                + $"invisible to the sum, and these floors are the only thing that sees "
                + $"it.\n{table}");
        }
    }

    /// <summary>
    /// The size each member is expected to keep, set below the measured
    /// population with room for ordinary drift.
    ///
    /// <para>They exist because the sum cannot see a MIGRATION: widen the fence
    /// detector so a hundred <see cref="Decline.NoVocabularyWord"/> mentions
    /// become <see cref="Decline.InFence"/> and the total is unchanged, every
    /// member is still non-empty, and the claims are untouched
    /// (AGENTS.md:114).</para>
    ///
    /// <para>A new <see cref="Decline"/> member reaches the <c>throw</c> rather
    /// than a compiler error, so what makes a missing floor visible is
    /// <see cref="EveryCodeMentionInTheTree_IsClassified"/> failing on the first
    /// run, not the build.</para>
    ///
    /// <para><see cref="Decline.Untracked"/> and <see cref="Decline.Missing"/>
    /// are floored at zero. The first grows with whatever has been built and the
    /// second must stay empty, so a floor over either would assert something
    /// other than the size of a population.</para>
    /// </summary>
    private static int Floor(Decline kind) => kind switch
    {
        Decline.Untracked => 0,
        Decline.Missing => 0,
        Decline.Derived => 30,
        Decline.DatedRecord => 90,
        Decline.Fixture => 1,
        Decline.InFence => 12,
        Decline.NoVocabularyWord => 250,
        Decline.SeveredByABreaker => 1,
        Decline.NoDeclaredSeverity => 8,
        Decline.Claim => 50,
        _ => throw new Xunit.Sdk.XunitException($"`{kind}` has no floor."),
    };

    /// <summary>
    /// The two facts about what this gate cannot reach that are not about a
    /// Markdown mention, so <see cref="Decline"/> has no member for them.
    ///
    /// <para>Both are pinned rather than floored, and both are meant to shrink:
    /// each names something a widening would buy.</para>
    /// </summary>
    [Fact]
    public void WhatThisGateDoesNotRead_IsRecordedAsANumber()
    {
        // TRULIC2168 joined with the type cases (#1241, D8): the typing pass
        // raises it as a hole, and the one site that turns holes into
        // diagnostics reads the code from the hole, so no raise site names it
        // beside a severity. A hole is always an error.
        Assert.Equal(
            // TRULIC3021 joins with the landing gate (#751): the Z3 tier raises
            // it, outside the compiler this reader scans. TRULIC3020 left the
            // list with the transition arrow's proof (#751, S6b), whose raise
            // site names it beside its severity. TRULIC3005 joins with the
            // outcome obligation (#302): the verifier's OutcomeObligationRule
            // raises it after the rows ran, outside the compiler too.
            ["TRULIC2054", "TRULIC2091", "TRULIC2107", "TRULIC2117", "TRULIC2126", "TRULIC2168", "TRULIC3005", "TRULIC3006", "TRULIC3007",
             "TRULIC3008", "TRULIC3016", "TRULIC3021", "TRULIC5006", "TRULIC5007", "TRULIC6003", "TRULIC6004"],
            HarvestProse(Breakers, DeclaredSeverities()).CodesWithNoDeclaredSeverity);

        var sites = RaiseSites().ToList();
        var unreadable = sites.Count(site => site.Code is null);
        var unreadableInfo = sites.Count(site => site.Code is null && site.Severity == DiagnosticSeverity.Info);

        Assert.True(
            unreadableInfo > 0,
            $"{unreadableInfo} of the {unreadable} raise sites this reader cannot attribute to a "
            + "code name `DiagnosticSeverity.Info` directly. At zero, no site both names that band "
            + "and withholds its code — which can happen because the sites started naming their "
            + "codes, or because they stopped naming their severity the way "
            + "`ProofConjectureDispatcher` already does. The first would make this gate's two-band "
            + "vocabulary a decision rather than a consequence of what the reader reaches; the "
            + "second would not. Read the sites before re-opening the `note` band.");
    }

    /// <summary>
    /// The size of the corpus this gate declines outright: code mentions in C#
    /// comments, <c>.trulic</c> rationale, project files and workflows.
    ///
    /// <para>A floor over a recomputed count, which is what
    /// <see cref="CitationIntegrityTests.Citation_LimitIsRecordedNotHidden"/>
    /// does for the population IT declines. A number here rots loudly — the
    /// floor fires when the corpus collapses — where a paragraph cannot rot at
    /// all, and this is the largest thing the gate does not read.</para>
    ///
    /// <para>Not a <see cref="Decline"/> member: those classify a mention the
    /// gate walked past, and this corpus is outside the Markdown boundary
    /// rather than declined inside it. The reason it stays outside is in the
    /// class docstring.</para>
    /// </summary>
    [Fact]
    public void TheCorpusThisGateDoesNotRead_IsRecordedAsANumber()
    {
        var unreadComments = CitationIntegrityTests.AuthoredCommentLines()
            .Sum(line => CodeMention.Count(line.Text));

        Assert.True(
            unreadComments >= 800,
            $"{unreadComments} code mentions sit in C# comments, `.trulic` rationale and the "
            + "project and workflow files, and this gate reads none of them. That is the accepted "
            + "limit. If this floor has fired, the corpus changed shape enough to re-open it.");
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
    private Harvest HarvestProse(
        IReadOnlyCollection<string> breakers,
        Dictionary<string, DiagnosticSeverity> declared,
        (string Pattern, DiagnosticSeverity States)[]? vocabulary = null)
    {
        var words = vocabulary ?? SeverityWords;
        var severityWord = Vocabulary(words);
        var breaker = BreakerPattern(breakers);

        var classified = new List<ClassifiedMention>();
        var unresolved = new SortedSet<string>(StringComparer.Ordinal);

        void Add(Decline kind, string path, int line, string code, string sentence) =>
            classified.Add(new ClassifiedMention(
                kind, new ProseClaim(path, line, code, default, string.Empty, sentence)));

        foreach (var document in _corpus.Value)
        {
            var path = document.Path;
            classified.AddRange(document.Mentions);
            foreach (var paragraph in document.Paragraphs)
            {
                if (paragraph.Fenced)
                {
                    foreach (Match mention in CodeMention.Matches(paragraph.Text))
                    {
                        Add(Decline.InFence, path, paragraph.LineAt(mention.Index),
                            mention.Value, paragraph.Text.Trim());
                    }

                    continue;
                }

                var offset = 0;
                foreach (var sentence in SentenceBoundary.Split(paragraph.Text))
                {
                    var at = paragraph.Text.IndexOf(sentence, offset, StringComparison.Ordinal);
                    offset = at < 0 ? offset : at + sentence.Length;

                    foreach (Match mention in CodeMention.Matches(sentence))
                    {
                        var line = paragraph.LineAt(at < 0 ? 0 : at + mention.Index);
                        var nearest = NearestSeverityWord(sentence, mention, severityWord, breaker);

                        if (nearest is null)
                        {
                            Add(
                                severityWord.IsMatch(sentence)
                                    ? Decline.SeveredByABreaker
                                    : Decline.NoVocabularyWord,
                                path, line, mention.Value, sentence.Trim());
                            continue;
                        }

                        if (!declared.ContainsKey(mention.Value))
                        {
                            unresolved.Add(mention.Value);
                            Add(Decline.NoDeclaredSeverity, path, line, mention.Value,
                                sentence.Trim());
                            continue;
                        }

                        classified.Add(new ClassifiedMention(
                            Decline.Claim,
                            new ProseClaim(
                                path, line, mention.Value, SeverityStatedBy(nearest, words),
                                nearest.Value, sentence.Trim())));
                    }
                }
            }
        }

        return new Harvest(classified, [.. unresolved]);
    }

    private static IEnumerable<ProseDocument> CaptureProse(
        IEnumerable<string> paths,
        IReadOnlySet<string> tracked,
        IReadOnlyDictionary<string, int> counted,
        Func<string, string>? readText = null)
    {
        readText ??= File.ReadAllText;
        foreach (var absent in tracked.Where(path => !File.Exists(path)))
        {
            var mentions = Enumerable.Range(0, counted.TryGetValue(absent, out var held) ? held : 0)
                .Select(_ => new ClassifiedMention(Decline.Missing,
                    new ProseClaim(absent, 0, string.Empty, default, string.Empty, string.Empty)))
                .ToArray();
            yield return new ProseDocument(absent, mentions, []);
        }

        foreach (var path in paths)
        {
            var text = readText(path);
            var kind = !tracked.Contains(Path.GetFullPath(path))
                ? Decline.Untracked
                : CitationIntegrityTests.ScopeOf(path) switch
                {
                    CitationIntegrityTests.MarkdownScope.Authored => Decline.Claim,
                    CitationIntegrityTests.MarkdownScope.Derived => Decline.Derived,
                    CitationIntegrityTests.MarkdownScope.DatedRecord => Decline.DatedRecord,
                    CitationIntegrityTests.MarkdownScope.Fixture => Decline.Fixture,
                    var scope => throw new Xunit.Sdk.XunitException(
                        $"`MarkdownScope.{scope}` has no `Decline` member. A new scope absorbed "
                        + "into an existing member is a population moving with nothing reporting it."),
                };

            if (kind == Decline.Claim)
            {
                yield return new ProseDocument(path, [], ParagraphsOf(path, text).ToArray());
                continue;
            }

            var mentions = new List<ClassifiedMention>();
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match mention in CodeMention.Matches(lines[i]))
                {
                    mentions.Add(new ClassifiedMention(kind,
                        new ProseClaim(path, i + 1, mention.Value, default, string.Empty, lines[i].Trim())));
                }
            }

            yield return new ProseDocument(path, mentions, []);
        }
    }

    private readonly record struct MarkdownParagraph(
        string Path, string Text, bool Fenced, IReadOnlyList<(int Offset, int Line)> Starts)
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
    /// <para>A fenced block is REPORTED, not dropped: each of its lines comes
    /// back as its own paragraph flagged <see cref="MarkdownParagraph.Fenced"/>,
    /// and the mentions in it classify as <see cref="Decline.InFence"/>. A code
    /// sample is not prose making a claim — <c>// Compile error (TRULIC2076)</c>
    /// inside an example is a label on the sample — but a mention nothing counts
    /// is the defect this gate exists to name, so the skip is a classification.
    /// The fence's own delimiter line comes back too, because an info string
    /// carries code mentions (<c>```trulic fails TRULIC3002</c>).</para>
    /// </summary>
    private static IEnumerable<MarkdownParagraph> ParagraphsOf(string path, string contents)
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

            var paragraph = new MarkdownParagraph(path, text.ToString(), false, [.. starts]);
            text.Clear();
            starts.Clear();
            return paragraph;
        }

        var lines = contents.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            var isFenceDelimiter = trimmed.StartsWith("```", StringComparison.Ordinal)
                || trimmed.StartsWith("~~~", StringComparison.Ordinal);

            if (isFenceDelimiter || fenced)
            {
                if (Flush() is { } beforeTheFence)
                {
                    yield return beforeTheFence;
                }

                if (isFenceDelimiter)
                {
                    fenced = !fenced;
                }

                yield return new MarkdownParagraph(path, trimmed, true, [(0, i + 1)]);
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

    private static Match? NearestSeverityWord(
        string sentence, Match mention, Regex severityWord, Regex breaker)
    {
        Match? best = null;
        var bestDistance = int.MaxValue;

        foreach (Match word in severityWord.Matches(sentence))
        {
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
            if (Regex.IsMatch(
                    word.Value, "^(?:" + pattern + ")$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return states;
            }
        }

        throw new Xunit.Sdk.XunitException(
            $"'{word.Value}' was matched by the vocabulary and then belonged to no entry in it.");
    }

    private static Regex Vocabulary((string Pattern, DiagnosticSeverity States)[] words) =>
        new(@"\b(?:" + string.Join('|', words.Select(w => w.Pattern)) + @")\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static Regex BreakerPattern(IReadOnlyCollection<string> breakers) =>
        breakers.Count == 0
            ? new Regex("(?!)", RegexOptions.None)
            : new Regex(
                @"\b(?:" + string.Join('|', breakers) + @")\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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
    /// prose asks about, as a set rather than a count. They arrive by three
    /// routes, and only two are a widening away: a helper that takes the code as
    /// a parameter, and a severity computed by the dogfooded verification
    /// policy. The third is <c>TRULIC5006</c>/<c>TRULIC5007</c>, which are
    /// <c>RenameRefusal</c> records carrying no severity at all — no reader of
    /// <c>new Diagnostic(...)</c> can ever reach those two.</para>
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

    private static IReadOnlyList<(string? Code, DiagnosticSeverity Severity)> RaiseSites() =>
        _raiseSites ??= [.. ReadRaiseSites()];

    /// <summary>
    /// Read once per test process: building it parses every shipping <c>.cs</c>
    /// file, and the tree does not change under a run.
    /// </summary>
    private static IReadOnlyList<(string? Code, DiagnosticSeverity Severity)>? _raiseSites;

    private static IEnumerable<(string? Code, DiagnosticSeverity Severity)> ReadRaiseSites()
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
