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
/// classifies one of the pair and not the other accepts a program the emitter
/// then lowers into C# the host refuses. That is the audit's largest bucket and
/// the tracker's largest family.
/// </para>
/// <para>
/// <b>The gate.</b> The pairs are read out of the emitters' own IL rather than
/// listed, so a node kind joins a class the day an emitter case lowers it and
/// no hand-written list stands between a new case and a red build. The
/// derivation is in <see cref="DeriveClasses"/>; the crossing against what each
/// analyzer type-tests is
/// <see cref="EveryAnalyzer_ReachesAWholeDerivedClass_OrTheBaselineNamesIt"/>.
/// </para>
/// <para>
/// <b>What it is not.</b> This gate does not say an analyzer is RIGHT about a
/// node kind, only that it has an opinion about it. The limits of what IL can
/// see — a name-keyed emitter dispatch above all — are recorded in
/// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c> § "Cannot generate the
/// input", which also records that five Phase 2 defects were measured against
/// this shape and none of them was red before its fix. The gate is a NECESSARY
/// condition on an analyzer's coverage, never a sufficient one.
/// </para>
/// </summary>
public class EmitterPairConvergenceTests
{
    private const string CodeGenNamespace = "Trulic.Compiler.CodeGen";
    private const string AnalysisNamespace = "Trulic.Compiler.Analysis";
    private const string BinderNamespace = "Trulic.Compiler.Analysis.Binding";

    private static readonly string GoldenDirectory =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Analysis", "EmitterPairs");

