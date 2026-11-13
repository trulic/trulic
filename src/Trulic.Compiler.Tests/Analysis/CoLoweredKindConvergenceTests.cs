using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Trulic.Compiler.Ast;
using Trulic.Testing;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The convergence gate over the ANALYZERS, and the sibling of
/// <see cref="BindingWalkConvergenceTests"/> (#689, #690).
/// <para>
/// <b>The defect.</b> An emitter lowers two AST node kinds through one case:
/// a member spelling and a dotted name both become a temporal projection, a
/// <c>match</c> and the <c>ExprStatement</c> the parser wraps an
/// expression-shaped arm body in both reach the arm reader. An analyzer that
/// classifies one of the two and not the other accepts a program the emitter
/// then lowers into C# the host refuses. That is the audit's largest bucket and
/// the tracker's largest family.
/// </para>
/// <para>
/// <b>The gate.</b> The classes are read out of the emitters' own IL rather than
/// listed, so a node kind joins a class the day an emitter case lowers it and
/// no hand-written list stands between a new case and a red build. The
/// derivation is in <see cref="DeriveClasses"/>; the crossing against what each
/// analyzer type-tests is
/// <see cref="EveryAnalyzer_ReachesAWholeCoLoweredKindClass_OrTheBaselineNamesIt"/>.
/// </para>
/// <para>
/// <b>What it is not.</b> This gate does not say an analyzer is RIGHT about a
/// node kind, only that it has an opinion about it. It names no program: a
/// half-reached class is a NECESSARY condition on coverage, never a sufficient
/// one, and the five Phase 2 defects measured against it were red on none. The limits of what IL can
/// see — a name-keyed emitter dispatch above all — are recorded in
/// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c> § "Cannot generate the
/// input", which also records that five Phase 2 defects were measured against
/// this shape and none of them was red before its fix. The gate is a NECESSARY
/// condition on an analyzer's coverage, never a sufficient one.
/// </para>
/// </summary>
public partial class CoLoweredKindConvergenceTests
{
    private const string CodeGenNamespace = "Trulic.Compiler.CodeGen";
    private const string AnalysisNamespace = "Trulic.Compiler.Analysis";
    private const string BinderNamespace = "Trulic.Compiler.Analysis.Binding";

    private static readonly string GoldenDirectory =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Analysis", "CoLoweredKinds");

    private static readonly string ClassesGolden = Path.Combine(GoldenDirectory, "derived-classes.txt");
    private static readonly string BaselinePath = Path.Combine(GoldenDirectory, "half-reached-baseline.txt");
    private static readonly string ExemptionsPath = Path.Combine(GoldenDirectory, "pass-through-exemptions.txt");

    /// <summary>
    /// The shared traversals that answer for EVERY node kind, so riding one
    /// cannot stand for classifying a kind.
    /// <para>
    /// They are the population of <see cref="BindingWalkConvergenceTests"/>,
    /// which holds them complete against the AST catalog. Reading their type
    /// tests into an analyzer's own set would make every consumer of
    /// <c>AstWalk</c> look total here, which is the opposite of #690's finding:
    /// riding the shared walk is the FIX, and a consumer that rides it still
    /// classifies with a switch of its own.
    /// </para>
    /// </summary>
    private static readonly string[] SharedTraversalOwners =
    [
        "AstWalk", "BoundNames", "BoundSites", "CodeRootEnumerator", "ExpressionRootEnumerator",
        "ExpressionTypes", "MatchBindingShadowRenamer", "SelfFieldNormalizer",
    ];

    // ---- P1. The classes, derived from emitter IL ----------------------------

    /// <summary>One co-lowered kind class: the node kinds one emitter case treats alike.</summary>
    /// <param name="Dispatch">The method whose type test decided the kind.</param>
    /// <param name="Kinds">The node kinds that reach the witnesses from that method.</param>
    /// <param name="Witnesses">The lowering helpers every kind in the class reaches.</param>
    internal sealed record CoLoweredKindClass(
        string Dispatch, IReadOnlyList<string> Kinds, IReadOnlyList<string> Witnesses);

