using System.Text;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Architecture ratchet for the alias walk (#620 review rounds 3-6).
///
/// <para>"Follow a type-alias chain to what it renames" acquired a defect four
/// times in four consecutive review rounds, each in a DIFFERENT consumer, each
/// the same idea: an import filter answers "what may the consumer SPELL", and
/// each consumer independently let it gate "how does a visible type UNFOLD".
/// The fourth was found only because a reviewer went looking; the pattern was
/// consumers being discovered one at a time.</para>
///
/// <para><c>VariantDomains.ResolveThroughAliases</c> now owns BOTH termination
/// and scope continuation, so a consumer receives the scope as a parameter
/// rather than rediscovering the rule. This test freezes two lists: every call
/// site of the owner, and every file that both traverses aliases and resolves a
/// variant domain — the two things a fifth consumer would have to do.</para>
///
/// <para>WHAT IT CATCHES, verified by simulating each shape rather than
/// reasoning about it: a new file that walks aliases to a domain; and a new walk
/// added INSIDE an already-listed file, including the map-based spelling that
/// calls neither the owner nor anything new — that one moves the domain-lookup
/// count and fails, which a file-level membership check could not see.</para>
///
/// <para>WHAT IT DOES NOT CATCH, and will not be chased further: a walk that
/// reuses an EXISTING <c>DomainOf</c> call site in an already-listed file and
/// never names <c>BaseType</c> itself moves no count. It also cannot judge
/// whether a listed call site uses the scope CORRECTLY. Both halves must appear
/// in one file to trip it at all.</para>
///
/// <para>PROPORTION. This is a safety net, not the fix. The fix is that
/// <c>VariantDomains.ResolveThroughAliases</c> owns scope continuation, so a
/// consumer receives the scope as a parameter instead of rediscovering the rule,
/// and it is pinned by tests that EXECUTE. Two successive review rounds found
/// holes in this gate by attacking it directly — an effective technique, and
/// also a measure of how much attack surface any textual gate has. A third hole
/// should be answered by narrowing the claim again, not by widening the
/// signatures until the allow-list is meaningless.</para>
/// </summary>
public class AliasWalkConvergenceTests
{
    private static readonly string[] ScannedProjects =
        ["src/Trulic.Compiler", "src/Trulic.Lsp", "src/Trulic.Verification", "src/Trulic.Cli"];

    /// <summary>
    /// Every production call site of the owner, with the number each file
    /// currently contains and why it walks. Asserted EXACTLY, so the list
    /// ratchets in both directions.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Sites, string Reason)> AllowedCallers =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            ["src/Trulic.Compiler/Analysis/VariantDomains.cs"] =
                (2, "the owner's own definition, plus DomainThroughAliases — the shared "
                    + "symbol-table resolver both analyzers call rather than each writing a walk"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.ForeignVariantValues.cs"] =
                (2, "TRULIC2099's target side: one walk in the current module's scope, one in a "
                    + "dependency's, both handing off per hop"),
            ["src/Trulic.Compiler/Analysis/UfcsRewriter.cs"] =
                (2, "code gen: the match/table subject's variant domain, and the primitive-alias "
                    + "unwrap DEPTH (same walk, domain never resolved — that is why the hop "
                    + "count is reported even when nothing resolves)"),
        };

    /// <summary>
    /// Every file that BOTH traverses alias declarations AND resolves a variant
    /// domain — the two things a first-family walk must do — with the number of
    /// each signature it currently contains and a reason it is not a
    /// hand-rolled variant-domain walk.
    /// <para>
    /// The axis is the QUESTION, not the spelling. An earlier version keyed on
    /// "a loop variable reassigned from <c>.BaseType</c>", which is only one way
    /// to write the walk: <c>IntegerRangeAnalyzer.ResolveBase</c> already
    /// follows a chain through a PREBUILT MAP, assigning nothing from
    /// <c>.BaseType</c> in a loop, and an equivalent variant-domain walk would
    /// have passed unnoticed. Requiring both halves in one file keys on what a
    /// walk DOES — a base-type walk has no domain lookup, a plain domain lookup
    /// has no alias traversal, so neither alone lands here.
    /// </para>
    /// <para>
    /// COUNTS, not membership. A file-level Boolean is blind exactly where a
    /// fifth consumer is most likely to go: <c>TransitionAnalyzer</c> is already
    /// listed and already contains unrelated traversals and domain lookups, so a
    /// new map-based walk there would trip nothing — it calls neither the owner
    /// nor a new file. Counting each signature per file makes that walk move a
    /// number and fail the build, which is the ratchet
    /// <see cref="AllowedCallers"/> already had. Both signatures are TOKENS (a
    /// member access, a call), so they count reliably; "a traversal" as a
    /// concept does not, which is why the gate counts these and not that.
    /// </para>
    /// <para>
    /// WHAT THIS STILL DOES NOT CATCH, and will not be chased further: a walk
    /// that reuses an EXISTING <c>DomainOf</c> call site in an already-listed
    /// file and never names <c>BaseType</c> itself moves no count. A textual
    /// gate cannot close that. It is a safety net, not the fix — the fix is that
    /// <see cref="VariantDomains.ResolveThroughAliases"/> owns scope
    /// continuation, so a consumer receives the scope as a parameter instead of
    /// rediscovering the rule, and that is pinned by tests which EXECUTE.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, (int AliasSites, int DomainSites, string Reason)>
        AllowedDomainWalkers =
        new(StringComparer.Ordinal)
        {
            ["src/Trulic.Compiler/Analysis/VariantDomains.cs"] =
                (3, 6, "the owner itself"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.ForeignVariantValues.cs"] =
                (3, 3, "routes both walks through the owner; its own remaining loop is "
                    + "ResolveContainerShape, whose destination is a type carrying TYPE ARGUMENTS, "
                    + "not a variant domain"),
            ["src/Trulic.Compiler/Analysis/UfcsRewriter.cs"] =
                (2, 3, "routes through the owner; its own remaining walk reports the primitive-alias "
                    + "unwrap DEPTH and never resolves a domain"),
            ["src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs"] =
                (3, 6, "routes the union half of ResolveSubjectDomain through the owner; its two "
                    + "private walks answer a diagnostic-text question and the Boolean-domain "
                    + "terminal"),
            ["src/Trulic.Compiler/Analysis/ModuleAnalysis.cs"] =
                (5, 2, "two SEPARATE questions in one file, not one walk: the base-type family "
                    + "(ResolveBaseTypeName / AliasChainContains / inherited checks, all ending at a "
                    + "primitive) and VisibleUnions, which enumerates domains without walking aliases"),
            ["src/Trulic.Compiler/CodeGen/CrossModuleGraph.cs"] =
                (1, 1, "alias mentions are declaration-kind switch arms collecting exported names; "
                    + "the domain lookup is a single DomainOf per declaration, with no chain"),
            ["src/Trulic.Compiler/CodeGen/ManifestEmitter.cs"] =
                (1, 1, "alias mentions are an emitted-name index; the domain lookup is a single "
                    + "BuildIndex(...).DomainOf for one union name"),
        };

    private static readonly Regex OwnerCall = new(
        @"ResolveThroughAliases\s*<", RegexOptions.Compiled);

    private static readonly Regex AliasTraversal = new(@"\.BaseType\b", RegexOptions.Compiled);
    private static readonly Regex DomainLookup = new(@"\bDomainOf\s*\(", RegexOptions.Compiled);

    private static IEnumerable<string> ProductionFiles()
    {
        var root = GoldenFile.RepoRoot();
        foreach (var project in ScannedProjects)
        {
            var dir = Path.Combine(root, project);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/obj/", StringComparison.Ordinal)
                    || rel.Contains("/bin/", StringComparison.Ordinal))
                    continue;
                yield return rel;
            }
        }
    }

    /// <summary>File text with doc comments stripped: the rule is described in
    /// prose constantly, and only code counts.</summary>
    private static string CodeOf(string path) =>
        string.Join("\n", File.ReadAllLines(path)
            .Where(l => !l.TrimStart().StartsWith("///", StringComparison.Ordinal)));

    private static void AssertFrozen(
        IReadOnlyDictionary<string, (int Sites, string Reason)> allowed,
        Regex signature,
        string what)
    {
        var root = GoldenFile.RepoRoot();
        var found = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var rel in ProductionFiles())
        {
            var text = File.ReadAllText(Path.Combine(root, rel));
            // Comments describe the rule constantly; only code counts.
            var code = string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("///", StringComparison.Ordinal)));
            var count = signature.Count(code);
            if (count > 0) found[rel] = count;
        }

        var report = new StringBuilder();
        foreach (var (file, count) in found)
        {
            if (!allowed.TryGetValue(file, out var entry))
            {
                report.AppendLine($"NEW {what} in '{file}' ({count} site(s)).");
                report.AppendLine("  -> Route it through VariantDomains.ResolveThroughAliases, which owns");
                report.AppendLine("     termination AND scope continuation, or add an allow-list entry here");
                report.AppendLine("     with a reason a reviewer can check.");
            }
            else if (entry.Sites != count)
            {
                report.AppendLine(
                    $"COUNT CHANGED for '{file}': allow-list says {entry.Sites}, found {count}.");
                report.AppendLine($"  Reason on record: {entry.Reason}");
            }
        }

        foreach (var (file, entry) in allowed)
        {
            if (!found.ContainsKey(file))
            {
                report.AppendLine(
                    $"RETIRED: '{file}' no longer contains a {what} — remove its allow-list entry ({entry.Sites} expected).");
            }
        }

        Assert.True(report.Length == 0, $"Alias-walk convergence drifted:\n{report}");
    }

    [Fact]
    public void EveryOwnerCallSite_IsOnTheFrozenList() =>
        AssertFrozen(AllowedCallers, OwnerCall, "call of the alias-walk owner");

    [Fact]
    public void EveryFileThatCouldHostADomainWalk_IsOnTheFrozenList_WithItsCounts()
    {
        var root = GoldenFile.RepoRoot();
        var found = new SortedDictionary<string, (int Alias, int Domain)>(StringComparer.Ordinal);
        foreach (var rel in ProductionFiles())
        {
            var code = CodeOf(Path.Combine(root, rel));
            var alias = AliasTraversal.Count(code);
            var domain = DomainLookup.Count(code);
            if (alias > 0 && domain > 0)
                found[rel] = (alias, domain);
        }

        var report = new StringBuilder();
        foreach (var (file, counts) in found)
        {
            if (!AllowedDomainWalkers.TryGetValue(file, out var entry))
            {
                report.AppendLine(
                    $"NEW file traverses aliases AND resolves a variant domain: '{file}' "
                    + $"({counts.Alias} traversal(s), {counts.Domain} domain lookup(s)).");
                report.AppendLine("  -> If it walks a chain to a domain, route it through");
                report.AppendLine("     VariantDomains.ResolveThroughAliases, which owns termination AND");
                report.AppendLine("     scope continuation. If the two are unrelated questions that merely");
                report.AppendLine("     share a file, add an entry here saying so.");
            }
            else if (entry.AliasSites != counts.Alias || entry.DomainSites != counts.Domain)
            {
                report.AppendLine(
                    $"COUNT CHANGED for '{file}': allow-list says {entry.AliasSites} traversal(s) / "
                    + $"{entry.DomainSites} domain lookup(s), found {counts.Alias} / {counts.Domain}.");
                report.AppendLine("  -> A site was added or removed. If it is a new alias-to-domain walk,");
                report.AppendLine("     route it through the owner; otherwise update the counts and say why.");
                report.AppendLine($"  Reason on record: {entry.Reason}");
            }
        }

        foreach (var (file, entry) in AllowedDomainWalkers)
        {
            if (!found.ContainsKey(file))
            {
                report.AppendLine(
                    $"RETIRED: '{file}' no longer does both — remove its entry "
                    + $"({entry.AliasSites}/{entry.DomainSites} expected).");
            }
        }

        Assert.True(report.Length == 0, $"Alias-walk convergence drifted:\n{report}");
    }

    [Fact]
    public void TheOwnerThreadsAScope_SoAConsumerCannotIgnoreIt()
    {
        // The structural half: the owner's step signature must TAKE a scope and
        // RETURN a declaring module. If either disappears, scope continuation
        // has silently gone back to being each consumer's problem — which is
        // how this defect reached four consumers.
        var owner = File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src/Trulic.Compiler/Analysis/VariantDomains.cs"));
        Assert.Contains(
            "Func<string, string?, (TDomain? Domain, TypeRef? AliasBase, string? DeclaringModule)> step",
            owner, StringComparison.Ordinal);
        Assert.Contains("string? consumingModule", owner, StringComparison.Ordinal);
    }
}
