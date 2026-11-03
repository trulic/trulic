using System.Text;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Architecture ratchet for the single-owner rule on "what variants does this
/// union-like declaration have" (#613, #615).
///
/// <para>#613 records the recurrence: a consumer answers that question from
/// raw declarations where it needs the effective set, or from an index that
/// misses <c>ErrorDecl</c> entirely — each one a "clean check, uncompilable
/// emit" bug. Call-site fixes do not stop the recurrence, so the #613
/// variant-domain owner (<c>VariantDomains</c>) answers every name-resolution
/// consumer, and this test freezes the files that enumerate union/error
/// declarations or read raw error variants — <b>and the number of matching
/// sites in each</b> (a file-level set alone would let a second re-derivation
/// slip into an already-listed file). A NEW file, or a NEW site in a listed
/// file, fails
/// the build and must either route through the owner
/// (<c>VariantDomains.DomainOf</c> / <c>VariantDomains.BuildIndex</c>) or be
/// allow-listed here with a reason a reviewer can check.</para>
///
/// <para>The lists are asserted <b>exactly</b>, so they also ratchet down:
/// when #613 routes a consumer through the owner, its entry (or count) must
/// shrink — the shrinking lists are the migration's progress bar. Counts, not
/// line anchors: a count only moves when a site is added or removed, so
/// unrelated edits to a listed file cannot churn the gate.</para>
///
/// <para>This is a textual gate over two SIGNATURES — the
/// <c>OfType&lt;UnionDecl|ErrorDecl&gt;</c> enumeration idiom and raw
/// <c>ErrorDecl</c>+<c>.Variants</c> reads — deliberately coarse. It cannot
/// judge whether a listed site's read is correct, and an enumeration written
/// in a different idiom (<c>is UnionDecl</c> pattern-matching over a
/// declarations loop) is outside its signatures; it exists to make the
/// established re-derivation idioms impossible to add silently, which is the
/// failure mode that produced #613's third recurrence.</para>
/// </summary>
public class VariantOwnershipRatchetTests
{
    private static readonly string[] ScannedProjects =
        ["src/Trulic.Compiler", "src/Trulic.Lsp", "src/Trulic.Verification", "src/Trulic.Cli"];