    /// <summary>
    /// The node kinds the emitters already treat as one case.
    /// <list type="number">
    ///   <item>A <b>dispatch method</b> is a method under
    ///   <c>Trulic.Compiler.CodeGen</c> whose IL type-tests a concrete
    ///   <see cref="AstNode"/> subtype. Its <b>case</b> for kind K is the set of
    ///   basic blocks the successful test DOMINATES — the blocks no path
    ///   reaches without K holding. Dominance rather than a span of offsets,
    ///   because an arm's <c>when</c> clauses and sub-cases branch away and
    ///   back.</item>
    ///   <item>From each case the walk follows calls into the compiler's own
    ///   methods and stops at the next dispatch method, which decides the kind
    ///   again and therefore owns what lies below it. What it collects on the
    ///   way are the <b>lowering helpers</b>: methods that do not type-test an
    ///   AST kind, are not AST accessors, and are not constructors, property
    ///   accessors or lambda stubs, and whose node use is not proven to read
    ///   only source location — the tail where the kind no longer matters.</item>
    ///   <item>Two kinds reaching one helper FROM ONE dispatch method are a
    ///   one class. Classes are per (dispatch method, witness) and they OVERLAP
    ///   rather than partition: the transitive closure of the relation
    ///   collapses to a single class over almost every expression kind, which
    ///   says nothing. Helpers of one dispatch method carrying the same kind
    ///   set are one class with several witnesses.</item>
    /// </list>
    /// <para>
    /// The same helper reached from two DIFFERENT dispatch methods is not one
    /// class, and neither is a helper the node cannot reach. Two switches that
    /// both escape a C# identifier share a utility, not a case — which is what
    /// the witness rule in <see cref="HelperName"/> holds inside one
    /// dispatch method and this keying holds across two.
    /// </para>
    /// </summary>
    private static List<CoLoweredKindClass> DeriveClasses()
    {
        var byKindSet = new Dictionary<string, (string Dispatch, List<string> Kinds, SortedSet<string> Witnesses)>(
            StringComparer.Ordinal);

        foreach (var type in TypesIn(CodeGenNamespace))
        foreach (var method in Il.DeclaredMethodsDeep(type))
        {
            var reached = CaseReach(method);
            if (reached.Count == 0) continue;

            var dispatch = Il.OutermostDeclaringType(method).Name + "." + method.Name;
            var kindsByHelper = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            foreach (var (kind, helpers) in reached)
                foreach (var helper in helpers)
                {
                    if (!kindsByHelper.TryGetValue(helper, out var kinds))
                        kindsByHelper[helper] = kinds = new SortedSet<string>(StringComparer.Ordinal);
                    kinds.Add(kind);
                }

            foreach (var (helper, kinds) in kindsByHelper)
            {
                if (kinds.Count < 2) continue;
                var id = dispatch + " | " + string.Join(" ", kinds);
                if (!byKindSet.TryGetValue(id, out var entry))
                {
                    byKindSet[id] = entry =
                        (dispatch, [.. kinds], new SortedSet<string>(StringComparer.Ordinal));
                }
                entry.Witnesses.Add(helper);
            }
        }

        return byKindSet.Values
            .Select(e => new CoLoweredKindClass(e.Dispatch, e.Kinds, [.. e.Witnesses]))
            .OrderBy(c => c.Dispatch, StringComparer.Ordinal)
            .ThenBy(c => string.Join(" ", c.Kinds), StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>node kind → the lowering helpers that kind's case in this method reaches.</summary>
    private static Dictionary<string, HashSet<string>> CaseReach(MethodBase method)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var il = Il.BodyOf(method);
        if (il.Length == 0) return result;

        var instructions = Il.Walk(il).ToList();
        if (instructions.Count == 0) return result;
        var flow = Il.ControlFlow.Of(instructions);
        var (typeArgs, methodArgs) = Il.ResolutionContext(method);
        var module = method.Module;

        // Each type test, with the block its success reaches.
        var tests = new List<(string Kind, int TrueBlock)>();
        for (var i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].Op != OpCodes.Isinst) continue;
            Type? tested;
            try { tested = module.ResolveType(instructions[i].Token, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (tested is null || tested.IsAbstract || !typeof(AstNode).IsAssignableFrom(tested)) continue;

            var trueBlock = TrueSuccessor(instructions, i, flow, token => IsHoistedField(method, token));
            if (trueBlock >= 0) tests.Add((tested.Name, trueBlock));
        }
        if (tests.Count == 0) return result;

        var dominated = new Dictionary<int, HashSet<int>>();
        foreach (var (_, trueBlock) in tests)
            dominated.TryAdd(trueBlock, [.. flow.DominatedBy(trueBlock)]);

        var guardedBy = new Dictionary<int, List<(string Kind, int TrueBlock)>>();
        foreach (var test in tests)
            foreach (var block in dominated[test.TrueBlock])
            {
                if (!guardedBy.TryGetValue(block, out var here)) guardedBy[block] = here = [];
                here.Add(test);
            }
        if (guardedBy.Count == 0) return result;

        foreach (var instruction in instructions)
        {
            if (!IsCall(instruction.Op)) continue;
            var block = flow.BlockAt(instruction.Offset);
            if (block < 0 || !guardedBy.TryGetValue(block, out var here)) continue;

            // `value is CallExpr { Target: MemberAccessExpr }` compiles to two
            // tests, and the inner one is dominated by the outer. That is ONE
            // case constrained on a CHILD, not two cases: keeping both would
            // report a node and its own child as kinds an emitter treats alike.
            // Only the tests no other test here dominates are alternatives.
            var kinds = here
                .Where(test => !here.Any(other =>
                    other.TrueBlock != test.TrueBlock
                    && dominated[other.TrueBlock].Contains(test.TrueBlock)))
                .Select(test => test.Kind)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (kinds.Count == 0) continue;

            MethodBase? target;
            try { target = module.ResolveMethod(instruction.Token, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (target is null || target.Module != CompilerModule) continue;

            var helpers = HelpersBelow(target);
            if (helpers.Count == 0) continue;
            foreach (var kind in kinds)
            {
                if (!result.TryGetValue(kind, out var set))
                    result[kind] = set = new HashSet<string>(StringComparer.Ordinal);
                set.UnionWith(helpers);
            }
        }
        return result;
    }

    /// <summary>
    /// The block the type test's SUCCESS reaches. A C# type switch compiles to
    /// <c>isinst; stloc; ldloc; brtrue &lt;arm&gt;</c> and an <c>is T t</c> to
    /// <c>isinst; dup; stloc; brfalse &lt;skip&gt;</c>, so the true block is the
    /// branch target in one shape and the fall-through in the other. Anything
    /// else consuming the test — a comparison, a call — withholds the region
    /// rather than guessing it.
    /// <para>
    /// A Debug build spells the same test inside an <c>&amp;&amp;</c> chain as
    /// <c>isinst; ldnull; cgt.un; br &lt;merge&gt;</c> — the truth as a boolean,
    /// carried to the chain's merge block, whose own <c>brfalse</c> decides. That
    /// pair is skipped and the jump followed, so both configurations read the
    /// same true block; <see cref="Il.ControlFlow"/> threads the merge so the
    /// same block is dominated in both. <see cref="TheCaseRead_SeesThroughADebugBooleanSpill"/>
    /// holds both shapes.
    /// </para>
    /// </summary>
    private static int TrueSuccessor(
        List<Il.Instruction> instructions, int test, Il.ControlFlow flow, Func<int, bool>? hoistedField = null)
    {
        var j = test + 1;
        for (var steps = 0; j < instructions.Count && steps < 16; steps++, j++)
        {
            var op = instructions[j].Op;
            if (op == OpCodes.Dup || op == OpCodes.Nop || IsLocalMove(op)) continue;
            // A pattern variable an iterator or async method keeps in a field
            // of its generated class: `stfld F; ldarg.0; ldfld F` is a move,
            // as `stloc; ldloc` is.
            if (op == OpCodes.Stfld && j + 2 < instructions.Count
                && instructions[j + 1].Op == OpCodes.Ldarg_0
                && instructions[j + 2].Op == OpCodes.Ldfld
                && instructions[j + 2].Token == instructions[j].Token
                && hoistedField?.Invoke(instructions[j].Token) == true)
            {
                j += 2;
                continue;
            }
            if (op == OpCodes.Ldnull && j + 1 < instructions.Count && instructions[j + 1].Op == OpCodes.Cgt_Un)
            {
                j++;
                continue;
            }
            if (op == OpCodes.Br || op == OpCodes.Br_S)
            {
                var target = instructions[j].BranchTarget;
                var at = instructions.FindIndex(i => i.Offset == target);
                if (at < 0) return -1;
                j = at - 1;
                continue;
            }
            if (op == OpCodes.Brfalse || op == OpCodes.Brfalse_S) return flow.BlockAt(instructions[j].Next);
            if (op == OpCodes.Brtrue || op == OpCodes.Brtrue_S) return flow.BlockAt(instructions[j].BranchTarget);
            return -1;
        }
        return -1;
    }

    /// <summary>
    /// The read answers alike in Debug and Release. A Debug build materializes
    /// an <c>if</c>'s <c>&amp;&amp;</c> chain as one boolean: every failed
    /// conjunct jumps to a shared <c>ldc.i4.0</c>, the last leaves its value on
    /// the stack and jumps past it, and both meet at <c>stloc; ldloc; brfalse</c>.
    /// Read literally, the body is dominated by that merge block and by nothing
    /// above it, so the case that opened the chain guards no call — which is
    /// how <c>EmitCoercedCore</c>'s <c>SomeExpr</c> and <c>ListExpr</c> arms read as
    /// reaching nothing in Debug while Release saw both reach
    /// <c>CommonEmitter.ResolveType</c>, and the goldens disagreed by
    /// configuration. The IL below is hand-built in the two Debug shapes, so the
    /// pin does not depend on which configuration compiled this assembly.
    /// </summary>
    [Fact]
    public void TheCaseRead_SeesThroughADebugBooleanSpill()
    {
        // `value is T t && other != null`: the test branches to the shared
        // false constant itself; a later conjunct spills.
        byte[] guardedChain =
        [
            0x02,                         //  0: ldarg.0
            0x75, 0x01, 0x00, 0x00, 0x02, //  1: isinst T
            0x0A,                         //  6: stloc.0
            0x06,                         //  7: ldloc.0
            0x2C, 0x09,                   //  8: brfalse.s -> 19
            0x03,                         // 10: ldarg.1
            0x2C, 0x06,                   // 11: brfalse.s -> 19
            0x03,                         // 13: ldarg.1
            0x14,                         // 14: ldnull
            0xFE, 0x03,                   // 15: cgt.un
            0x2B, 0x01,                   // 17: br.s -> 20
            0x16,                         // 19: ldc.i4.0
            0x0B,                         // 20: stloc.1
            0x07,                         // 21: ldloc.1
            0x2C, 0x07,                   // 22: brfalse.s -> 31
            0x06,                         // 24: ldloc.0        (body)
            0x28, 0x01, 0x00, 0x00, 0x06, // 25: call H
            0x2A,                         // 30: ret
            0x14,                         // 31: ldnull         (skip)
            0x2A,                         // 32: ret
        ];
        var instructions = Il.Walk(guardedChain).ToList();
        var flow = Il.ControlFlow.Of(instructions);
        var trueBlock = TrueSuccessor(instructions, instructions.FindIndex(i => i.Op == OpCodes.Isinst), flow);
        Assert.Equal(flow.BlockAt(10), trueBlock);
        var dominated = flow.DominatedBy(trueBlock).ToList();
        Assert.Contains(flow.BlockAt(24), dominated);
        Assert.DoesNotContain(flow.BlockAt(31), dominated);

        // `other != null && value is T t`: the test IS the spilled conjunct,
        // so its truth reaches the merge block as `ldnull; cgt.un; br`.
        byte[] spilledTest =
        [
            0x03,                         //  0: ldarg.1
            0x2C, 0x0D,                   //  1: brfalse.s -> 16
            0x02,                         //  3: ldarg.0
            0x75, 0x01, 0x00, 0x00, 0x02, //  4: isinst T
            0x0A,                         //  9: stloc.0
            0x06,                         // 10: ldloc.0
            0x14,                         // 11: ldnull
            0xFE, 0x03,                   // 12: cgt.un
            0x2B, 0x01,                   // 14: br.s -> 17
            0x16,                         // 16: ldc.i4.0
            0x0B,                         // 17: stloc.1
            0x07,                         // 18: ldloc.1
            0x2C, 0x07,                   // 19: brfalse.s -> 28
            0x06,                         // 21: ldloc.0        (body)
            0x28, 0x01, 0x00, 0x00, 0x06, // 22: call H
            0x2A,                         // 27: ret
            0x14,                         // 28: ldnull         (skip)
            0x2A,                         // 29: ret
        ];
        instructions = Il.Walk(spilledTest).ToList();
        flow = Il.ControlFlow.Of(instructions);
        var testAt = instructions.FindIndex(i => i.Op == OpCodes.Isinst);
        trueBlock = TrueSuccessor(instructions, testAt, flow);
        Assert.Equal(flow.BlockAt(21), trueBlock);
        var testBlock = flow.BlockAt(instructions[testAt].Offset);
        Assert.Contains(trueBlock, flow.DominatedBy(testBlock));
        Assert.DoesNotContain(flow.BlockAt(28), flow.DominatedBy(testBlock));
    }

    private static readonly Memo<IReadOnlyList<string>> Below = new();

    /// <summary>
    /// The typed table (#1241) answers one question, the type of a node, for
    /// EVERY kind, and the emitter reads each type it spells from it. Two
    /// kinds that read their type there share the owner of types, not a case,
    /// so a read of the table neither names a class nor is walked through:
    /// the table's owners (<c>Typer</c>, <c>TypedModule</c>) and the emitter's
    /// readers of it (<c>EmittedTypeOf</c>, <c>TypeArgumentOf</c>,
    /// <c>SourceTypeOf</c>, <c>OperandType</c> and <c>MatchSubjectType</c>).
    /// Alias projection reads the operand type; it does not give distinct
    /// syntax kinds one operator.
    /// </summary>
    private static readonly string[] TypedTableReaders =
    [
        "Typer", "TypedModule", "ExpressionEmitter.EmittedTypeOf", "ExpressionEmitter.TypeArgumentOf",
        "ExpressionEmitter.SourceTypeOf", "ExpressionEmitter.OperandType",
        "ExpressionEmitter.MatchSubjectType",
    ];

    private static bool ReadsTheTypedTable(MethodBase method)
    {
        var owner = Il.OutermostDeclaringType(method).Name;
        return TypedTableReaders.Contains(owner, StringComparer.Ordinal)
            || TypedTableReaders.Contains(owner + "." + method.Name, StringComparer.Ordinal);
    }

    [Fact]
    public void MatchSubjectType_IsATypedTableReader()
    {
        var method = typeof(global::Trulic.Compiler.CodeGen.ExpressionEmitter).GetMethod(
            "MatchSubjectType", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True(ReadsTheTypedTable(method));
    }

    /// <summary>
    /// The lowering helpers a case reaches through <paramref name="target"/>:
    /// the target itself when it is one, and — when it re-decides nothing — the
    /// helpers its own calls reach. A dispatch method stops the walk.
    /// </summary>
    private static IReadOnlyList<string> HelpersBelow(MethodBase target) =>
        Below.GetOrAddCyclic(target.MetadataToken, [], () =>
        {
            var found = new List<string>();
            // A method that type-tests an AST kind DECIDES the kind again, so it
            // is a dispatch method rather than a lowering helper: `Emit` calling
            // `Emit` on a child is descent, not two kinds sharing one case. It
            // neither names the class nor is walked through.
            if (TypeTests(target).Count > 0) return found;
            if (ReadsTheTypedTable(target)) return found;
            if (HelperName(target) is { } name) found.Add(name);
            foreach (var token in Callees(target))
            {
                if (!ByToken.TryGetValue(token, out var callee)) continue;
                found.AddRange(HelpersBelow(callee));
            }
            return found.Distinct(StringComparer.Ordinal).ToList();
        });

    /// <summary>
    /// <paramref name="method"/> as a lowering helper, or null when it is not
    /// one. An AST accessor is an EDGE, which
    /// <see cref="BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots"/>
    /// owns. A property accessor on an emitter reads threaded context rather
    /// than lowering anything, and a constructor or a lambda stub is the same
    /// case as the member that holds it.
    /// </summary>
    private static string? HelperName(MethodBase method)
    {
        var owner = Il.OutermostDeclaringType(method);
        if (typeof(AstNode).IsAssignableFrom(owner)) return null;
        if (method.IsConstructor) return null;
        if (owner.Name.StartsWith('<')) return null;
        if (method is MethodInfo info && info.IsSpecialName) return null;
        if (method.Name.Contains("b__", StringComparison.Ordinal)) return null;
        if (!TakesAnAstNode(method)) return null;
        if (UsesOnlyLocation(method, [])) return null;
        return owner.Name + "." + method.Name;
    }

    /// <summary>
    /// A helper can witness a class when an <see cref="AstNode"/> parameter
    /// reaches it, unless <see cref="UsesOnlyLocation"/> proves metadata-only use.
    /// <para>
    /// A collection of nodes does not count. <c>RewriteAll(IReadOnlyList&lt;AstNode&gt;)</c>
    /// is a loop that hands each child back to the dispatch method, which is
    /// descent; <c>MapType(string)</c>, <c>EscapeCSharpIdentifier(string)</c> and
    /// <c>ResetLineMapping(string indent)</c> never see a node at all. Two kinds
    /// calling one such utility share a utility, not a case — the same principle
    /// that keeps a helper reached from two DIFFERENT dispatch methods out,
    /// applied inside one.
    /// </para>
    /// <para>
    /// <b>The rule is ONE-SIDED, deliberately.</b>
    /// <see cref="SharedTraversalOwners"/> keeps a shared traversal out of an
    /// ANALYZER's reach, because riding one cannot stand for classifying a kind.
    /// It is not applied here, so a binder helper may witness a class:
    /// <c>ExpressionTypes.ArmBoundNames</c> is the sole witness of
    /// <c>SiblingCallQualifier.Rewrite | MatchExpr TableExpr</c>. The two sides
    /// answer different questions. On the analyzer side the traversal answers
    /// for EVERY kind, so reading it in says nothing about this analyzer. On
    /// this side the question is whether ONE dispatch method sends two kinds to
    /// one treatment, and it does: both arms extend a shadow scope with the
    /// names the arms bind. Applying the exclusion symmetrically would drop that
    /// class and 5 of the 43 crossings, and it would drop them for a reason that
    /// is about the helper's OWNER rather than about what the case does.
    /// </para>
    /// </summary>
    private static bool TakesAnAstNode(MethodBase method)
    {
        foreach (var parameter in method.GetParameters())
            if (typeof(AstNode).IsAssignableFrom(parameter.ParameterType))
                return true;
        return false;
    }

    // ---- P2. What each analyzer type-tests -----------------------------------

    /// <summary>
    /// The concrete AST node kinds each analyzer classifies: the type tests in
    /// its own methods and in the analysis helpers it calls, excluding
    /// <see cref="SharedTraversalOwners"/>.
    /// <para>
    /// <c>isinst</c> and <c>castclass</c> read an <c>is</c>, a cast and a
    /// <c>switch</c> arm. A generic call's type arguments read
    /// <c>OfType&lt;T&gt;()</c> and <c>Cast&lt;T&gt;()</c>, which emit no
    /// <c>isinst</c> in the caller at all.
    /// </para>
    /// </summary>
    private static Dictionary<string, IReadOnlySet<string>> DeriveAnalyzerReach()
    {
        var analysisTypes = AnalysisTypes().ToList();
        var inScope = new Dictionary<int, MethodBase>();
        foreach (var type in analysisTypes)
        {
            if (Array.IndexOf(SharedTraversalOwners, type.Name) >= 0) continue;
            foreach (var method in Il.DeclaredMethodsDeep(type)) inScope[method.MetadataToken] = method;
        }

        var reach = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var analyzer in analysisTypes.Where(IsAnalyzer))
        {
            var kinds = new SortedSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<int>();
            var frontier = new Queue<MethodBase>();

            void Reach(MethodBase method)
            {
                if (!seen.Add(method.MetadataToken)) return;
                frontier.Enqueue(method);

                // An iterator's switch lives in a compiler-generated state
                // machine whose `MoveNext` nothing CALLS — the stub only
                // CONSTRUCTS the machine — so a reached constructor activates
                // its own MoveNext and nothing else. A lambda body needs no
                // help: `Callees` reads `ldftn`, so a lambda the analyzer still
                // USES is reached and one it has stopped using is not.
                if (!method.IsConstructor) return;
                if (StateMachineMoveNext(method.DeclaringType) is { } moveNext
                    && seen.Add(moveNext.MetadataToken))
                {
                    frontier.Enqueue(moveNext);
                }
            }

            // From the ENTRY POINTS, not from every declared method. A private
            // helper the analyzer stopped calling would otherwise keep answering
            // for the node kind it used to classify, which is the exact
            // regression this gate exists to see.
            foreach (var entry in analyzer.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
                | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                // Not private: an analyzer's entry point is `internal static
                // Analyze(...)` as often as it is public. A private member is
                // reached only by being called, which is the point.
                if (!entry.IsPrivate) Reach(entry);
            }

            while (frontier.Count > 0)
            {
                var current = frontier.Dequeue();
                kinds.UnionWith(TypeTests(current));
                foreach (var token in Callees(current))
                    if (inScope.TryGetValue(token, out var callee)) Reach(callee);
            }
            reach[analyzer.Name] = kinds;
        }
        return reach;
    }

    /// <summary>
    /// The <c>MoveNext</c> of a compiler-generated state machine, or null for
    /// any other type. Named by the compiler's own convention — a nested type
    /// whose name carries <c>&lt;</c> — so a hand-written nested class does not
    /// hand its methods over for free.
    /// </summary>
    private static MethodInfo? StateMachineMoveNext(Type? nested)
    {
        if (nested is not { IsNested: true }) return null;
        if (!nested.Name.Contains('<', StringComparison.Ordinal)) return null;
        return nested.GetMethod(
            "MoveNext",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.DeclaredOnly);
    }

    private static bool IsAnalyzer(Type type) =>
        !type.IsNested && type.Name.EndsWith("Analyzer", StringComparison.Ordinal);

    /// <summary>
    /// Every type under the analysis namespace TREE, not only its two topmost
    /// namespaces. An analyzer added under a subnamespace — <c>Analysis.Mutation</c>
    /// already exists — would otherwise be outside both the closure and the
    /// population census, and both would stay green without it.
    /// </summary>
    private static IEnumerable<Type> AnalysisTypes() =>
        CompilerAssembly.GetTypes().Where(t =>
            !t.IsNested
            && t.Namespace is { } ns
            && (string.Equals(ns, AnalysisNamespace, StringComparison.Ordinal)
                || ns.StartsWith(AnalysisNamespace + ".", StringComparison.Ordinal)));

    // ---- The gates -----------------------------------------------------------

    /// <summary>
    /// The co-lowered kind classes, as a golden. The set moves when an emitter gains a
    /// case, merges two, or stops merging two — which is the point: nothing
    /// here lists a node kind, so the day an emitter lowers a new kind through
    /// an existing helper the class grows and this file says so.
    /// </summary>
    [Fact]
    public void TheCoLoweredKindClasses_AreWhatTheEmittersTreatAsOneCase()
    {
        var classes = Classes.Value;

        var rendered = new StringBuilder();
        rendered.AppendLine("# Co-lowered kind classes (#689, #690). Each block is one DISPATCH");
        rendered.AppendLine("# method, the node KINDS its cases lower through one helper, and the");
        rendered.AppendLine("# helpers that witness it. Derived from the shipped assembly's IL by");
        rendered.AppendLine("# CoLoweredKindConvergenceTests.DeriveClasses; regenerate with UPDATE_GOLDENS=1.");
        foreach (var derived in classes)
        {
            rendered.AppendLine();
            rendered.AppendLine(derived.Dispatch);
            rendered.AppendLine("    " + string.Join(" ", derived.Kinds));
            foreach (var witness in derived.Witnesses) rendered.AppendLine("      via " + witness);
            rendered.AppendLine("      reached by " + string.Join(" ", ReachersOf(derived)));
        }

        rendered.AppendLine();
        rendered.AppendLine("# Every analyzer, and what it does with the classes above.");
        rendered.AppendLine("# converged  — reaches every class it touches whole");
        rendered.AppendLine("# rows: N    — N rows in half-reached-baseline.txt");
        rendered.AppendLine("# outside    — reaches no member of any class; the reason is in");
        rendered.AppendLine("#              AnalyzersOutsideEveryClass");
        foreach (var (analyzer, status) in AnalyzerStatus())
            rendered.AppendLine($"{analyzer} — {status}");

        GoldenFile.AssertMatches(ClassesGolden, rendered.ToString(),
            "This file carries TWO populations and either one can move it.\n"
            + "THE CLASSES — an emitter gained a case, or a witness stopped being shared. A class "
            + "that GREW is a node kind every analyzer reaching its siblings must now reach; a class "
            + "that VANISHED means the gate stopped watching a merge it used to see.\n"
            + "THE REACH CENSUS and the per-analyzer status — an analyzer gained or LOST a class it "
            + "reaches, and no emitter need have moved. A name leaving a `reached by` line is an "
            + "analyzer that lost its LAST member of that class: coverage got worse, and the "
            + "crossing cannot see it because a row needs one member reached and one not. That is "
            + "the only red that case produces.\n"
            + "Read the diff before regenerating.");

        // Non-vacuity. The golden alone cannot hold this: a derivation that
        // collapsed to nothing would regenerate to an empty file and pass. Both
        // classes are measured evidence the read reaches the emitters — an
        // expression-shaped arm body beside the `match` that holds it (#594),
        // and a member access beside the dotted name that spells the same
        // receiver (#1036). Each names a witness too, so a class that survived
        // with only a utility behind it would fail here.
        Assert.Contains(classes, c =>
            c.Dispatch == "ExpressionEmitter.FallOff"
            && c.Kinds.SequenceEqual(["ExprStatement", "MatchExpr"])
            && c.Witnesses.Contains("MatchArmSubsumption.LiveArms"));
        Assert.Contains(classes, c =>
            c.Dispatch == "ExpressionEmitter.Emit"
            && c.Kinds.SequenceEqual(["MemberAccessExpr", "QualifiedIdentifierExpr"])
            && c.Witnesses.Contains("ExpressionEmitter.IntrinsicOperationOf"));

    }

    /// <summary>
    /// THE GATE, and it is a NECESSARY condition rather than a sufficient one.
    /// An analyzer that classifies one member of a co-lowered kind class and not
    /// another has an opinion about one spelling of a thing the emitter lowers
    /// one way. That is where this family of defects has come from; it is not a
    /// proof that a program exists, and #1000 is the measured case where an
    /// analyzer reached both members and the rule was still wrong.
    /// <para>
    /// Both directions, as
    /// <c>ConstructMatrix/matrix-baseline.txt</c> does: a crossing missing from
    /// the baseline fails, and a baseline row the derivation no longer finds
    /// fails too. The second half is what keeps the file from becoming a list
    /// of claims nothing re-takes — a fix must delete its rows.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryAnalyzer_ReachesAWholeCoLoweredKindClass_OrTheBaselineNamesIt()
    {
        var found = HalfReached();

        // Non-vacuity: the crossing must see both sides. An empty derivation, or
        // an analyzer read that stopped seeing type tests, would otherwise
        // report nothing and pass its own baseline.
        Assert.NotEmpty(Classes.Value);
        Assert.Contains("MemberAccessExpr", AnalyzerReach.Value["UndefinedReferenceAnalyzer"]);
        Assert.Contains("MatchExpr", AnalyzerReach.Value["TaintAnalyzer"]);
        Assert.Equal(
            AnalyzersOutsideEveryClass.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            AnalyzerStatus().Where(entry => entry.Status == "outside")
                .Select(entry => entry.Analyzer).ToArray());

        var baseline = ReadBaseline();
        var exempt = ReadExemptions();

        // A row is a defect somebody owns or a pass-through the cells in
        // EveryPassThroughExemption_StillReachesTheUnhandledSibling re-take.
        // Never both: one of the two answers would then be unread.
        Assert.Empty(baseline.Keys.Intersect(exempt.Keys, StringComparer.Ordinal));

        if (GoldenFile.UpdateGoldens)
        {
            WriteBaseline(found.Where(row => !exempt.ContainsKey(row.Key))
                .ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal), baseline);
            return;
        }

        var unlisted = found.Keys.Where(row => !baseline.ContainsKey(row) && !exempt.ContainsKey(row))
            .OrderBy(row => row, StringComparer.Ordinal).ToList();
        var stale = baseline.Keys.Concat(exempt.Keys).Where(row => !found.ContainsKey(row))
            .OrderBy(row => row, StringComparer.Ordinal).ToList();

        Assert.True(unlisted.Count == 0 && stale.Count == 0,
            RenderDrift(unlisted, stale, baseline));
    }

    /// <summary>
    /// The falsifiability control, and it is the gate's own crossing rather than
    /// a copy of it: take an analyzer that reaches a WHOLE class, drop one
    /// member, and the crossing must report the class. Without this the gate
    /// could report nothing for any input and still pass its baseline, because
    /// an empty finding set matches an empty baseline.
    /// </summary>
    [Fact]
    public void TheCrossing_ReportsAClass_WhenAnAnalyzerLosesOneMember()
    {
        var (derived, analyzer) = AnAnalyzerReachingAWholeClass();

        var complete = Cross(Classes.Value, One(analyzer.Key, analyzer.Value));
        Assert.DoesNotContain(complete.Keys, row => row.Contains(ClassId(derived), StringComparison.Ordinal));

        var blinded = new SortedSet<string>(analyzer.Value, StringComparer.Ordinal);
        blinded.Remove(derived.Kinds[0]);
        var partial = Cross(Classes.Value, One(analyzer.Key, blinded));

        Assert.Contains(partial.Keys, row => row.Contains(ClassId(derived), StringComparison.Ordinal));
    }

    /// <summary>
    /// The OTHER direction of the same control, and the one the crossing alone
    /// cannot see: an analyzer that loses its LAST member of a class stops
    /// producing a row, so coverage gets strictly worse and the baseline gets
    /// SHORTER — which reads as a fix. The class's reach census is what carries
    /// it, and this requires the census to lose the name.
    /// </summary>
    [Fact]
    public void TheReachCensus_LosesAnAnalyzer_WhenItLosesEveryMember()
    {
        var (derived, analyzer) = AnAnalyzerReachingAWholeClass();

        Assert.Contains(analyzer.Key, ReachersOf(derived));

        var blind = new SortedSet<string>(analyzer.Value, StringComparer.Ordinal);
        foreach (var kind in derived.Kinds) blind.Remove(kind);

        // Blinded to every member, the analyzer produces NO row — which is why
        // the crossing cannot hold this direction on its own.
        var rows = Cross(Classes.Value, One(analyzer.Key, blind));
        Assert.DoesNotContain(rows.Keys, row => row.Contains(ClassId(derived), StringComparison.Ordinal));

        Assert.DoesNotContain(analyzer.Key, ReachersOf(derived, One(analyzer.Key, blind)));
    }

    private static (CoLoweredKindClass Class, KeyValuePair<string, IReadOnlySet<string>> Analyzer)
        AnAnalyzerReachingAWholeClass()
    {
        foreach (var derived in Classes.Value)
            foreach (var analyzer in AnalyzerReach.Value)
                if (derived.Kinds.All(analyzer.Value.Contains))
                    return (derived, analyzer);

        throw new InvalidOperationException(
            "No analyzer reaches a whole class, so neither falsifiability control has an input. "
            + "That is itself a finding: read the golden's per-analyzer section.");
    }

    private static Dictionary<string, IReadOnlySet<string>> One(string analyzer, IReadOnlySet<string> kinds) =>
        new(StringComparer.Ordinal) { [analyzer] = kinds };

    /// <summary>
    /// Every class's kinds are ALTERNATIVES, stated as a rule over all of them
    /// rather than as one method's name.
    /// <para>
    /// <c>value is CallExpr { Target: MemberAccessExpr }</c> compiles to two
    /// type tests, and the inner one is dominated by the outer: that is one case
    /// constrained on a CHILD, not two cases. A read that keeps both reports a
    /// node beside its own child, which is what
    /// <c>ExpressionEmitter.IsSameTypeRejectingCall</c> did before the dominance
    /// filter in <see cref="CaseReach"/>. Pinning that one method pins the
    /// instance; the rule is that for every class and every two of its kinds,
    /// the dispatch method tests them somewhere as SIBLINGS — neither test's
    /// success dominating the other's.
    /// </para>
    /// <para>
    /// The CFG is read again here from each dispatch method's own IL, so a
    /// filter that was deleted or weakened fails by the rule and on whichever
    /// method breaks it, rather than on a name this test remembered.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryClassPairsKindsTestedAsSiblings_NeverANodeAndItsChild()
    {
        var offenders = new List<string>();

        foreach (var derived in Classes.Value)
        {
            var tests = TypeTestsOf(DispatchMethod(derived.Dispatch));
            foreach (var kind in derived.Kinds)
            foreach (var other in derived.Kinds)
            {
                if (string.Equals(kind, other, StringComparison.Ordinal)) continue;
                var siblings = tests
                    .Where(a => string.Equals(a.Kind, kind, StringComparison.Ordinal))
                    .Any(a => tests
                        .Where(b => string.Equals(b.Kind, other, StringComparison.Ordinal))
                        .Any(b => !a.Dominated.Contains(b.TrueBlock)
                                  && !b.Dominated.Contains(a.TrueBlock)));

                if (!siblings)
                    offenders.Add($"{derived.Dispatch} | {kind} and {other}");
            }
        }

        // Non-vacuity: a run that found no test at all would report nothing.
        Assert.NotEmpty(Classes.Value);
        Assert.All(Classes.Value, derived =>
            Assert.NotEmpty(TypeTestsOf(DispatchMethod(derived.Dispatch))));

        Assert.True(offenders.Count == 0,
            "These classes pair a node kind with one the dispatch method only tests INSIDE the "
            + "other's case — a constraint on a child read as a second case, so the class says two "
            + "spellings are lowered alike when one is part of the other:\n  "
            + string.Join("\n  ", offenders.Distinct(StringComparer.Ordinal)));
    }

    private static MethodBase DispatchMethod(string dispatch)
    {
        var dot = dispatch.LastIndexOf('.');
        var owner = CompilerAssembly.GetTypes().Single(t =>
            !t.IsNested
            && string.Equals(t.Namespace, CodeGenNamespace, StringComparison.Ordinal)
            && string.Equals(t.Name, dispatch[..dot], StringComparison.Ordinal));
        var name = dispatch[(dot + 1)..];

        return Il.DeclaredMethodsDeep(owner).First(m =>
            string.Equals(m.Name, name, StringComparison.Ordinal) && TypeTestsOf(m).Count > 0);
    }

    /// <summary>
    /// Each AST type test in a method, with the block its success reaches and
    /// every block that block dominates.
    /// </summary>
    private static List<(string Kind, int TrueBlock, HashSet<int> Dominated)> TypeTestsOf(
        MethodBase method)
    {
        var found = new List<(string, int, HashSet<int>)>();
        var il = Il.BodyOf(method);
        if (il.Length == 0) return found;
        var instructions = Il.Walk(il).ToList();
        if (instructions.Count == 0) return found;

        var flow = Il.ControlFlow.Of(instructions);
        var (typeArgs, methodArgs) = Il.ResolutionContext(method);
        for (var i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].Op != OpCodes.Isinst) continue;
            Type? tested;
            try { tested = method.Module.ResolveType(instructions[i].Token, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (tested is null || tested.IsAbstract || !typeof(AstNode).IsAssignableFrom(tested)) continue;

            var trueBlock = TrueSuccessor(instructions, i, flow, token => IsHoistedField(method, token));
            if (trueBlock >= 0) found.Add((tested.Name, trueBlock, [.. flow.DominatedBy(trueBlock)]));
        }
        return found;
    }

    /// <summary>
    /// The dominance read must attribute a call to its OWN arm. A span-of-offsets
    /// read ends at the first branch an arm takes, which is its first
    /// <c>when</c> clause, so every sub-case below one is lost along with each
    /// class behind it. The assertions below are what hold that; no count of
    /// helpers is restated here, because nothing re-takes one.
    /// </summary>
    [Fact]
    public void TheCaseRead_GivesEachArmItsOwnHelpers()
    {
        var emit = CompilerAssembly.GetType($"{CodeGenNamespace}.ExpressionEmitter")!
            .GetMethod("Emit", BindingFlags.Public | BindingFlags.Static)!;
        var reach = CaseReach(emit);

        // The literal arm lowers through EmitLiteral and the binary arm through
        // EmitBinary, and neither reaches the other's helper.
        Assert.Contains("ExpressionEmitter.EmitLiteral", reach["LiteralExpr"]);
        Assert.DoesNotContain("ExpressionEmitter.EmitBinary", reach["LiteralExpr"]);
        Assert.Contains("ExpressionEmitter.EmitBinary", reach["BinaryExpr"]);

        // The `when`-guarded temporal arms sit BEHIND a branch inside the
        // MemberAccessExpr arm, so a read that stopped at the first branch
        // would miss them.
        Assert.Contains("ExpressionEmitter.TemporalShapeOf", reach["MemberAccessExpr"]);
        Assert.Contains("ExpressionEmitter.EmitZeroArgumentIntrinsic", reach["MemberAccessExpr"]);

        // The arm's LAST sub-cases, not only its first. A span-of-offsets read
        // ends at the first branch the arm takes, which is the first `when`
        // guard, so everything below is lost and every class behind it with it.
        Assert.True(reach["MemberAccessExpr"].Count >= 5,
            $"The MemberAccessExpr arm reaches {reach["MemberAccessExpr"].Count} witnesses. "
            + "It has several `when`-guarded sub-cases and each contributes one, so a count "
            + "this low means the read has stopped following the arm past its first branch.");
    }

    /// <summary>
    /// A type switch inside an iterator keeps a pattern variable in a field of
    /// the iterator's generated class when it lives across a <c>yield</c>, and
    /// a Debug build does so for every one: <c>isinst T; stfld F; ldarg.0;
    /// ldfld F; brtrue</c>. The arm is still a case, so the read follows the
    /// field as it follows a local, and Debug and Release read it alike.
    /// CrossModuleGraph's reference walk is the shipped instance: its
    /// TypeAliasDecl arm keeps <c>t</c> in a field in both configurations and
    /// walks the alias's base type through FlattenTypeRef before its first
    /// <c>yield</c>. (A call the arm makes after a <c>yield</c> is entered
    /// again from the state switch when the iterator resumes, so the arm does
    /// not dominate it in either configuration.)
    /// </summary>
    [Fact]
    public void TheCaseRead_SeesAnIteratorsHoistedPatternVariable()
    {
        var walk = CompilerAssembly.GetType($"{CodeGenNamespace}.CrossModuleGraph")!
            .GetNestedTypes(BindingFlags.NonPublic)
            .Single(type => type.Name.StartsWith("<CollectReferencedTypeNames>", StringComparison.Ordinal))
            .GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        var reach = CaseReach(walk);
        Assert.True(reach.ContainsKey("TypeAliasDecl"), "the TypeAliasDecl arm of the reference walk reads as no case");
        Assert.Contains("CrossModuleGraph.FlattenTypeRef", reach["TypeAliasDecl"]);

        // The shape itself, hand-built so the pin does not depend on which
        // configuration compiled this assembly.
        byte[] hoisted =
        [
            0x02,                         //  0: ldarg.0
            0x02,                         //  1: ldarg.0
            0x7B, 0x01, 0x00, 0x00, 0x04, //  2: ldfld <>current
            0x75, 0x01, 0x00, 0x00, 0x02, //  7: isinst T
            0x7D, 0x02, 0x00, 0x00, 0x04, // 12: stfld <t>
            0x02,                         // 17: ldarg.0
            0x7B, 0x02, 0x00, 0x00, 0x04, // 18: ldfld <t>
            0x2D, 0x02,                   // 23: brtrue.s -> 27
            0x14,                         // 25: ldnull        (skip)
            0x2A,                         // 26: ret
            0x02,                         // 27: ldarg.0       (body)
            0x7B, 0x02, 0x00, 0x00, 0x04, // 28: ldfld <t>
            0x28, 0x01, 0x00, 0x00, 0x06, // 33: call H
            0x2A,                         // 38: ret
        ];
        var instructions = Il.Walk(hoisted).ToList();
        var flow = Il.ControlFlow.Of(instructions);
        var test = instructions.FindIndex(i => i.Op == OpCodes.Isinst);
        Assert.Equal(flow.BlockAt(27), TrueSuccessor(instructions, test, flow, _ => true));
        // A store to a field the method does not own is not a move.
        Assert.Equal(-1, TrueSuccessor(instructions, test, flow, _ => false));
    }

    /// <summary>
    /// The emitter population is bounded by the repository, not by the gate.
    /// A <c>CodeGen</c> file the build stops compiling would otherwise shrink
    /// the derivation silently, and the classes would go with it.
    /// </summary>
    [Fact]
    public void TheEmitterPopulation_IsEveryCodeGenTypeTheRepositoryDeclares()
    {
        var declared = TypesDeclaredUnder(Path.Combine("src", "Trulic.Compiler", "CodeGen"), "*.cs");
        Assert.NotEmpty(declared);

        var compiled = TypesIn(CodeGenNamespace).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var missing = declared.Where(name => !compiled.Contains(name)).ToList();

        Assert.True(missing.Count == 0,
            "These types are declared under src/Trulic.Compiler/CodeGen and the derivation does not "
            + "read them, so it sees less of the emitters than the directory holds: "
            + string.Join(", ", missing));
    }

    /// <summary>
    /// The analyzer population is bounded the same way, from the directory that
    /// holds them. An analyzer added without a file of its own name, or a file
    /// that stops declaring one, fails here rather than dropping out of the
    /// crossing unnoticed.
    /// </summary>
    [Fact]
    public void TheAnalyzerPopulation_IsEveryAnalyzerTheRepositoryDeclares()
    {
        var onDisk = TypesDeclaredUnder(
                Path.Combine("src", "Trulic.Compiler", "Analysis"), "*Analyzer.cs", recursive: true)
            .Where(name => name.EndsWith("Analyzer", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(onDisk);

        var crossed = AnalyzerReach.Value.Keys.ToHashSet(StringComparer.Ordinal);
        var missing = onDisk.Where(name => !crossed.Contains(name)).ToList();

        Assert.True(missing.Count == 0,
            "These analyzers are declared under src/Trulic.Compiler/Analysis and the crossing does not "
            + "read them, so nothing measures what they classify: " + string.Join(", ", missing));
    }

    /// <summary>
    /// Every baseline row carries an issue. A row citing nothing is a finding
    /// with no owner, and the regeneration path writes <c>#TODO</c> for a new
    /// one so it cannot be committed as a silent acceptance.
    /// </summary>
    [Fact]
    public void EveryBaselineRow_CitesAnIssue()
    {
        // An issue reference and nothing else. `#TODO` is the regeneration
        // sentinel and is refused by name; without the shape test `#TODO: soon`,
        // `#bogus` and `#0` all read as owned.
        var issueReference = new Regex(@"^#[1-9][0-9]*$");
        var unfiled = ReadBaseline()
            .Where(entry => !issueReference.IsMatch(entry.Value))
            .Select(entry => $"{entry.Key}  (cites `{entry.Value}`)")
            .OrderBy(row => row, StringComparer.Ordinal)
            .ToList();

        Assert.True(unfiled.Count == 0,
            "Baseline rows carry no issue. Each half-reached class is a defect somebody owns; file it "
            + "or cite the issue that already does. A row must cite `#<number>` and nothing else:\n  "
            + string.Join("\n  ", unfiled));
    }

    /// <summary>
    /// Every analyzer that reaches NO member of any co-lowered kind class, each
    /// against the reason.
    /// <para>
    /// A missing row must not be ambiguous. An analyzer with no row has either
    /// CONVERGED — it reaches every class it touches whole — or it has no
    /// business in any class, and those are different facts about coverage. The
    /// golden's per-analyzer section says which; this table is where the second
    /// answer carries its reason, and
    /// <see cref="EveryAnalyzer_ReachesAWholeCoLoweredKindClass_OrTheBaselineNamesIt"/>
    /// crosses it both ways, so an analyzer that FALLS out of every class —
    /// coverage getting worse — arrives here rather than going quiet.
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AnalyzersOutsideEveryClass =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AliasCycleAnalyzer"] =
                "walks alias declarations to their base types and looks for a cycle (#968)",
            ["RecursiveValueLayoutAnalyzer"] =
                "walks alias declarations and inline container arguments for a storage cycle (#1076)",
            ["CheckLabelAnalyzer"] =
                "judges a check clause's LABEL, which is a string beside the condition (#210)",
            ["EmitNamespaceCollisionAnalyzer"] =
                "crosses emitted type names across modules (#306); no expression reaches it",
            ["ExamplesImportAnalyzer"] =
                "reads an import's module name off the import list (ADR-0017)",
            ["ExternModuleAnalyzer"] =
                "judges which DECLARATIONS an extern module may hold (ADR-0001)",
            ["FallOffAnalyzer"] =
                "asks the emitter's own ExpressionEmitter.FallOff where a body ends, and tests no node kind itself (#1355)",
            ["HostMemberNameAnalyzer"] =
                "judges a declaration's NAME, and its fields' names, against the members of the type it emits as (#1241)",
            ["ImportGraphAnalyzer"] =
                "builds a graph over module names and looks for a cycle (#401)",
            ["PropertyVerificationAnalyzer"] =
                "judges a proof or conjecture BINDING against the enclosing signature (#200)",
            ["ReservedVariantNameAnalyzer"] =
                "reserves one variant name against the emitted holder class (#402)",
            ["SubjectKeywordAnalyzer"] =
                "judges WHERE the subject keyword may appear, by row position (ADR-0012)",
            ["TypeUnionAnalyzer"] =
                "judges the TYPES a union lists as its cases, a declaration with no expression (#1241, D8b)",
            ["VerifyLabelAnalyzer"] =
                "compares a function's verify block labels, never an expression (#922)",
        };

    /// <summary>
    /// The type names a directory's sources declare, read from the source text.
    /// A file does not have to be named after the type it holds
    /// (<c>CodeGen/BranchTable.cs</c> declares three, and none of them is
    /// <c>BranchTable</c>), so a census keyed on the file name reports a
    /// population the directory does not have.
    /// </summary>
    private static List<string> TypesDeclaredUnder(
        string relativeDirectory, string pattern, bool recursive = false)
    {
        var declaration = new Regex(
            @"^(?:public |internal |file )?(?:static |sealed |abstract |partial |readonly |ref )*"
            + @"(?:class|record|struct|enum|interface)\s+(?:class\s+|struct\s+)?([A-Za-z_][A-Za-z0-9_]*)",
            RegexOptions.None);

        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(
            Path.Combine(GoldenFile.RepoRoot(), relativeDirectory), pattern,
            recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
        {
            foreach (var line in File.ReadAllLines(file))
            {
                if (line.Length == 0 || line[0] is ' ' or '\t' or '/') continue;
                if (declaration.Match(line) is { Success: true } match)
                    names.Add(match.Groups[1].Value);
            }
        }
        return [.. names];
    }

    // ---- Crossing and baseline ------------------------------------------------

    private static string ClassId(CoLoweredKindClass derived) =>
        derived.Dispatch + " | " + string.Join(" ", derived.Kinds);

    /// <summary>row → the members the analyzer does reach.</summary>
    private static Dictionary<string, string> Cross(
        List<CoLoweredKindClass> classes,
        IReadOnlyDictionary<string, IReadOnlySet<string>> analyzers)
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (analyzer, kinds) in analyzers.OrderBy(e => e.Key, StringComparer.Ordinal))
        foreach (var derived in classes)
        {
            var reached = derived.Kinds.Where(kinds.Contains).ToList();
            if (reached.Count == 0 || reached.Count == derived.Kinds.Count) continue;
            rows[$"{analyzer} | {ClassId(derived)}"] = string.Join(" ", reached);
        }
        return rows;
    }

    private static Dictionary<string, string> HalfReached() => Cross(Classes.Value, AnalyzerReach.Value);

    /// <summary>
    /// The analyzers that reach AT LEAST ONE member of a class.
    /// <para>
    /// This is what closes the gate's monotonicity hole. A crossing row exists
    /// only when an analyzer reaches SOME members and not the rest, so an
    /// analyzer that drops its LAST member of a class loses its row — coverage
    /// gets strictly worse and the baseline gets shorter, which reads as a fix.
    /// Recorded here, the same edit takes a name out of this list and the golden
    /// moves. An analyzer absent from a class's line reaches no member of it.
    /// </para>
    /// </summary>
    private static List<string> ReachersOf(
        CoLoweredKindClass derived, IReadOnlyDictionary<string, IReadOnlySet<string>>? over = null) =>
        (over ?? AnalyzerReach.Value)
            .Where(entry => derived.Kinds.Any(entry.Value.Contains))
            .Select(entry => entry.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every analyzer against what it does with the classes, so a missing row
    /// is never ambiguous: an analyzer with no row either converged or has no
    /// business here, and those are different facts.
    /// </summary>
    private static List<(string Analyzer, string Status)> AnalyzerStatus()
    {
        var rows = HalfReached();
        return AnalyzerReach.Value
            .Select(entry =>
            {
                var touched = Classes.Value.Count(c => c.Kinds.Any(entry.Value.Contains));
                if (touched == 0) return (entry.Key, "outside");
                var count = rows.Keys.Count(row =>
                    row.StartsWith(entry.Key + " | ", StringComparison.Ordinal));
                return (entry.Key, count == 0 ? "converged" : $"rows: {count}");
            })
            .OrderBy(entry => entry.Item1, StringComparer.Ordinal)
            .ToList();
    }


    private static Dictionary<string, string> ReadBaseline()
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(BaselinePath)) return rows;
        foreach (var line in File.ReadAllLines(BaselinePath))
        {
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith("# ", StringComparison.Ordinal)) continue;
            var mark = text.LastIndexOf(" | ", StringComparison.Ordinal);
            var body = text[..mark];
            var issue = text[(mark + 3)..].Trim();
            var reaches = body.LastIndexOf(" | reaches ", StringComparison.Ordinal);
            rows[body[..reaches]] = issue;
        }
        return rows;
    }

