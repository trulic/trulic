using System.Text;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Architecture ratchet for the single-owner rule on "what variants does this
/// union-like declaration have" (#613, #615).
///
/// <para>#613 documents three PRs in a row where a consumer answered that
/// question from raw declarations where it needed the effective set, or from
/// an index that misses <c>ErrorDecl</c> entirely — each one a
/// "clean check, uncompilable emit" bug. Call-site fixes have not stopped the
/// recurrence, so until #613's variant-domain owner lands, this test freezes
/// the files that enumerate union/error declarations or read raw error
/// variants — <b>and the number of matching sites in each</b> (Codex review,
/// PR #623: a file-level set alone would let a second re-derivation slip into
/// an already-listed file). A NEW file, or a NEW site in a listed file, fails
/// the build and must either route through the owner
/// (<c>TransitionAnalyzer.SubjectUnionOf</c> /
/// <c>ExternContracts.GetEffectiveErrorVariants</c> today, the #613 index once
/// it exists) or be allow-listed here with a reason a reviewer can check.</para>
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
                (4, "latent (#613): variant payload indices keyed by name — routes through the owner when it lands"),
            ["src/Trulic.Compiler/Analysis/UfcsRewriter.cs"] =
                (1, "latent (#613): the pattern-qualification index that misses ErrorDecl — #613's defect site"),
            ["src/Trulic.Compiler/Analysis/IntentInferrer.cs"] =
                (3, "pending classification under #613's raw-vs-latent split (not in its survey)"),
            ["src/Trulic.Compiler/CodeGen/CSharpEmitter.cs"] =
                (2, "raw is right: emits the declared shape; error emission already routes through the effective set"),
            ["src/Trulic.Compiler/CodeGen/DocumentationJsonEmitter.cs"] =
                (2, "raw is right: renders what the author wrote (uses the effective helper where faults matter)"),
            ["src/Trulic.Compiler/CodeGen/DocumentationMarkdownEmitter.cs"] =
                (2, "raw is right: renders what the author wrote (uses the effective helper where faults matter)"),
            ["src/Trulic.Compiler/CodeGen/GovernanceViews.cs"] =
                (2, "raw is right: tag applications attach to declared variants"),
            ["src/Trulic.Cli/Commands/CompileDocsCommand.cs"] =
                (1, "latent (#613): resolves a transitions block's status union from raw declarations for Mermaid rendering — the question SubjectUnionOf owns"),
        };

    /// <summary>
    /// Files reading <c>ErrorDecl</c> variants, with the number of
    /// <c>.Variants</c> sites each currently contains — every file matching
    /// the signature is listed and classified, <b>including</b> the ones that
    /// also call <c>ExternContracts.GetEffectiveErrorVariants</c>: a correct
    /// helper call at one site must not exempt an unrelated raw read elsewhere
    /// in the same file (Codex review, PR #623 —
    /// `TransitionAnalyzer.SubjectUnionOf` uses the helper while
    /// `VariantPayloadFields` returns raw <c>error.Variants</c>, which is
    /// precisely #613's latent column). The count is of ALL
    /// <c>.Variants</c> reads in the file (union and error alike): mixed files
    /// carry both, and a coarser count that still moves on every added or
    /// removed site is what the ratchet needs.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Sites, string Reason)> AllowedRawErrorVariantReaders =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            // ExternContracts.cs (the GetEffectiveErrorVariants owner) is
            // intentionally absent: it contains neither the ErrorDecl token
            // nor a .Variants access, so it does not match the signature.

            // Raw is right — author-facing validation and rendering (#613 table 1).
            ["src/Trulic.Compiler/Analysis/ReservedVariantNameAnalyzer.cs"] =
                (2, "raw is right: validates the names the author declared"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.cs"] =
                (2, "raw is right: checks declared variant fields (value-position assignability lands here via #612)"),
            ["src/Trulic.Compiler/Analysis/BytesConstructorAnalyzer.cs"] =
                (2, "raw is right: walks declared payload fields"),
            ["src/Trulic.Compiler/CodeGen/UnionEmitter.cs"] =
                (2, "raw is right: emits the declared shape"),
            ["src/Trulic.Compiler/Formatting/DocBuilder.Declarations.cs"] =
                (2, "raw is right: prints source"),
            ["src/Trulic.Compiler/CodeGen/GovernanceViews.cs"] =
                (2, "raw is right: tag applications attach to declared variants"),
            ["src/Trulic.Compiler/CodeGen/CSharpEmitter.cs"] =
                (2, "raw is right: emits the declared shape; error emission routes through the effective set"),
            ["src/Trulic.Compiler/CodeGen/DocumentationJsonEmitter.cs"] =
                (3, "raw is right: renders what the author wrote (uses the effective helper where faults matter)"),
            ["src/Trulic.Compiler/CodeGen/DocumentationMarkdownEmitter.cs"] =
                (3, "raw is right: renders what the author wrote (uses the effective helper where faults matter)"),

            // Latent — name-resolution consumers #613 lists for migration.
            ["src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs"] =
                (12, "latent (#613): VariantPayloadFields returns raw error.Variants (injected/extern payloads missed) even though SubjectUnionOf uses the helper"),
            ["src/Trulic.Compiler/Analysis/UndefinedReferenceAnalyzer.cs"] =
                (2, "latent (#613): known-variant-name set"),
            ["src/Trulic.Compiler/Analysis/VariantConstructionAnalyzer.cs"] =
                (2, "latent (#613): variant index"),
            ["src/Trulic.Compiler/Analysis/ModuleAnalysis.cs"] =
                (2, "latent (#613): variant payload indices"),
            ["src/Trulic.Compiler/Analysis/TaintAnalyzer.cs"] =
                (4, "latent (#613): variant walk"),
            ["src/Trulic.Compiler/Analysis/ForeignVariantPatternAnalyzer.cs"] =
                (4, "latent (#613): bare-name scan routed through SubjectUnionOf in #609; residual reads pending the index"),
            ["src/Trulic.Compiler/CodeGen/ExpressionEmitter.cs"] =
                (3, "latent (#613): bare-name-to-owner registry"),
            ["src/Trulic.Compiler/CodeGen/CrossModuleGraph.cs"] =
                (2, "latent (#613): graph nodes"),
            ["src/Trulic.Compiler/CodeGen/ManifestEmitter.cs"] =
                (4, "latent (#613): variants of a named union"),

            // Outside #613's compiler-only survey — classify when its index lands.
            ["src/Trulic.Compiler/Analysis/ContractValidator.cs"] =
                (1, "pending classification under #613's raw-vs-latent split (rejection-obligation reads)"),
            ["src/Trulic.Lsp/Handlers/DocumentSymbolHandler.cs"] =
                (2, "pending classification under #613's raw-vs-latent split (LSP outline rendering, likely raw-is-right)"),
            ["src/Trulic.Lsp/Handlers/HoverHandler.cs"] =
                (2, "pending classification under #613's raw-vs-latent split (LSP hover rendering, likely raw-is-right)"),
            ["src/Trulic.Lsp/Refactoring/SymbolGraph.cs"] =
                (8, "pending classification under #613's raw-vs-latent split (rename graph is name resolution, likely latent)"),
            ["src/Trulic.Verification/Smt/RejectionCompletenessGenerator.cs"] =
                (2, "pending classification under #613's raw-vs-latent split (rejection-set VC enumeration, likely latent)"),
        };

    // Cached: both facts scan the same tree, and the read-everything pass is
    // the expensive half of the ratchet (Copilot review, PR #623).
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
        // slip a new index builder past the gate (Copilot review, PR #623).
        var actual = CountMatches(@"OfType\s*<\s*(UnionDecl|ErrorDecl)\s*>", requireErrorDecl: false);

        AssertRatchet(actual, AllowedIndexBuilders, "builds a variant index by enumerating declarations",
            "route the lookup through the variant-domain owner (TransitionAnalyzer.SubjectUnionOf / " +
            "ExternContracts.GetEffectiveErrorVariants today; the #613 index once it lands)");
    }

    /// <summary>
    /// Generated dogfooded-union backing types whose <c>X.Variants.Y</c>
    /// accesses are emitted-vocabulary usage, not AST variant reads (Codex
    /// review, PR #623, rounds 10-11). The census is repo-wide
    /// (<c>\b[A-Za-z]+\.Variants\.</c> over the scanned projects); a NEW
    /// container that appears here first shows up as a count bump to classify
    /// deliberately, which fails closed.
    /// </summary>
    private static readonly string[] GeneratedVocabularyContainers =
    [
        "LspSymbolKind", "LspCompletionKind", "TraceObligation", "RejectionDischarge",
        "SmtSort", "ConfigSeverity", "ProofEngineOutcome", "PolicyState", "EqualityEncoding",
    ];

    [Fact]
    public void RawErrorVariantReaders_AreExactlyTheAllowListedSites()
    {
        var lookbehind = $"(?<!\\b(?:{string.Join("|", GeneratedVocabularyContainers)}))";
        var actual = CountMatches(lookbehind + @"\.Variants\b", requireErrorDecl: true);

        AssertRatchet(actual, AllowedRawErrorVariantReaders, "reads ErrorDecl variants",
            "use ExternContracts.GetEffectiveErrorVariants (injected InvalidState and extern faults count), " +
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
            // deleting a doc mention offset a newly added real read (Codex
            // review, PR #623: DocumentSymbolHandler counted 10 noise matches
            // against 2 real reads). Inline trailing comments still count —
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
            $"{report}Per the single-owner rule (#613, CLAUDE.md), do not re-derive variant resolution: {fix}.\n" +
            "If a new site genuinely belongs on the raw AST, add or bump its allow-list entry with the reason.");
    }
}