    /// <summary>
    /// Files allowed to build a variant index by enumerating declarations
    /// (<c>OfType&lt;UnionDecl&gt;()</c> / <c>OfType&lt;ErrorDecl&gt;()</c>),
    /// with the number of such sites each currently contains.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Sites, string Reason)> AllowedIndexBuilders =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            ["src/Trulic.Compiler/Analysis/ModuleAnalysis.cs"] =
                (2, "raw is right for VISIBILITY only: VisibleUnions/VisibleErrors decide which declarations "
                    + "are in scope (own + direct selective imports); their variant domains route through "
                    + "VariantDomains (#613). Ratcheted 4 -> 2 in #353: VisibleUnions yields unions and "
                    + "enums through one declaration-kind filter instead of two typed enumerations"),
            ["src/Trulic.Compiler/Analysis/IntentInferrer.cs"] =
                (1, "raw is right: resolves which unions are event unions from emit statements — a union-NAME "
                    + "question over declared unions; errors are not event-eligible and variants are not read. "
                    + "Ratcheted 3 -> 1 in #602 review round 24: InferEmits now reads its visible declarations "
                    + "through UfcsRewriter.VisibleDeclarations and asks VariantDomains whether a dotted target "
                    + "is a construction, so two raw reads went away"),
            ["src/Trulic.Compiler/CodeGen/CSharpEmitter.cs"] =
                (2, "raw is right: emits the declared shape; error emission already routes through the effective set"),
            ["src/Trulic.Compiler/Analysis/SemanticAnalyzer.cs"] =
                (2, "raw is right: finds each union that declares a transitions block (#744) to run the "
                    + "block's exhaustiveness and graph checks on it; a HOST question, no variant is resolved"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.ConditionalEffects.cs"] =
                (1, "raw is right: finds each union that declares a transitions block (#744) to check the "
                    + "calls in its guards; a HOST question, no variant is resolved"),
            ["src/Trulic.Compiler/CodeGen/DocumentationJsonEmitter.cs"] =
                (2, "raw is right: renders what the author wrote (uses the effective helper where faults matter)"),
            ["src/Trulic.Compiler/CodeGen/DocumentationMarkdownEmitter.cs"] =
                (2, "raw is right: renders what the author wrote (uses the effective helper where faults matter)"),
            ["src/Trulic.Compiler/CodeGen/GovernanceViews.cs"] =
                (3, "raw is right: tag applications attach to declared variants, and a union's transitions "
                    + "block (#744) carries `fulfills` rows like a shape's"),
            ["src/Trulic.Compiler/Analysis/TypeUnionAnalyzer.cs"] =
                (2, "raw is right: validates the type cases the author DECLARED on each union of the module, "
                    + "and reads the trait cases DECLARED by the unions of modules that cannot see one of its shapes "
                    + "(#1241, D8b); no variant is resolved, and a case's type is bound through ModuleAnalysis"),
            ["src/Trulic.Compiler/Analysis/Binding/Typer.Joins.cs"] =
                (1, "raw is right for the D4 join's candidate set only: which visible unions list types as cases "
                    + "is a declaration question (#1241, D4); every case they hold is read through the variant "
                    + "domain (ConversionLattice.TypeCaseFit)"),
            ["src/Trulic.Compiler/Analysis/TransitionTargets.cs"] =
                (1, "raw is right: whether any union of the program lists a type as a case decides whether "
                    + "an arrow's target can enter one (#744 with #1241, D8), a HOST question; the case a target "
                    + "enters is read off the typed table, and no variant is resolved"),
            ["src/Trulic.Compiler/CodeGen/ManifestEmitter.cs"] =
                (1, "raw is right: whether the union that owns a transitions block lists a type as a case "
                    + "decides how a row's expected state is written (#744 with #1241, D8), a HOST question; "
                    + "no variant is resolved"),
            ["src/Trulic.Verification/Coverage/CallerRows.cs"] =
                (1, "raw is right: a doc page quotes a caller's rejection by the error type of the callee's "
                    + "`rejects` clause that DECLARES the kind (#1278 D, PR 3 decision 6), the name the "
                    + "author wrote, bound in the caller's module (its own, then its imports; review N13); "
                    + "an injected variant has no declaring clause to name"),
        };

    /// <summary>
    /// Files reading <c>ErrorDecl</c> variants, with the number of
    /// <c>.Variants</c> sites each currently contains — every file matching
    /// the signature is listed and classified, <b>including</b> the ones that
    /// also route through the owner: a correct owner call at one site must not
    /// exempt an unrelated raw read elsewhere in the same file. The
    /// count is of ALL
    /// <c>.Variants</c> reads in the file (union and error alike): mixed files
    /// carry both, and a coarser count that still moves on every added or
    /// removed site is what the ratchet needs.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Sites, string Reason)> AllowedRawErrorVariantReaders =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            // ExternContracts.cs (the effective-variant computation
            // VariantDomains delegates to) is intentionally absent: it contains
            // neither the ErrorDecl token nor a .Variants access, so it does
            // not match the signature.