    private static void WriteBaseline(
        Dictionary<string, string> found, Dictionary<string, string> existing)
    {
        var rendered = new StringBuilder();
        rendered.AppendLine("# Half-reached co-lowered kind classes (#689, #690): every analyzer that");
        rendered.AppendLine("# classifies SOME member of a class the emitters lower through one case");
        rendered.AppendLine("# and not the rest, against the issue that owns it. Asserted in both");
        rendered.AppendLine("# directions by");
        rendered.AppendLine("# CoLoweredKindConvergenceTests.EveryAnalyzer_ReachesAWholeCoLoweredKindClass_OrTheBaselineNamesIt,");
        rendered.AppendLine("# so a fix must delete its rows. Regenerate with UPDATE_GOLDENS=1; issue");
        rendered.AppendLine("# links are kept by row and a new row gets #TODO for a human to fill in.");
        rendered.AppendLine("# A row whose rule has nothing to judge in the missing member is a");
        rendered.AppendLine("# pass-through and lives in pass-through-exemptions.txt instead.");
        rendered.AppendLine("# Format: analyzer | dispatch method | class | reaches <members> | #issue");
        // A NEW row gets #TODO and nothing else. Copying the issue from another
        // row of the same class would record an ownership nobody read: a second
        // analyzer half-reaching one class can be a different defect, and the
        // class is a shape rather than a cause. #TODO then fails
        // EveryBaselineRow_CitesAnIssue until a person writes the number, which
        // is the triage this file exists to force.
        foreach (var row in found.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var issue = existing.TryGetValue(row, out var known) ? known : "#TODO";
            rendered.AppendLine($"{row} | reaches {found[row]} | {issue}");
        }
        Directory.CreateDirectory(GoldenDirectory);
        File.WriteAllText(BaselinePath, rendered.ToString());
    }

