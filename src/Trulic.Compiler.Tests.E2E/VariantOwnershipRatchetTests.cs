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
/// the set of files that enumerate union/error declarations or read raw error
/// variants: a NEW file matching either signature fails the build and must
/// either route through the owner (<c>TransitionAnalyzer.SubjectUnionOf</c> /
/// <c>ExternContracts.GetEffectiveErrorVariants</c> today, the #613 index once
/// it exists) or be allow-listed here with a reason a reviewer can check.</para>
///
/// <para>The lists are asserted <b>exactly</b>, so they also ratchet down:
/// when #613 routes a consumer through the owner, its entry must be removed —
/// the shrinking list is the migration's progress bar.</para>
///
/// <para>This is a textual, file-granularity gate over two SIGNATURES — the
/// <c>OfType&lt;UnionDecl|ErrorDecl&gt;</c> enumeration idiom and raw
/// <c>ErrorDecl</c>+<c>.Variants</c> reads — deliberately coarse. It cannot
/// judge whether a listed file's reads are correct, and an enumeration
/// written in a different idiom (<c>is UnionDecl</c> pattern-matching over a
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
    /// (<c>OfType&lt;UnionDecl&gt;()</c> / <c>OfType&lt;ErrorDecl&gt;()</c>).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AllowedIndexBuilders =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/Trulic.Compiler/Analysis/ModuleAnalysis.cs"] =
                "latent (#613): variant payload indices keyed by name — routes through the owner when it lands",
            ["src/Trulic.Compiler/Analysis/UfcsRewriter.cs"] =
                "latent (#613): the pattern-qualification index that misses ErrorDecl — #613's defect site",
            ["src/Trulic.Compiler/Analysis/IntentInferrer.cs"] =
                "pending classification under #613's raw-vs-latent split (not in its survey)",
            ["src/Trulic.Compiler/CodeGen/CSharpEmitter.cs"] =
                "raw is right: emits the declared shape; error emission already routes through the effective set",
            ["src/Trulic.Compiler/CodeGen/DocumentationJsonEmitter.cs"] =
                "raw is right: renders what the author wrote (uses the effective helper where faults matter)",
            ["src/Trulic.Compiler/CodeGen/DocumentationMarkdownEmitter.cs"] =
                "raw is right: renders what the author wrote (uses the effective helper where faults matter)",
            ["src/Trulic.Compiler/CodeGen/GovernanceViews.cs"] =
                "raw is right: tag applications attach to declared variants",
            ["src/Trulic.Cli/Commands/CompileDocsCommand.cs"] =
                "latent (#613): resolves a transitions block's status union from raw declarations for Mermaid rendering — the question SubjectUnionOf owns",
        };

    /// <summary>
    /// Files reading <c>ErrorDecl</c> variants — every file matching the
    /// signature is listed and classified, <b>including</b> the ones that also
    /// call <c>ExternContracts.GetEffectiveErrorVariants</c>: a correct helper
    /// call at one site must not exempt an unrelated raw read elsewhere in the
    /// same file (Codex review, PR #623 — `TransitionAnalyzer.SubjectUnionOf`
    /// uses the helper while `VariantPayloadFields` returns raw
    /// <c>error.Variants</c>, which is precisely #613's latent column).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AllowedRawErrorVariantReaders =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // ExternContracts.cs (the GetEffectiveErrorVariants owner) is
            // intentionally absent: it contains neither the ErrorDecl token
            // nor a .Variants access, so it does not match the signature.

            // Raw is right — author-facing validation and rendering (#613 table 1).
            ["src/Trulic.Compiler/Analysis/ReservedVariantNameAnalyzer.cs"] =
                "raw is right: validates the names the author declared",
            ["src/Trulic.Compiler/Analysis/TypeChecker.cs"] =
                "raw is right: checks declared variant fields (value-position assignability lands here via #612)",
            ["src/Trulic.Compiler/Analysis/BytesConstructorAnalyzer.cs"] =
                "raw is right: walks declared payload fields",
            ["src/Trulic.Compiler/CodeGen/UnionEmitter.cs"] =
                "raw is right: emits the declared shape",
            ["src/Trulic.Compiler/Formatting/DocBuilder.Declarations.cs"] =
                "raw is right: prints source",
            ["src/Trulic.Compiler/CodeGen/GovernanceViews.cs"] =
                "raw is right: tag applications attach to declared variants",
            ["src/Trulic.Compiler/CodeGen/CSharpEmitter.cs"] =
                "raw is right: emits the declared shape; error emission routes through the effective set",
            ["src/Trulic.Compiler/CodeGen/DocumentationJsonEmitter.cs"] =
                "raw is right: renders what the author wrote (uses the effective helper where faults matter)",
            ["src/Trulic.Compiler/CodeGen/DocumentationMarkdownEmitter.cs"] =
                "raw is right: renders what the author wrote (uses the effective helper where faults matter)",

            // Latent — name-resolution consumers #613 lists for migration.
            ["src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs"] =
                "latent (#613): VariantPayloadFields returns raw error.Variants (injected/extern payloads missed) even though SubjectUnionOf uses the helper",
            ["src/Trulic.Compiler/Analysis/UndefinedReferenceAnalyzer.cs"] =
                "latent (#613): known-variant-name set",
            ["src/Trulic.Compiler/Analysis/VariantConstructionAnalyzer.cs"] =
                "latent (#613): variant index",
            ["src/Trulic.Compiler/Analysis/ModuleAnalysis.cs"] =
                "latent (#613): variant payload indices",
            ["src/Trulic.Compiler/Analysis/TaintAnalyzer.cs"] =
                "latent (#613): variant walk",
            ["src/Trulic.Compiler/Analysis/ForeignVariantPatternAnalyzer.cs"] =
                "latent (#613): bare-name scan routed through SubjectUnionOf in #609; residual reads pending the index",
            ["src/Trulic.Compiler/CodeGen/ExpressionEmitter.cs"] =
                "latent (#613): bare-name-to-owner registry",
            ["src/Trulic.Compiler/CodeGen/CrossModuleGraph.cs"] =
                "latent (#613): graph nodes",
            ["src/Trulic.Compiler/CodeGen/ManifestEmitter.cs"] =
                "latent (#613): variants of a named union",

            // Outside #613's compiler-only survey — classify when its index lands.
            ["src/Trulic.Compiler/Analysis/ContractValidator.cs"] =
                "pending classification under #613's raw-vs-latent split (rejection-obligation reads)",
            ["src/Trulic.Lsp/Handlers/DocumentSymbolHandler.cs"] =
                "pending classification under #613's raw-vs-latent split (LSP outline rendering, likely raw-is-right)",
            ["src/Trulic.Lsp/Handlers/HoverHandler.cs"] =
                "pending classification under #613's raw-vs-latent split (LSP hover rendering, likely raw-is-right)",
            ["src/Trulic.Lsp/Refactoring/SymbolGraph.cs"] =
                "pending classification under #613's raw-vs-latent split (rename graph is name resolution, likely latent)",
            ["src/Trulic.Verification/Smt/RejectionCompletenessGenerator.cs"] =
                "pending classification under #613's raw-vs-latent split (rejection-set VC enumeration, likely latent)",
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
    public void VariantIndexBuilders_AreExactlyTheAllowListedSet()
    {
        // Whitespace-tolerant so a line break or space inside the call cannot
        // slip a new index builder past the gate (Copilot review, PR #623).
        var actual = ScannedFiles.Value
            .Where(f => Regex.IsMatch(f.Content, @"OfType\s*<\s*(UnionDecl|ErrorDecl)\s*>"))
            .Select(f => f.RelativePath)
            .ToHashSet(StringComparer.Ordinal);

        AssertRatchet(actual, AllowedIndexBuilders, "builds a variant index by enumerating declarations",
            "route the lookup through the variant-domain owner (TransitionAnalyzer.SubjectUnionOf / " +
            "ExternContracts.GetEffectiveErrorVariants today; the #613 index once it lands)");
    }

    [Fact]
    public void RawErrorVariantReaders_AreExactlyTheAllowListedSet()
    {
        var actual = ScannedFiles.Value
            .Where(f => f.Content.Contains("ErrorDecl", StringComparison.Ordinal)
                        && Regex.IsMatch(f.Content, @"\.Variants\b"))
            .Select(f => f.RelativePath)
            .ToHashSet(StringComparer.Ordinal);

        AssertRatchet(actual, AllowedRawErrorVariantReaders, "reads ErrorDecl variants",
            "use ExternContracts.GetEffectiveErrorVariants (injected InvalidState and extern faults count), " +
            "unless the site is author-facing validation/rendering where raw is right — then allow-list it " +
            "with that reason");
    }

    private static void AssertRatchet(
        HashSet<string> actual,
        IReadOnlyDictionary<string, string> allowed,
        string signature,
        string fix)
    {
        var added = actual.Except(allowed.Keys, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var removed = allowed.Keys.Except(actual, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList();

        Assert.True(added.Count == 0 && removed.Count == 0,
            (added.Count > 0
                ? $"NEW file(s) that {signature}:\n  {string.Join("\n  ", added)}\n" +
                  $"Per the single-owner rule (#613, CLAUDE.md), do not re-derive variant resolution: {fix}.\n" +
                  "If the site genuinely belongs on the raw AST, add it to the allow-list with the reason.\n\n"
                : "") +
            (removed.Count > 0
                ? $"Allow-listed file(s) no longer {signature} — remove their entries (the shrinking " +
                  $"list is #613's progress bar):\n  {string.Join("\n  ", removed)}"
                : ""));
    }
}