            // Raw is right — author-facing validation and rendering (#613 table 1).
            ["src/Trulic.Compiler/Analysis/SymbolTable.cs"] =
                (2, "raw is right: remembers the author-declared cases of a hidden private declaration "
                    + "to report its visibility diagnostic; injected extern faults have no private source declaration"),
            ["src/Trulic.Compiler/Analysis/VisibilityAnalyzer.cs"] =
                (2, "raw is right: checks author-declared union and error payload field signatures "
                    + "for private types; injected extern faults declare no source payload fields"),
            ["src/Trulic.Compiler/Analysis/ReservedVariantNameAnalyzer.cs"] =
                (3, "raw is right: validates the names the author declared (union, error and enum members)"),
            ["src/Trulic.Compiler/Analysis/HostMemberNameAnalyzer.cs"] =
                (2, "raw is right: validates the payload field names the author declared against their case (#1241)"),
            ["src/Trulic.Compiler/Analysis/ForeignSpellingRewriter.cs"] =
                (2, "raw is right: the `compile fix` rename declines when the author declared the name, "
                    + "a union or error variant among them (#1246)"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.cs"] =
                (5, "raw is right: checks declared variant fields, asks whether a construction's head "
                    + "is a name the author declared anywhere (#1037), and names a declared case to copy in "
                    + "a `with` refusal's help (#751)"),
            // TypeChecker.ForeignVariantValues.cs (#612) is intentionally
            // absent: it routes every membership/payload lookup through the
            // VariantDomains owner and carries no countable .Variants read.
            ["src/Trulic.Compiler/CodeGen/UnionEmitter.cs"] =
                (5, "raw is right: emits the declared shape, a type union's inline cases among them (#1241, D8)"),
            ["src/Trulic.Compiler/Formatting/DocBuilder.Declarations.cs"] =
                (3, "raw is right: prints source, and a union of type cases alone prints no brace (#1241, D8)"),
            ["src/Trulic.Compiler/CodeGen/DocTaggedFields.cs"] =
                (2, "raw is right: documentation redacts tags on author-declared union and error payload fields; "
                    + "injected variants declare no tagged source fields"),
            ["src/Trulic.Compiler/CodeGen/GovernanceViews.cs"] =
                (2, "raw is right: tag applications attach to declared variants"),
            ["src/Trulic.Compiler/CodeGen/CSharpEmitter.cs"] =
                (2, "raw is right: emits the declared shape; error emission routes through the effective set"),
            ["src/Trulic.Compiler/CodeGen/DocumentationJsonEmitter.cs"] =
                (4, "raw is right: renders what the author wrote (uses the effective helper where faults matter); "
                    + "a union's `cases` list its declared inline cases after its type cases (#1241, D8), "
                    + "the transition graph reads the declared states of its union (#744), and a fact's `_` "
                    + "arrow draws an edge from each of them (#744, PR 4). Ratcheted 6 -> 4 in #744 PR 4 with "
                    + "#1241 D8: a block's states are read through TransitionFacts.StatesOf, which lists its "
                    + "union's type cases with its inline cases"),
            ["src/Trulic.Compiler/CodeGen/DocumentationMarkdownEmitter.cs"] =
                (3, "raw is right: renders what the author wrote (uses the effective helper where faults matter); "
                    + "the transition graph reads the declared states of its union (#744), and the fact table "
                    + "reads them to leave out an arm an earlier arrow takes first (#744, PR 4). Ratcheted "
                    + "5 -> 3 in #744 PR 4 with #1241 D8: a block's states are read through "
                    + "TransitionFacts.StatesOf, which lists its union's type cases with its inline cases"),

            // The owner itself (#613): the ONLY place effective variant domains
            // are derived from raw declarations. Every name-resolution consumer
            // routes through it; a fifth site here is a new derivation to review.
            ["src/Trulic.Compiler/Analysis/VariantDomains.cs"] =
                (4, "THE variant-domain owner (#613): raw union/error variants enter here, effective domains leave; "
                    + "an enum's payload-less member view (EnumDecl.Variants, #353) enters the same two switches. "
                    + "Ratcheted 6 -> 4 in #1241: a union's cases, its type cases first, enter through UnionCases.Of"),

            // Residual raw reads in routed files — each author-facing, none an index.
            ["src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs"] =
                (3, "raw is right: the declared states of a transitions target union and a handles "
                    + "group's declared event variants, both author-declared surfaces; every name-resolution path "
                    + "routes through VariantDomains (#613). Ratcheted 3 -> 2 in #744: no member is injected "
                    + "into a transition's error union, so the clash check went away. 2 -> 5 in #744 PR 4: a "
                    + "handles group's facts are checked against the declared states, and a record seed's "
                    + "governed field must name one (TRULIC2006, and its help names the first). 5 -> 4 in "
                    + "#744 PR 4 (D5): the projection's own variant read went with its analysis. 4 -> 3 in "
                    + "#744 PR 4 with #1241 D8: a block's states are read through TransitionFacts.StatesOf, "
                    + "which lists its union's type cases with its inline cases"),
            ["src/Trulic.Compiler/Analysis/TaintAnalyzer.cs"] =
                (2, "raw is right: validates the tag applications the author wrote on declared variant fields "
                    + "(injected variants carry no tags); the variant payload lookup routes through the owner"),
            ["src/Trulic.Compiler/Analysis/ContractValidator.cs"] =
                (1, "raw is right: feeds the DECLARED variants into ExternContracts.GetEffectiveErrorVariantNames "
                    + "— the owner helper's sanctioned input, not a re-derivation"),
            ["src/Trulic.Compiler/Analysis/Mutation/MutationVariantGenerator.cs"] =
                (3, "raw is right: mutation writes AUTHOR-level source edits, so a rejection-kind/cell-flip "
                    + "candidate must be a variant the author could have written — the declared set filters "
                    + "the owner's effective domain (name resolution itself routes through VariantDomains); "
                    + "substituting an injected variant (Unexpected) would derive a program "
                    + "no source spelling produces; the third site is an enum's declared members (#353)"),

            // Outside the compiler pipeline — classified with #613's index landed.
            ["src/Trulic.Lsp/Handlers/DocumentSymbolHandler.cs"] =
                (2, "raw is right: the LSP outline renders the declarations the author wrote"),
            ["src/Trulic.Lsp/Handlers/HoverHandler.cs"] =
                (2, "raw is right: hover renders the declared source signature"),
            ["src/Trulic.Lsp/Refactoring/SymbolGraph.cs"] =
                (10, "raw is right: rename rewrites author-written occurrences only — injected variants have no "
                    + "source spans to rename, so the declared set is exactly the rename domain; two sites read "
                    + "an enum's declared members the same way (#353)"),
            ["src/Trulic.Verification/Coverage/CallerRows.cs"] =
                (1, "raw is right: a doc page quotes a caller's rejection qualified by the error type that "
                    + "declares the kind (#1278 D), the name the author wrote"),
            ["src/Trulic.Verification/Smt/RejectionCompletenessGenerator.cs"] =
                (2, "raw is right: rejection-producibility obligations cover the variants the author DECLARED on "
                    + "the contract; enumerating injected variants (Unexpected, never produced by "
                    + "the function body) would report every one as a dead contract member"),
        };