    private static readonly string ClassesGolden = Path.Combine(GoldenDirectory, "derived-classes.txt");
    private static readonly string BaselinePath = Path.Combine(GoldenDirectory, "half-reached-baseline.txt");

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
        "MatchBindingShadowRenamer", "SelfFieldNormalizer",
    ];

    // ---- P1. The classes, derived from emitter IL ----------------------------

    /// <summary>One derived class: the node kinds one emitter case treats alike.</summary>
    /// <param name="Dispatch">The method whose type test decided the kind.</param>
    /// <param name="Kinds">The node kinds that reach the witnesses from that method.</param>
    /// <param name="Witnesses">The lowering helpers every kind in the class reaches.</param>
    internal sealed record DerivedClass(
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
    ///   accessors or lambda stubs — the tail where the kind no longer
    ///   matters.</item>
    ///   <item>Two kinds reaching one helper FROM ONE dispatch method are a
    ///   pair. Classes are per (dispatch method, helper) and they OVERLAP
    ///   rather than partition: the transitive closure of the pair relation
    ///   collapses to a single class over almost every expression kind, which
    ///   says nothing. Helpers of one dispatch method carrying the same kind
    ///   set are one class with several witnesses.</item>
    /// </list>
    /// <para>
    /// The same helper reached from two DIFFERENT dispatch methods is not a
    /// pair. Two switches that both escape a C# identifier share a utility, not
    /// a case; measured, that reading alone carried 66 of 211 crossings before
    /// the classes were keyed on the dispatch method.
    /// </para>
    /// </summary>
    private static List<DerivedClass> DeriveClasses()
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
            .Select(e => new DerivedClass(e.Dispatch, e.Kinds, [.. e.Witnesses]))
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

        var guardedBy = new Dictionary<int, HashSet<string>>();
        for (var i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].Op != OpCodes.Isinst) continue;
            Type? tested;
            try { tested = module.ResolveType(instructions[i].Token, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (tested is null || tested.IsAbstract || !typeof(AstNode).IsAssignableFrom(tested)) continue;

            var trueBlock = TrueSuccessor(instructions, i, flow);
            if (trueBlock < 0) continue;
            foreach (var block in flow.DominatedBy(trueBlock))
            {
                if (!guardedBy.TryGetValue(block, out var kinds))
                    guardedBy[block] = kinds = new HashSet<string>(StringComparer.Ordinal);
                kinds.Add(tested.Name);
            }
        }
        if (guardedBy.Count == 0) return result;

        foreach (var instruction in instructions)
        {
            if (!IsCall(instruction.Op)) continue;
            var block = flow.BlockAt(instruction.Offset);
            if (block < 0 || !guardedBy.TryGetValue(block, out var kinds)) continue;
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
    /// </summary>
    private static int TrueSuccessor(List<Il.Instruction> instructions, int test, Il.ControlFlow flow)
    {
        for (var j = test + 1; j < instructions.Count && j <= test + 8; j++)
        {
            var op = instructions[j].Op;
            if (op == OpCodes.Dup || op == OpCodes.Nop || IsLocalMove(op)) continue;
            if (op == OpCodes.Brfalse || op == OpCodes.Brfalse_S) return flow.BlockAt(instructions[j].Next);
            if (op == OpCodes.Brtrue || op == OpCodes.Brtrue_S) return flow.BlockAt(instructions[j].BranchTarget);
            return -1;
        }
        return -1;
    }

    private static readonly Memo<IReadOnlyList<string>> Below = new();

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
        return owner.Name + "." + method.Name;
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
        var analysisTypes = TypesIn(AnalysisNamespace).Concat(TypesIn(BinderNamespace)).ToList();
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
            foreach (var method in Il.DeclaredMethodsDeep(analyzer))
                if (seen.Add(method.MetadataToken)) frontier.Enqueue(method);

            while (frontier.Count > 0)
            {
                var current = frontier.Dequeue();
                kinds.UnionWith(TypeTests(current));
                foreach (var token in Callees(current))
                    if (inScope.TryGetValue(token, out var callee) && seen.Add(token))
                        frontier.Enqueue(callee);
            }
            reach[analyzer.Name] = kinds;
        }
        return reach;
    }

    private static bool IsAnalyzer(Type type) =>
        !type.IsNested && type.Name.EndsWith("Analyzer", StringComparison.Ordinal);

    // ---- The gates -----------------------------------------------------------

    /// <summary>
    /// The derived classes, as a golden. The set moves when an emitter gains a
    /// case, merges two, or stops merging two — which is the point: nothing
    /// here lists a node kind, so the day an emitter lowers a new kind through
    /// an existing helper the class grows and this file says so.
    /// </summary>
    [Fact]
    public void TheDerivedClasses_AreWhatTheEmittersTreatAsOneCase()
    {
        var classes = Classes.Value;

        // Non-vacuity. The golden alone cannot hold this: a derivation that
        // collapsed to nothing would regenerate to an empty file and pass. These
        // three classes are the measured evidence the gate exists for — an
        // expression-shaped arm body beside the `match` that holds it (#594), a
        // member access beside the dotted name that spells the same receiver,
        // and a call beside its parenless spelling (#834) — so the read is
        // reaching the emitters when they are present.
        Assert.Contains(classes, c =>
            c.Dispatch == "ExpressionEmitter.AlwaysExits"
            && c.Kinds.SequenceEqual(["ExprStatement", "MatchExpr"]));
        Assert.Contains(classes, c =>
            c.Dispatch == "ExpressionEmitter.Emit"
            && c.Kinds.SequenceEqual(["MemberAccessExpr", "QualifiedIdentifierExpr"]));
        Assert.Contains(classes, c =>
            c.Dispatch == "ExpressionEmitter.IsSameTypeRejectingCall"
            && c.Kinds.SequenceEqual(["CallExpr", "MemberAccessExpr"]));

        var rendered = new StringBuilder();
        rendered.AppendLine("# Emitter-derived pair classes (#689, #690). Each block is one DISPATCH");
        rendered.AppendLine("# method, the node KINDS its cases lower through one helper, and the");
        rendered.AppendLine("# helpers that witness it. Derived from the shipped assembly's IL by");
        rendered.AppendLine("# EmitterPairConvergenceTests.DeriveClasses; regenerate with UPDATE_GOLDENS=1.");
        foreach (var derived in classes)
        {
            rendered.AppendLine();
            rendered.AppendLine(derived.Dispatch);
            rendered.AppendLine("    " + string.Join(" ", derived.Kinds));
            foreach (var witness in derived.Witnesses) rendered.AppendLine("      via " + witness);
        }

        GoldenFile.AssertMatches(ClassesGolden, rendered.ToString(),
            "The node kinds the emitters treat as one case have moved. An emitter gained a case, "
            + "or a lowering helper stopped being shared. Read the diff before regenerating: a class "
            + "that GREW is a node kind every analyzer reaching its siblings must now reach, and "
            + "a class that VANISHED means the gate stopped watching a merge it used to see.");
    }

    /// <summary>
    /// THE GATE. An analyzer that classifies one member of a derived class and
    /// not another accepts a program the emitter lowers through the same case,
    /// so the host compiler is the first thing to object.
    /// <para>
    /// Both directions, as
    /// <c>ConstructMatrix/matrix-baseline.txt</c> does: a crossing missing from
    /// the baseline fails, and a baseline row the derivation no longer finds
    /// fails too. The second half is what keeps the file from becoming a list
    /// of claims nothing re-takes — a fix must delete its rows.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryAnalyzer_ReachesAWholeDerivedClass_OrTheBaselineNamesIt()
    {
        var found = HalfReached();

        // Non-vacuity: the crossing must see both sides. An empty derivation, or
        // an analyzer read that stopped seeing type tests, would otherwise
        // report nothing and pass its own baseline.
        Assert.NotEmpty(Classes.Value);
        Assert.Contains("MemberAccessExpr", AnalyzerReach.Value["UndefinedReferenceAnalyzer"]);
        Assert.Contains("MatchExpr", AnalyzerReach.Value["TaintAnalyzer"]);
        Assert.Equal(
            AstBlindAnalyzers.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            AnalyzerReach.Value.Where(entry => entry.Value.Count == 0)
                .Select(entry => entry.Key).OrderBy(name => name, StringComparer.Ordinal).ToArray());

        var baseline = ReadBaseline();

        if (GoldenFile.UpdateGoldens)
        {
            WriteBaseline(found, baseline);
            return;
        }

        var unlisted = found.Keys.Where(row => !baseline.ContainsKey(row))
            .OrderBy(row => row, StringComparer.Ordinal).ToList();
        var stale = baseline.Keys.Where(row => !found.ContainsKey(row))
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
        var whole = Classes.Value
            .Select(c => (Class: c, Analyzer: AnalyzerReach.Value
                .FirstOrDefault(a => c.Kinds.All(a.Value.Contains))))
            .FirstOrDefault(pair => pair.Analyzer.Key is not null);

        Assert.NotNull(whole.Analyzer.Key);

        var complete = Cross(Classes.Value, new Dictionary<string, IReadOnlySet<string>>
        {
            [whole.Analyzer.Key] = whole.Analyzer.Value,
        });
        var rowsForClass = complete.Keys.Count(row => row.Contains(ClassId(whole.Class), StringComparison.Ordinal));
        Assert.Equal(0, rowsForClass);

        var blinded = new SortedSet<string>(whole.Analyzer.Value, StringComparer.Ordinal);
        blinded.Remove(whole.Class.Kinds[0]);
        var partial = Cross(Classes.Value, new Dictionary<string, IReadOnlySet<string>>
        {
            [whole.Analyzer.Key] = blinded,
        });

        Assert.Contains(partial.Keys, row => row.Contains(ClassId(whole.Class), StringComparison.Ordinal));
    }

    /// <summary>
    /// The dominance read must attribute a call to its OWN arm. A span-of-offsets
    /// read stops at the first branch an arm takes, which silently loses every
    /// arm that carries a <c>when</c> clause — measured: it attributed 3 helpers
    /// where the dominance read attributes 49.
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
        Assert.Contains("ExpressionEmitter.FormatTemporal", reach["MemberAccessExpr"]);
        Assert.Contains("ExpressionEmitter.EmitZeroArgumentIntrinsic", reach["MemberAccessExpr"]);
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
        var onDisk = TypesDeclaredUnder(Path.Combine("src", "Trulic.Compiler", "Analysis"), "*Analyzer.cs")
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
        var unfiled = ReadBaseline()
            .Where(entry => !entry.Value.StartsWith('#')
                || entry.Value.Equals("#TODO", StringComparison.Ordinal))
            .Select(entry => entry.Key)
            .OrderBy(row => row, StringComparer.Ordinal)
            .ToList();

        Assert.True(unfiled.Count == 0,
            "Baseline rows carry no issue. Each half-reached class is a defect somebody owns; file it "
            + "or cite the issue that already does:\n  " + string.Join("\n  ", unfiled));
    }

    /// <summary>
    /// The analyzers that type-test no AST node kind at all, each against the
    /// reason. They read a DECLARATION list the AST already types — a module's
    /// imports, a module's name — so there is no node kind for them to
    /// classify and no class for them to half-reach.
    /// <para>
    /// Named rather than skipped: an analyzer that stops seeing node kinds
    /// leaves every class it used to cross, and its crossings would vanish from
    /// the baseline as a fix rather than as the regression it is. A third name
    /// here fails
    /// <see cref="EveryAnalyzer_ReachesAWholeDerivedClass_OrTheBaselineNamesIt"/>.
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AstBlindAnalyzers =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ExamplesImportAnalyzer"] = "reads ImportDecl.ModuleName off the import list; no expression reaches it",
            ["ImportGraphAnalyzer"] = "builds a graph over ModuleDecl.Name; no expression reaches it",
        };

    /// <summary>
    /// The type names a directory's sources declare, read from the source text.
    /// A file does not have to be named after the type it holds
    /// (<c>CodeGen/BranchTable.cs</c> declares three, and none of them is
    /// <c>BranchTable</c>), so a census keyed on the file name reports a
    /// population the directory does not have.
    /// </summary>
    private static List<string> TypesDeclaredUnder(string relativeDirectory, string pattern)
    {
        var declaration = new Regex(
            @"^(?:public |internal |file )?(?:static |sealed |abstract |partial |readonly |ref )*"
            + @"(?:class|record|struct|enum|interface)\s+(?:class\s+|struct\s+)?([A-Za-z_][A-Za-z0-9_]*)",
            RegexOptions.None);

        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(
            Path.Combine(GoldenFile.RepoRoot(), relativeDirectory), pattern))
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

    private static string ClassId(DerivedClass derived) =>
        derived.Dispatch + " | " + string.Join(" ", derived.Kinds);

    /// <summary>row → the members the analyzer does reach.</summary>
    private static Dictionary<string, string> Cross(
        List<DerivedClass> classes,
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

    /// <summary>The class half of a row, with the analyzer dropped.</summary>
    private static string ClassOf(string row) =>
        row[(row.IndexOf(" | ", StringComparison.Ordinal) + 3)..];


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
        rendered.AppendLine("# Half-reached emitter pair classes (#689, #690): every analyzer that");
        rendered.AppendLine("# classifies SOME member of a class the emitters lower through one case");
        rendered.AppendLine("# and not the rest, against the issue that owns it. Asserted in both");
        rendered.AppendLine("# directions by");
        rendered.AppendLine("# EmitterPairConvergenceTests.EveryAnalyzer_ReachesAWholeDerivedClass_OrTheBaselineNamesIt,");
        rendered.AppendLine("# so a fix must delete its rows. Regenerate with UPDATE_GOLDENS=1; issue");
        rendered.AppendLine("# links are kept by row and a new row gets #TODO for a human to fill in.");
        rendered.AppendLine("# Format: analyzer | dispatch method | class | reaches <members> | #issue");
        // A class is one defect shape and every analyzer half-reaching it is an
        // instance, so a row arriving for a class already owned inherits that
        // owner rather than landing as #TODO. The row still shows up in this
        // file's diff, which is where a reader meets it.
        var byClass = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (row, issue) in existing)
            byClass.TryAdd(ClassOf(row), issue);

        foreach (var row in found.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var issue = existing.TryGetValue(row, out var known) ? known
                : byClass.TryGetValue(ClassOf(row), out var owner) ? owner
                : "#TODO";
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
                "An analyzer now classifies part of a class the emitters lower through one case. The "
                + "member it does not classify is a program `compile check` accepts and the host "
                + "compiler refuses. Teach the analyzer the missing member, or file the defect and "
                + "add the row with its issue:");
            foreach (var row in unlisted) report.AppendLine("  + " + row);
        }
        if (stale.Count > 0)
        {
            report.AppendLine(
                "These baseline rows no longer hold. A fix retires its row rather than leaving it, "
                + "because a row nothing re-takes reads as a defect that is still there:");
            foreach (var row in stale)
                report.AppendLine($"  - {row}  (cites {baseline[row]})");
        }
        report.AppendLine("Regenerate with UPDATE_GOLDENS=1 and read the diff before committing it.");
        return report.ToString();
    }

    // ---- Reflection plumbing --------------------------------------------------

    private static readonly Assembly CompilerAssembly = typeof(AstNode).Assembly;
    private static readonly Module CompilerModule = CompilerAssembly.ManifestModule;

    private static readonly Lazy<List<DerivedClass>> Classes =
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
