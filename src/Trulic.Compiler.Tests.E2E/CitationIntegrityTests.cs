using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate for cite-do-not-restate (#813). AGENTS.md states a design rule in
/// one place. Every other surface cites that place instead of paraphrasing it.
///
/// <para><b>What the compiler already covers.</b> A <c>see cref</c> resolves at
/// build time, because <c>GenerateDocumentationFile</c> is on and this repo
/// treats a warning as an error. Move the target and the build breaks.</para>
///
/// <para><b>What it cannot cover.</b> A cref points one way along the reference
/// graph. Production code cannot cite a test, and AGENTS.md asks exactly that:
/// name the test that re-takes a measurement. Such a citation is plain comment
/// text, so nothing resolves it. The same holds for a probe directory.</para>
///
/// <para>This test closes those two gaps. It reads every comment-bearing file
/// in the tree — source, probe modules, workflows, project files and Markdown
/// alike — and collects each token naming a test type (outside a link to
/// another repository, see <see cref="ForeignLink"/>) and each <c>probes/</c>
/// path. It resolves them against what the projects actually compile and what
/// the corpus actually runs. Those two sets are narrower than the files it
/// reads, deliberately: see <see cref="CompiledFiles"/>.</para>
///
/// <para><b>The limit.</b> Every gate here resolves a POINTER. No gate here
/// finds an uncited paraphrase; see <see cref="Citation_LimitIsRecordedNotHidden"/>
/// for the evidence. <see cref="ProseSeverityClaimTests"/> reads a claim
/// instead, over one token class, and shares this file's corpus so the two
/// cannot disagree about which prose is ours.</para>
/// </summary>
[Collection(TreeMutatingCollection)]
public class CitationIntegrityTests
{
    /// <summary>
    /// The classes that read this repository's own working tree run one at a
    /// time. <see cref="AnUntrackedDocumentInTheCheckout_ReddensNeitherCitationGate"/>
    /// writes a Markdown file into that tree and removes it again, and
    /// <see cref="ProseSeverityClaimTests"/> walks the same tree and READS every
    /// Markdown file the walk yields. In parallel the two can make a file
    /// disappear between the walk and the read, which is a red result the code
    /// did not cause.
    /// </summary>
    internal const string TreeMutatingCollection = "the repository working tree";

    private static readonly Regex TestTypeCitation = new(@"\b([A-Z]\w*Tests)\b", RegexOptions.Compiled);
    private static readonly Regex DefaultItemExcludes = new(
        @"<DefaultItemExcludes>([^<]*)</DefaultItemExcludes>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CompileRemove = new(
        @"<Compile\s+Remove=""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ProbeCitation = new(@"\bprobes/([A-Za-z0-9][\w.-]*)", RegexOptions.Compiled);

    /// <summary>
    /// The floor under each extractor. A regex that silently stops matching
    /// turns this gate green while every citation goes unchecked, so each test
    /// asserts it still found roughly what the tree holds. The numbers are a
    /// floor, not a count, so ordinary growth never touches them.
    /// </summary>
    private const int LeastTestTypeCitations = 80;

    private const int LeastProbeCitations = 5;

    private const int LeastSectionCitations = 200;

    private static readonly Regex SectionCitation = new(@"§(\d+(?:\.\d+)*)", RegexOptions.Compiled);

    private static readonly Regex NumberedHeading = new(
        @"^#{1,6}\s+(\d+(?:\.\d+)*)\.?\s", RegexOptions.Compiled);

    /// <summary>
    /// A citation this repository does not own the numbering of. The C# spec
    /// and the like are cited by section too, and resolving those against our
    /// own headings would be a coincidence check.
    /// </summary>
    private static readonly Regex ForeignSpecification = new(
        @"(?:C#|CLR|ECMA|ISO|Unicode|SMT-LIB)\s+(?:spec(?:ification)?\s+)?§$",
        RegexOptions.Compiled);

    [Fact]
    public void EveryCitedTestTypeExists()
    {
        var declared = CitableTypeNames();
        var report = new StringBuilder();
        var cited = 0;

        foreach (var (path, line, text) in Comments())
        {
            foreach (var name in TestTypeCitations(text))
            {
                cited++;
                if (!declared.Contains(name))
                {
                    report.AppendLine(
                        $"{Show(path)}:{line} cites '{name}', which no type declares.");
                }
            }
        }

        Assert.True(
            cited >= LeastTestTypeCitations,
            $"Found only {cited} cited test types, below the floor of {LeastTestTypeCitations}. "
            + "The extractor stopped matching, so this gate proves nothing. Repair it before you lower the floor.");

        Assert.True(report.Length == 0, $"A cited test does not exist:\n{report}");
    }

    /// <summary>A link to another repository (an external URL other than this
    /// repository's, or an inline Markdown link to one, label included) cites
    /// none of our test types. The part of a URL after a parenthesis and a
    /// reference-style label stay checked (<see cref="TheUncoveredLinkForms_AreStillChecked"/>).</summary>
    private static readonly Regex ForeignLink = new(
        @"\[[^\]]*\]\(\s*<?" + ForeignUrl + @"[^)]*\)|" + ForeignUrl + @"[^\s)>\]]+",
        RegexOptions.Compiled);

    private const string ForeignUrl = @"https?://(?!(?i:(?:www\.)?github\.com/trulic/trulic)(?![\w.-]))";

    /// <summary>The test-type names <paramref name="text"/> cites outside a
    /// <see cref="ForeignLink"/>.</summary>
    internal static IEnumerable<string> TestTypeCitations(string text)
    {
        var foreign = ForeignLink.Matches(text);
        return TestTypeCitation.Matches(text)
            .Where(match => !foreign.Any(link =>
                match.Index >= link.Index && match.Index < link.Index + link.Length))
            .Select(match => match.Groups[1].Value);
    }

    [Fact]
    public void AForeignLink_CitesNoTestTypeAndBareProseStillDoes()
    {
        Assert.Empty(TestTypeCitations(
            "See [NoSuchThingTests.cs](https://github.com/example/repo/blob/0/NoSuchThingTests.cs)."));
        Assert.Empty(TestTypeCitations("See https://example.com/src/NoSuchThingTests/Case.cs for it."));
        Assert.Equal(
            ["NoSuchThingTests", "OtherTests"],
            TestTypeCitations(
                "NoSuchThingTests runs it; [OtherTests](docs/x.md) and "
                + "[a link](https://example.com/NoSuchThingTests) sit beside it."));
    }

    /// <summary>A link to this repository is ours, so a name in it is still
    /// checked.</summary>
    [Fact]
    public void ALinkToThisRepository_StillCitesATestType()
    {
        Assert.Equal(
            ["NoSuchThingTests", "NoSuchThingTests"],
            TestTypeCitations(
                "[NoSuchThingTests](https://github.com/trulic/trulic/blob/main/NoSuchThingTests.cs)"));
        Assert.Equal(
            ["NoSuchThingTests"],
            TestTypeCitations("See https://github.com/trulic/trulic/tree/main/src/NoSuchThingTests."));
    }

    /// <summary>GitHub reads the host, the owner and the repository without
    /// case, so any casing of this repository's URL is still checked.</summary>
    [Theory]
    [InlineData("https://GitHub.com/trulic/trulic/blob/main/NoSuchThingTests.cs")]
    [InlineData("https://github.com/Trulic/Trulic/blob/main/NoSuchThingTests.cs")]
    [InlineData("https://WWW.GITHUB.COM/TRULIC/TRULIC/tree/main/NoSuchThingTests")]
    public void ALinkToThisRepositoryInAnyCase_StillCitesATestType(string url)
    {
        Assert.Equal(["NoSuchThingTests"], TestTypeCitations($"See {url} for it."));
    }

    /// <summary>An inline link with an angle-bracket destination or a title
    /// is foreign as a whole, label included.</summary>
    [Theory]
    [InlineData("[NoSuchThingTests](<https://example.com/x>)")]
    [InlineData("[NoSuchThingTests](https://example.com/x \"title\")")]
    [InlineData("[NoSuchThingTests](<https://example.com/a b> 'title')")]
    public void AForeignLinkWithABracketOrATitle_CitesNoTestType(string link)
    {
        Assert.Empty(TestTypeCitations($"See {link}."));
    }

    [Fact]
    public void TheUncoveredLinkForms_AreStillChecked()
    {
        Assert.Equal(
            ["NoSuchThingTests"],
            TestTypeCitations("See https://example.com/a_(b)/NoSuchThingTests.cs."));
        Assert.Equal(
            ["NoSuchThingTests"],
            TestTypeCitations("[NoSuchThingTests][r]\n[r]: https://example.com/OtherTests.cs"));
    }

    [Fact]
    public void EveryCitedProbeExists()
    {
        // A probe is a DIRECTORY, because that is what ProbeCorpusTests runs.
        // A same-named FILE left behind by a deleted probe would otherwise keep
        // this green while nothing executes it.
        //
        // A path under probes/ that names a FILE is a different citation, and
        // asking the directories about it reports a correct line as rot:
        // probes/README.md and probes/probes-index.txt are each cited and each
        // exist. A citation carrying an extension is therefore resolved against
        // the files beside the probes. The extension is what separates the two
        // questions, and it is what holds the leftover-file hazard shut: a
        // deleted probe that leaves a same-named file behind still reddens,
        // because a probe name carries no extension and is still asked of the
        // directories. This replaces a Markdown-only exception, which was one
        // instance of the same rule.
        var probesDir = Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes");
        var probes = Directory
            .EnumerateDirectories(probesDir)
            .Select(entry => Path.GetFileName(entry) ?? string.Empty)
            .ToHashSet(StringComparer.Ordinal);

        var beside = Directory
            .EnumerateFiles(probesDir)
            .Select(entry => Path.GetFileName(entry) ?? string.Empty)
            .ToHashSet(StringComparer.Ordinal);

        var report = new StringBuilder();
        var cited = 0;

        foreach (var (path, line, text) in Comments())
        {
            foreach (Match match in ProbeCitation.Matches(text))
            {
                var name = match.Groups[1].Value.TrimEnd('.', ',', ';', ')');
                var end = match.Index + match.Length;

                // A glob names a family. A trailing hyphen at end of line is a
                // citation the author wrapped. Both are a prefix, and both rot
                // the same way: when no probe carries that prefix any more.
                var isGlob = end < text.Length && text[end] == '*';
                var isWrapped = end == text.Length && name.EndsWith('-');
                if (name.Length == 0)
                {
                    continue;
                }

                cited++;
                if (isGlob || isWrapped)
                {
                    if (!probes.Any(entry => entry.StartsWith(name, StringComparison.Ordinal)))
                    {
                        report.AppendLine(
                            $"{Show(path)}:{line} cites probe '{name}', which prefixes no probe.");
                    }
                }
                else if (Path.GetExtension(name).Length > 0 && !probes.Contains(name))
                {
                    if (!beside.Contains(name))
                    {
                        report.AppendLine(
                            $"{Show(path)}:{line} cites '{name}', which is no file beside the probes.");
                    }
                }
                else if (!probes.Contains(name))
                {
                    report.AppendLine($"{Show(path)}:{line} cites probe '{name}', which does not exist.");
                }
            }
        }

        Assert.True(
            cited >= LeastProbeCitations,
            $"Found only {cited} probe citations, below the floor of {LeastProbeCitations}. "
            + "The extractor stopped matching, so this gate proves nothing. Repair it, do not lower the floor.");

        Assert.True(report.Length == 0, $"A cited probe does not exist:\n{report}");
    }

    /// <summary>
    /// The third citation form a <c>cref</c> cannot reach: a reference SECTION.
    /// A section number is prose, so nothing resolves it, and a renumbered
    /// heading leaves every pointer at it silently wrong.
    ///
    /// <para>Each citation is resolved against ONE document — the one it
    /// belongs to — rather than against a union of every heading the repository
    /// declares. A union resolves <c>§3</c> from any Markdown that happens to
    /// number a third section, and this corpus is full of documents that number
    /// their own sections from one upward — so a rename of the reference's own
    /// §3 would leave every pointer at it green, resolved from somewhere else.
    /// Keeping the document in the lookup key is what makes the rename fail.
    /// (This sentence carried a count of the shadowed sections, and the count
    /// named a different set from the one the clause beside it named.)</para>
    ///
    /// <para>The owning document is the one named beside the citation
    /// ("language-reference §5.2", "the usage guide §15.1"); failing that, the
    /// Markdown file the citation sits in, when that file numbers its own
    /// sections; failing that, the language reference, which is what a bare
    /// <c>§</c> in code means. A citation attributed to a FOREIGN
    /// specification is skipped: we do not own that numbering, and checking it
    /// here would assert a coincidence.</para>
    /// </summary>
    [Fact]
    public void EveryCitedReferenceSection_NamesAHeading()
    {
        var documents = NumberedDocuments();
        var report = new StringBuilder();
        var cited = 0;

        foreach (var (path, line, text) in Comments())
        {
            foreach (Match match in SectionCitation.Matches(text))
            {
                if (ForeignSpecification.IsMatch(text[..match.Index] + "§"))
                {
                    continue;
                }

                cited++;
                var owner = OwningDocument(documents, path, text, match);
                if (!documents[owner].Contains(match.Groups[1].Value))
                {
                    report.AppendLine(
                        $"{Show(path)}:{line} cites §{match.Groups[1].Value}, which "
                        + $"{Show(owner)} does not declare.");
                }
            }
        }

        Assert.True(
            cited >= LeastSectionCitations,
            $"Found only {cited} section citations, below the floor of {LeastSectionCitations}. "
            + "The extractor stopped matching, so this gate proves nothing. Repair it, do not lower the floor.");

        Assert.True(report.Length == 0, $"A cited reference section does not exist:\n{report}");
    }

    /// <summary>
    /// The prose half reads the documents the repository HAS, so a document
    /// only the working directory holds reddens neither citation gate (#927).
    /// </summary>
    /// <remarks>
    /// The test writes a real file where this tooling puts its agent worktrees
    /// and where <c>.gitignore</c> already sends them. Both gates then run over
    /// the whole tree rather than over a stub, so the property holds for the
    /// reader the suite runs and not for a copy of it.
    /// <para>
    /// <b>This test proves the plant is rot before it plants it.</b> A file
    /// whose citations resolve leaves both gates green while they read it, and
    /// this test then passes for the wrong reason. So it asks first whether any
    /// type declares the name and whether any document declares the section, and
    /// each question fails loudly the day somebody answers yes.
    /// </para>
    /// <para>
    /// <b>The plant cannot reach the tests beside it.</b> Every reader of the
    /// citation SITES takes its file set from git, and git does not hold this
    /// file. <see cref="AllMarkdown"/> does find it, and the two gates over that
    /// walk are safe by their own shapes:
    /// <see cref="EveryMarkdownScope_HasFilesInIt"/> asks each kind for one
    /// file, which a further file cannot deny it, and
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>
    /// counts diagnostic-code mentions, of which the plant carries none. The
    /// class this test sits in shares a collection with that one, for the
    /// reason <see cref="TreeMutatingCollection"/> states.
    /// </para>
    /// <para>
    /// <b>What this does not pin.</b> The TARGETS stay outside git:
    /// <see cref="CitableTypeNames"/> reads <see cref="CompiledFiles"/>, which
    /// walks, so an untracked <c>.cs</c> under <c>src/</c> that declares the
    /// planted name reddens the first assertion here, and a stray copy answers a
    /// citation the repository cannot.
    /// </para>
    /// <para>
    /// <b>The trade this gate takes.</b> <see cref="TrackedMarkdown"/> reads
    /// git's index, and <see cref="TrackedCodeMentions"/> states that trade and
    /// its cost for the sibling question. This gate takes the same one.
    /// </para>
    /// </remarks>
    [Fact]
    public void AnUntrackedDocumentInTheCheckout_ReddensNeitherCitationGate()
    {
        const string PlantedType = "ZzUntrackedPlantTests";
        const string PlantedSection = "4242.4242";

        Assert.DoesNotContain(PlantedType, CitableTypeNames());
        Assert.DoesNotContain(PlantedSection, ReferenceSections());

        // Under .gitignore's own entry for the agent worktrees, so the plant is
        // untracked by the repository's rule rather than by this test's luck,
        // and git reports no change while it stands. The name is unique and the
        // removal takes only this directory, because the real worktrees beside
        // it belong to other agents.
        var worktrees = Path.Combine(GoldenFile.RepoRoot(), ".claude", "worktrees");
        var worktreesStood = Directory.Exists(worktrees);
        var planted = Directory.CreateDirectory(
            Path.Combine(worktrees, "citation-plant-" + Guid.NewGuid().ToString("n")));

        try
        {
            var document = Path.Combine(planted.FullName, "doc.md");
            File.WriteAllText(
                document,
                $"# A planted document\n\n{PlantedType} runs it, and it states the rule at "
                + $"§{PlantedSection}.\n");

            Assert.False(
                AuthoredMarkdown().Any(found => string.Equals(
                    Path.GetFullPath(found), Path.GetFullPath(document), StringComparison.Ordinal)),
                $"{Show(document)} is a file the repository does not track, and the prose half "
                + "read it. That population follows the working directory again, so a checkout "
                + "holding a nested clone reports rot nobody here can repair.");

            EveryCitedTestTypeExists();
            EveryCitedReferenceSection_NamesAHeading();
        }
        finally
        {
            planted.Delete(recursive: true);

            if (!worktreesStood)
            {
                // The read and the delete both race the agent tooling, which
                // writes into this directory, and a parallel run of this test
                // that also created it. A worktree that arrives makes the
                // directory somebody else's, and a parallel run may have
                // removed it already. Either outcome leaves the tree as this
                // test found it, so neither is a red this test should cause.
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(worktrees).Any())
                    {
                        Directory.Delete(worktrees);
                    }
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>
    /// The sections <c>docs/language-reference.md</c> declares. Exposed because
    /// a grid may carry a reference section as DATA rather than as prose, and
    /// one reader should answer "is that a real section?" for both.
    /// </summary>
    internal static HashSet<string> ReferenceSections() =>
        SectionsDeclaredBy(Path.Combine(GoldenFile.RepoRoot(), "docs", "language-reference.md"));

    /// <summary>
    /// One section's OWN prose in <c>docs/language-reference.md</c> — from its
    /// heading to the next heading of any level, so a subsection's text is not
    /// borrowed by its parent. Exposed so a citation carried as DATA can be
    /// checked for saying what the citing rule claims it says, which is the
    /// half a bare "does the section exist" check leaves open.
    /// </summary>
    internal static string ReferenceSectionProse(string section)
    {
        var lines = File.ReadAllLines(
            Path.Combine(GoldenFile.RepoRoot(), "docs", "language-reference.md"));

        var body = new StringBuilder();
        var inside = false;
        foreach (var line in lines)
        {
            var match = NumberedHeading.Match(line);
            if (match.Success)
            {
                if (inside)
                {
                    break;
                }

                inside = string.Equals(match.Groups[1].Value, section, StringComparison.Ordinal);
                continue;
            }

            if (inside)
            {
                body.AppendLine(line);
            }
        }

        return body.ToString();
    }

    /// <summary>
    /// The reference: what a bare <c>§</c> means where no document is named.
    /// </summary>
    private static string ReferencePath() =>
        Path.Combine(GoldenFile.RepoRoot(), "docs", "language-reference.md");

    /// <summary>
    /// Every Markdown document that numbers its own sections, each with the
    /// sections it declares. A <c>CHANGELOG</c> is excluded: its numbered
    /// headings are RELEASES, and admitting them would let a version number
    /// answer for a section.
    /// </summary>
    private static Dictionary<string, HashSet<string>> NumberedDocuments()
    {
        // The corpus comes from AuthoredMarkdown rather than from a walk written
        // out again here, and matching it to the citation SOURCE is a
        // correctness requirement of OwningDocument rather than tidiness.
        // Comments reads citations from BOTH halves and git bounds both, so
        // every file a citation can arrive from is one the repository has.
        // Owners came from a walk, which is bounded by nothing. A document the
        // walk finds and no citation can arrive from therefore never RESOLVES
        // one — it can only make a name ambiguous, because OwningDocument names
        // an owner only where exactly ONE document matches the name written
        // beside the citation. A second copy in the working directory drops the
        // resolution to the file the citation sits in, and every citation there
        // pointing at another document is reported as rot.
        var documents = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var path in AuthoredMarkdown()
                     .Where(p => !p.EndsWith("CHANGELOG.md", StringComparison.Ordinal)))
        {
            var sections = SectionsDeclaredBy(path);
            if (sections.Count > 0)
            {
                documents[path] = sections;
            }
        }

        documents.TryAdd(ReferencePath(), []);
        return documents;
    }

    /// <summary>
    /// How near a citation a document's name has to sit to be qualifying it.
    /// A name further off is prose about another document, not part of this
    /// pointer — a "see design-philosophy.md" trailing the sentence was
    /// capturing the citation before this window was applied.
    /// </summary>
    private const int NamedDocumentWindow = 40;

    /// <summary>
    /// The document one citation is against. Chosen from where the citation
    /// sits, never from whether the answer would resolve — a lookup that
    /// picked the document that happens to declare the section could not fail.
    /// </summary>
    private static string OwningDocument(
        Dictionary<string, HashSet<string>> documents, string path, string text, Match citation)
    {
        var start = Math.Max(0, citation.Index - NamedDocumentWindow);
        var end = Math.Min(text.Length, citation.Index + citation.Length + NamedDocumentWindow);
        var window = text[start..end];

        var named = documents.Keys
            .Where(d => DocumentName(d).IsMatch(window))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (named.Count == 1)
        {
            return named[0];
        }

        return documents.ContainsKey(path) ? path : ReferencePath();
    }

    /// <summary>
    /// A document's name as prose spells it: the file stem with either a hyphen
    /// or a space. Short stems are left out — a two-letter name matches inside
    /// ordinary words and would attribute citations at random.
    /// </summary>
    private static Regex DocumentName(string path) =>
        _documentNames.TryGetValue(path, out var cached)
            ? cached
            : _documentNames[path] = BuildDocumentName(path);

    private static readonly Dictionary<string, Regex> _documentNames = new(StringComparer.Ordinal);

    private static Regex BuildDocumentName(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        return stem.Length < ShortestDocumentName
            ? NeverMatches
            : new Regex(Regex.Escape(stem).Replace("-", "[- ]", StringComparison.Ordinal),
                RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }

    private const int ShortestDocumentName = 8;

    private static readonly Regex NeverMatches = new(@"(?!)", RegexOptions.Compiled);

    private static HashSet<string> SectionsDeclaredBy(string path)
    {
        var sections = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path))
        {
            var match = NumberedHeading.Match(line);
            if (match.Success)
            {
                sections.Add(match.Groups[1].Value);
            }
        }

        return sections;
    }

    /// <summary>
    /// Why a paraphrase detector is declined, computed rather than asserted.
    /// #813 reports one rule restated across three surfaces whose wordings
    /// share no phrase beyond the subject noun. A lexical rule wide enough to
    /// join them fires on ordinary prose.
    ///
    /// <para>It counts C# comment lines carrying that vocabulary, which is the
    /// corpus #813's figure named. The bound is a COARSE FLOOR and not evidence
    /// for any particular figure — dividing by a literal three would have been
    /// the same floor wearing a ratio. It fires only if the corpus collapses,
    /// at which point the question is worth re-opening. The number a reader
    /// wants is in the message, recomputed every run.</para>
    ///
    /// <para>It guards nothing else. Reading it as a health check on the
    /// extractors would be the aggregate-vacuity error this repository has
    /// already made once. The floor that guards each extractor lives inside
    /// that extractor's own test.</para>
    /// </summary>
    [Fact]
    public void Citation_LimitIsRecordedNotHidden()
    {
        string[] genericVocabulary = ["refuse", "surface", "member"];

        var commentLines = CommentsInSource()
            .Where(c => Path.GetExtension(c.Path) == ".cs")
            .Select(c => c.Text)
            .Where(t => t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 5)
            .Count(t => genericVocabulary.Any(word =>
                t.Contains(word, StringComparison.OrdinalIgnoreCase)));

        Assert.True(
            commentLines >= 500,
            $"A detector on this vocabulary would triage {commentLines} comment lines to reach "
            + "the three restatements #813 found. That is the reason a paraphrase gate is "
            + "declined. If this floor has fired, the corpus shrank enough to re-open it.");
    }

    /// <summary>
    /// The pin under <see cref="CompiledFiles"/>. Every exclusion route this
    /// repository uses gets a row, because a route nobody pins is a route that
    /// can be dropped while this stays green.
    /// </summary>
    [Fact]
    public void CompiledSet_HonoursEachProjectsExclusions()
    {
        var compiled = CompiledFiles().ToHashSet(StringComparer.Ordinal);
        var citable = CitableTypeNames();

        // Route 1: Compile Remove, forward-slash glob. These names are declared
        // in generated snapshots that no assembly runs.
        foreach (var excluded in new[] { "DoubleTests", "IncrementTests", "SafeRootTests" })
        {
            Assert.False(
                citable.Contains(excluded),
                $"'{excluded}' is declared only where its project removes it from compilation, "
                + "so nothing runs it and no citation to it can be honest.");
        }

        // Route 2: Compile Remove, BACKSLASH glob. This directory declares no
        // test-shaped name, so only a file check exercises the separator
        // normalisation — without this row, dropping it stays green.
        AssertNotCompiled(compiled, "src/Trulic.Compiler.Tests.E2E/AliasChainGoldens/foreign-terminal.cs");

        // Route 3: DefaultItemExcludes, which removes whole subtrees before the
        // default globs run. No file pins this: each excluded subtree holds its
        // own project, which legitimately compiles what the parent drops. So
        // the pin is on the READING of the property.
        var subtreeExcluder = Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Testing.Tests", "Trulic.Testing.Tests.csproj");
        var patterns = CompileExclusions(subtreeExcluder);

        foreach (var dropped in new[] { "Adopter/X.cs", "Dogfood/X.cs", "Child/X.cs" })
        {
            Assert.True(
                patterns.Any(pattern => pattern.IsMatch(dropped)),
                $"'{dropped}' is inside a DefaultItemExcludes subtree, and the derivation no "
                + "longer matches it. That property has stopped being read.");
        }

        // The same derivation must still admit what IS compiled.
        Assert.Contains("CitationIntegrityTests", citable);
    }

    private static void AssertNotCompiled(HashSet<string> compiled, string relative)
    {
        var path = Path.Combine(GoldenFile.RepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"the pin names '{relative}', which no longer exists");
        Assert.False(
            compiled.Contains(path),
            $"'{relative}' is excluded from compilation by its project, but the derivation "
            + "counted it. An exclusion route has stopped being read.");
    }

    private static string Show(string path) =>
        Path.GetRelativePath(GoldenFile.RepoRoot(), path).Replace('\\', '/');

    /// <summary>
    /// "What types exist to be cited?" — the files the projects actually
    /// compile, so a type nothing builds cannot satisfy a citation.
    ///
    /// <para>Derived from each project's own exclusions rather than from a list
    /// here. A directory of generated snapshots declares test-shaped type names
    /// that no assembly runs, and a plain glob would let a citation to one of
    /// those pass. The next subtree someone excludes is picked up with no edit
    /// to this file, by either route.</para>
    ///
    /// <para>Both exclusion routes are read: <c>Compile Remove</c> and
    /// <c>DefaultItemExcludes</c>. <see cref="CompiledSet_HonoursEachProjectsExclusions"/>
    /// pins one of each, so dropping either route turns it red.</para>
    ///
    /// <para>Exposed because <see cref="EnumAxisSurface"/> asks the same
    /// question of one project's share of the same files. Two derivations of
    /// "which source does this repository compile" would answer differently the
    /// day an exclusion route moved, and the narrower one would go quiet.</para>
    /// </summary>
    internal static IEnumerable<string> CompiledFiles()
    {
        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(GoldenFile.RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var directory = Path.GetDirectoryName(project)!;
            var removals = CompileExclusions(project);

            foreach (var path in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildArtifact(path))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                if (!removals.Any(pattern => pattern.IsMatch(relative)))
                {
                    yield return path;
                }
            }
        }
    }

    /// <summary>
    /// The files a project takes out of a compilation. A generated snapshot is
    /// not an authored surface: nobody maintains its text, and a name inside it
    /// is emitted rather than cited. So it supplies no citable type, and it is
    /// not read as a citation site either. One derivation answers both.
    /// </summary>
    private static HashSet<string> ExcludedFromCompilation()
    {
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(GoldenFile.RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var directory = Path.GetDirectoryName(project)!;
            var removals = CompileExclusions(project);
            if (removals.Count == 0)
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                if (removals.Any(pattern => pattern.IsMatch(relative)))
                {
                    excluded.Add(path);
                }
            }
        }

        return excluded;
    }

    /// <summary>
    /// Every way this repository takes a source file out of a compilation.
    /// <c>Compile Remove</c> drops named files. <c>DefaultItemExcludes</c>
    /// drops whole subtrees before the default globs ever see them, which is
    /// how the fixture projects under a test project are kept out. Reading one
    /// and not the other lets a type nothing compiles satisfy a citation.
    /// </summary>
    private static List<Regex> CompileExclusions(string project)
    {
        var text = File.ReadAllText(project);
        var globs = CompileRemove.Matches(text).Select(m => m.Groups[1].Value).ToList();

        foreach (Match match in DefaultItemExcludes.Matches(text))
        {
            // The property is a semicolon list and carries inherited values
            // through $(DefaultItemExcludes); only the literal globs matter.
            globs.AddRange(match.Groups[1].Value
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length > 0 && !part.StartsWith("$(", StringComparison.Ordinal)));
        }

        var patterns = new List<Regex>();
        foreach (var raw in globs)
        {
            var glob = raw.Replace('\\', '/');
            var expression = "^" + Regex.Escape(glob)
                .Replace(@"\*\*/", "(.*/)?")
                .Replace(@"\*\*", ".*")
                .Replace(@"\*", "[^/]*")
                .Replace(@"\?", "[^/]") + "$";
            patterns.Add(new Regex(
                expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }

        return patterns;
    }

    /// <summary>
    /// "Where do citations live?" — every comment-bearing file in the tree,
    /// which is a wider set than the compiled one. A citation is prose, and
    /// prose is not confined to the projects: a probe module, a workflow and a
    /// project file each carry one.
    ///
    /// <para>Derived from the repository root for the same reason the Markdown
    /// side is. Rooting this at <c>src/</c> was an allow-list wearing a glob,
    /// and it omitted a probe whose citation had already rotted.</para>
    /// </summary>
    private static IEnumerable<string> CommentBearingFiles()
    {
        var generated = ExcludedFromCompilation();

        foreach (var path in TrackedFiles())
        {
            if (IsBuildArtifact(path) || generated.Contains(path) || !InScope(path))
            {
                continue;
            }

            // Markdown is the OTHER half's corpus and LinesInMarkdown reads it.
            // This is a routing decision between two halves that both take their
            // file set from git, not a narrowing: every tracked file reaches one
            // of them.
            if (Path.GetExtension(path) != ".md")
            {
                yield return path;
            }
        }
    }

    /// <summary>
    /// Every path the repository TRACKS, asked of git.
    /// </summary>
    /// <remarks>
    /// <b>The file set is taken from a party this gate cannot narrow.</b> It was a walk of the
    /// tree filtered through a list of seven extensions this class wrote down, and nothing
    /// answered which extensions carry a comment. A citation that rotted in a file outside that
    /// list could not redden anything — <c>.gitattributes</c> and
    /// <c>src/Trulic.Verification/Purity/BannedSymbols.txt</c> each carry a citation that list
    /// could not reach. #870 made the same move for the Markdown half; this is the source half,
    /// and the extension list is gone rather than lengthened.
    /// <para>
    /// Built here rather than in a helper shared with <see cref="TrackedMarkdown"/>, for the
    /// reason stated there: one shared invoker is one place to add an argument that narrows both
    /// questions at once.
    /// </para>
    /// <para>
    /// Without git this fails rather than falling back to a walk. A fallback would answer the
    /// question an extension list answers, which is the defect.
    /// </para>
    /// </remarks>
    internal static IReadOnlySet<string> TrackedFiles()
    {
        if (_trackedFiles is not null)
        {
            return _trackedFiles;
        }

        var invocation = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        invocation.ArgumentList.Add("-C");
        invocation.ArgumentList.Add(GoldenFile.RepoRoot());
        invocation.ArgumentList.Add("ls-files");
        invocation.ArgumentList.Add("-z");
        PinRepository(invocation.Environment);

        Process started;
        try
        {
            started = Process.Start(invocation)
                ?? throw new InvalidOperationException("no process was started");
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception
                                            or InvalidOperationException
                                            or PlatformNotSupportedException)
        {
            throw new Xunit.Sdk.XunitException(
                NoGit("ls-files", $"could not be run: {failure.Message}"));
        }

        return _trackedFiles = Drain(started, "ls-files")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(relative => Path.GetFullPath(Path.Combine(GoldenFile.RepoRoot(), relative)))
            .Where(File.Exists)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static IReadOnlySet<string>? _trackedFiles;

    private static bool IsBuildArtifact(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.Ordinal)
            || normalized.Contains("/obj/", StringComparison.Ordinal)
            || normalized.EndsWith(".g.cs", StringComparison.Ordinal);
    }

    /// <summary>
    /// Prose lives in a C# comment and in Markdown alike, and #813 is about a
    /// rule restated across both. AGENTS.md cites this test by name, so that
    /// citation is checked here too.
    /// </summary>
    private static IEnumerable<(string Path, int Line, string Text)> Comments() =>
        CommentsInSource().Concat(LinesInMarkdown());

    /// <summary>
    /// Every Markdown file this repository AUTHORS: a file the repository
    /// TRACKS, scoped by <see cref="InScope"/>. What the citation gate reads as
    /// prose.
    /// </summary>
    /// <remarks>
    /// <b>Membership is git's, and the walk only finds candidates.</b> A walk
    /// alone answers "what is on this disk", which is not the same question: a
    /// nested checkout, a stray copy, an editor's backup are all prose to a walk
    /// and none of them is prose this repository has. Such a file reddened this
    /// gate for citations nobody here can repair.
    /// <para>
    /// <see cref="TestingDocuments.All"/> and
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>
    /// each resolve that same question against <see cref="TrackedMarkdown"/>.
    /// This is their move, in the reader that had not taken it.
    /// </para>
    /// <para>
    /// <b>Before adding a narrowing here, the question is not how many callers
    /// this method has.</b> It is whether the narrowing can reach the census
    /// that stops a prose gate moving both sides of itself at once. That census
    /// compares <see cref="AllMarkdown"/> with <see cref="TrackedCodeMentions"/>:
    /// neither of those IS this method, and neither CALLS it, so nothing added
    /// here lands on either of its sides. A <c>.Where</c> in
    /// <see cref="AllMarkdown"/> does land on one, which is what reddens it.
    /// </para>
    /// <para>
    /// That test is written as a relation rather than as a caller count on
    /// purpose. This paragraph carried counts once — "one caller" for this
    /// method, "no caller here" for that walk — and both were wrong, in the two
    /// ways a count goes wrong. The next commit in the same push gave this
    /// method a second caller. The other count was already false in the commit
    /// that wrote it, because the walk was called in this class at the time.
    /// A number in a comment cannot fail, and a false premise that a reader
    /// checks before narrowing something is worse than no premise at all. What
    /// makes a number in a comment dangerous is a LIVE referent: one about
    /// something deleted cannot drift, and callers are not deleted.
    /// </para>
    /// </remarks>
    internal static IEnumerable<string> AuthoredMarkdown()
    {
        var tracked = TrackedMarkdown();

        return Directory
            .EnumerateFiles(GoldenFile.RepoRoot(), "*.md", SearchOption.AllDirectories)
            .Where(path => tracked.Contains(Path.GetFullPath(path)))
            .Where(InScope);
    }

    /// <summary>
    /// Every Markdown file the working directory holds, filtered by nothing.
    /// What a prose gate WALKS.
    ///
    /// <para>This side is editable, and that is the point: a narrowing added
    /// here has to be visible to something, and the something is
    /// <see cref="TrackedCodeMentions"/>. The two are compared by
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>,
    /// so a <c>.Where</c> in this method reddens that sum rather than moving
    /// both of its sides at once.</para>
    /// </summary>
    internal static IEnumerable<string> AllMarkdown() =>
        Directory.EnumerateFiles(GoldenFile.RepoRoot(), "*.md", SearchOption.AllDirectories);

    /// <summary>
    /// Every Markdown path the repository TRACKS, asked of git. What decides
    /// whether a file the walk found is prose the repository has.
    ///
    /// <para>This is one of TWO git questions, and they are deliberately not the
    /// same question. This one yields PATHS and feeds only the classifier;
    /// <see cref="TrackedCodeMentions"/> yields a COUNT and feeds only the
    /// census denominator. Narrowing ONE of them moves one side of that sum and
    /// reddens it, which is what handing the two sides different questions
    /// buys. Three things are still common to both, and
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>
    /// states what each reaches.</para>
    ///
    /// <para>What this settles and what it does not. It puts the population
    /// outside this assembly's own walks: an edit to <see cref="AllMarkdown"/>,
    /// to <see cref="InScope"/> or to <see cref="ScopeOf"/> cannot reach it. It
    /// does not put the population outside this METHOD — a pathspec added here
    /// narrows what the classifier treats as tracked, and the census is what
    /// catches that, not this sentence.</para>
    ///
    /// <para>It is independent of build state, which a filesystem walk is not:
    /// <c>bin/</c> carries copies of fixture Markdown. A copy is untracked, so
    /// it is <see cref="ProseSeverityClaimTests.Decline.Untracked"/> and never
    /// part of the census. The same rule makes a stray file anywhere in this
    /// tree somebody's measurement error rather than a silent shift in what
    /// these gates cover.</para>
    ///
    /// <para>Without git this fails rather than falling back to a walk. A
    /// fallback would be the gate choosing its own denominator again.</para>
    /// </summary>
    internal static IReadOnlySet<string> TrackedMarkdown()
    {
        if (_trackedMarkdown is not null)
        {
            return _trackedMarkdown;
        }

        // Built here rather than in a helper the other question also calls. One
        // shared invoker is one place to add an argument that reaches both, and
        // the census's value is that narrowing one question leaves the other
        // standing. The duplication below is the property.
        var invocation = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        invocation.ArgumentList.Add("-C");
        invocation.ArgumentList.Add(GoldenFile.RepoRoot());
        invocation.ArgumentList.Add("ls-files");
        invocation.ArgumentList.Add("-z");
        invocation.ArgumentList.Add("--");
        invocation.ArgumentList.Add("*.md");
        PinRepository(invocation.Environment);

        Process started;
        try
        {
            started = Process.Start(invocation)
                ?? throw new InvalidOperationException("no process was started");
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception
                                            or InvalidOperationException
                                            or PlatformNotSupportedException)
        {
            throw new Xunit.Sdk.XunitException(
                NoGit("ls-files", $"could not be run: {failure.Message}"));
        }

        return _trackedMarkdown = Drain(started, "ls-files")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(relative => Path.GetFullPath(Path.Combine(GoldenFile.RepoRoot(), relative)))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static IReadOnlySet<string>? _trackedMarkdown;

    /// <summary>
    /// How many <c>TRULICNNNN</c> occurrences the tracked Markdown holds, per
    /// path, COUNTED BY GIT over its own index.
    ///
    /// <para>The census denominator, and a count rather than a file list. A
    /// denominator handed to the classifier as a list is a denominator the
    /// classifier can narrow: both sides then move together and the census
    /// cannot see it. This method yields no paths — those come from
    /// <see cref="TrackedMarkdown"/>.</para>
    ///
    /// <para>What that separation buys. Each accessor owns its own
    /// <c>ProcessStartInfo</c>, its own subcommand and its own pathspec, so a
    /// pathspec written at one does not reach the other. Three things are still
    /// common to both — <c>GoldenFile.RepoRoot()</c>, which supplies the
    /// <c>-C</c> argument; <see cref="PinRepository"/>; and
    /// <see cref="Drain"/> — and
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>
    /// states what each of them reaches, with the figures.</para>
    ///
    /// <para><c>--cached</c> reads the INDEX, so a tracked file deleted from the
    /// working tree still counts and the census reports the shortfall. The cost
    /// is real: an UNCOMMITTED Markdown edit that adds or removes a code mention
    /// makes the index and the working tree disagree, and the census reddens
    /// until it is committed or stashed. That is the likeliest way this gate
    /// fails, so
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>
    /// names it first. The census measures the repository, not the desk.</para>
    ///
    /// <para><c>-o</c> prints one line per OCCURRENCE rather than per matching
    /// line, so a sentence naming two codes contributes two. It is load-bearing:
    /// without it git counts matching lines and undercounts this tree.</para>
    /// </summary>
    internal static IReadOnlyDictionary<string, int> TrackedCodeMentions()
    {
        if (_trackedCodeMentions is not null)
        {
            return _trackedCodeMentions;
        }

        // Built here, not in a shared helper. See TrackedMarkdown.
        var invocation = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        invocation.ArgumentList.Add("-C");
        invocation.ArgumentList.Add(GoldenFile.RepoRoot());
        invocation.ArgumentList.Add("grep");
        invocation.ArgumentList.Add("--cached");
        invocation.ArgumentList.Add("-o");
        // Without --text git prints `Binary file … matches` for a path it judges
        // binary — one line, no path separator, and every occurrence in that file
        // absent from the count. --text makes it count them; the assertion below
        // is the backstop if some other line shape ever reaches the parse.
        invocation.ArgumentList.Add("--text");
        invocation.ArgumentList.Add("-e");
        invocation.ArgumentList.Add(@"TRULIC[0-9]\{4\}");
        invocation.ArgumentList.Add("--");
        invocation.ArgumentList.Add("*.md");
        PinRepository(invocation.Environment);

        Process started;
        try
        {
            started = Process.Start(invocation)
                ?? throw new InvalidOperationException("no process was started");
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception
                                            or InvalidOperationException
                                            or PlatformNotSupportedException)
        {
            throw new Xunit.Sdk.XunitException(
                NoGit("grep", $"could not be run: {failure.Message}"));
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var unattributed = new List<string>();

        foreach (var line in Drain(started, "grep")
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.LastIndexOf(':');
            if (separator <= 0)
            {
                unattributed.Add(line);
                continue;
            }

            var path = Path.GetFullPath(Path.Combine(GoldenFile.RepoRoot(), line[..separator]));
            counts[path] = counts.TryGetValue(path, out var seen) ? seen + 1 : 1;
        }

        // A line this parse cannot attribute is a mention absent from the
        // denominator, and a silent drop in the reading of git's own output is
        // the defect these gates exist to name. `Binary file … matches` is the
        // shape that reaches here.
        Assert.True(
            unattributed.Count == 0,
            $"`git grep` returned {unattributed.Count} line(s) this parse cannot attribute to a "
            + "path, so their mentions are missing from the census denominator:\n  "
            + string.Join("\n  ", unattributed));

        Assert.NotEmpty(counts);
        return _trackedCodeMentions = counts;
    }

    private static IReadOnlyDictionary<string, int>? _trackedCodeMentions;

    /// <summary>
    /// The repository these questions are about, fixed against the environment
    /// they inherit. The five variables do not behave alike, and only the first
    /// two are the reason this method exists: each is annotated with what an
    /// inherited — or assigned — value does.
    ///
    /// <para>Removing them is not a guarantee about this method. Both questions
    /// call it, so a statement here that SETS one of the silent two reaches
    /// both, exactly as an inherited one would. It cannot reach the arguments,
    /// because it never sees an invocation — a claim about this helper only.
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>
    /// states what the three shared things reach and what bounds them.</para>
    /// </summary>
    private static void PinRepository(IDictionary<string, string?> environment)
    {
        // Silent: git answers from another index, both sides move together, and
        // the census re-balances at the smaller population.
        environment.Remove("GIT_INDEX_FILE");
        environment.Remove("GIT_DIR");

        // Not silent, and removed for uniformity rather than for safety. This
        // one moves neither side; the two below make git exit non-zero, which
        // the census reports as a decline rather than absorbing.
        environment.Remove("GIT_WORK_TREE");
        environment.Remove("GIT_COMMON_DIR");
        environment.Remove("GIT_OBJECT_DIRECTORY");
    }

    /// <summary>
    /// Read one git process that is ALREADY RUNNING.
    ///
    /// <para>An argument added to <paramref name="git"/>'s start info here
    /// compiles and does nothing: the question has been asked, so the mutation
    /// never reaches git and the census is unmoved. The ANSWER is the reach that
    /// is real — a statement filtering the output before returning it narrows
    /// both questions, and does so silently.
    /// <see cref="ProseSeverityClaimTests.EveryCodeMentionInTheTree_IsClassified"/>
    /// states that alongside the other two shared things.</para>
    /// </summary>
    private static string Drain(Process git, string question)
    {
        using (git)
        {
            // Both pipes are read concurrently: draining one to the end while
            // the other fills its buffer deadlocks.
            var stdout = git.StandardOutput.ReadToEndAsync();
            var stderr = git.StandardError.ReadToEndAsync();
            git.WaitForExit();

            var output = stdout.GetAwaiter().GetResult();
            var diagnostics = stderr.GetAwaiter().GetResult();

            Assert.True(
                git.ExitCode == 0,
                NoGit(question, $"exited {git.ExitCode}: {diagnostics.Trim()}"));

            return output;
        }
    }

    private static string NoGit(string question, string outcome) =>
        $"`git {question}` {outcome}. The prose gates take their population from what the "
        + "repository tracks, so that no edit inside their own walks can move it. Without git "
        + "there is no such population and they cannot say what they cover.";

    /// <summary>
    /// Every comment line in the non-Markdown surfaces — C# comment trivia, and
    /// every line of a <c>.trulic</c> module or project file. Exposed because
    /// <see cref="ProseSeverityClaimTests"/> records the size of that corpus as
    /// the largest thing it does not read.
    /// </summary>
    internal static IEnumerable<(string Path, int Line, string Text)> AuthoredCommentLines() =>
        CommentsInSource();

    /// <summary>
    /// Which kind one Markdown file is. Ordered, and the order is the
    /// definition: a dated record inside a test project is a dated record.
    /// Total by construction — every file gets a value, so a new kind is a new
    /// enum member and never a silent omission.
    /// </summary>
    [AxisWithNoOwner(
        "these are the kinds this gate sorts a Markdown file into, and nothing outside it names "
        + "them: `derived`, `dated record` and `fixture` are judgements about what prose is worth "
        + "repairing, not properties any tool reports. The set is total by construction — ScopeOf "
        + "returns one for every file — so what can go wrong is a kind that empties rather than a "
        + "file that lands nowhere, and EveryMarkdownScope_HasFilesInIt is that check")]
    internal enum MarkdownScope
    {
        Derived,
        DatedRecord,
        Fixture,
        Authored,
    }

    internal static MarkdownScope ScopeOf(string path) =>
        IsDerivedOrVendored(path) ? MarkdownScope.Derived
        : IsDatedRecord(path) ? MarkdownScope.DatedRecord
        : InsideATestProject(path) ? MarkdownScope.Fixture
        : MarkdownScope.Authored;

    /// <summary>
    /// No scope has quietly emptied. A kind nothing lands in is a rule that has
    /// stopped firing, and its population then moves with nothing reporting it.
    /// Derived from the enum, so a new kind is checked without an edit here.
    /// </summary>
    [Fact]
    public void EveryMarkdownScope_HasFilesInIt()
    {
        var byScope = AllMarkdown().ToLookup(ScopeOf);

        foreach (var scope in Enum.GetValues<MarkdownScope>())
        {
            Assert.True(
                byScope[scope].Any(),
                $"no Markdown file is classified {scope}, so that kind reads nothing and the "
                + "population it names has silently emptied.");
        }
    }

    private static IEnumerable<(string Path, int Line, string Text)> NumberedLines(string path)
    {
        var lines = File.ReadAllText(path).Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            yield return (path, i + 1, lines[i]);
        }
    }

    private static IEnumerable<(string Path, int Line, string Text)> LinesInMarkdown()
    {
        foreach (var path in AuthoredMarkdown())
        {
            foreach (var line in NumberedLines(path))
            {
                yield return line;
            }
        }
    }

    /// <summary>
    /// Derived from the whole tree, never an allow-list of directories: a
    /// listed set silently omits the next Markdown file someone adds, and
    /// <c>probes/README.md</c> was already outside one.
    ///
    /// <para>Three kinds drop out, for three different reasons. Derived or
    /// vendored trees are not ours to repair. A dated record is not wrong to
    /// name a thing that has gone, so it gets the same excuse. And a Markdown
    /// file inside a test project is a FIXTURE — the two here are emitter
    /// goldens regenerated under <c>UPDATE_GOLDENS</c>, which is the same
    /// machine-rendered category as <c>/docs/generated/</c>. That last one is
    /// Markdown-only: a test project's C# comments are authored prose and stay
    /// in the citation corpus.</para>
    /// </summary>
    private static bool InScope(string path) =>
        Path.GetExtension(path) == ".md"
            ? ScopeOf(path) == MarkdownScope.Authored
            : !IsDerivedOrVendored(path) && !IsDatedRecord(path) && !IsCapturedRunData(path);

    /// <summary>
    /// A ledger, TRX or hash list that a run captured under <c>artifacts/</c>. It
    /// names the tests of the tree it measured, so it is a dated record. The
    /// Markdown reports beside it stay in their own scope.
    /// </summary>
    private static bool IsCapturedRunData(string path) =>
        Path.GetRelativePath(GoldenFile.RepoRoot(), path).Replace('\\', '/')
            .StartsWith("artifacts/", StringComparison.Ordinal);

    /// <summary>
    /// Build output, an installed package, machine-rendered docs. Not ours to
    /// repair, so not ours to check.
    /// </summary>
    private static bool IsDerivedOrVendored(string path)
    {
        var normalized = path.Replace('\\', '/');

        string[] derivedOrVendored =
        [
            "/bin/", "/obj/", "/node_modules/", "/docs/generated/", "/.git/",
        ];

        return derivedOrVendored.Any(
            marker => normalized.Contains(marker, StringComparison.Ordinal));
    }

    /// <summary>
    /// A record of what was true on one day: an ADR, and any CHANGELOG. "We
    /// deleted X" stays correct after X goes, so a dated record gets an excuse a
    /// live design surface does not. Matching the SUFFIX rather than the whole
    /// filename is load-bearing — this repository keeps five per-schema records
    /// named <c>&lt;schema&gt;.CHANGELOG.md</c>, which an exact-name rule does not
    /// reach.
    /// </summary>
    private static bool IsDatedRecord(string path)
    {
        var normalized = path.Replace('\\', '/');

        return normalized.Contains("/docs/adr/", StringComparison.Ordinal)
            || Path.GetFileName(normalized).EndsWith("CHANGELOG.md", StringComparison.Ordinal);
    }

    /// <summary>
    /// The directories a project marks <c>IsTestProject</c>. Read from each
    /// project file rather than from a name pattern, so a new test project — and
    /// a fixture project nested inside one — is covered with no edit here.
    /// Exposed because <see cref="ProseSeverityClaimTests"/> asks the same
    /// question of the C# side.
    /// </summary>
    internal static IReadOnlyList<string> TestProjectTrees() =>
        _testProjectTrees ??= Directory
            .EnumerateFiles(Path.Combine(GoldenFile.RepoRoot(), "src"), "*.csproj",
                SearchOption.AllDirectories)
            .Where(project => TestProjectMarker.IsMatch(File.ReadAllText(project)))
            .Select(project => Path.GetDirectoryName(project)! + Path.DirectorySeparatorChar)
            .ToList();

    private static IReadOnlyList<string>? _testProjectTrees;

    /// <summary>
    /// How a project declares itself a test project, read WIDER than MSBuild
    /// reads it and deliberately so.
    ///
    /// <para>MSBuild does not trim a property value, so a spaced element is not
    /// <c>true</c> to a condition comparing against it, and this pattern still
    /// treats it as one. No test here re-takes MSBuild's behaviour, so read that
    /// as the reason for the tolerance rather than as a fact this suite holds;
    /// what IS re-taken is the consequence, by the two populations named
    /// below.</para>
    ///
    /// <para>That direction is the safe one here, on both sides it touches.
    /// On the DECLARED side, matching wider means a project leaves the
    /// shipping-source walk, so at worst a real raise site goes unread and a
    /// prose claim about it lands in
    /// <see cref="ProseSeverityClaimTests.Decline.NoDeclaredSeverity"/>, which
    /// is counted and pinned as a set. On the CLAIM side it also decides which
    /// Markdown is a <see cref="ProseSeverityClaimTests.Decline.Fixture"/>:
    /// matching wider moves a file out of the read corpus, which is a migration
    /// between two members rather than a drop — so the census total is unchanged
    /// and <see cref="ProseSeverityClaimTests.Floor"/> is what notices, with
    /// <see cref="EveryMarkdownScope_HasFilesInIt"/> noticing a scope emptying
    /// altogether. Matching narrower
    /// would admit a test project's fabricated diagnostics into the severity
    /// map — one side of the gate — and nothing would report it. A tolerance
    /// that fails toward the counted populations is worth more than one that
    /// mirrors MSBuild exactly.</para>
    /// </summary>
    private static readonly Regex TestProjectMarker = new(
        @"<IsTestProject>\s*true\s*</IsTestProject>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool InsideATestProject(string path) =>
        !InsideTheProbeCorpus(path)
        && TestProjectTrees().Any(tree => path.StartsWith(tree, StringComparison.Ordinal));

    /// <summary>
    /// The probe corpus lives inside the E2E test project, but its Markdown is
    /// authored prose about captured defects, not a regenerated golden. It
    /// stays in the authored scope.
    /// </summary>
    private static bool InsideTheProbeCorpus(string path) =>
        path.Replace('\\', '/').Contains(
            "/src/Trulic.Compiler.Tests.E2E/probes/", StringComparison.Ordinal);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        (string Path, long Ticks, long Length), (string[] Types, (int Line, string Text)[] Comments)>
        ParsedCSharpCache = new();

    private static (string[] Types, (int Line, string Text)[] Comments) ParseCSharpFile(string path)
    {
        var info = new FileInfo(path);
        var key = (info.FullName, info.LastWriteTimeUtc.Ticks, info.Length);
        return ParsedCSharpCache.GetOrAdd(key, static k =>
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(k.Path)).GetRoot();
            var types = root.DescendantNodes()
                .OfType<BaseTypeDeclarationSyntax>()
                .Select(node => node.Identifier.ValueText)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var comments = new List<(int Line, string Text)>();
            foreach (var trivia in root.DescendantTrivia())
            {
                if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                    && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                    && !trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                    && !trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                {
                    continue;
                }

                var first = trivia.GetLocation().GetLineSpan().StartLinePosition.Line;
                var lines = trivia.ToFullString().Replace("\r\n", "\n").Split('\n');
                for (var offset = 0; offset < lines.Length; offset++)
                {
                    comments.Add((first + offset + 1, lines[offset]));
                }
            }
            return (types, comments.ToArray());
        });
    }

    /// <summary>
    /// Every type name a compiled file declares, read from the syntax tree
    /// rather than from raw text. A regex over file text counts a name inside a
    /// comment or a string literal, so a citation could satisfy itself.
    /// </summary>
    private static HashSet<string> CitableTypeNames()
    {
        var files = CompiledFiles().ToArray();
        var perFile = new string[files.Length][];
        Parallel.For(0, files.Length, i => perFile[i] = ParseCSharpFile(files[i]).Types);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var types in perFile)
            foreach (var name in types)
                declared.Add(name);
        return declared;
    }

    private static IEnumerable<(string Path, int Line, string Text)> CommentsInSource()
    {
        var files = CommentBearingFiles().ToArray();
        var perFile = new (int Line, string Text)[files.Length][];
        Parallel.For(0, files.Length, i =>
        {
            var path = files[i];
            if (Path.GetExtension(path) is not ".cs")
            {
                // A .trulic module and a project file both carry citations, and
                // neither parses as C#. Every line is a candidate, and the
                // citation regex selects, exactly as it does for Markdown.
                var lines = File.ReadAllText(path).Replace("\r\n", "\n").Split('\n');
                var numbered = new (int Line, string Text)[lines.Length];
                for (var j = 0; j < lines.Length; j++)
                    numbered[j] = (j + 1, lines[j]);
                perFile[i] = numbered;
                return;
            }
            perFile[i] = ParseCSharpFile(path).Comments;
        });

        for (var i = 0; i < files.Length; i++)
        {
            var path = files[i];
            foreach (var (line, text) in perFile[i])
                yield return (path, line, text);
        }
    }
}
