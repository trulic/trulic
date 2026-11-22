using System.Text;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Architecture ratchet for the alias walk.
///
/// <para>"Follow a type-alias chain to what it renames" is one rule with many
/// consumers, and each consumer is a place to get it wrong the same way: an
/// import filter answers "what may the consumer SPELL", and must not gate
/// "how does a visible type UNFOLD".</para>
///
/// <para><c>VariantDomains.ResolveThroughAliases</c> owns BOTH termination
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
/// <para>PROPORTION. This is a safety net, not the rule. The rule is that
/// <c>VariantDomains.ResolveThroughAliases</c> owns scope continuation, so a
/// consumer receives the scope as a parameter instead of rediscovering the rule,
/// and it is pinned by tests that EXECUTE. Any textual gate has attack surface.
/// A hole in this one should be answered by narrowing the claim, not by
/// widening the signatures until the allow-list is meaningless.</para>
/// </summary>
public class AliasWalkConvergenceTests
{
    /// <summary>
    /// The scanned project set, DERIVED rather than enumerated: every directory
    /// under <c>src/</c> that holds a <c>.csproj</c>, minus test projects, which
    /// are excluded by a stated predicate and not by absence from a list.
    /// <para>
    /// A hand-written array was wrong TWICE for the same reason — it listed four
    /// projects, then six, and still missed <c>Trulic.Benchmarks</c> — while
    /// `EveryOwnerCallSite_IsOnTheFrozenList` quantified over all of them.
    /// AGENTS.md's rule is the general form: <em>a convergence gate must DERIVE
    /// its axis, not enumerate it; when a gate needs manual extension to see a
    /// new case, that gate is the next bug.</em> A project added to the repo is
    /// now scanned without anyone remembering to add it.
    /// </para>
    /// <para>
    /// Test projects are excluded because the gate freezes PRODUCTION walk
    /// sites; fixtures legitimately mention alias and domain vocabulary, and
    /// counting them would make the allow-list churn on every test edit. That is
    /// a predicate with a reason, which the rule allows — unlike silence.
    /// </para>
    /// </summary>
    private static IEnumerable<string> ScannedProjects()
    {
        var src = Path.Combine(GoldenFile.RepoRoot(), "src");
        foreach (var dir in Directory.GetDirectories(src).OrderBy(d => d, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(dir);
            if (name.Contains(".Tests", StringComparison.Ordinal))
                continue;
            if (!Directory.EnumerateFiles(dir, "*.csproj").Any())
                continue;
            yield return "src/" + name;
        }
    }

    /// <summary>The derivation is itself pinned: the scan must see the projects
    /// a reader expects and must NOT see the test projects. Without this, a
    /// predicate that accidentally matched everything — or nothing — would make
    /// the gate silently vacuous rather than loudly wrong.</summary>
    [Fact]
    public void ScannedProjects_IsDerivedFromTheRepo_AndExcludesTestsOnly()
    {
        var scanned = ScannedProjects().ToList();

        Assert.Contains("src/Trulic.Compiler", scanned);
        Assert.Contains("src/Trulic.Benchmarks", scanned);
        Assert.Contains("src/Trulic.SourceGenerator", scanned);
        Assert.DoesNotContain(scanned, p => p.Contains(".Tests", StringComparison.Ordinal));

        // Every non-test project directory under src/ that has a project file.
        var expected = Directory.GetDirectories(Path.Combine(GoldenFile.RepoRoot(), "src"))
            .Where(d => !Path.GetFileName(d).Contains(".Tests", StringComparison.Ordinal))
            .Where(d => Directory.EnumerateFiles(d, "*.csproj").Any())
            .Select(d => "src/" + Path.GetFileName(d))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expected, scanned);
    }

    /// <summary>
    /// AN ALLOW-LIST ENTRY'S REASON IS WRITTEN AGAINST THE OWNER'S CONTRACT,
    /// so changing that contract expires every reason at once. Removing the
    /// owner's depth cap without re-reading them leaves "this walk keeps its own
    /// bound" — a fair judgement while the owner also bounds — standing after it
    /// has stopped being one: a `TransitionAnalyzer` fallback that stays capped
    /// hands a legal program behind 33 aliases a false, non-overridable
    /// TRULIC2097 from the standalone entry points while the module pipeline
    /// accepts it.
    /// <para>
    /// The gate cannot catch that — these entries are human judgements, which is
    /// the point of them. So the rule is procedural: <b>when
    /// <c>ResolveThroughAliases</c>'s termination, scoping or return contract
    /// changes, re-read every reason below and say whether it still holds.</b>
    /// A settled-looking list is exactly what stops people looking.
    /// </para>
    /// </summary>
    private const string AllowListReasonsExpireWithTheOwnersContract = "";

