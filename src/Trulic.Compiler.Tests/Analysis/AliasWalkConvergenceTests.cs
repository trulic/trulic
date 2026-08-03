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
/// rather than rediscovering the rule. This test freezes the consumer list, so
/// a fifth consumer — or a new private walk that bypasses the owner — fails the
/// build instead of shipping and being found in a later round.</para>
///
/// <para>This is a textual gate, deliberately coarse. It cannot judge whether a
/// listed call site uses the scope correctly; it exists to make "quietly add
/// another walk" impossible, which is the failure mode that actually
/// recurred.</para>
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
    /// Private alias walks that remain, with a reason each is not the owner's
    /// business. A new entry here is the thing this gate exists to catch.
    /// <para>
    /// There are two families, and the distinction is the whole point. A
    /// VARIANT-DOMAIN walk asks "what union does this rename", must cross module
    /// boundaries, and therefore needs the declaring-scope hand-off — that is
    /// <see cref="VariantDomains.ResolveThroughAliases"/>'s, and the four
    /// defects were all in it. A BASE-TYPE walk asks "what primitive does this
    /// bottom out at"; its destination resolves in every scope (built-in names
    /// are universal), so the hand-off buys it nothing, and its owner is
    /// <c>ModuleAnalysis</c> — the binder's documented alias facility — not this
    /// one. Listing the second family here records that they were examined and
    /// classified, rather than leaving a reader to wonder whether they were
    /// missed.
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Sites, string Reason)> AllowedPrivateWalks =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            // --- BASE-TYPE family: destination is a primitive. ---
            ["src/Trulic.Compiler/Analysis/ModuleAnalysis.cs"] =
                (3, "base-type family, and its OWNER: ResolveBaseTypeName, AliasChainContains and "
                    + "the inherited-checks fold are the binder's alias facilities, walked over "
                    + "its own import-closure index"),
            ["src/Trulic.Compiler/Analysis/ComparisonOperatorAnalyzer.cs"] =
                (1, "base-type family: walks to the primitive to judge comparison legality"),
            ["src/Trulic.Compiler/Analysis/NumericNarrowingAnalyzer.cs"] =
                (1, "base-type family: walks to the primitive to classify a numeric width"),

            // --- Neither family: different destinations entirely. ---
            ["src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs"] =
                (2, "ResolveThroughAliases(name, symbols) answers a DIAGNOSTIC-TEXT question — "
                    + "'is this non-union field an alias of a union, so the message can say so' — "
                    + "and ResolveAliasChain answers 'what primitive does this end at' for the "
                    + "Boolean domain test. Neither resolves a variant domain; the union half of "
                    + "ResolveSubjectDomain goes through the owner"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.ForeignVariantValues.cs"] =
                (1, "ResolveContainerShape follows a chain until a type carrying TYPE ARGUMENTS "
                    + "is reached (`type Amounts: List<Status>`), which is a different "
                    + "destination from a variant domain"),
        };

    private static readonly Regex OwnerCall = new(
        @"ResolveThroughAliases\s*<", RegexOptions.Compiled);

    /// <summary>
    /// The signature of a hand-written alias WALK: a loop variable reassigned
    /// from an alias's <c>BaseType</c>, which is how a chain is followed one hop
    /// at a time.
    /// <para>
    /// Deliberately narrower than "mentions <c>TypeAliasDecl</c>". Nearly every
    /// analyzer and emitter has a <c>case TypeAliasDecl a:</c> arm in a
    /// declaration-kind switch — collecting names, formatting source, emitting a
    /// struct — and none of those follows a chain. Matching those would freeze
    /// twenty files that have nothing to do with this rule, and a gate that
    /// broad is one that gets allow-listed into uselessness. An index BUILD
    /// (<c>map[a.Name] = a.BaseType</c>) is excluded the same way: its
    /// left-hand side is an indexer, not a loop variable.
    /// </para>
    /// </summary>
    private static readonly Regex PrivateWalk = new(
        @"(?m)^\s*(?:var\s+)?\w+\s*=\s*[\w.]+\.BaseType\b", RegexOptions.Compiled);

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
    public void EveryRemainingPrivateAliasWalk_IsOnTheFrozenList() =>
        AssertFrozen(AllowedPrivateWalks, PrivateWalk, "hand-written alias walk");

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