    // Cached: both facts scan the same tree, and the read-everything pass is
    // the expensive half of the ratchet.
    private static readonly Lazy<IReadOnlyList<(string RelativePath, string Content)>> ScannedFiles =
        new(() =>
        {
            var files = new List<(string, string)>();
            var root = GoldenFile.RepoRoot();
            foreach (var project in ScannedProjects)
            {
                var dir = Path.Combine(root, project.Replace('/', Path.DirectorySeparatorChar));
                foreach (var file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                    // The AST model declares Variants; generated and build
                    // output are not hand-written consumers.
                    if (rel.Contains("/obj/", StringComparison.Ordinal)
                        || rel.Contains("/bin/", StringComparison.Ordinal)
                        || rel.Contains("/Generated/", StringComparison.Ordinal)
                        || rel.StartsWith("src/Trulic.Compiler/Ast/", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    files.Add((rel, File.ReadAllText(file)));
                }
            }
            return files;
        });

    [Fact]
    public void VariantIndexBuilders_AreExactlyTheAllowListedSites()
    {
        // Whitespace-tolerant so a line break or space inside the call cannot
        // slip a new index builder past the gate.
        var actual = CountMatches(@"OfType\s*<\s*(UnionDecl|ErrorDecl)\s*>", requireErrorDecl: false);

        AssertRatchet(actual, AllowedIndexBuilders, "builds a variant index by enumerating declarations",
            "route the lookup through the variant-domain owner (VariantDomains.DomainOf for symbol-keyed " +
            "lookups, VariantDomains.BuildIndex for name-keyed module scopes)");
    }

    /// <summary>
    /// Generated dogfooded-union backing types whose <c>X.Variants.Y</c>
    /// accesses are emitted-vocabulary usage, not AST variant reads. The
    /// census is repo-wide
    /// (<c>\b[A-Za-z]+\.Variants\.</c> over the scanned projects); a NEW
    /// container that appears here first shows up as a count bump to classify
    /// deliberately, which fails closed.
    /// </summary>
    private static readonly string[] GeneratedVocabularyContainers =
    [
        "LspSymbolKind", "LspCompletionKind", "HappyPathObligation", "RejectionDischarge",
        "SmtSort", "ConfigSeverity", "ProofEngineOutcome", "PolicyState", "EqualityEncoding",
        "ScalarClass", "LiteralPatternFit", "LiteralRemedy", "CaseFit",
    ];

    [Fact]
    public void RawErrorVariantReaders_AreExactlyTheAllowListedSites()
    {
        var lookbehind = $"(?<!\\b(?:{string.Join("|", GeneratedVocabularyContainers)}))";
        var actual = CountMatches(lookbehind + @"\.Variants\b", requireErrorDecl: true);

        AssertRatchet(actual, AllowedRawErrorVariantReaders, "reads ErrorDecl variants",
            "route through VariantDomains (injected extern faults count), " +
            "unless the site is author-facing validation/rendering where raw is right — then allow-list it " +
            "with that reason");
    }

    private static Dictionary<string, int> CountMatches(string pattern, bool requireErrorDecl)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (path, content) in ScannedFiles.Value)
        {
            if (requireErrorDecl && !content.Contains("ErrorDecl", StringComparison.Ordinal))
                continue;
            // Comment lines don't access anything — counting them would let
            // deleting a doc mention offset a newly added real read. Inline
            // trailing comments still count —
            // rare, and over-counting fails closed.
            var code = string.Join("\n",
                content.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            var n = Regex.Count(code, pattern);
            if (n > 0)
                counts[path] = n;
        }
        return counts;
    }

    private static void AssertRatchet(
        Dictionary<string, int> actual,
        IReadOnlyDictionary<string, (int Sites, string Reason)> allowed,
        string signature,
        string fix)
    {
        var report = new StringBuilder();

        foreach (var (path, count) in actual.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!allowed.TryGetValue(path, out var entry))
            {
                report.AppendLine($"NEW file that {signature} ({count} site(s)): {path}");
            }
            else if (count > entry.Sites)
            {
                report.AppendLine(
                    $"NEW site(s) in an allow-listed file: {path} has {count}, allow-list says {entry.Sites}.");
            }
            else if (count < entry.Sites)
            {
                report.AppendLine(
                    $"RATCHET DOWN: {path} has {count} site(s), allow-list says {entry.Sites} — " +
                    "update the count (the shrinking number is #613's progress bar).");
            }
        }

        foreach (var path in allowed.Keys.Except(actual.Keys, StringComparer.Ordinal)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            report.AppendLine($"Allow-listed file no longer {signature} — remove its entry: {path}");
        }

        Assert.True(report.Length == 0,
            $"{report}Per the single-owner rule (#613, AGENTS.md), do not re-derive variant resolution: {fix}.\n" +
            "If a new site genuinely belongs on the raw AST, add or bump its allow-list entry with the reason.");
    }
}