    /// <summary>
    /// Every production call site of the owner, with the number each file
    /// currently contains and why it walks. Asserted EXACTLY, so the list
    /// ratchets in both directions.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Sites, string Reason)> AllowedCallers =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            ["src/Trulic.Compiler/Analysis/VariantDomains.cs"] =
                (3, "the owner's own definition, plus DomainThroughAliases — the shared "
                    + "symbol-table resolver both analyzers call rather than each writing a walk — "
                    + "plus AliasBaseChain, the emitter-facing chain enumeration (#641): the "
                    + "alias-struct emitter needs every hop's TYPE to close C#'s "
                    + "no-chained-user-conversions gap, and the hops must come from the owner's "
                    + "walk, not a re-derived one"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.ForeignVariantValues.cs"] =
                (2, "TRULIC2099's target side: one walk in the current module's scope, one in a "
                    + "dependency's, both handing off per hop"),
            ["src/Trulic.Compiler/Analysis/UfcsRewriter.cs"] =
                (1, "code gen: ONE walk, and it runs at index-build time. BuildVisibleAliasIndex "
                    + "unfolds each visible chain once — per link, in the scope of the module that "
                    + "declared that link — and records the end and the hop count on the entry, so "
                    + "the subject's variant domain and the primitive-alias unwrap DEPTH are both "
                    + "LOOKUPS afterwards rather than two more walks. It fell from 2 to 1 in #638: "
                    + "the pass supplies only what is genuinely its own, an emitter-side scope "
                    + "built from declarations with poison-on-conflict, and resolves no TDomain at "
                    + "all — the answer is the chain's end, captured per hop"),
            ["src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs"] =
                (2, "exhaustiveness: the no-module-set fallback that walks a subject's alias "
                    + "chain to its base name. Routed here in round 20 for TERMINATION, and in "
                    + "round 21 it stopped discarding the scope: it holds one symbol table, so a "
                    + "hop that leaves the module is answered only when that table's entry was "
                    + "DECLARED there, and otherwise declines. Both faces of the discard were "
                    + "measured — a missed TRULIC2097 and a false non-overridable one — at every "
                    + "chain length. PLUS the TRULIC2065 message walk, which the round-21 derived "
                    + "sweep found off the owner entirely: it decides no verdict, but naming a "
                    + "union is an ownership claim. Round 21 gave it a bare `null` foreign "
                    + "lookup; round 22 measured that this declines on EVERY cross-module alias, "
                    + "including the unambiguous unfiltered import, so both now share the same "
                    + "scope-VALIDATED step — the validation is what closes the same-name "
                    + "collision, not the decline"),
        };