    private static string RenderDrift(
        List<string> unlisted, List<string> stale, Dictionary<string, string> baseline)
    {
        var report = new StringBuilder();
        if (unlisted.Count > 0)
        {
            report.AppendLine(
                "An analyzer now classifies part of a class the emitters lower through one case, and "
                + "not the rest. That is a NECESSARY condition on the analyzer's coverage and not a "
                + "sufficient one: it does not prove a program exists, and an analyzer can reach "
                + "every member and still decide the wrong thing. Read the class, decide whether the "
                + "missing member is one this analyzer must judge, then teach it the member or add "
                + "the row against the issue that owns the gap:");
            foreach (var row in unlisted) report.AppendLine("  + " + row);
        }
        if (stale.Count > 0)
        {
            report.AppendLine(
                "These baseline rows no longer hold. A fix retires its row rather than leaving it, "
                + "because a row nothing re-takes reads as a defect that is still there:");
            foreach (var row in stale)
                report.AppendLine(baseline.TryGetValue(row, out var issue)
                    ? $"  - {row}  (cites {issue})"
                    : $"  - {row}  (pass-through exemption; delete its line and its cells)");
        }
        report.AppendLine("Regenerate with UPDATE_GOLDENS=1 and read the diff before committing it.");
        return report.ToString();
    }

