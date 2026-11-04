using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// Convergence gates for the mutation generator, both with a DERIVED axis
/// (never a hand-kept list of node kinds):
/// <list type="number">
///   <item>Every AST node kind that carries an operator / kind DISCRIMINATOR —
///   read by reflection off the AST assembly, so a new discriminator-bearing
///   node enters the axis the moment it is declared — is either claimed by an
///   edit operator (a type-test somewhere in
///   <see cref="MutationVariantGenerator"/>, read from its IL) or allow-listed
///   with a written reason. A new operator-bearing expression kind therefore
///   FAILS this gate until the mutator either sees it or a human writes down
///   why it must not.</item>
///   <item>Every declaration kind <see cref="CodeRootEnumerator"/> roots
///   executable code under is one <c>MutationRewriter.ReplaceInDeclaration</c>
///   can rewrite — both sides read from IL, of two INDEPENDENT subjects, so
///   the gate fails whichever side falls behind. A kind the enumerator gains
///   and the rewriter lacks would make every variant under it silently
///   unbuildable.</item>
/// </list>
/// </summary>
public class MutationConvergenceTests
{
    /// <summary>
    /// Discriminator-bearing node kinds that deliberately have NO claim in the
    /// mutation catalog, each with the reason. An entry here is a decision on
    /// the record, and <see cref="DiscriminatorAllowList_NamesOnlyRealDiscriminatorBearers"/>
    /// keeps it from outliving the node it excuses.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> DiscriminatorsNotMutated =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FunctionDecl"] = "FunctionKind selects the declaration's emit form (pure/contextual/"
                + "extern) and Visibility who may import it (#1247), both contract modifiers — "
                + "mutation edits executable expressions, never declaration contracts",
            ["TraitDecl"] = "Visibility says who may import the trait (#1247), a declaration "
                + "contract; a trait holds no executable expression to edit",
            ["VerifyExpectation"] = "ComparisonOp discriminates a SPECIFICATION row's expectation; "
                + "specification expressions are the oracle and are never mutated (ADR-0019)",
        };

    [Fact]
    public void EveryDiscriminatorBearingNodeKind_IsClaimedByAnEditOperator_OrAllowListed()
    {
        var axis = DiscriminatorBearingAstTypes();
        Assert.NotEmpty(axis);
        // Non-vacuity of the derivation: the axis must actually contain the
        // operator carriers the catalog exists for.
        Assert.Contains(typeof(BinaryExpr), axis);
        Assert.Contains(typeof(UnaryExpr), axis);
        Assert.Contains(typeof(RoundedExpr), axis);
        Assert.Contains(typeof(LiteralExpr), axis);

        var claimed = TypeTestedAstTypes(typeof(MutationVariantGenerator));
        // Non-vacuity of the IL read: the generator demonstrably dispatches.
        Assert.Contains(typeof(BinaryExpr), claimed);
        Assert.Contains(typeof(RoundedExpr), claimed);
        Assert.Contains(typeof(LiteralExpr), claimed);

        var unaccounted = axis
            .Where(t => !claimed.Contains(t) && !DiscriminatorsNotMutated.ContainsKey(t.Name))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.True(unaccounted.Count == 0,
            "AST node kind(s) carry an operator/kind discriminator but are neither claimed by a "
            + "mutation edit operator nor allow-listed with a reason — a new operator-bearing "
            + "construct would ship invisible to mutation analysis: "
            + string.Join(", ", unaccounted));
    }

    [Fact]
    public void DiscriminatorAllowList_NamesOnlyRealDiscriminatorBearers()
    {
        var axisNames = DiscriminatorBearingAstTypes()
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);
        var stale = DiscriminatorsNotMutated.Keys
            .Where(name => !axisNames.Contains(name))
            .ToList();
        Assert.True(stale.Count == 0,
            "Mutation discriminator allow-list names node kind(s) that carry no discriminator "
            + "(stale reason masking nothing): " + string.Join(", ", stale));
    }

    [Fact]
    public void EveryDeclarationKindTheEnumeratorRoots_IsRewritableByTheMutationRewriter()
    {
        // Side 1: the declaration kinds CodeRootEnumerator's per-declaration
        // switch dispatches — read from the iterator state machines' IL. Both
        // `Enumerate` overloads compile to a state machine; the union covers
        // whichever carries the declaration switch.
        var rooted = IteratorMoveNexts(typeof(CodeRootEnumerator), "Enumerate")
            .SelectMany(DispatchedTypes)
            .Where(IsDeclarationKind)
            .ToHashSet();
        Assert.Equal(
            new[]
            {
                typeof(EntityDecl),
                typeof(FunctionDecl),
                typeof(ShapeDecl),
                typeof(TypeAliasDecl),
                typeof(UnionDecl),
            },
            rooted.OrderBy(type => type.Name, StringComparer.Ordinal).ToArray());

        // Side 2: the declaration kinds MutationRewriter.ReplaceInDeclaration
        // can rebuild — read from ITS IL, an independent subject.
        var rewriterMethod = typeof(MutationRewriter).GetMethod(
                "ReplaceInDeclaration", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("MutationRewriter.ReplaceInDeclaration not found.");
        var rewritable = DispatchedTypes(rewriterMethod).Where(IsDeclarationKind).ToHashSet();

        var missing = rooted
            .Where(t => !rewritable.Contains(t))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0,
            "CodeRootEnumerator roots executable code under declaration kind(s) MutationRewriter "
            + "cannot rewrite — every mutation site under them is silently unbuildable: "
            + string.Join(", ", missing));
    }

    // ---- The derived axis -----------------------------------------------------

    /// <summary>
    /// A node carries an operator / kind discriminator when one of its public
    /// instance properties selects among a closed set of behaviors: an
    /// enum-typed property (<c>LiteralExpr.Kind</c>,
    /// <c>FunctionDecl.Kind</c>), or a string-typed property whose name marks
    /// it as an operator or mode (<c>BinaryExpr.Operator</c>,
    /// <c>RoundedExpr.RoundingMode</c>, <c>VerifyExpectation.ComparisonOp</c>).
    /// Derived from the AST assembly so a NEW discriminator-bearing node kind
    /// enters the axis without anyone predicting it.
    /// </summary>
    private static List<Type> DiscriminatorBearingAstTypes()
    {
        var result = new List<Type>();
        foreach (var type in typeof(AstNode).Assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(AstNode).IsAssignableFrom(type)) continue;
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.GetIndexParameters().Length != 0) continue;
                var isDiscriminator = prop.PropertyType.IsEnum
                    || (prop.PropertyType == typeof(string) && IsOperatorLikeName(prop.Name));
                if (!isDiscriminator) continue;
                result.Add(type);
                break;
            }
        }
        return result;
    }

    private static bool IsOperatorLikeName(string name) =>
        name.Contains("Op", StringComparison.Ordinal)
        || name.EndsWith("Mode", StringComparison.Ordinal);

    private static bool IsDeclarationKind(Type t) =>
        // Declaration kinds are the AstNode subtypes a ModuleDecl carries
        // directly; for this gate the discriminating property is that they are
        // NOT reachable as expression/statement children of the interior walk
        // — read simply: everything the enumerator/rewriter switch dispatches
        // except the interior node kinds AstWalk owns.
        typeof(AstNode).IsAssignableFrom(t) && !InteriorWalkKinds.Value.Contains(t);

    /// <summary>The interior expression/statement kinds — derived from
    /// <c>AstWalk.Children</c>'s own IL, the owner of the interior walk — so
    /// the declaration/interior split is read from the code, not enumerated
    /// here.</summary>
    private static readonly Lazy<HashSet<Type>> InteriorWalkKinds = new(() =>
        DispatchedTypes(IteratorMoveNext(typeof(AstWalk), "Children")));

    // ---- IL reading (mirrors BindingWalkConvergenceTests' reader) -------------

    private static HashSet<Type> TypeTestedAstTypes(Type subject)
    {
        var types = new HashSet<Type>();
        foreach (var method in DeclaredMethodsDeep(subject))
            foreach (var t in DispatchedTypes(method))
                types.Add(t);
        return types;
    }

    private static IEnumerable<MethodBase> DeclaredMethodsDeep(Type type)
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var m in type.GetMethods(All)) yield return m;
        foreach (var c in type.GetConstructors(All)) yield return c;
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            foreach (var m in DeclaredMethodsDeep(nested))
                yield return m;
    }

    private static MethodInfo IteratorMoveNext(Type declaring, string iteratorName) =>
        IteratorMoveNexts(declaring, iteratorName).First();

    private static IEnumerable<MethodInfo> IteratorMoveNexts(Type declaring, string iteratorName)
    {
        var found = false;
        foreach (var nested in declaring.GetNestedTypes(BindingFlags.NonPublic))
        {
            if (!nested.Name.Contains($"<{iteratorName}>", StringComparison.Ordinal)) continue;
            var moveNext = nested.GetMethod(
                "MoveNext", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (moveNext is null) continue;
            found = true;
            yield return moveNext;
        }
        if (!found)
        {
            throw new InvalidOperationException(
                $"State machine for iterator {declaring.Name}.{iteratorName} not found.");
        }
    }

    private static HashSet<Type> DispatchedTypes(MethodBase method)
    {
        var types = new HashSet<Type>();
        var body = method.GetMethodBody();
        if (body is null) return types;

        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = method.Module;
        var typeArgs = method.DeclaringType?.GetGenericArguments();
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;

        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode != OpCodes.Isinst && opcode != OpCodes.Castclass) continue;
            Type resolved;
            try { resolved = module.ResolveType(operand, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (typeof(AstNode).IsAssignableFrom(resolved)) types.Add(resolved);
        }
        return types;
    }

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
