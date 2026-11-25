using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Convergence gates for the shared binder traversals (#394, recommendation
/// B/C): a node the binder forgets to descend into is a SILENT PASS for every
/// consumer — a <c>table</c> or <c>match</c> nested in it never surfaces as a
/// verification obligation, a guard referencing a name through it is never
/// seen by shadow-dropping, and a <c>self.&lt;field&gt;</c> inside it is never
/// normalized. Every concrete <see cref="AstNode"/> subtype that can host an
/// expression/statement child must therefore have an explicit case in EACH of
/// the traversal owners — <see cref="BoundSites"/>.Visit (the
/// scope/guard-threading site walk), <see cref="AstWalk"/>.Children (the flat
/// child enumeration <see cref="FreeIdentifiers"/> rides on),
/// <see cref="SelfFieldNormalizer"/>.Normalize (the rewriter), and
/// <see cref="MatchBindingShadowRenamer"/>.Rewrite (the #596 shadow-rename
/// rewriter, where a missed node is an unrewritten reference → CS0103 in the
/// emitted C#) — or be listed
/// in <see cref="AllowedWithoutCase"/> with a reason. Enumerated by reflection
/// over the AST assembly; the handled set is read from each method's IL, so
/// the assertion tracks the actual switch rather than a hand-maintained
/// mirror.
/// <para>
/// That axis is about the INTERIOR of an expression. The other axis — which
/// ROOTS reach the walkers at all — is
/// <see cref="EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots"/>, and
/// it is derived from the emitters rather than from the AST's shape. Three
/// successive rounds of the same #616 defect got through shape-derived gates
/// because each new lowered position had to be predicted; a gate that needs
/// manual extension to see a new case is the next bug.
/// </para>
/// </summary>
public class BindingWalkConvergenceTests
{
    // Child-bearing AstNode subtypes that intentionally have NO dedicated case
    // in the expression/statement walkers, each with the reason it is still
    // covered.
    //
    //  - INLINE holders: their expression/statement children are walked inside
    //    the parent node's case (MatchExpr walks its arms, TableExpr its rows,
    //    IndexedFieldAssignment its segments), so a node nested in them is
    //    reached without a case of their own.
    //  - DECLARATION / structural nodes: executable code inside these is lifted
    //    out by CodeRootEnumerator (function bodies, check conditions,
    //    transition targets, projection blocks, …) and handed to the walkers as
    //    a root, so the walkers never see the declaration node itself.
    private static readonly IReadOnlyDictionary<string, string> AllowedWithoutCase =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Inline child holders — walked by the parent case.
            ["MatchArm"] = "walked inline by the MatchExpr case (pattern/guard/body)",
            ["TableRow"] = "walked inline by the TableExpr case (patterns/result)",
            ["PathSegment"] = "walked inline by the IndexedFieldAssignment case (segment index)",

            // Declaration / structural nodes — executable code is lifted to a
            // walker root by CodeRootEnumerator, not reached by walking the
            // declaration itself.
            ["ModuleDecl"] = "top-level container; declarations are enumerated by CodeRootEnumerator",
            ["TypeAliasDecl"] = "alias check conditions are lifted by CodeRootEnumerator",
            ["ShapeDecl"] = "shape checks/transitions are lifted by CodeRootEnumerator",
            ["EntityDecl"] = "entity checks/transitions are lifted by CodeRootEnumerator",
            ["UnionDecl"] = "union variants carry no expression body",
            ["UnionVariant"] = "variant payload fields carry no expression body",
            ["ErrorDecl"] = "error variants carry no expression body",
            ["EnumDecl"] = "enum members carry no expression body",
            ["EnumMember"] = "member discriminant and alias are literals; no expression body",
            ["TraitDecl"] = "trait fields carry no expression body",
            ["FieldDecl"] = "field default/type are not walker code roots",
            ["ParamDecl"] = "parameter type only; no expression body",
            ["FunctionDecl"] = "function body/checks are lifted by CodeRootEnumerator",
            ["TagDecl"] = "tag fields carry no expression body",
            ["TagApplication"] = "tag argument values are lifted by ExpressionRootEnumerator",
            ["TransitionsBlock"] = "transition entries are lifted by CodeRootEnumerator",
            ["TransitionEntry"] = "transition arrows are lifted by CodeRootEnumerator",
            ["TransitionArrow"] = "arrow target/with-updates are lifted by CodeRootEnumerator",
            ["HandlesGroup"] = "a group's facts are lifted by CodeRootEnumerator",
            ["ExampleBlock"] = "example assignment values are lifted by ExpressionRootEnumerator",
            ["VerifyBlock"] = "verify rows are lifted to a walker root by ExpressionRootEnumerator",
            ["VerifyAssertion"] = "verify inputs/expectation are lifted by ExpressionRootEnumerator",
            ["VerifyExpectation"] = "verify expectation values are lifted by ExpressionRootEnumerator",
            ["VerifyPatternItem"] = "verify pattern items are lifted by ExpressionRootEnumerator",
            ["ForallBlock"] = "forall rows are lifted to a walker root by ExpressionRootEnumerator",
            ["ForallBinding"] = "quantifier binding type only; no expression body",
            ["CheckClause"] = "check condition/rejects-expr are lifted by CodeRootEnumerator",
            ["ImplementBlock"] = "trait field alias mappings carry no expression body",
            ["ProjectionDecl"] = "retired (#744): TRULIC2160, and SemanticAnalyzer drops it before any walker runs",
            ["WhenHandler"] = "retired with ProjectionDecl (#744): no walker runs over a handler body",
            ["TypeRef"] = "type structure only; can never host walker-rooted code",
            ["TypeCasePattern"] = "a type case in a pattern (`List<Money>`, #1241 D8b); its one child is a TypeRef",
            ["QualifiedIdentifierExpr"] = "a dotted name; its head type arguments (`Box<Integer>.Empty`) are type structure only",
        };

    public static IEnumerable<object[]> Walkers()
    {
        yield return new object[] { "BoundSites.Visit" };
        yield return new object[] { "AstWalk.Children" };
        yield return new object[] { "SelfFieldNormalizer.Normalize" };
        yield return new object[] { "MatchBindingShadowRenamer.Rewrite" };
        // The mutation core's identity-replacement rewriter (a missed node
        // would silently drop a variant whose site sits inside it).
        yield return new object[] { "MutationRewriter.Replace" };
    }

    [Theory]
    [MemberData(nameof(Walkers))]
    public void EveryChildBearingAstNode_HasAWalkerCase_OrIsAllowListed(string walker)
    {
        var childBearing = ConcreteAstNodeTypes()
            .Where(HasAstNodeChild)
            .ToList();
        Assert.NotEmpty(childBearing);

        var handled = DispatchedTypes(WalkerMethod(walker));

        // The gate must not pass vacuously: if IL reflection ever stops seeing
        // the switch (an iterator rewrite, an expression-tree refactor), the
        // dispatched set collapses and this fails loudly instead of the main
        // assertion silently passing an unwalked node.
        Assert.Contains(typeof(TableExpr), handled);
        Assert.Contains(typeof(MatchExpr), handled);
        Assert.Contains(typeof(Block), handled);

        var unaccounted = childBearing
            .Where(t => !handled.Contains(t) && !AllowedWithoutCase.ContainsKey(t.Name))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            $"AstNode subtype(s) host expression/statement children but have no {walker} case "
            + "and are not allow-listed (a node nested in them would be a SILENT PASS for every "
            + "consumer of the binder). Add a case to the walker, or an entry to AllowedWithoutCase "
            + "with a reason: " + string.Join(", ", unaccounted));
    }

    // ---- Arm-pattern binder readers ------------------------------------------

    /// <summary>
    /// Every SPELLING an arm pattern has, and the name each one binds. The
    /// axis is pattern FORM rather than AST node type, because the defect this
    /// gate exists for was a node kind no reader knew about: a gate keyed on
    /// the types a reader already dispatches cannot see the one it is missing.
    /// <para>
    /// <c>Some(v)</c> parses to its own <c>SomeExpr</c> node rather than a call
    /// over <c>Some</c>, and <c>ExpressionTypes.ArmBindingIdentifiers</c> and
    /// <c>ArmBindingPositions</c> — two switches over one question — knew only
    /// call shapes. The binder was invisible to every consumer that asks what
    /// an arm binds, while <c>BoundSites</c>, <c>SelfFieldNormalizer</c> and
    /// <c>MatchBindingShadowRenamer</c> each carried a case for it. It cost a
    /// false TRULIC2002 on legal code (#725) and a divisor that escaped the
    /// zero rule (#874 review).
    /// </para>
    /// <para>
    /// Behavioural on purpose: the arm body REFERENCES the bound name, so a
    /// reader that cannot see the binder fails with an undefined reference
    /// rather than by disagreeing with another accessor. The arm is
    /// BLOCK-BODIED, and that is the whole gate: a single-expression arm
    /// resolves the name by another route and stays green with the binder
    /// reader blind, which is what `probes/725-option-block-arm-binding`
    /// separates. Written with `=> v` this theory passed with the defect
    /// present. This axis reaches
    /// <c>ArmBindingIdentifiers</c>; <c>TheTwoArmBinderReaders_DispatchOnTheSameNodeKinds</c>
    /// is what reaches <c>ArmBindingPositions</c>. That reader's
    /// <c>SomeExpr</c> case is LIVE: <c>ExtendWithArmBindings</c> no longer
    /// returns before the positions are read, so deleting it turns
    /// <c>DivisionGuardAnalyzerTests.AnArmBinderOverANonNumericParameter_DoesNotInheritItsType</c>
    /// red.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string, string> ArmPatternSpellings()
    {
        var data = new TheoryData<string, string, string, string>();
        // form id, the subject's declared type, the arm pattern, the other arm
        data.Add("positional-variant", "Wrapper", "Wrapped(v)", "Empty");
        data.Add("named-variant", "Wrapper", "Wrapped { V: v }", "Empty");
        data.Add("qualified-variant", "Wrapper", "Wrapper.Wrapped(v)", "Empty");
        data.Add("option-some", "Option<Decimal>", "Some(v)", "None");
        // NESTED, both ways round. A binder below one layer is bound by the
        // same readers and typed by walking the pattern and the subject's type
        // down together; each direction was a live CS8510 until it was
        // (`probes/874-a-nested-some-payload-takes-the-variants-type`,
        // `probes/874-a-variant-payload-option-binder-is-typed`).
        data.Add("variant-under-some", "Option<Wrapper>", "Some(Wrapped(v))", "_");
        data.Add("some-under-variant", "Boxed", "Holds(Some(v))", "Bare");
        return data;
    }

    [Theory]
    [MemberData(nameof(ArmPatternSpellings))]
    public void EveryArmPatternSpelling_BindsItsPayloadWhereBindersAreRead(
        string form, string subject, string pattern, string other)
    {
        var module = TrulicParser.Parse($$"""
            module Test.ArmBinders

            union Wrapper {
              Wrapped(V: Decimal)
              Empty
            }

            union Boxed {
              Holds(Inner: Option<Decimal>)
              Bare
            }

            pure Read(w: {{subject}}): Decimal
            {
              match w {
                {{pattern}} => {
                  return v;
                }
                {{other}} => return 0.0
              };
            }
            """);

        var undefined = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UndefinedSymbol)
            .ToList();

        Assert.True(undefined.Count == 0,
            $"The `{form}` arm pattern `{pattern}` binds `v`, but a reader of "
            + "arm binders cannot see it — `v` is reported undefined in the arm body. "
            + "Both `ExpressionTypes.ArmBindingIdentifiers` and `ArmBindingPositions` need a case "
            + "for this pattern's node kind; they are two switches over one question and a "
            + "kind missing from either is invisible to every consumer.\n"
            + string.Join("\n", undefined.Select(d => $"{d.Code}: {d.Message}")));
    }

    /// <summary>
    /// The SAME spellings, crossed against the shadow renamer — a FOURTH
    /// reader of what an arm pattern binds, and the only one that must rewrite
    /// the binder rather than merely report it. It decides a rename from
    /// <c>ExpressionTypes.ArmBoundNames</c> and then rewrites the pattern from
    /// its own switch, so a spelling one knows and the other does not renames
    /// the arm body's USES and leaves the binder alone: the emitted C# then
    /// declares one name and reads another.
    /// <para>
    /// Sharing <see cref="ArmPatternSpellings"/> is the point — a spelling
    /// added there crosses this reader too, rather than needing to be
    /// remembered here.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ArmPatternSpellings))]
    public void EveryArmPatternSpelling_RenamesItsBinderWithItsUses(
        string form, string subject, string pattern, string other)
    {
        // `v` is also a PARAMETER, so the arm binder collides with the emitted
        // method's own C# parameter and the renamer must act.
        var module = TrulicParser.Parse($$"""
            module Test.ArmRename

            union Wrapper {
              Wrapped(V: Decimal)
              Empty
            }

            union Boxed {
              Holds(Inner: Option<Decimal>)
              Bare
            }

            pure Read(v: Decimal, w: {{subject}}): Decimal
            {
              match w {
                {{pattern}} => {
                  return v;
                }
                {{other}} => return 0.0
              };
            }
            """);

        var fn = MatchBindingShadowRenamer.RewriteModule(module)
            .Declarations.OfType<FunctionDecl>().Single();
        var arm = FirstArm(fn.Body!);
        var binders = ExpressionTypes.ArmBoundNames(arm.Pattern).ToList();
        var read = ReturnedName(arm.Body);

        // The fixture collides `v` with a PARAMETER, so a rename is owed. Ask
        // for it first: `binders.Contains(read)` is trivially true when
        // nothing was renamed at all, so on its own it cannot express the one
        // state this fixture exists to produce.
        Assert.True(
            !string.Equals(read, "v", StringComparison.Ordinal),
            $"The `{form}` arm binds `v`, which the emitted method already takes as a "
            + "C# parameter. Nothing was renamed, so the arm's local collides (CS0136) — "
            + "the defect this renamer exists to prevent.");

        Assert.True(
            binders.Contains(read, StringComparer.Ordinal),
            $"The `{form}` arm pattern `{pattern}` had its body's use of the payload "
            + $"renamed to `{read}`, but the pattern still binds [{string.Join(", ", binders)}]. "
            + "The renamer decides the rename from `ArmBoundNames` and rewrites the pattern "
            + "from its own switch; a spelling missing from the second declares one name and "
            + "reads another, which is a C# compile error on a program analysis passed.");
    }

    private static MatchArm FirstArm(AstNode node)
    {
        if (node is MatchExpr { Arms.Count: > 0 } match) return match.Arms[0];
        foreach (var child in AstWalk.Children(node))
            if (FirstArmOrNull(child) is { } found) return found;
        throw new InvalidOperationException("No match arm in the rewritten module.");
    }

    private static MatchArm? FirstArmOrNull(AstNode node)
    {
        if (node is MatchExpr { Arms.Count: > 0 } match) return match.Arms[0];
        foreach (var child in AstWalk.Children(node))
            if (FirstArmOrNull(child) is { } found) return found;
        return null;
    }

    /// <summary>The name the arm body returns — the payload's one use.</summary>
    private static string ReturnedName(AstNode body)
    {
        if (body is ReturnStatement { Value: IdentifierExpr id }) return id.Name;
        foreach (var child in AstWalk.Children(body))
            if (ReturnedNameOrNull(child) is { } found) return found;
        throw new InvalidOperationException("The arm body returns no bare identifier.");
    }

    private static string? ReturnedNameOrNull(AstNode node)
    {
        if (node is ReturnStatement { Value: IdentifierExpr id }) return id.Name;
        foreach (var child in AstWalk.Children(node))
            if (ReturnedNameOrNull(child) is { } found) return found;
        return null;
    }

    /// <summary>
    /// Pattern-position node kinds that BIND nothing, so no reader needs a
    /// case. Each is a claim about the form, not a waiver.
    /// </summary>
    private static readonly Dictionary<string, string> NonBindingPatternKinds =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // The corpus driver is arithmetic — `Ready(4 / 2)`, the shape the
            // zero rule reaches through reflection and the binder walk does not.
            ["BinaryExpr"] = "arithmetic or relational pattern (`4 / 2`, `> 100`) — computes, never binds",
            ["UnaryExpr"] = "negated comparison operand (`> (-1)`) — constrains, never binds",
            ["FieldAssignment"] = "named-destructuring carrier; ConstructExpr's case reads its Value",
            ["MemberAccessExpr"] = "member read in pattern position (`limits.Heavy`) — computes, never binds",
            // The corpus driver is probes/880-a-list-literal-sub-pattern.
            ["ListExpr"] = "list literal in pattern position (`Items: [Color.Red]`) — not a pattern form (#880); the emitter writes a construction, never binds",
            ["QualifiedIdentifierExpr"] = "a qualified variant or constant (`Status.Draft`) — names a value, never binds",
        };

    private static IEnumerable<AstNode> Descend(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var deeper in Descend(child))
                yield return deeper;
    }

    /// <summary>
    /// Every pattern position under <paramref name="root"/>.
    /// <c>AstWalk.Children</c> does not yield the <c>MatchArm</c> /
    /// <c>TableRow</c> wrappers, so the pattern edges are reached through their
    /// owners.
    /// </summary>
    private static IEnumerable<AstNode> PatternRoots(AstNode root)
    {
        foreach (var node in Descend(root))
        {
            if (node is MatchExpr match)
            {
                foreach (var arm in match.Arms) yield return arm.Pattern;
            }
            else if (node is TableExpr table)
            {
                foreach (var row in table.Rows)
                    foreach (var pattern in row.Patterns)
                        yield return pattern;
            }
        }
    }

    /// <summary>
    /// Every <c>.trulic</c> file in the repository's corpus, which is what the
    /// three sweeps below take their axis from. One owner: the corpus moved
    /// once (<c>probes/</c> to the E2E project) and three copies of the list
    /// would have been three silent 145-file walks past a floor written for
    /// 300.
    /// <para>
    /// The floor is asserted HERE rather than at each caller, so a directory
    /// that disappears fails loudly instead of shrinking the population a
    /// sweep believes it covered.
    /// </para>
    /// </summary>
    private static List<string> CorpusFiles()
    {
        var roots = new[]
        {
            "examples",
            "stdlib",
            Path.Combine("src", "Trulic.Compiler.Tests.E2E", "probes"),
            "samples",
        };

        var missing = roots
            .Where(d => !Directory.Exists(Path.Combine(GoldenFile.RepoRoot(), d)))
            .ToList();
        Assert.True(missing.Count == 0,
            "These corpus directories do not exist, so every sweep over them is reading less "
            + "than it thinks: " + string.Join(", ", missing) + ".");

        var files = roots
            .SelectMany(d => Directory.GetFiles(
                Path.Combine(GoldenFile.RepoRoot(), d), "*.trulic", SearchOption.AllDirectories))
            .ToList();

        Assert.True(files.Count > 300, $"the corpus walk found {files.Count} files");
        return files;
    }

    /// <summary>
    /// Every node kind that REACHES a pattern position in the corpus is one the
    /// arm-binder readers dispatch, or is named as binding nothing.
    /// <para>
    /// The axis is DERIVED from parsed programs, never from either reader's
    /// dispatch set — which is what lets it catch a kind missing from BOTH,
    /// the property containment cannot have. A failure names the kind and one
    /// corpus file that spells it; WHICH file is enumeration order, so the
    /// message reports it rather than this comment promising one.
    /// </para>
    /// <para>
    /// Nested destructuring and decision-table rows ride along:
    /// <see cref="Descend"/> walks the whole pattern subtree, so
    /// <c>Holds(One(r))</c> contributes the inner <c>CallExpr</c> and a row's
    /// patterns are in the same walk. This proves the KIND is read; that the
    /// recursion works is <c>ArmBoundNamesTests</c>' nested rows, and the two
    /// are complementary.
    /// </para>
    /// <para>
    /// The limit, stated rather than left to be found: a corpus-derived axis
    /// is blind to a pattern form no corpus file uses. That is the corpus every
    /// other gate here trusts, and a new form already owes a probe.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryPatternPositionKind_IsReadByTheArmBinderReaders()
    {
        var files = CorpusFiles();

        var axis = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            ModuleDecl module;
            try { module = TrulicParser.Parse(File.ReadAllText(file)); }
            catch { continue; }

            foreach (var root in ExpressionRootEnumerator.Enumerate(module))
                foreach (var pattern in PatternRoots(root.Node))
                    foreach (var node in Descend(pattern))
                        if (HasAstNodeChild(node.GetType()))
                            axis.TryAdd(node.GetType().Name, Path.GetFileName(file));
        }
        Assert.Contains("CallExpr", axis.Keys);

        var dispatched =
            DispatchedTypes(IteratorMoveNext(typeof(ExpressionTypes), "ArmBindingIdentifiers"))
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);

        var unread = axis
            .Where(kv => !dispatched.Contains(kv.Key) && !NonBindingPatternKinds.ContainsKey(kv.Key))
            .Select(kv => $"{kv.Key} (e.g. {kv.Value})")
            .ToList();

        Assert.True(unread.Count == 0,
            "Node kind(s) reach a pattern position in the corpus but `ArmBindingIdentifiers` has no "
            + "case for them, so any name they bind is invisible to every consumer that asks "
            + "what an arm binds: " + string.Join(", ", unread)
            + ".\nAdd a case, or an entry to NonBindingPatternKinds saying what the form binds.");
    }

    /// <summary>
    /// Every pattern kind that BINDS a name is also one that can TYPE it.
    /// <c>ArmBindingIdentifiers</c> and <c>ArmBindingPositions</c> are two switches
    /// over one question, and a kind in the first but not the second binds a
    /// name nothing resolves a payload for — the quieter half of the defect
    /// above. Read out of the IL of each method separately, so the two sides
    /// come from different places.
    /// <para>
    /// Containment, not equality: <c>ArmBindingPositions</c> also dispatches
    /// <c>IdentifierExpr</c> inline, where <c>ArmBindingIdentifiers</c> reaches
    /// the same case through its shared sub-pattern helper. That asymmetry
    /// is structural and says nothing about which patterns either understands.
    /// </para>
    /// </summary>
    [Fact]
    public void TheTwoArmBinderReaders_DispatchOnTheSameNodeKinds()
    {
        // Both are iterators: the switch lives in the compiler-generated state
        // machine's MoveNext, not the stub method body.
        var names = DispatchedTypes(IteratorMoveNext(typeof(ExpressionTypes), "ArmBindingIdentifiers"));
        var positions =
            DispatchedTypes(IteratorMoveNext(typeof(ExpressionTypes), "ArmBindingPositions"));

        // Not vacuous: if IL reflection stops seeing either switch, both sets
        // collapse and a containment check would pass on nothing. A kind absent
        // from BOTH readers is
        // `EveryPatternPositionKind_IsReadByTheArmBinderReaders`' question, not
        // this one.
        Assert.Contains(typeof(CallExpr), names);
        Assert.NotEmpty(positions);

        var binds = names.Select(t => t.Name).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var types = positions.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var unTypeable = binds.Where(x => !types.Contains(x)).ToList();

        Assert.True(unTypeable.Count == 0,
            "Pattern kind(s) `ArmBindingIdentifiers` binds a name for, which "
            + "`ArmBindingPositions` cannot resolve a payload position for — the name binds "
            + "and nothing types it: " + string.Join(", ", unTypeable)
            + $".\nArmBindingIdentifiers=[{string.Join(",", binds)}] "
            + $"ArmBindingPositions=[{string.Join(",", types.OrderBy(x => x, StringComparer.Ordinal))}]");
    }

    /// <summary>
    /// Every division the EVALUATED walk reaches is one
    /// <c>BoundSites.Collect</c> collects. <c>DivisionGuardAnalyzer</c> reads
    /// the binders at a division out of a map keyed by the nodes
    /// <c>Collect</c> returns, and a division missing from that map has no
    /// binders to read — there is no fallback for it to take, by design, so a
    /// miss would silently decline where the rule should answer.
    /// The analyzer now rides <c>AstWalk.EvaluatedChildren</c> rather than
    /// reflecting over <c>AstNode</c> properties, so the two are the same
    /// owner's answer and agreement is structural rather than maintained.
    /// This holds that.
    /// <para>
    /// Each scope comes from <see cref="ExpressionRootEnumerator"/>, the same
    /// owner the analyzer reads. The comparison therefore covers every root
    /// and cannot stay green when only the function-body scope changes.
    /// </para>
    /// <para>
    /// EVALUATED divisions, which is the whole of what this rule asks the
    /// binder about. A division inside a PATTERN reaches no site — the walk
    /// does not enter one — and is resolved against the parameter list
    /// instead, so it belongs to no reconciliation. The restriction was a
    /// narrowing when it was added and is the property itself now.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryDivision_TheReflectionWalkReaches_IsCollectedByTheBinderWalk()
    {
        var files = CorpusFiles();

        var divisions = 0;
        var missed = new List<string>();
        foreach (var file in files)
        {
            ModuleDecl module;
            try { module = TrulicParser.Parse(File.ReadAllText(file)); }
            catch { continue; }

            var analysis = ModuleAnalysis.Build(module, [module]);
            foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            {
                var collected = BoundSites
                    .Collect(root, analysis, IsDivision)
                    .Select(site => site.Node)
                    .ToHashSet(ReferenceEqualityComparer.Instance);

                foreach (var node in DescendEvaluated(root.Node).Where(IsDivision))
                {
                    divisions++;
                    if (!collected.Contains(node))
                        missed.Add($"{Path.GetFileName(file)}:{root.Node.GetType().Name} @ {node.Location}");
                }
            }
        }

        Assert.True(divisions > 0, "the sweep found no division to compare");
        Assert.True(missed.Count == 0,
            "Division(s) the evaluated walk reaches that `BoundSites.Collect` does not return, "
            + "so `DivisionGuardAnalyzer` has no binders to read there and declines a division "
            + "it should answer for: " + string.Join(", ", missed));
    }

    private static bool IsDivision(AstNode node) =>
        DivisionGuardAnalyzer.TryGetDivisor(node, out _, out _);

    /// <summary>
    /// An early exit narrows what follows it as an explicit <c>else</c> does
    /// (#751): the code after <c>if (c) { return … }</c> runs only under
    /// <c>¬c</c>, and the code after an <c>if</c> whose <c>else</c> alone
    /// leaves runs only under <c>c</c>. The binder records each as a path
    /// guard, so every consumer of <see cref="BoundSites"/> reads the two
    /// spellings alike. An <c>if</c> neither or both of whose sides leave
    /// narrows nothing.
    /// </summary>
    [Theory]
    [InlineData(
        "if (n <= 5) { return 0; }\n  return 10 / n;",
        "if (n <= 5) { return 0; } else { return 10 / n; }",
        "!(n <= 5)")]
    [InlineData(
        "if (n > 5) { let a = 1; } else { reject Bad; }\n  return 10 / n;",
        "if (n > 5) { return 10 / n; } else { reject Bad; }",
        "(n > 5)")]
    [InlineData(
        "if (n <= 5) { if (n < 0) { return 1; } else { reject Bad; } }\n  return 10 / n;",
        "if (n <= 5) { if (n < 0) { return 1; } else { reject Bad; } } else { return 10 / n; }",
        "!(n <= 5)")]
    [InlineData(
        "if (n <= 5) { let a = 1; }\n  return 10 / n;",
        "return 10 / n;",
        "")]
    public void AnEarlyExit_NarrowsWhatFollows_AsAnElseDoes(string exiting, string branching, string guards)
    {
        Assert.Equal(guards, GuardsAtTheDivision(exiting));
        Assert.Equal(guards, GuardsAtTheDivision(branching));
    }

    private static string GuardsAtTheDivision(string body)
    {
        var module = TrulicParser.Parse($$"""
            module Test.ExitNarrowing

            pure Ratio(n: Integer): Integer
              rejects Bad
            {
              {{body}}
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var site = Assert.Single(ExpressionRootEnumerator.Enumerate(module)
            .SelectMany(root => BoundSites.Collect(root, analysis, IsDivision)));
        return string.Join(" && ", site.Guards.Select(guard =>
            (guard.Negated ? "!" : "") + "(" + Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(guard.Node) + ")"));
    }

    /// <summary>
    /// <see cref="Descend"/> minus the pattern edges — the walk that answers
    /// "what code RUNS", which is the question the zero rule asks.
    /// </summary>
    private static IEnumerable<AstNode> DescendEvaluated(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.EvaluatedChildren(node))
            foreach (var deeper in DescendEvaluated(child))
                yield return deeper;
    }

    /// <summary>
    /// <c>EvaluatedChildren</c> and <c>PatternChildren</c> PARTITION
    /// <c>Children</c>: every child is in exactly one, by reference.
    /// <para>
    /// This is what makes "answer evaluated positions from the binder, pattern
    /// positions from the divisor's form" a total rule rather than two rules
    /// with a gap between them. A child in neither walk is a position nothing
    /// answers for; a child in both is a position answered twice.
    /// </para>
    /// <para>
    /// It also subsumes the walk-parity check below.
    /// <c>EveryPatternEdge_IsExcludedFromTheEvaluatedWalk</c> derives which AST
    /// kinds CARRY a pattern edge and never reaches
    /// <c>PatternChildren</c> — deleting that method's <c>TableExpr</c> case
    /// left every test in this project green while a constant-zero divisor in
    /// a table row still reported at head.
    /// </para>
    /// </summary>
    [Fact]
    public void TheEvaluatedAndPatternWalks_PartitionTheChildWalk()
    {
        var files = CorpusFiles();

        var nodes = 0;
        var splitters = 0;
        var unanswered = new List<string>();
        var answeredTwice = new List<string>();
        foreach (var file in files)
        {
            ModuleDecl module;
            try { module = TrulicParser.Parse(File.ReadAllText(file)); }
            catch { continue; }

            foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            foreach (var node in Descend(root.Node))
            {
                var children = AstWalk.Children(node).ToList();
                if (children.Count == 0) continue;
                nodes++;
                if (node is MatchExpr or TableExpr) splitters++;

                var evaluated = AstWalk.EvaluatedChildren(node)
                    .ToHashSet(ReferenceEqualityComparer.Instance);
                var patterns = AstWalk.PatternChildren(node)
                    .ToHashSet(ReferenceEqualityComparer.Instance);

                foreach (var child in children)
                {
                    var inEvaluated = evaluated.Contains(child);
                    var inPattern = patterns.Contains(child);
                    var where = $"{Path.GetFileName(file)}: {node.GetType().Name} -> "
                        + $"{child.GetType().Name} @ {child.Location}";
                    if (!inEvaluated && !inPattern) unanswered.Add(where);
                    else if (inEvaluated && inPattern) answeredTwice.Add(where);
                }
            }
        }

        Assert.True(nodes > 0, "the sweep found no child-bearing node to compare");
        // The two walks differ on `MatchExpr` and `TableExpr` alone; every
        // other node partitions trivially, so a corpus with none of those
        // would satisfy the count above while testing nothing.
        Assert.True(splitters > 0, "the sweep found no MatchExpr or TableExpr to split");
        Assert.True(unanswered.Count == 0,
            "Child edge(s) in NEITHER walk — a position no rule keyed on the split answers "
            + "for: " + string.Join(", ", unanswered.Take(8)));
        Assert.True(answeredTwice.Count == 0,
            "Child edge(s) in BOTH walks — a position two rules answer for: "
            + string.Join(", ", answeredTwice.Take(8)));
    }

    // ---- Specification-block roots -------------------------------------------

    /// <summary>
    /// Declaration kinds that HOLD a specification block but need no case of
    /// their own in <c>ExpressionRootEnumerator.SpecificationRoots</c>, with
    /// the case that reaches them.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> SpecificationHoldersReachedByOwner =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TransitionsBlock"] = "reached through the ShapeDecl / EntityDecl cases",
            ["ProjectionDecl"] = "retired (#744): TRULIC2160, and SemanticAnalyzer drops it before any pass reads its rows",
        };

    /// <summary>
    /// A NARROW second axis, kept because it covers what the emitter-derived
    /// gate below structurally cannot: <c>verify … forall</c> rows
    /// are never lowered by <c>ExpressionEmitter</c> (they take SMT discharge
    /// and interpreted sampling instead), so no call-graph walk from the
    /// emitters can see them, yet they bind names in the same module and
    /// <see cref="ExpressionRootEnumerator"/> carries them for the same
    /// over-approximation reason. Every declaration kind that can hold a
    /// <c>verify</c> (with or without <c>forall</c>) block must therefore
    /// have a case there.
    /// </summary>
    [Fact]
    public void EverySpecificationBlockHolder_HasAnExpressionRootCase_OrIsReachedByItsOwner()
    {
        var holders = ConcreteAstNodeTypes()
            .Where(HoldsSpecificationBlock)
            .ToList();
        Assert.NotEmpty(holders);

        var handled = DispatchedTypes(
            IteratorMoveNext(typeof(ExpressionRootEnumerator), "SpecificationRoots"));

        // Non-vacuity: if IL reflection stops seeing the switch, fail loudly
        // rather than pass an unenumerated holder.
        Assert.Contains(typeof(FunctionDecl), handled);
        Assert.Contains(typeof(ShapeDecl), handled);

        var unaccounted = holders
            .Where(t => !handled.Contains(t) && !SpecificationHoldersReachedByOwner.ContainsKey(t.Name))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "AstNode subtype(s) carry a verify block but have no "
            + "ExpressionRootEnumerator.SpecificationRoots case and are not accounted for by an owner "
            + "(a binder inside them would be invisible to BoundNames, and the import-qualifier strip "
            + "would silently re-bind a member path rooted at it). Add a case, or an entry to "
            + "SpecificationHoldersReachedByOwner naming the case that reaches it: "
            + string.Join(", ", unaccounted));
    }

    [Fact]
    public void SpecificationHolderAllowList_NamesOnlyRealHolders()
    {
        var holderNames = ConcreteAstNodeTypes()
            .Where(HoldsSpecificationBlock)
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);
        var stale = SpecificationHoldersReachedByOwner.Keys
            .Where(name => !holderNames.Contains(name))
            .ToList();
        Assert.True(stale.Count == 0,
            "Specification-holder allow-list names non-existent / non-holding AstNode type(s): "
            + string.Join(", ", stale));
    }

    // ---- Emitter-lowered roots (the derived axis) ----------------------------

    /// <summary>
    /// AST edges an emitter lowers that are DELIBERATELY not reachable from the
    /// binder's roots, each with the reason a binder there cannot matter — the
    /// residual of the derivation below, asserted non-stale by
    /// <see cref="LoweredEdgeResidual_NamesOnlyEdgesThatAreStillLowered"/> so a
    /// reason cannot outlive the position it excuses. Keep it SMALL and keep
    /// every reason mechanical: an entry whose justification is a judgement call
    /// is a position where a silent mis-binding is being argued away rather than
    /// prevented. The five below are all one fact, and that fact is itself a
    /// test (<see cref="TagAttributes_AreEmittedOnlyForFieldsAndParameters"/>).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> LoweredEdgesNotBinderReachable =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // The derivation is EDGE-level, not path-level: it keeps an edge
            // whose target can transitively reach an expression slot, even when
            // the emitter reading it never travels that far. These five are the
            // whole of that imprecision. Each is expression-bearing solely via
            // FieldDecl.Tags -> TagApplication.Args -> FieldAssignment.Value,
            // and no emitter lowers a tag argument at any of them: the two
            // tag-attribute emitters are reached only from shape/entity field
            // emission and function/transition/facade parameter emission, which
            // TagAttributes_AreEmittedOnlyForFieldsAndParameters pins as an
            // exact set — so the premise of every reason below is asserted, not
            // asserted-by-comment.
            ["UnionDecl.Variants"] =
                "UnionEmitter reads variants for names and payload TYPES; a variant field's tags reach "
                + "no tag-attribute emitter, so no expression under this edge is lowered",
            ["ErrorDecl.Variants"] =
                "same as UnionDecl.Variants (error unions emit through the same path); walking variants "
                + "here would also re-derive variant structure the #613 owner rule reserves for VariantDomains",
            ["UnionVariant.Fields"] =
                "payload field names and types only — the emitted record's positional parameters",
            ["TraitDecl.Fields"] =
                "trait contract field names and types only; no tag attributes are emitted on them",
            ["TagDecl.Fields"] =
                "read by CommonEmitter to ORDER a tag application's arguments positionally; the values it "
                + "lowers come from TagApplication.Args, which IS enumerated",
        };

    /// <summary>
    /// The wide convergence axis. A gate that asks a question about the AST's
    /// SHAPE ("does this node hold a specification block?") needs each new
    /// lowered position predicted and hand-added; this one asks a question
    /// about the EMITTERS, and derives the answer from their IL:
    /// <list type="number">
    ///   <item>walk the compiler's call graph BACKWARDS from
    ///   <c>ExpressionEmitter</c>'s lowering entry points (<c>Emit</c>,
    ///   <c>EmitCoerced</c>, <c>EmitBlock</c>, <c>EmitStatement</c>,
    ///   <c>EmitResultError</c>) to every method that can reach one — the
    ///   LOWERING methods;</item>
    ///   <item>then FORWARDS from those through the calls that hand back AST,
    ///   so an emitter that delegates a read (<c>EmitMatch</c> takes its arms
    ///   from <c>MatchArmSubsumption.LiveArms</c>) still accounts for the edge
    ///   the helper descended;</item>
    ///   <item>read that whole set's IL for property getters on
    ///   <see cref="AstNode"/> subtypes returning an AST edge — the positions an
    ///   emitter actually descends through on its way to lowering
    ///   something;</item>
    ///   <item>keep the edges that can host an expression at all (an edge whose
    ///   target transitively reaches an open <c>AstNode</c> slot), which drops
    ///   the type/doc structure an emitter also reads;</item>
    ///   <item>subtract everything the binder's own traversals LIVE-read — the
    ///   two root enumerators, <see cref="BoundNames"/>, and the interior
    ///   walkers, reached from their public entry points so a helper nobody
    ///   calls any more stops answering.</item>
    /// </list>
    /// What remains is a position an emitter lowers and the binder cannot see:
    /// a <c>match</c> arm binder there is invisible to <see cref="BoundNames"/>
    /// and the import-qualifier strip silently re-binds a member path rooted at
    /// it. Adding an emitter, or teaching an existing one to descend one edge
    /// further, extends the gate automatically — nothing here lists positions.
    /// <para>
    /// Two limits are inherent, and both are asserted rather than assumed. The
    /// call graph is STATIC, so a lowering reached only through a delegate in a
    /// field or an interface dispatch would be missed — pinned by
    /// <see cref="TheLoweringEmitters_AreExactlyTheOnesThatBuildCSharp"/>. And
    /// coverage is judged per EDGE, not per path: reading <c>ShapeDecl.Fields</c>
    /// for a scope counts as reading it, and an edge is kept whenever its target
    /// COULD reach an expression even where the emitter stops short — the first
    /// makes the gate a necessary rather than sufficient condition on the
    /// enumeration, the second is what <see cref="LoweredEdgesNotBinderReachable"/>
    /// absorbs.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots()
    {
        var lowered = EmitterLoweredEdges();
        var reachable = BinderReachableEdges();

        // Non-vacuity, three ways: the IL read must actually see edges, the
        // expression-bearing filter must actually admit and reject, and the
        // binder side must actually see the roots it owns.
        Assert.Contains("MatchExpr.Arms", lowered);
        Assert.Contains("ShapeDecl.Examples", lowered);
        Assert.Contains("TagApplication.Args", lowered);
        Assert.Contains("FunctionDecl.Body", reachable);
        Assert.Contains("FunctionDecl.VerifyBlocks", reachable);

        var unaccounted = lowered
            .Where(e => !reachable.Contains(e) && !LoweredEdgesNotBinderReachable.ContainsKey(e))
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "AST edge(s) an emitter lowers through are reachable from NEITHER root enumerator nor "
            + "the interior walkers, so a `match` / `table` / lambda binder in that position is "
            + "invisible to BoundNames and the #593 import-qualifier strip will silently re-bind a "
            + "member path rooted at it. Enumerate the position in ExpressionRootEnumerator (or walk "
            + "it in AstWalk/BoundSites), or add it to LoweredEdgesNotBinderReachable with a reason: "
            + string.Join(", ", unaccounted));
    }

    /// <summary>
    /// The static call graph is the derivation's one soft spot: a lowering
    /// reached only through a delegate field or an interface would not appear.
    /// Pinning the exact set of emitters that both lower AND read an AST edge
    /// turns that into a visible fact — a doc emitter appearing here means the
    /// documentation path started lowering to C#, and an emitter DISAPPEARING
    /// means the walk stopped following it, which is how the gate would go
    /// quietly vacuous.
    /// </summary>
    [Fact]
    public void TheLoweringEmitters_AreExactlyTheOnesThatBuildCSharp()
    {
        Assert.Equal(
            new[]
            {
                "CSharpEmitter", "CheckOwnerEmitter", "CommonEmitter", "EntityEmitter", "EnumEmitter", "ExpressionEmitter",
                "FacadeEmitter", "FunctionEmitter", "ManifestEmitter", "ParserEmitter",
                "RecordGuardEmitter", "ShapeEmitter", "TransitionEmitter", "TypeEmitter",
                "UnionEmitter",
            },
            LoweringOwnerNames().OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The expression-bearing filter must reject as well as admit, or step 3
    /// degenerates into "every edge" (noise that forces allow-list entries) or
    /// "no edge" (a vacuous gate). A <c>TypeRef</c> and a <c>DocComment</c> can
    /// never host an expression; a <c>FieldDecl</c> can, through its tags.
    /// </summary>
    [Theory]
    [InlineData("ShapeDecl", "Examples", true)]
    [InlineData("ShapeDecl", "Fields", true)]
    [InlineData("TagApplication", "Args", true)]
    [InlineData("RoundedExpr", "Increment", true)]
    [InlineData("ShapeDecl", "TraitImpls", false)]
    [InlineData("ShapeDecl", "Doc", false)]
    [InlineData("TypeRef", "TypeArgs", false)]
    [InlineData("ImplementBlock", "Mappings", false)]
    public void ExpressionBearing_AdmitsExpressionSlots_AndRejectsTypeAndDocStructure(
        string typeName, string propertyName, bool expected)
    {
        var type = ConcreteAstNodeTypes().Single(t => t.Name == typeName);
        var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{typeName}.{propertyName} not found.");
        var element = EnumerableElement(property.PropertyType)
            ?? (typeof(AstNode).IsAssignableFrom(property.PropertyType) ? property.PropertyType : null)
            ?? throw new InvalidOperationException($"{typeName}.{propertyName} is not an AST edge.");

        Assert.Equal(expected, CanHostExpression(element, new HashSet<Type>()));
    }

    /// <summary>
    /// The premise every residual entry rests on. A <c>@Tag(…)</c> argument
    /// becomes C# only through <c>CommonEmitter</c>'s two tag-attribute
    /// emitters, and those are reached from exactly five emitters — the ones
    /// that emit shape/entity FIELDS and function/transition/facade PARAMETERS.
    /// A union variant's payload field, a trait field and a tag declaration's
    /// own fields are therefore positions where a binder in a tag argument
    /// cannot be lowered at all, which is why <see cref="ExpressionRootEnumerator"/>
    /// does not enumerate them and the residual excuses their edges. Teaching
    /// any other emitter to emit tag attributes fails here first.
    /// </summary>
    [Fact]
    public void TagAttributes_AreEmittedOnlyForFieldsAndParameters()
    {
        var commonEmitter = typeof(AstNode).Assembly.GetType($"{CodeGenNamespace}.CommonEmitter")
            ?? throw new InvalidOperationException("CommonEmitter not found.");
        var tagEmitters = commonEmitter
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name is "EmitFieldTagAttributes" or "EmitParameterTagAttributes")
            .Select(m => m.MetadataToken)
            .ToHashSet();
        Assert.Equal(2, tagEmitters.Count);

        var callers = typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsNested && string.Equals(t.Namespace, CodeGenNamespace, StringComparison.Ordinal))
            .SelectMany(Il.DeclaredMethodsDeep)
            .Where(m => Scan(m).CalleeTokens.Any(tagEmitters.Contains))
            .Select(m => Il.OutermostDeclaringType(m).Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "EntityEmitter", "FacadeEmitter", "FunctionEmitter",
                "ShapeEmitter", "TransitionEmitter",
            },
            callers);
    }

    [Fact]
    public void LoweredEdgeResidual_NamesOnlyEdgesThatAreStillLowered()
    {
        var lowered = EmitterLoweredEdges();
        var stale = LoweredEdgesNotBinderReachable.Keys
            .Where(e => !lowered.Contains(e))
            .ToList();
        Assert.True(stale.Count == 0,
            "Lowered-edge residual names edge(s) no emitter lowers any more: " + string.Join(", ", stale));
    }

    /// <summary>
    /// <see cref="BoundNames"/> must own NO traversal of its own: it reads
    /// roots from <see cref="ExpressionRootEnumerator"/> and interior binders
    /// from <see cref="BoundSites"/>, so a new binder kind is inherited rather
    /// than re-implemented. A hand-coded switch over the binder-introducing
    /// node kinds drifts from <see cref="BoundSites"/>. The only AST types it
    /// may type-test are the
    /// field-owning declarations, whose fields are bindings whether or not the
    /// declaration carries any expression at all.
    /// </summary>
    [Fact]
    public void BoundNames_OwnsNoTraversalOfItsOwn()
    {
        var method = typeof(BoundNames).GetMethod("OfModule", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("BoundNames.OfModule not found.");

        var allowed = new HashSet<Type> { typeof(ShapeDecl), typeof(EntityDecl) };
        var dispatched = DispatchedTypes(method).Where(t => !allowed.Contains(t)).ToList();

        // Non-vacuity: the field-owning declarations ARE type-tested, so an IL
        // read that sees nothing at all is a broken assertion, not a pass.
        Assert.Contains(typeof(ShapeDecl), DispatchedTypes(method));

        Assert.True(dispatched.Count == 0,
            "BoundNames type-tests AST node kind(s) it should be inheriting from the binder: "
            + string.Join(", ", dispatched.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal))
            + ". Extend BoundSites (the single owner of let/lambda/arm/row bindings) or "
            + "ExpressionRootEnumerator instead of walking here.");
    }

    [Fact]
    public void AllowList_NamesOnlyRealChildBearingNodes()
    {
        // Every allow-list entry names a real, currently child-bearing node —
        // so a stale reason cannot silently mask a regression.
        var childBearingNames = ConcreteAstNodeTypes()
            .Where(HasAstNodeChild)
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);
        var stale = AllowedWithoutCase.Keys
            .Where(name => !childBearingNames.Contains(name))
            .ToList();
        Assert.True(stale.Count == 0,
            "Allow-list names non-existent / non-child-bearing AstNode type(s): "
            + string.Join(", ", stale));
    }

    /// <summary>
    /// The emits inference decides a function's emitted SIGNATURE and the intent
    /// its manifest advertises. A hand-maintained switch of its own falls off
    /// its end for the node kinds it forgets, so an emitting callee nested in
    /// an `if` expression, a `table`, an index, a list, a `Some`, a unary or a
    /// rounded division leaves the caller unwrapped. Both of its walks ride
    /// <see cref="AstWalk"/>, so the only AST kinds either may type-test are the
    /// ones it CLASSIFIES — a call site, an emit site, and the braced form of an
    /// emit's event.
    /// <para>
    /// <b>What this can see</b>: every <c>isinst</c>/<c>castclass</c> against a
    /// child-bearing AST type anywhere in the class, including inside iterator
    /// state machines and lambda display classes. Reintroducing a
    /// <c>case TableExpr</c> fails it by name.
    /// <b>What it cannot see</b>: a re-derived walk written WITHOUT type tests —
    /// reading `.Arms` off an already-typed local, say. The behavioural grid
    /// (<c>NestedCalleeKindGridTests</c>) is the check for that direction; this
    /// one is the check that the shape cannot come back.
    /// </para>
    /// </summary>
    [Fact]
    public void IntentInferrer_OwnsNoTraversalOfItsOwn()
    {
        // The kinds it CLASSIFIES rather than traverses.
        var classified = new HashSet<Type>
        {
            typeof(CallExpr),          // is this node a call
            typeof(MemberAccessExpr),  // …and the UFCS spelling of its target
            typeof(EmitStatement),     // is this node an emit
            typeof(ConstructExpr),     // `emit T.Variant { … }` — the braced event
        };

        // The universe is AstWalk.Children's own dispatched set — the
        // expression/statement kinds a traversal would have to enumerate.
        // Declaration kinds are excluded by construction: selecting
        // `Declarations.OfType<FunctionDecl>()` is a different question, and it
        // has its own owner in UfcsRewriter.VisibleDeclarations.
        var expressionUniverse = DispatchedTypes(WalkerMethod("AstWalk.Children"));
        Assert.Contains(typeof(TableExpr), expressionUniverse);

        var dispatched = new HashSet<Type>();
        foreach (var method in Il.DeclaredMethodsDeep(typeof(IntentInferrer)))
        {
            if (method is not MethodInfo info) continue;
            foreach (var type in DispatchedTypes(info)) dispatched.Add(type);
        }

        // Non-vacuity: the classification tests ARE present, so an IL read that
        // sees nothing at all is a broken assertion rather than a pass.
        Assert.Contains(typeof(CallExpr), dispatched);
        Assert.Contains(typeof(EmitStatement), dispatched);

        var traversed = dispatched
            .Where(t => expressionUniverse.Contains(t) && HasAstNodeChild(t) && !classified.Contains(t))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(traversed.Count == 0,
            "IntentInferrer type-tests child-bearing AST node kind(s) it should be inheriting "
            + "from AstWalk: " + string.Join(", ", traversed)
            + ". A walk of its own falls off its end for whatever kind is added next — ride "
            + "AstWalk.EvaluatedChildren and keep only the classification here.");
    }

    /// <summary>
    /// <see cref="AstWalk"/>.<c>EvaluatedChildren</c> is <c>Children</c> minus
    /// the PATTERN positions, for consumers that reason about evaluated code: a
    /// pattern is syntactically an expression (`Ready(v)` is a
    /// <see cref="CallExpr"/>) and semantically a binder, so a call-graph walk
    /// that descends into one reports an edge to whatever function shares the
    /// variant's name.
    /// <para>
    /// The pattern edges are DERIVED from the AST — every <see cref="AstNode"/>
    /// property whose name is <c>Pattern</c>/<c>Patterns</c> — so a new
    /// pattern-bearing node fails this gate rather than joining a list. The exclusion itself is asserted by CONSTRUCTION against
    /// real nodes rather than by reading the switch, which is why an identical
    /// literal in a pattern and in a body cannot be confused: the check is
    /// reference identity.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryPatternEdge_IsExcludedFromTheEvaluatedWalk()
    {
        var owners = ConcreteAstNodeTypes()
            .Where(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Any(p => p.GetIndexParameters().Length == 0
                          && (p.Name == "Pattern" || p.Name == "Patterns")
                          && IsAstNodeEdge(p.PropertyType)))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        // Exactly two carry a pattern edge, and both are excluded below.
        // `VerifyPatternItem` is deliberately NOT one: it names its parts
        // `Field` / `Predicate`, and a verify row is lifted by
        // ExpressionRootEnumerator rather than reached by this walk at all.
        Assert.Equal(new[] { "MatchArm", "TableRow" }, owners);

        var loc = new SourceLocation(1, 1);
        var literal = new LiteralExpr(LiteralKind.Integer, "1", loc);
        var pattern = new LiteralExpr(LiteralKind.Integer, "1", loc);
        var guard = new IdentifierExpr("g", loc);
        var subject = new IdentifierExpr("s", loc);

        var match = new MatchExpr(subject, [new MatchArm(pattern, guard, literal, loc)], loc);
        var matchChildren = AstWalk.Children(match).ToList();
        var matchEvaluated = AstWalk.EvaluatedChildren(match).ToList();

        Assert.Contains(matchChildren, c => ReferenceEquals(c, pattern));
        Assert.DoesNotContain(matchEvaluated, c => ReferenceEquals(c, pattern));
        // The identical literal in the BODY survives — the exclusion is by
        // identity, not by structural equality.
        Assert.Contains(matchEvaluated, c => ReferenceEquals(c, literal));
        Assert.Contains(matchEvaluated, c => ReferenceEquals(c, guard));
        Assert.Contains(matchEvaluated, c => ReferenceEquals(c, subject));

        var rowPattern = new LiteralExpr(LiteralKind.Integer, "1", loc);
        var rowResult = new LiteralExpr(LiteralKind.Integer, "1", loc);
        var input = new IdentifierExpr("n", loc);
        var table = new TableExpr([input], [new TableRow([rowPattern], rowResult, loc)], loc);
        var tableEvaluated = AstWalk.EvaluatedChildren(table).ToList();

        Assert.Contains(AstWalk.Children(table), c => ReferenceEquals(c, rowPattern));
        Assert.DoesNotContain(tableEvaluated, c => ReferenceEquals(c, rowPattern));
        Assert.Contains(tableEvaluated, c => ReferenceEquals(c, rowResult));
        Assert.Contains(tableEvaluated, c => ReferenceEquals(c, input));

        // Everything else falls through to Children unchanged, so a node kind
        // added there is inherited here rather than predicted.
        var binary = new BinaryExpr(literal, "+", guard, loc);
        Assert.Equal(AstWalk.Children(binary).ToList(), AstWalk.EvaluatedChildren(binary).ToList());
    }

    /// <summary>
    /// Pattern kinds <c>ExpressionEmitter.EmitPattern</c> lowers as a pattern
    /// that the shared descent <c>PatternPositions.Below</c> (which <c>Collect</c> rides) does not enter, each
    /// with the reason it holds no position to type.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> PatternLeavesTheDescentSkips =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["IdentifierExpr"] = "a binding or a discard: it names a value, it holds no literal",
            ["QualifiedIdentifierExpr"] = "a variant or constant name: it holds no literal",
            ["LiteralExpr"] = "the literal itself: each consumer's stopping rule answers it before any descent",
            ["NoneExpr"] = "a payload-free case: it has no position",
        };

    /// <summary>
    /// #683: every pattern kind the EMITTER lowers as a pattern is one the
    /// shared descent enters, or a leaf listed with a reason. The emitter side
    /// is read from <c>EmitPattern</c>'s IL and the descent side from
    /// <c>PatternPositions.Below</c>'s (#1241), so a new case in the emitter fails here
    /// until the descent names it. TRULIC2101's pre-scan and its report both
    /// ride that one descent, so they cannot disagree.
    /// <para>
    /// The population is the emitter's dispatch, not the parser's. A pattern is
    /// parsed with the full expression grammar, and a kind <c>EmitPattern</c>
    /// does not name falls to <c>Emit(pattern)</c>: it lowers as an expression,
    /// holds no typed pattern position, and needs a probe rather than a case.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryPatternKindTheEmitterLowers_IsDescendedOrALeaf()
    {
        var emitted = PatternKindsTheEmitterLowers();
        var descended = PatternKindsTheDescentEnters();

        // Not vacuous: an IL reader that stopped seeing either switch would
        // make the containment below pass on nothing.
        Assert.Contains("SomeExpr", emitted);
        Assert.Contains("ConstructExpr", emitted);
        Assert.Contains("CallExpr", descended);

        var undescended = Undescended(emitted, descended, PatternLeavesTheDescentSkips.Keys);
        Assert.True(undescended.Count == 0,
            "ExpressionEmitter.EmitPattern lowers these pattern kinds, and PatternPositions.Below "
            + "does not enter them, so a literal inside is typed by no rule: "
            + string.Join(", ", undescended)
            + ".\nAdd a case to PatternPositions.Below, or a leaf entry with a reason.");

        var stale = PatternLeavesTheDescentSkips.Keys
            .Where(k => !emitted.Contains(k) || descended.Contains(k))
            .ToList();
        Assert.True(stale.Count == 0,
            "Leaf entries the emitter no longer dispatches, or the descent now enters: "
            + string.Join(", ", stale));
    }

    /// <summary>The comparison above detects drift: the descent as it stood
    /// before #683 omitted <c>SomeExpr</c>, and the gate names exactly it.</summary>
    [Fact]
    public void ThePatternKindGate_NamesAKindTheDescentDropped()
    {
        var emitted = PatternKindsTheEmitterLowers();
        var before683 = PatternKindsTheDescentEnters()
            .Where(k => k != "SomeExpr")
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(["SomeExpr"], Undescended(emitted, before683, PatternLeavesTheDescentSkips.Keys));
    }

    private static HashSet<string> PatternKindsTheEmitterLowers() =>
        DispatchedTypes(
                typeof(Trulic.Compiler.CodeGen.ExpressionEmitter).GetMethod(
                    "EmitPattern", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("ExpressionEmitter.EmitPattern not found."))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> PatternKindsTheDescentEnters() =>
        DispatchedTypes(
                typeof(PatternPositions).GetMethod(
                    "Below", BindingFlags.Public | BindingFlags.Static)
                ?? throw new InvalidOperationException("PatternPositions.Below not found."))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

    private static List<string> Undescended(
        HashSet<string> emitted, HashSet<string> descended, IEnumerable<string> leaves)
    {
        var skipped = leaves.ToHashSet(StringComparer.Ordinal);
        return emitted
            .Where(k => !descended.Contains(k) && !skipped.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    // ---- Walker method lookup ------------------------------------------------

    private static MethodInfo WalkerMethod(string walker) => walker switch
    {
        "BoundSites.Visit" => typeof(BoundSites)
            .GetMethod("Visit", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("BoundSites.Visit not found."),
        // AstWalk.Children is an iterator: its switch lives in the compiler-
        // generated state machine's MoveNext, not the stub method body.
        "AstWalk.Children" => IteratorMoveNext(typeof(AstWalk), "Children"),
        "SelfFieldNormalizer.Normalize" => typeof(SelfFieldNormalizer)
            .GetMethod("Normalize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("SelfFieldNormalizer.Normalize not found."),
        "MatchBindingShadowRenamer.Rewrite" => typeof(MatchBindingShadowRenamer)
            .GetMethod("Rewrite", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("MatchBindingShadowRenamer.Rewrite not found."),
        "MutationRewriter.Replace" => typeof(Trulic.Compiler.Analysis.Mutation.MutationRewriter)
            .GetMethod("Replace", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("MutationRewriter.Replace not found."),
        _ => throw new ArgumentOutOfRangeException(nameof(walker)),
    };

    private static MethodInfo IteratorMoveNext(Type declaring, string iteratorName)
    {
        foreach (var nested in declaring.GetNestedTypes(BindingFlags.NonPublic))
        {
            if (!nested.Name.Contains($"<{iteratorName}>", StringComparison.Ordinal)) continue;
            var moveNext = nested.GetMethod(
                "MoveNext", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (moveNext is not null) return moveNext;
        }
        throw new InvalidOperationException(
            $"State machine for iterator {declaring.Name}.{iteratorName} not found.");
    }

    // ---- Reflection over the AST catalog -------------------------------------

    private static IEnumerable<Type> ConcreteAstNodeTypes() =>
        typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t));

    // A node can host nested code iff one of its properties is an AstNode or a
    // collection of AstNodes (its expression/statement/type children).
    private static bool HasAstNodeChild(Type type)
    {
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            if (IsAstNodeEdge(prop.PropertyType)) return true;
        }
        return false;
    }

    // A node HOLDS a specification block iff one of its properties is a
    // collection of VerifyBlock / ForallBlock.
    private static bool HoldsSpecificationBlock(Type type)
    {
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            var element = EnumerableElement(prop.PropertyType);
            if (element == typeof(VerifyBlock)
                || element == typeof(ForallBlock)
                || element == typeof(ForallBlock))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsAstNodeEdge(Type t)
    {
        if (typeof(AstNode).IsAssignableFrom(t)) return true;
        var element = EnumerableElement(t);
        return element is not null && typeof(AstNode).IsAssignableFrom(element);
    }

    private static Type? EnumerableElement(Type t)
    {
        if (t == typeof(string)) return null;
        foreach (var i in new[] { t }.Concat(t.GetInterfaces()))
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return i.GetGenericArguments()[0];
        return null;
    }

    // ---- Deriving the lowered positions from the emitters ---------------------

    private const string CodeGenNamespace = "Trulic.Compiler.CodeGen";

    // ExpressionEmitter's lowering entry points: every path that turns a Trulic
    // AST node into C# source text passes through one of these.
    private static readonly string[] LoweringEntryPoints =
        ["Emit", "EmitCoerced", "EmitBlock", "EmitStatement", "EmitResultError"];

    // The binder's own traversals — the two root enumerators, the module-wide
    // binder set, and the interior walkers. An AST edge any of them reads is an
    // edge BoundNames can reach.
    private static readonly string[] BinderTraversalOwners =
        ["CodeRootEnumerator", "ExpressionRootEnumerator", "BoundNames", "BoundSites", "AstWalk"];

    private static readonly Module CompilerModule = typeof(AstNode).Assembly.ManifestModule;

    private sealed record MethodScan(IReadOnlyList<int> CalleeTokens, IReadOnlyList<string> AstEdges);

    private static readonly ConcurrentDictionary<int, MethodScan> Scans = new();
    private static readonly ConcurrentDictionary<string, PropertyInfo> EdgeProperties = new(StringComparer.Ordinal);

    private static readonly Lazy<(IReadOnlySet<string> Edges, IReadOnlyList<string> Owners)> Lowered =
        new(DeriveLoweredEdges, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<IReadOnlySet<string>> BinderEdges =
        new(DeriveBinderReachableEdges, LazyThreadSafetyMode.ExecutionAndPublication);

    private static IReadOnlySet<string> EmitterLoweredEdges() => Lowered.Value.Edges;

    private static IReadOnlyList<string> LoweringOwnerNames() => Lowered.Value.Owners;

    private static IReadOnlySet<string> BinderReachableEdges() => BinderEdges.Value;

    /// <summary>
    /// The lowering methods and the AST edges they descend through, in two
    /// passes over the whole compiler's call graph:
    /// <list type="number">
    ///   <item><b>backwards</b> from <c>ExpressionEmitter</c>'s lowering entry
    ///   points — every method that can reach one is a method whose AST reads
    ///   end up as emitted C#;</item>
    ///   <item><b>forwards</b> from those, through calls that HAND BACK AST
    ///   (a return type mentioning an <see cref="AstNode"/>). An emitter that
    ///   delegates a read — <c>EmitMatch</c> takes its arms from
    ///   <c>MatchArmSubsumption.LiveArms</c>, <c>ManifestEmitter</c> lowers the
    ///   module <c>UfcsRewriter</c> hands it — still descends through the edge
    ///   the helper read, and following AST-returning calls is what keeps that
    ///   edge in the set. Non-AST calls (string building, dictionaries,
    ///   diagnostics) are not followed, which is what keeps the closure to the
    ///   AST plumbing.</item>
    /// </list>
    /// </summary>
    private static (IReadOnlySet<string> Edges, IReadOnlyList<string> Owners) DeriveLoweredEdges()
    {
        var universe = typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsNested)
            .SelectMany(Il.DeclaredMethodsDeep)
            .ToList();
        var byToken = new Dictionary<int, MethodBase>();
        foreach (var method in universe)
            byToken[method.MetadataToken] = method;

        var callers = new Dictionary<int, List<MethodBase>>();
        foreach (var method in universe)
        {
            foreach (var callee in Scan(method).CalleeTokens)
            {
                if (!callers.TryGetValue(callee, out var list))
                    callers[callee] = list = [];
                list.Add(method);
            }
        }

        var expressionEmitter = typeof(AstNode).Assembly.GetType($"{CodeGenNamespace}.ExpressionEmitter")
            ?? throw new InvalidOperationException("ExpressionEmitter not found.");
        var frontier = new Queue<MethodBase>();
        var seen = new HashSet<int>();
        foreach (var sink in expressionEmitter
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => Array.IndexOf(LoweringEntryPoints, m.Name) >= 0))
        {
            if (seen.Add(sink.MetadataToken)) frontier.Enqueue(sink);
        }

        // Pass 1: callers of a lowering entry point.
        var lowering = new List<MethodBase>();
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            lowering.Add(current);
            if (!callers.TryGetValue(current.MetadataToken, out var preds)) continue;
            foreach (var pred in preds)
                if (seen.Add(pred.MetadataToken)) frontier.Enqueue(pred);
        }

        // Pass 2: the AST-returning helpers those methods pull their nodes from.
        foreach (var method in lowering) frontier.Enqueue(method);
        var providers = new List<MethodBase>();
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            foreach (var token in Scan(current).CalleeTokens)
            {
                if (!byToken.TryGetValue(token, out var callee)) continue;
                if (callee is not MethodInfo info || !MentionsAstNode(info.ReturnType)) continue;
                if (!seen.Add(token)) continue;
                providers.Add(callee);
                frontier.Enqueue(callee);
            }
        }

        var edges = new HashSet<string>(StringComparer.Ordinal);
        var owners = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in lowering)
        {
            var read = Scan(method).AstEdges;
            if (read.Count == 0) continue;
            owners.Add(Il.OutermostDeclaringType(method).Name);
            foreach (var edge in read)
                if (IsExpressionBearingEdge(edge)) edges.Add(edge);
        }
        foreach (var method in providers)
            foreach (var edge in Scan(method).AstEdges)
                if (IsExpressionBearingEdge(edge)) edges.Add(edge);

        return (edges, [.. owners]);
    }

    // A method HANDS BACK AST when its return type mentions an AstNode anywhere
    // — the node itself, a collection of them, or a tuple carrying one.
    private static bool MentionsAstNode(Type type)
    {
        if (typeof(AstNode).IsAssignableFrom(type)) return true;
        if (type.IsArray) return MentionsAstNode(type.GetElementType()!);
        if (!type.IsGenericType) return false;
        foreach (var argument in type.GetGenericArguments())
            if (MentionsAstNode(argument)) return true;
        return false;
    }

    /// <summary>
    /// The AST edges the binder's traversals LIVE-read: a forward closure from
    /// each owner's public entry points through the calls that stay inside the
    /// owner set. Reachability, not mere presence, is what makes the gate honest
    /// — a private helper the enumerator stopped calling would otherwise keep
    /// answering for the position it used to enumerate, and the gate would pass
    /// on a module the emitter has already mis-lowered.
    /// </summary>
    private static HashSet<string> DeriveBinderReachableEdges()
    {
        var owners = typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsNested && Array.IndexOf(BinderTraversalOwners, t.Name) >= 0)
            .ToList();
        if (owners.Count != BinderTraversalOwners.Length)
        {
            throw new InvalidOperationException(
                "Binder traversal owner(s) not found: "
                + string.Join(", ", BinderTraversalOwners.Except(owners.Select(t => t.Name), StringComparer.Ordinal)));
        }

        var inOwners = new Dictionary<int, MethodBase>();
        foreach (var method in owners.SelectMany(Il.DeclaredMethodsDeep))
            inOwners[method.MetadataToken] = method;

        var seen = new HashSet<int>();
        var frontier = new Queue<MethodBase>();
        void Reach(MethodBase method)
        {
            if (!seen.Add(method.MetadataToken)) return;
            frontier.Enqueue(method);
            // An iterator's switch lives in a compiler-generated state machine
            // whose MoveNext nothing in the owner CALLS — the stub only
            // constructs it — so reaching the type reaches all of its methods.
            if (method.DeclaringType?.IsNested != true) return;
            foreach (var sibling in Il.DeclaredMethodsDeep(method.DeclaringType))
                if (seen.Add(sibling.MetadataToken)) frontier.Enqueue(sibling);
        }

        foreach (var entry in owners.SelectMany(t =>
            t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)))
        {
            Reach(entry);
        }

        var edges = new HashSet<string>(StringComparer.Ordinal);
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            var scan = Scan(current);
            foreach (var edge in scan.AstEdges) edges.Add(edge);
            foreach (var token in scan.CalleeTokens)
                if (inOwners.TryGetValue(token, out var callee)) Reach(callee);
        }
        return edges;
    }

    // One IL pass per method: the calls it makes (for the call graph) and the
    // AST property getters among them (for the edge set).
    private static MethodScan Scan(MethodBase method) =>
        Scans.GetOrAdd(method.MetadataToken, _ => ScanCore(method));

    private static MethodScan ScanCore(MethodBase method)
    {
        var il = Il.BodyOf(method);
        if (il.Length == 0) return new MethodScan([], []);

        var module = method.Module;
        var (typeArgs, methodArgs) = Il.ResolutionContext(method);

        var callees = new List<int>();
        var edges = new List<string>();
        foreach (var instruction in Il.Walk(il))
        {
            var opcode = instruction.Op;
            if (opcode != OpCodes.Call && opcode != OpCodes.Callvirt && opcode != OpCodes.Newobj
                && opcode != OpCodes.Ldftn && opcode != OpCodes.Ldvirtftn)
            {
                continue;
            }

            MethodBase? target;
            try { target = module.ResolveMethod(instruction.Token, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (target is null || target.Module != CompilerModule) continue;
            callees.Add(target.MetadataToken);

            if (target is not MethodInfo getter
                || !getter.IsSpecialName
                || !getter.Name.StartsWith("get_", StringComparison.Ordinal))
            {
                continue;
            }
            var owner = getter.DeclaringType;
            if (owner is null || !typeof(AstNode).IsAssignableFrom(owner)) continue;

            var property = owner.GetProperty(
                getter.Name[4..], BindingFlags.Public | BindingFlags.Instance);
            if (property is null || !IsAstNodeEdge(property.PropertyType)) continue;

            var edge = $"{owner.Name}.{property.Name}";
            EdgeProperties[edge] = property;
            edges.Add(edge);
        }

        return new MethodScan(callees, edges);
    }

    private static bool IsExpressionBearingEdge(string edge)
    {
        var property = EdgeProperties[edge];
        var element = EnumerableElement(property.PropertyType)
            ?? (typeof(AstNode).IsAssignableFrom(property.PropertyType) ? property.PropertyType : null);
        return element is not null && CanHostExpression(element, []);
    }

    // A node can host an expression iff it is the AST's open expression slot
    // (`AstNode` itself) or transitively reaches one. Everything the AST types
    // precisely — TypeRef, DocComment, FieldAliasMapping — is thereby excluded,
    // which is what keeps the derived edge set to positions where a binder
    // could actually appear.
    private static bool CanHostExpression(Type type, HashSet<Type> seen)
    {
        if (type == typeof(AstNode)) return true;
        if (!seen.Add(type)) return false;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0) continue;
            var element = EnumerableElement(property.PropertyType)
                ?? (typeof(AstNode).IsAssignableFrom(property.PropertyType) ? property.PropertyType : null);
            if (element is not null && CanHostExpression(element, seen)) return true;
        }
        return false;
    }

    // The set of AstNode subtypes a method type-tests, read from its IL
    // (isinst / castclass operands) so the assertion tracks the actual switch.
    // A superset of the switch's case types: it also includes types referenced
    // by incidental `is`/`as` checks in case bodies (leaf nodes such as
    // IdentifierExpr, so never a child-bearing false positive).
    private static HashSet<Type> DispatchedTypes(MethodInfo method)
    {
        var body = method.GetMethodBody()
            ?? throw new InvalidOperationException($"{method.Name} has no method body.");

        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = method.Module;
        var typeArgs = method.DeclaringType?.GetGenericArguments();
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;

        var types = new HashSet<Type>();
        foreach (var instruction in Il.Walk(il))
        {
            if (instruction.Op != OpCodes.Isinst && instruction.Op != OpCodes.Castclass) continue;
            var resolved = module.ResolveType(instruction.Token, typeArgs, methodArgs);
            if (typeof(AstNode).IsAssignableFrom(resolved)) types.Add(resolved);
        }
        return types;
    }

}