    // ---- Reflection plumbing --------------------------------------------------

    private static readonly Assembly CompilerAssembly = typeof(AstNode).Assembly;
    private static readonly Module CompilerModule = CompilerAssembly.ManifestModule;

    private static readonly Lazy<List<CoLoweredKindClass>> Classes =
        new(DeriveClasses, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Dictionary<string, IReadOnlySet<string>>> AnalyzerReach =
        new(DeriveAnalyzerReach, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Dictionary<int, MethodBase>> Index = new(() =>
    {
        var byToken = new Dictionary<int, MethodBase>();
        foreach (var type in CompilerAssembly.GetTypes().Where(t => !t.IsNested))
            foreach (var method in Il.DeclaredMethodsDeep(type))
                byToken[method.MetadataToken] = method;
        return byToken;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    private static Dictionary<int, MethodBase> ByToken => Index.Value;

    private static IEnumerable<Type> TypesIn(string ns) =>
        CompilerAssembly.GetTypes().Where(t => !t.IsNested && string.Equals(t.Namespace, ns, StringComparison.Ordinal));

    private static bool IsCall(OpCode op) =>
        op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj
        || op == OpCodes.Ldftn || op == OpCodes.Ldvirtftn;

    /// <summary>Whether <paramref name="token"/> names a field of the class
    /// the compiler generates for <paramref name="method"/>'s iterator or
    /// async state machine, where a Debug build, and a Release build for a
    /// variable that lives across a <c>yield</c> or an <c>await</c>, keeps a
    /// local.</summary>
    private static bool IsHoistedField(MethodBase method, int token)
    {
        var (typeArgs, methodArgs) = Il.ResolutionContext(method);
        FieldInfo? field;
        try { field = method.Module.ResolveField(token, typeArgs, methodArgs); }
        catch (ArgumentException) { return false; }
        return field?.DeclaringType is { } owner
            && owner == method.DeclaringType
            && owner.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false);
    }

    private static bool IsLocalMove(OpCode op) =>
        op.Name is { } name
        && (name.StartsWith("stloc", StringComparison.Ordinal)
            || name.StartsWith("ldloc", StringComparison.Ordinal)
            || name.StartsWith("starg", StringComparison.Ordinal));

    private static readonly Memo<IReadOnlyList<int>> CalleeCache = new();
    private static readonly Memo<IReadOnlySet<string>> TypeTestCache = new();

    private static IReadOnlyList<int> Callees(MethodBase method) =>
        CalleeCache.GetOrAdd(method.MetadataToken, () =>
        {
            var il = Il.BodyOf(method);
            if (il.Length == 0) return [];
            var (typeArgs, methodArgs) = Il.ResolutionContext(method);
            var module = method.Module;
            var tokens = new List<int>();
            foreach (var instruction in Il.Walk(il))
            {
                if (!IsCall(instruction.Op)) continue;
                MethodBase? target;
                try { target = module.ResolveMethod(instruction.Token, typeArgs, methodArgs); }
                catch (ArgumentException) { continue; }
                if (target is null || target.Module != CompilerModule) continue;
                tokens.Add(target.MetadataToken);
            }
            return tokens;
        });

    /// <summary>
    /// The concrete AST node kinds a method distinguishes: an <c>isinst</c> or
    /// <c>castclass</c> operand, and the type argument of a generic call, which
    /// is how <c>OfType&lt;T&gt;()</c> spells the same question.
    /// </summary>
    private static IReadOnlySet<string> TypeTests(MethodBase method) =>
        TypeTestCache.GetOrAdd(method.MetadataToken, () =>
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            var il = Il.BodyOf(method);
            if (il.Length == 0) return found;
            var (typeArgs, methodArgs) = Il.ResolutionContext(method);
            var module = method.Module;
            foreach (var instruction in Il.Walk(il))
            {
                if (instruction.Op == OpCodes.Isinst || instruction.Op == OpCodes.Castclass)
                {
                    Type? tested;
                    try { tested = module.ResolveType(instruction.Token, typeArgs, methodArgs); }
                    catch (ArgumentException) { continue; }
                    if (tested is not null && !tested.IsAbstract && typeof(AstNode).IsAssignableFrom(tested))
                        found.Add(tested.Name);
                }
                else if (instruction.Op == OpCodes.Call || instruction.Op == OpCodes.Callvirt)
                {
                    MethodBase? target;
                    try { target = module.ResolveMethod(instruction.Token, typeArgs, methodArgs); }
                    catch (ArgumentException) { continue; }
                    if (target is not MethodInfo { IsGenericMethod: true } generic) continue;
                    foreach (var argument in generic.GetGenericArguments())
                        if (!argument.IsAbstract && typeof(AstNode).IsAssignableFrom(argument))
                            found.Add(argument.Name);
                }
            }
            return found;
        });

    /// <summary>A memo keyed on a metadata token, under one lock.</summary>
    private sealed class Memo<TValue>
        where TValue : class
    {
        private readonly Dictionary<int, TValue> _entries = [];
        private readonly Lock _gate = new();

        public TValue GetOrAdd(int key, Func<TValue> compute)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var hit)) return hit;
                var value = compute();
                _entries[key] = value;
                return value;
            }
        }

        /// <summary>
        /// As <see cref="GetOrAdd"/>, with <paramref name="guard"/> written
        /// before the computation runs. The call graph below an emitter is
        /// recursive — <c>Emit</c> lowers a child through <c>Emit</c> — so a
        /// walk that only wrote its answer at the end would not terminate.
        /// </summary>
        public TValue GetOrAddCyclic(int key, TValue guard, Func<TValue> compute)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var hit)) return hit;
                _entries[key] = guard;
                var value = compute();
                _entries[key] = value;
                return value;
            }
        }
    }
}