    /// <summary>
    /// Every file that BOTH traverses alias declarations AND resolves a variant
    /// domain — the two things a first-family walk must do — with the number of
    /// each signature it currently contains and a reason it is not a
    /// hand-rolled variant-domain walk.
    /// <para>
    /// The axis is the QUESTION, not the spelling. Keying on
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
    /// gate cannot close that. It is a safety net, not the rule — the rule is that
    /// <see cref="Compiler.Analysis.VariantDomains.ResolveThroughAliases"/> owns scope
    /// continuation, so a consumer receives the scope as a parameter instead of
    /// rediscovering the rule, and that is pinned by tests which EXECUTE.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, (int AliasSites, int DomainSites, string Reason)>
        AllowedDomainWalkers =
        new(StringComparer.Ordinal)
        {
            ["src/Trulic.Compiler/Analysis/OrderabilityAnalyzer.cs"] =
                (1, 2, "the alias BaseType occurrence enumerates declared Map type positions, while "
                    + "the two domain lookups read effective union/error payloads; alias resolution "
                    + "itself delegates to ModuleAnalysis.ResolveBaseType"),
            ["src/Trulic.Compiler/Analysis/VariantDomains.cs"] =
                (2, 8, "VisibleAlias delegates to the declaration owner; the remaining walks are the owner itself and the index's domain of a constrained alias's own "
                    + "rejections, read off that alias's checks by its own name with no chain (#751), "
                    + "and the same domain of a shape's or an entity's own rejections, read off the "
                    + "record's checks by its own name"),
            ["src/Trulic.Compiler/CodeGen/TypeEmitter.cs"] =
                (7, 1, "keeps no walk to a domain. Its BaseType mentions spell the alias struct over "
                    + "its base, and one asks ModuleAnalysis.StringAliasHops, the owner, whether the "
                    + "chain ends at String (#825); its one domain lookup is AliasRejectionKinds.DomainOf, "
                    + "the alias's OWN inline rejections read off its own checks, with no chain (#751)"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.ForeignVariantValues.cs"] =
                (5, 2, "routes the target and value-owner walks through ResolveUnionEntry; the "
                    + "value side no longer performs a separate direct domain lookup. The added alias mention "
                    + "pairs a direct verify-row value with the alias declaration's BaseType through "
                    + "ModuleAnalysis, and its own remaining "
                    + "loops are ResolveContainerShape, whose destination is a type carrying TYPE "
                    + "ARGUMENTS, and its scalar sibling ResolveScalarBaseName, whose destination "
                    + "is a PRIMITIVE NAME — the `LocalDateTime` position the instant-literal rule "
                    + "answers for (#724). Neither can end at a variant domain, so neither is a "
                    + "first-family walk: a union is not a container and not a primitive"),
            ["src/Trulic.Compiler/Analysis/UfcsRewriter.cs"] =
                (3, 10, "routes its ONE walk through the owner and keeps none of its own. The three "
                    + "BaseType mentions are not traversals: two build a single scope level "
                    + "(BuildAliasScope's visible map and its poison-on-conflict comparison) and "
                    + "one binds `value` in an alias check clause. Of the ten domain lookups, "
                    + "eight are unrelated to aliases (the error union a rejecting callee declares, "
                    + "read by the handling form in the callee's own module (#860), a variant "
                    + "payload's type, the construction "
                    + "position's owner segment, and VariantValueUnionType's single-hop DomainOf — "
                    + "a variant-VALUE head like `Channel.RowFailure` is checked against the "
                    + "visible domain index directly and never walks a chain; an alias-named head "
                    + "declines — plus an owned built-in match subject's payload domain, and the "
                    + "union a Color Color head names, read by its own name with no chain (#1127), and "
                    + "whether a module-qualified construction's owner is the visible one, read by "
                    + "its own name with no chain (#694), and whether code gen must spell a union by "
                    + "its global name because the import list hides it, read by its own name with "
                    + "no chain (#694), and the cases of the union-variant index, read from the "
                    + "domain that owns each name so a private namesake lends none, with no chain) and two "
                    + "are the chain's ENDPOINTS — the direct union hit, and the "
                    + "terminal name resolved in AliasEntry.UltimateOwner's scope"),
            ["src/Trulic.Compiler/Analysis/RejectionChannels.cs"] =
                (1, 5, "keeps no walk to a domain. Its one BaseType mention is ChainOf, which lists "
                    + "an alias and its bases for their CHECKS — the inline rejections a verify row "
                    + "may name bare — through ModuleAnalysis.AliasDeclarationsOf, and ends at no "
                    + "variant domain. Its domain lookups resolve a `rejects` channel's owner by its "
                    + "own name with no chain: a whole declared error, and the alias, shape or entity "
                    + "whose inline rejections a channel names (#751); the alias form of DomainOf "
                    + "forwards to the one that reads any type's own checks, which HandledOwners "
                    + "also reads for an alias's own rejections"),
            ["src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs"] =
                (1, 8, "routes the union half of ResolveSubjectDomain through the owner. The "
                    + "governed-write analyzer now reads BoundSites and removed one private traversal "
                    + "and one domain lookup. Its remaining walks — the no-module-set exhaustiveness fallback and the "
                    + "TRULIC2065 message — now share ONE scope-validated hop (ScopedStep), which "
                    + "is why the traversal count fell from 3 to 2 in round 22. Round 21 had "
                    + "written that rule twice and the second copy was a bare `null`; sharing it "
                    + "makes the two agree by construction, and a mutation to the shared check "
                    + "fails BOTH consumers' tests at once. The seventh domain lookup is "
                    + "AliasedVariantDomain, which ResolveMatchSubject asks when the subject's "
                    + "declared type is an alias: it takes the SAME two routes this file already "
                    + "took — the scoped DomainThroughAliases when a module set is in hand, and "
                    + "the scope-validated ScopedStep fallback otherwise — so TRULIC2077 reaches "
                    + "an aliased subject on exactly the terms TRULIC2097 already did. The eighth "
                    + "is BoundVariantDomain, which asks AliasedVariantDomain for the union the "
                    + "BINDER named when the arm-name resolver declined; it adds a caller, not a "
                    + "route. A payload field's alias is resolved by UfcsRewriter through the "
                    + "shared ModuleAnalysis owner before it qualifies a nested union pattern "
                    + "(probes/679-alias-typed-union-subpattern). The ninth is "
                    + "BoundVariantDomain's own last resort, which reads the union out of the "
                    + "module that DECLARED it when a selective import hides it from the "
                    + "consumer — one lookup in a module the caller already holds, not a walk. "
                    + "ReportBareNameOverHandling and its DomainOf lookup went with the handling-form "
                    + "rules D16 deletes (#1241): a lowercase name binds and a PascalCase one is a "
                    + "case, so ForeignVariantPatternAnalyzer judges the arm as it judges any other"),
            ["src/Trulic.Compiler/Analysis/TraitEqualityAnalyzer.cs"] =
                (2, 1, "two unrelated questions in one file: the alias mentions walk a constrained "
                    + "alias declaration's own checks and verify rows with `value` typed as its base "
                    + "(no chain is followed), and the one domain lookup reads the "
                    + "handling form's error union by its own name (DomainOf on the resolved entry, no "
                    + "chain) so a kind's payload binding is typed from the union's EffectiveVariants, "
                    + "an injected kind included, as VariantOwnershipRatchetTests requires"),
            ["src/Trulic.Compiler/Analysis/ModuleAnalysis.cs"] =
                (11, 4, "two SEPARATE questions in one file, not one walk: the type-resolution family "
                    + "(base resolution, declared identity, slot compatibility and equality, all retaining each TypeRef's "
                    + "declaring module, including the occurrence-bound conversion path and AliasCall's direct-base binding) and the domain projections, "
                    + "which read VisibleUnions, an already-resolved BoundType, or the shared VariantDomains index when a construct head may be a local variant. "
                    + "Four fewer walks since #1241: the TypeRef forms of ValueFitsSlot and HasDeclaredEquality and their "
                    + "scope-retaining helpers had no caller left. One more since Codex round 3 on #1286: AliasChainContains' "
                    + "BoundType form binds each alias's base in its declaring module, so the first hop of an alias chain is "
                    + "compared by identity, not by name. FieldAliasBasesDisagree compares accessible direct base names in the caller scope; "
                    + "it does not follow a chain or resolve a domain"),
            ["src/Trulic.Compiler/Docs/DocSystemBuilder.Relationships.cs"] =
                (1, 2, "independent displayed positions: an alias contributes its direct base; "
                    + "unions and errors contribute effective variant payloads. Neither follows an alias chain"),
            ["src/Trulic.Compiler/CodeGen/CrossModuleGraph.cs"] =
                (1, 1, "alias mentions are declaration-kind switch arms collecting exported names; "
                    + "the domain lookup is a single DomainOf per declaration, with no chain"),
            ["src/Trulic.Compiler/Analysis/UndefinedReferenceAnalyzer.cs"] =
                (1, 1, "two SEPARATE questions in one file, and neither walks a chain: the alias "
                    + "mention is ONE hop off each VISIBLE alias (the first base is spellable "
                    + "regardless of what lies past it), and the chain's END is CONSUMED from the "
                    + "owner — DomainThroughAliases per visible alias — after the one-hop-only "
                    + "version fired TRULIC2002 on the terminal union of a chain whose middle hop "
                    + "the import filter hid (#641 review; probe 636-hidden-alias-chain-head). "
                    + "The domain lookup is a single DomainOf per entry building the "
                    + "known-variant-name set"),
            ["src/Trulic.Compiler/Analysis/TypeChecker.cs"] =
                (1, 2, "two SEPARATE questions in one file, and the domain side walks no chain: the "
                    + "alias mention is a type-alias declaration's own base handed to CheckTypeRef "
                    + "(TRULIC2001 resolves ONE name), while the two domain lookups are the "
                    + "ENDPOINTS of the rejection-channel comparison — which declaration each "
                    + "side's `rejects` clause names, the callee's resolved in its own module's "
                    + "index and the caller's in the checked module's (#714). Each is a single "
                    + "first-wins DomainOf, the same endpoints and the same scope order the "
                    + "emitter's half of the comparison uses; the two halves must agree, so "
                    + "neither may grow a walk the other lacks. An ALIAS-named error channel is "
                    + "simply not found, and the refusal declines — the conservative answer here, "
                    + "because a refusal of a SHARED channel would reject a program that compiles"),
            ["src/Trulic.Compiler/CodeGen/ManifestEmitter.cs"] =
                (5, 2, "three SEPARATE questions in one file, and none walks a chain to a "
                    + "domain: the alias mention reads the BASE of each alias "
                    + "`VisibleDeclarations` yields, building the one-hop index the expectation "
                    + "lift consults for its outermost NAME only. The other alias mentions enumerate "
                    + "direct alias verification and target-type its input and expectation against "
                    + "the declaration's direct BaseType. (#1241 adds one: the direct row declares its expectation local at that BaseType.) The two domain lookups "
                    + "are single first-wins DomainOf calls over names the emitter already "
                    + "holds — whether a slot's declared type declares the bare head a payload "
                    + "value writes (ADR-0030), and the declaring identity used to qualify a "
                    + "projection variant type position. An expected event's union is read from "
                    + "the typed table, not looked up (#1374). None is a chain: an alias-named slot resolves to no domain "
                    + "and the value is left for the coercion owner to lower, which is the "
                    + "decline. The member a `rejects` row names is resolved by "
                    + "`RejectionForms`, not here. The lift deliberately does NOT continue "
                    + "through the base: a chain resolved "
                    + "over the CONSUMER's names re-binds an imported alias's internal link "
                    + "(probes/602-alias-chain-intermediate-collision), so the walk that stops "
                    + "at one hop is the correct one here"),
        };

    private static readonly Regex OwnerCall = new(
        @"ResolveThroughAliases\s*<", RegexOptions.Compiled);

    private static readonly Regex AliasTraversal = new(@"\.BaseType\b", RegexOptions.Compiled);
    private static readonly Regex DomainLookup = new(@"\bDomainOf\s*\(", RegexOptions.Compiled);

    private static IEnumerable<string> ProductionFiles()
    {
        var root = GoldenFile.RepoRoot();
        foreach (var project in ScannedProjects())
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

    /// <summary>
    /// File text with every COMMENT and STRING LITERAL removed, so the counts
    /// measure code and nothing else. Doc comments describe this rule
    /// constantly, and an emitted-source string could contain either signature;
    /// both would be pure false positives, and a gate that fires on prose is one
    /// people learn to silence.
    /// <para>
    /// A declaration still counts as a site — deliberately. Excluding it needs
    /// pattern-matching on modifiers and return types, which is exactly the
    /// fragile spelling-based rule this gate avoids; and adding a
    /// <c>DomainOf</c> overload to the owner is a change a reviewer should
    /// glance at anyway. So the numbers below are "declarations plus calls", and
    /// an overload moves one by design rather than by accident.
    /// </para>
    /// </summary>
    private static string CodeOf(string path)
    {
        var text = File.ReadAllText(path);
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = Math.Min(i + 2, text.Length);
                continue;
            }

            // Raw string literal: an opening run of three or more quotes is
            // closed by a run of the same length.
            if (c == '"' && i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"')
            {
                var quotes = 0;
                while (i + quotes < text.Length && text[i + quotes] == '"') quotes++;
                var fence = new string('"', quotes);
                i += quotes;
                var end = text.IndexOf(fence, i, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + quotes;
                continue;
            }

            if (c == '@' && i + 1 < text.Length && text[i + 1] == '"')
            {
                i += 2;
                while (i < text.Length)
                {
                    if (text[i] != '"') { i++; continue; }
                    if (i + 1 < text.Length && text[i + 1] == '"') { i += 2; continue; }
                    i++;
                    break;
                }
                continue;
            }

            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == quote) { i++; break; }
                    i++;
                }
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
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
            // ONE stripper for BOTH frozen signatures. Counting doc comments
            // out but leaving `//` comments and emitted-source string literals
            // in would make this half of the gate answer a different question
            // from the other half, and the claim "the counts read code" true of
            // neither reliably.
            var count = signature.Count(CodeOf(Path.Combine(root, rel)));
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
    public void CodeOf_StripsCommentsAndLiterals_SoProseCannotMoveACount()
    {
        // The counts are only meaningful if they measure CODE. Every form below
        // mentions both signatures and must contribute nothing: a gate that
        // fires when someone writes about the rule in a comment is one that gets
        // silenced, and the allow-list then means nothing.
        // Assembled from parts rather than one literal: the fixture must itself
        // contain a raw string, and nesting those is unreadable.
        // All THREE frozen signatures, because both gates now share this
        // stripper: `AssertFrozen` counting `ResolveThroughAliases<` and the
        // domain-walk gate counting `DomainOf(` / `.BaseType`.
        const string Both = "DomainOf( and .BaseType and ResolveThroughAliases<";
        var q = '"';
        var triple = new string(q, 3);
        var fixture = string.Join("\n",
        [
            $"// {Both} in a line comment",
            $"/// <summary>{Both} in a doc comment</summary>",
            $"/* {Both} in a block comment */",
            "class Sample",
            "{",
            $"    const string A = {q}{Both} in a string{q};",
            $"    const string B = @{q}{Both} verbatim{q};",
            $"    const string C = {triple}",
            $"        {Both} raw",
            $"        {triple};",
            $"    const char Q = '{q}';",
            "}",
        ]);

        var path = Path.Combine(Path.GetTempPath(), $"alias-gate-{Guid.NewGuid():N}.cs");
        File.WriteAllText(path, fixture);

        try
        {
            var code = CodeOf(path);
            Assert.Equal(0, DomainLookup.Count(code));
            Assert.Equal(0, AliasTraversal.Count(code));
            Assert.Equal(0, OwnerCall.Count(code));
            // …and the stripper must not have eaten the code around them.
            Assert.Contains("class Sample", code, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CodeOf_KeepsRealSites()
    {
        // The other direction, so the test above cannot be satisfied by a
        // stripper that deletes everything.
        var path = Path.Combine(Path.GetTempPath(), $"alias-gate-{Guid.NewGuid():N}.cs");
        File.WriteAllText(path, """
            class Sample
            {
                object? M(object x) => VariantDomains.DomainOf(x);
                object? N(TypeAliasDecl a) => a.BaseType;
                object? O() => VariantDomains.ResolveThroughAliases<object>(null!, null, null!, null, out _);
            }
            """);

        try
        {
            var code = CodeOf(path);
            Assert.Equal(1, DomainLookup.Count(code));
            Assert.Equal(1, AliasTraversal.Count(code));
            Assert.Equal(1, OwnerCall.Count(code));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// AN OWNER THAT THREADS A VALUE TO A CALLBACK HAS NOT ENFORCED ANYTHING —
    /// IT HAS OFFERED. Threading <c>(name, scopeModule)</c> to one lambda
    /// is precisely what a <c>_</c> can discard, silently. That is the limit of
    /// scope continuation by parameter, and the answer is structural rather than
    /// procedural: the owner takes TWO lookups and picks which one a hop
    /// gets, so a consumer that cannot resolve in another module's scope passes
    /// null and the walk DECLINES at the boundary. The home lookup is never
    /// invoked for a foreign hop, so "resolve it at home instead" is not an
    /// available answer rather than merely a discouraged one.
    /// <para>
    /// What is still not enforceable in C#: a consumer may pass a foreign lookup
    /// that ignores its module argument. Two do — both reading the unscoped
    /// <c>_aliasBaseByName</c>, which is #643, documented at its construction
    /// and probed. The difference is that it is a second lambda discarding a
    /// NON-NULL module name, which a reviewer sees, rather than an underscore in
    /// the middle of one.
    /// </para>
    /// </summary>
    [Fact]
    public void TheOwnerPicksTheLookupPerHop_SoDiscardingTheScopeIsNotOnOffer()
    {
        // The structural half: two lookups, the foreign one NULLABLE (that is
        // how a consumer declines) and taking a NON-NULL module name (that is
        // how it cannot be confused with home). If this collapses back to one
        // step taking `string?`, scope continuation has gone back to being
        // something each consumer may quietly opt out of.
        var owner = File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src/Trulic.Compiler/Analysis/VariantDomains.cs"));
        Assert.Contains(
            "Func<string, (TDomain? Domain, TypeRef? AliasBase, string? DeclaringModule)> stepAtHome",
            owner, StringComparison.Ordinal);
        Assert.Contains(
            "Func<string, string, (TDomain? Domain, TypeRef? AliasBase, string? DeclaringModule)>?\n"
            + "            stepInDeclaringModule",
            owner.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("string? consumingModule", owner, StringComparison.Ordinal);
        // …and the boundary rule itself, not just its signature.
        Assert.Contains(
            "if (scopeModule is not null && stepInDeclaringModule is null)",
            owner, StringComparison.Ordinal);
    }
}
