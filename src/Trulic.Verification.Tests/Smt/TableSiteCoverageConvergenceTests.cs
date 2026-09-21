using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Z3;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Corpus convergence gate for decision-table VC coverage (#394,
/// recommendation C): for every <c>.trulic</c> in <c>examples/</c> and
/// <c>stdlib/</c>, each <c>table</c> in the AST enumerates exactly one
/// <see cref="ModuleVcClaim.DecisionTableCoverage"/> subject — a table that
/// produced none would be invisible to verification (a SILENT PASS). The
/// structural sibling gate — every child-bearing AST node kind has an explicit
/// case in the shared binder walkers — lives with the walkers, in the
/// compiler's <c>BindingWalkConvergenceTests</c>.
/// </summary>
public class TableSiteCoverageConvergenceTests
{
    // ---- Gate 2: corpus every-table-has-a-VC ---------------------------------

    // The shipped corpora the sweep runs over. Each directory is a self-contained
    // import group (examples import Examples.*, stdlib imports Std.*), collected
    // together so cross-file imports resolve — exactly as the real verify run
    // sees them, so a String/Money column encodes rather than falling to the
    // unencodable path a standalone parse would take.
    public static IEnumerable<object[]> CorpusGroups()
    {
        foreach (var dir in new[] { "examples", "stdlib" })
            yield return new object[] { dir };
    }

    [Theory]
    [MemberData(nameof(CorpusGroups))]
    public void EveryTableInCorpusGroup_EnumeratesACoverageSubject(string group)
    {
        var root = Path.Combine(AppContext.BaseDirectory, group);
        if (!Directory.Exists(root)) return; // group not deployed in this build
        var files = Directory.GetFiles(root, "*.trulic", SearchOption.AllDirectories);
        if (files.Length == 0) return;

        var modules = files.Select(f => TrulicParser.Parse(File.ReadAllText(f))).ToArray();
        var names = files.Select(f => Path.GetFileName(f)).ToArray();

        // Every `table` in the AST must be accounted for: a coverage subject
        // enumerated AT the table's own source position, OR ownership by the
        // compiler's syntactic exhaustiveness tier (TRULIC2013) — a catch-all
        // table on a function/shape/entity/projection root whose totality is
        // certified without a decision-table VC. A table matched by neither is
        // invisible to verification (a silent pass). Matching by source position
        // (coverage subjects carry the table's Line/Column) is exact and avoids
        // replicating column-encodability logic.
        var subjects = ModuleVcGenerator.CollectSubjects(modules, names);
        var coveredPositions = subjects
            .Where(s => s.Claim == ModuleVcClaim.DecisionTableCoverage)
            .Select(s => (s.SourceFile, s.Line, s.Column))
            .ToHashSet();

        for (var i = 0; i < modules.Length; i++)
        {
            foreach (var table in Descendants(modules[i]).OfType<TableExpr>())
            {
                var hasSubject = coveredPositions.Contains(
                    (names[i], table.Location.Line, table.Location.Column));
                var syntacticOwned = SyntacticTierOwns(modules[i], table);

                Assert.True(hasSubject || syntacticOwned,
                    $"{names[i]}: the `table` at {table.Location.Line}:{table.Location.Column} "
                    + "enumerates no DecisionTableCoverage subject and is not owned by the syntactic "
                    + "exhaustiveness tier — it is invisible to verification (the binder walk failed "
                    + "to descend into its site).");
            }
        }
    }

    // Whether the compiler's syntactic exhaustiveness tier (TRULIC2013) — not a
    // decision-table VC — certifies this table's coverage: it sits on a function /
    // shape / entity / projection body (a "syntactic" root) and has an all-
    // wildcard catch-all row, making it trivially total without SMT.
    private static bool SyntacticTierOwns(ModuleDecl module, TableExpr table)
    {
        var onSyntacticRoot = module.Declarations.Any(d =>
            d is FunctionDecl or ShapeDecl or EntityDecl or ProjectionDecl
            && Descendants(d).OfType<TableExpr>().Contains(table));
        if (!onSyntacticRoot) return false;
        return HasAllWildcardCatchAllRow(table);
    }

    // A catch-all row matches every column, so it must be ARITY-CORRECT: a
    // wrong-arity all-wildcard row (`(_)` in a 2-column table) is malformed — the
    // production `PlanColumns` / `FirstAllWildcardRowIndex` refuse it (:867/:288),
    // so it does NOT make coverage trivially total and the syntactic tier does not
    // own it. Mirrors `FirstAllWildcardRowIndex` (that helper is private to the
    // production type, so the arity + wildcard rule is re-implemented here).
    private static bool HasAllWildcardCatchAllRow(TableExpr table) =>
        table.Rows.Any(r =>
            r.Patterns.Count == table.InputVars.Count
            && r.Patterns.All(TableSitePatternIsWildcard));

    private static bool TableSitePatternIsWildcard(AstNode pattern) =>
        pattern is IdentifierExpr { Name: "_" };

    [Fact]
    public void SyntacticTierOwns_WrongArityAllWildcardRow_IsNotTreatedAsCatchAll()
    {
        // A `(_)` row in a 2-column table is malformed: the production
        // PlanColumns / FirstAllWildcardRowIndex refuse a wrong-arity row
        // (:867/:288), so it does NOT make coverage trivially total. The gate's
        // ownership check must agree — otherwise a table that enumerated no
        // DecisionTableCoverage subject could be silently excused, defeating the
        // sweep.
        var module = TrulicParser.Parse(
            "module T\n\npure F(a: Integer, b: Integer): Integer {\n"
            + "  return table (a, b) {\n    (_) => 1\n  };\n}\n");
        var table = Descendants(module).OfType<TableExpr>().Single();
        Assert.False(SyntacticTierOwns(module, table));
    }

    [Fact]
    public void SyntacticTierOwns_CorrectArityAllWildcardRow_IsCatchAll()
    {
        // The arity-correct counterpart still counts, so the arity guard did not
        // over-tighten: a genuine `(_, _)` catch-all on a function root is owned.
        var module = TrulicParser.Parse(
            "module T\n\npure F(a: Integer, b: Integer): Integer {\n"
            + "  return table (a, b) {\n    (_, _) => 1\n  };\n}\n");
        var table = Descendants(module).OfType<TableExpr>().Single();
        Assert.True(SyntacticTierOwns(module, table));
    }

    [Fact]
    public void Corpus_ContainsAtLeastOneTable_SoTheGateIsExercised()
    {
        var total = 0;
        foreach (var group in new[] { "examples", "stdlib" })
        {
            var root = Path.Combine(AppContext.BaseDirectory, group);
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.GetFiles(root, "*.trulic", SearchOption.AllDirectories))
                total += Descendants(TrulicParser.Parse(File.ReadAllText(file))).OfType<TableExpr>().Count();
        }
        Assert.True(total >= 1, "The examples/ + stdlib/ corpus contains no `table` — gate 2 is vacuous.");
    }

    // ---- Solver bound wiring -------------------------------------------------

    [Fact]
    public void EverySolverTheDischargeClusterCreates_IsBounded()
    {
        // An unbounded query hangs `compile verify` / the LSP instead of degrading
        // to the UNKNOWN every caller routes to Unverified.
        //
        // The unit is the CREATION, not the bounding call. Counting bounding
        // calls against creations let one solver take two calls and excuse an
        // unbounded neighbour, so `SolverBounds` now creates and bounds in one
        // step and every other production site must come through it. WHAT
        // creates is read off the return type — every call whose result is a Z3
        // Solver or Optimize — so `MkSimpleSolver`, `Tactic.Solver` and
        // `Solver.Translate` are covered without being predicted.
        //
        // The axis is "a call returning a Solver outside SolverBounds", not "an
        // unbounded solver", so it fails CLOSED on a production helper that
        // returns a bounded solver: the HELPER passes and its CALLER is named,
        // with a message that says "created outside SolverBounds" when nothing
        // was created. No production method may hand a solver to another by
        // return value while that holds.
        var raw = ProductionMethods()
            .Where(m => m.DeclaringType != typeof(SolverBounds))
            .Select(m => (Method: m, Tally: TallySolverSites(m)))
            .Where(x => x.Tally.RawSolvers > 0 || x.Tally.RawOptimizes > 0)
            .Select(x =>
                $"{x.Method.DeclaringType?.Name}.{x.Method.Name} "
                + $"(solvers {x.Tally.RawSolvers}, optimizes {x.Tally.RawOptimizes} "
                + "created outside SolverBounds)")
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            [
                "BoundedOptimize.Check (solvers 1, optimizes 0 created outside SolverBounds)",
                "BoundedSolver.Check (solvers 1, optimizes 0 created outside SolverBounds)",
                "SmtWorkerProtocol.ExecuteSolver (solvers 2, optimizes 0 created outside SolverBounds)",
                "SmtWorkerProtocol.NewSolver (solvers 1, optimizes 0 created outside SolverBounds)"
            ],
            raw);
    }

    [Fact]
    public void SolverBounds_HoldsTheOnlyRawCreations_SoItsExemptionIsNarrow()
    {
        // The gate above exempts SolverBounds, which is where the raw creation
        // has to live. The exemption is bounded here: exactly one raw Solver and
        // one raw Optimize, so a third raw creation added beside the factories
        // cannot hide behind the exemption. That the factories BOUND what they
        // make is measured, not counted — see SolverBoundsTests.
        var tally = ProductionMethods()
            .Where(m => m.DeclaringType == typeof(SolverBounds))
            .Select(TallySolverSites)
            .Aggregate(default(SolverTally), (a, b) => a.Plus(b));

        Assert.Equal(4, tally.RawSolvers);
        Assert.Equal(1, tally.RawOptimizes);
    }

    [Fact]
    public void TheGateSeesEverySolverSite_SoItIsNotVacuous()
    {
        // Derived on one side only: this counts factory calls found in the IL,
        // against the count the discharge cluster is known to have. A refactor
        // that hides every site behind a helper would otherwise make the gate
        // above pass by finding nothing to check. Both kinds are counted, so
        // losing sight of the single Optimize cannot hide behind the solvers.
        var tally = ProductionMethods()
            .Where(m => m.DeclaringType != typeof(SolverBounds))
            .Select(TallySolverSites)
            .Aggregate(default(SolverTally), (a, b) => a.Plus(b));

        Assert.True(tally.BoundedSolvers >= 2 && tally.BoundedOptimizes >= 1,
            $"Expected at least 2 Solver and 1 Optimize creation sites in the "
            + $"discharge cluster; found {tally.BoundedSolvers} and "
            + $"{tally.BoundedOptimizes}. If a site moved behind a helper, point "
            + "this count at the helper rather than lowering it.");
    }

    [Fact]
    public void EveryNativeCheck_RunsOnlyInTheWorkerProtocol()
    {
        var checks = ProductionMethods()
            .Where(method => method.DeclaringType != typeof(SmtWorkerProtocol))
            .SelectMany(method => CalledMethods(method)
                .OfType<MethodInfo>()
                .Where(called => called.Name == nameof(Solver.Check)
                    && (called.DeclaringType == typeof(Solver)
                        || called.DeclaringType == typeof(Optimize)))
                .Select(_ => $"{method.DeclaringType?.Name}.{method.Name}"))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(checks);

        var workerChecks = ProductionMethods()
            .Where(method => method.DeclaringType == typeof(SmtWorkerProtocol))
            .SelectMany(method => CalledMethods(method)
                .OfType<MethodInfo>()
                .Where(called => called.Name == nameof(Solver.Check)
                    && (called.DeclaringType == typeof(Solver)
                        || called.DeclaringType == typeof(Optimize)))
                .Select(_ => $"{method.DeclaringType?.Name}.{method.Name}"))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["SmtWorkerProtocol.ExecuteOptimize", "SmtWorkerProtocol.ExecuteSolver"],
            workerChecks);
    }

    [Fact]
    public void TheClusterCreatesNoFixedpoint_WhichTheAxisWouldNotSee()
    {
        // A Fixedpoint is neither a Solver nor an Optimize, so the return-type
        // axis is blind to it. Microsoft.Z3.Fixedpoint.Parameters is settable, so
        // one CAN be resource-bounded — it needs a third factory, not an excuse.
        // Nothing creates one today, and this keeps that true.
        var fixedpoints = ProductionMethods()
            .SelectMany(CalledMethods)
            .OfType<MethodInfo>()
            .Count(m => typeof(Fixedpoint).IsAssignableFrom(m.ReturnType));

        Assert.True(fixedpoints == 0,
            "The discharge cluster creates a Fixedpoint, which SolverBounds has "
            + "no factory for. Add one before you use it.");
    }

    [Fact]
    public void TheSolverAxis_ReadsTheReturnType_NotAListOfNames()
    {
        // The gate above is only as wide as this predicate. Z3's own surface is
        // the fixture: every method it exposes that hands back a Solver or an
        // Optimize must count as a creation, which a name list cannot promise.
        var z3 = typeof(Microsoft.Z3.Context).Assembly;
        var creators = z3.GetTypes()
            .SelectMany(t => t.GetMembers(
                BindingFlags.Public | BindingFlags.Static
                | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .OfType<MethodInfo>()
            .Where(ReturnsASolverOrOptimize)
            .Select(m => $"{m.DeclaringType?.Name}.{m.Name}")
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("Context.MkSolver", creators);
        Assert.Contains("Context.MkOptimize", creators);
        Assert.Contains("Context.MkSimpleSolver", creators);
        Assert.Contains("Tactic.get_Solver", creators);
        Assert.Contains("Solver.Translate", creators);
    }

    // Every method AND constructor of the production verification assembly,
    // whatever its namespace. Scoping this to `Trulic.Verification.Smt` would
    // make a solver created one namespace over invisible, and the boundary is
    // not the one that matters: Microsoft.Z3 is referenced by this assembly
    // alone, so the assembly IS the reachable surface. Constructors carry field
    // initializers, so a long-lived encoder holding a solver in a field — the
    // natural shape — is inside the surface and not outside it.
    private static IEnumerable<MethodBase> ProductionMethods() =>
        typeof(SolverBounds).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(DeclaredMembers).Cast<MethodBase>()
                .Concat(t.GetConstructors(DeclaredMembers)));

    private const BindingFlags DeclaredMembers =
        BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private readonly record struct SolverTally(
        int RawSolvers, int BoundedSolvers, int RawOptimizes, int BoundedOptimizes)
    {
        public SolverTally Plus(SolverTally other) => new(
            RawSolvers + other.RawSolvers,
            BoundedSolvers + other.BoundedSolvers,
            RawOptimizes + other.RawOptimizes,
            BoundedOptimizes + other.BoundedOptimizes);
    }

    // Creations, separated by kind and by whether the creating call is a
    // SolverBounds factory. Counting the CREATION rather than a later bounding
    // call is what makes a second solver unable to ride on its neighbour.
    private static SolverTally TallySolverSites(MethodBase method)
    {
        int rawSolvers = 0, boundedSolvers = 0, rawOptimizes = 0, boundedOptimizes = 0;
        foreach (var called in CalledMethods(method))
        {
            if (called is not MethodInfo info) continue;
            var bounded = info.DeclaringType == typeof(SolverBounds);
            if (typeof(Solver).IsAssignableFrom(info.ReturnType))
            {
                if (bounded) boundedSolvers++; else rawSolvers++;
            }
            else if (typeof(Optimize).IsAssignableFrom(info.ReturnType))
            {
                if (bounded) boundedOptimizes++; else rawOptimizes++;
            }
        }
        return new SolverTally(rawSolvers, boundedSolvers, rawOptimizes, boundedOptimizes);
    }

    private static bool ReturnsASolverOrOptimize(MethodInfo method) =>
        typeof(Solver).IsAssignableFrom(method.ReturnType)
        || typeof(Optimize).IsAssignableFrom(method.ReturnType);

    // The methods a method calls, resolved from its IL call / callvirt operands.
    private static IEnumerable<MethodBase> CalledMethods(MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body is null) yield break;
        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = method.Module;
        var typeArgs = method.DeclaringType?.GetGenericArguments();
        // ConstructorInfo declines GetGenericArguments; a constructor is never
        // generic on its own, so its declaring type's arguments are the whole
        // context ResolveMethod needs.
        var methodArgs = method is MethodInfo generic ? generic.GetGenericArguments() : Type.EmptyTypes;
        foreach (var (op, token) in WalkIl(il))
        {
            if (op != OpCodes.Call && op != OpCodes.Callvirt) continue;
            MethodBase? resolved = null;
            try { resolved = module.ResolveMethod(token, typeArgs, methodArgs); }
            catch (ArgumentException) { /* vararg / generic edge — not a SetTimeout call */ }
            if (resolved is not null) yield return resolved;
        }
    }

    // ---- Reflection helpers --------------------------------------------------

    private static IEnumerable<Type> ConcreteAstNodeTypes() =>
        typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t));

    // A node can host a nested table iff one of its properties is an AstNode or a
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

    // Every immediate AstNode child of a node, discovered reflectively so a new
    // node form is walked without updating this test.
    private static IEnumerable<AstNode> ImmediateChildren(AstNode node)
    {
        foreach (var prop in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            if (!IsAstNodeEdge(prop.PropertyType)) continue;
            var value = prop.GetValue(node);
            if (value is AstNode child)
            {
                yield return child;
            }
            else if (value is IEnumerable seq)
            {
                foreach (var item in seq)
                    if (item is AstNode c) yield return c;
            }
        }
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        var stack = new Stack<AstNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            foreach (var child in ImmediateChildren(node))
                stack.Push(child);
        }
    }

    // Minimal but sound IL walk: yields each instruction's opcode and (for
    // 4-byte-token instructions) its operand token, skipping every instruction's
    // operand by the exact width the runtime's OpCode metadata reports so a token
    // byte is never mistaken for an opcode.
    private static IEnumerable<(OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            OpCode op;
            var first = il[pos++];
            if (first == 0xFE)
            {
                var second = il[pos++];
                op = TwoByteOps[second];
            }
            else
            {
                op = OneByteOps[first];
            }

            var operandToken = 0;
            var size = OperandSize(op.OperandType, il, pos);
            if (size == 4 && Emits4ByteToken(op.OperandType))
                operandToken = BitConverter.ToInt32(il, pos);
            pos += size;
            yield return (op, operandToken);
        }
    }

    private static bool Emits4ByteToken(OperandType t) => t is
        OperandType.InlineType or OperandType.InlineField or OperandType.InlineMethod
        or OperandType.InlineTok or OperandType.InlineString or OperandType.InlineSig;

    private static int OperandSize(OperandType type, byte[] il, int pos) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI
            or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString
            or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, pos)),
        _ => throw new NotSupportedException($"Unhandled operand type {type}."),
    };

    private static readonly Dictionary<byte, OpCode> OneByteOps = BuildOpcodeMap(twoByte: false);
    private static readonly Dictionary<byte, OpCode> TwoByteOps = BuildOpcodeMap(twoByte: true);

    private static Dictionary<byte, OpCode> BuildOpcodeMap(bool twoByte)
    {
        var map = new Dictionary<byte, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            var value = (ushort)op.Value;
            var isPrefixed = (value & 0xFF00) == 0xFE00;
            if (isPrefixed != twoByte) continue;
            map[(byte)(value & 0xFF)] = op;
        }
        return map;
    }
}
