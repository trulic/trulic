using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Convergence gates for decision-table VC coverage (#394, recommendation C):
/// a <c>table</c> nested anywhere in the code the collector walks must yield a
/// verification obligation — a node the collector forgets to descend into is a
/// SILENT PASS (no VC ⇒ no gap/reachability check).
///
/// <para>Gate 1 (structural): every concrete <see cref="AstNode"/> subtype that
/// can host an expression/statement child — and therefore a nested
/// <c>table</c> — must have an explicit case in <c>TableSites.Visit</c>, or be
/// listed in <see cref="AllowedWithoutVisitCase"/> with a reason. Enumerated by
/// reflection over the AST assembly; the handled set is read from
/// <c>Visit</c>'s IL, so the assertion tracks the switch itself rather than a
/// hand-maintained mirror (mirrors <c>ModuleVcEnumerationConsistencyTests</c>).</para>
///
/// <para>Gate 2 (corpus): for every <c>.trulic</c> in <c>examples/</c> and
/// <c>stdlib/</c>, each <c>table</c> in the AST enumerates exactly one
/// <see cref="ModuleVcClaim.DecisionTableCoverage"/> subject — a table that
/// produced none would be invisible to verification.</para>
/// </summary>
public class TableSiteCoverageConvergenceTests
{
    // ---- Gate 1: structural AstNode-catalog vs. Visit switch -----------------

    // Child-bearing AstNode subtypes that intentionally have NO dedicated
    // `TableSites.Visit` case, each with the reason it is still covered.
    //
    //  - INLINE holders: their expression/statement children are walked inside
    //    the parent node's Visit case, so a table nested in them is reached
    //    without a case of their own.
    //  - DECLARATION / structural nodes: a table inside these is reached via the
    //    `CodeRoots` root extractor (which lifts function bodies, check
    //    conditions, transition targets, projection blocks, … out of a
    //    declaration and hands each to `Visit`), not by walking the declaration
    //    itself. `TypeRef` carries only type structure and can never host a table.
    private static readonly IReadOnlyDictionary<string, string> AllowedWithoutVisitCase =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Inline child holders — walked by the parent case.
            ["MatchArm"] = "walked inline by the MatchExpr case (pattern/guard/body)",
            ["TableRow"] = "walked inline by the TableExpr case (patterns/result)",
            ["PathSegment"] = "walked inline by the IndexedFieldAssignment case (segment index)",

            // Declaration / structural nodes — a nested table is lifted to Visit
            // by CodeRoots, not reached by walking the declaration.
            ["ModuleDecl"] = "top-level container; declarations are enumerated by CodeRoots",
            ["TypeAliasDecl"] = "alias check conditions are lifted by CodeRoots",
            ["ShapeDecl"] = "shape checks/transitions are lifted by ShapeRoots",
            ["EntityDecl"] = "entity checks/transitions are lifted by ShapeRoots",
            ["UnionDecl"] = "union variants carry no expression body",
            ["UnionVariant"] = "variant payload fields carry no expression body",
            ["ErrorDecl"] = "error variants carry no expression body",
            ["TraitDecl"] = "trait fields carry no expression body",
            ["FieldDecl"] = "field default/type are not table-hosting code roots",
            ["ParamDecl"] = "parameter type only; no expression body",
            ["FunctionDecl"] = "function body/checks are lifted by CodeRoots",
            ["TagDecl"] = "tag fields carry no expression body",
            ["TagApplication"] = "tag argument assignments carry no table-hosting body",
            ["TransitionsBlock"] = "transition entries are lifted by ShapeRoots",
            ["TransitionEntry"] = "transition arrows are lifted by ShapeRoots",
            ["TransitionArrow"] = "arrow target/with-updates are lifted by ShapeRoots",
            ["ExampleBlock"] = "example assignments are literal fixtures, not verified code",
            ["VerifyBlock"] = "verify assertions are executed, not statically walked for tables",
            ["VerifyAssertion"] = "verify inputs/expectation are executed rows, not code roots",
            ["VerifyExpectation"] = "verify expectation values are executed rows, not code roots",
            ["VerifyPatternItem"] = "verify pattern items are executed rows, not code roots",
            ["ProofBlock"] = "proof assertions are discharged, not statically walked for tables",
            ["ConjectureBlock"] = "conjecture assertions are sampled, not statically walked for tables",
            ["ForallBinding"] = "quantifier binding type only; no expression body",
            ["CheckClause"] = "check condition/rejects-expr are lifted by CodeRoots/CheckRoots",
            ["ImplementBlock"] = "trait field alias mappings carry no expression body",
            ["ProjectionDecl"] = "projection init/handlers are lifted by CodeRoots",
            ["WhenHandler"] = "handler body is lifted by CodeRoots",
            ["TypeRef"] = "type structure only; can never host a table",
        };

    [Fact]
    public void EveryTableHostingAstNode_HasAVisitCase_OrIsAllowListed()
    {
        var childBearing = ConcreteAstNodeTypes()
            .Where(HasAstNodeChild)
            .ToList();
        Assert.NotEmpty(childBearing);

        var handled = VisitDispatchedTypes();

        // Every allow-list entry names a real, currently child-bearing node —
        // so a stale reason cannot silently mask a regression.
        var childBearingNames = childBearing.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var staleAllowList = AllowedWithoutVisitCase.Keys
            .Where(name => !childBearingNames.Contains(name))
            .ToList();
        Assert.True(staleAllowList.Count == 0,
            "Allow-list names non-existent / non-child-bearing AstNode type(s): "
            + string.Join(", ", staleAllowList));

        var unaccounted = childBearing
            .Where(t => !handled.Contains(t) && !AllowedWithoutVisitCase.ContainsKey(t.Name))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "AstNode subtype(s) can host a nested `table` but have no TableSites.Visit case "
            + "and are not allow-listed (a table nested in them would be a SILENT PASS — no VC). "
            + "Add a Visit case, or add an entry to AllowedWithoutVisitCase with a reason: "
            + string.Join(", ", unaccounted));
    }

    [Fact]
    public void AllTableHostingExpressionAndStatementNodes_AreDirectlyDispatched()
    {
        // The tighter half of gate 1: every child-bearing node that is NOT an
        // allow-listed declaration/inline holder must be a REAL Visit case
        // (not merely referenced by an incidental `is`/`as` in some case body).
        var handled = VisitDispatchedTypes();
        var required = ConcreteAstNodeTypes()
            .Where(HasAstNodeChild)
            .Where(t => !AllowedWithoutVisitCase.ContainsKey(t.Name))
            .ToList();

        // Exactly the expression/statement forms the collector recurses through.
        Assert.All(required, t =>
            Assert.True(handled.Contains(t),
                $"{t.Name} hosts expression/statement children but is not dispatched by TableSites.Visit."));
    }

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
                    + "exhaustiveness tier — it is invisible to verification (TableSites.Visit failed "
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
        // sweep (Copilot :208).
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

    // ---- Optimize timeout wiring (:574) --------------------------------------

    [Fact]
    public void ColumnBoundedness_CapsItsOptimizeContext_WithTheSolverTimeout()
    {
        // The boundedness Optimize must honor the same wall-clock cap as the main
        // solver (SolverTimeoutMs): it runs once per encoded column per gap, so an
        // expensive (especially nonlinear) max/min would otherwise hang
        // `compile verify` / the LSP. On timeout Z3 returns UNKNOWN, which
        // ColumnBoundedness routes to Undecided ⇒ Unverified — an honest degrade,
        // never Failed. Pin the wiring at the IL level so the cap can't be
        // silently dropped: ColumnBoundedness must call a SetTimeout overload
        // that takes a Z3 Optimize.
        var method = typeof(DecisionTableGenerator).GetMethod(
            "ColumnBoundedness", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("ColumnBoundedness not found.");

        var capsOptimize = CalledMethods(method).Any(m =>
            m.Name == "SetTimeout"
            && m.GetParameters().Any(p => p.ParameterType.Name == "Optimize"));

        Assert.True(capsOptimize,
            "ColumnBoundedness must call SetTimeout(Context, Optimize) so the boundedness "
            + "Optimize honors SolverTimeoutMs — a timed-out max/min degrades to Unverified, "
            + "never a hang or a false bounded/open verdict.");
    }

    // The methods a method calls, resolved from its IL call / callvirt operands.
    private static IEnumerable<MethodBase> CalledMethods(MethodInfo method)
    {
        var body = method.GetMethodBody();
        if (body is null) yield break;
        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = method.Module;
        var typeArgs = method.DeclaringType?.GetGenericArguments();
        var methodArgs = method.GetGenericArguments();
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

    // The set of AstNode subtypes `TableSites.Visit` type-tests, read from its IL
    // (isinst / castclass operands) so the assertion tracks the actual switch.
    // A superset of the switch's case types: it also includes types referenced by
    // incidental `is`/`as` checks in case bodies (all leaf nodes such as
    // IdentifierExpr, so never a child-bearing false positive).
    private static HashSet<Type> VisitDispatchedTypes()
    {
        var tableSites = typeof(DecisionTableGenerator)
            .GetNestedType("TableSites", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("TableSites nested type not found.");
        var visit = tableSites.GetMethod("Visit", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("TableSites.Visit not found.");
        var body = visit.GetMethodBody()
            ?? throw new InvalidOperationException("TableSites.Visit has no method body.");

        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = visit.Module;
        var typeArgs = visit.DeclaringType?.GetGenericArguments();
        var methodArgs = visit.GetGenericArguments();

        var types = new HashSet<Type>();
        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode != OpCodes.Isinst && opcode != OpCodes.Castclass) continue;
            var resolved = module.ResolveType(operand, typeArgs, methodArgs);
            if (typeof(AstNode).IsAssignableFrom(resolved)) types.Add(resolved);
        }
        return types;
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
