using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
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
            ["TraitDecl"] = "trait fields carry no expression body",
            ["FieldDecl"] = "field default/type are not walker code roots",
            ["ParamDecl"] = "parameter type only; no expression body",
            ["FunctionDecl"] = "function body/checks are lifted by CodeRootEnumerator",
            ["TagDecl"] = "tag fields carry no expression body",
            ["TagApplication"] = "tag argument assignments carry no walker-rooted body",
            ["TransitionsBlock"] = "transition entries are lifted by CodeRootEnumerator",
            ["TransitionEntry"] = "transition arrows are lifted by CodeRootEnumerator",
            ["TransitionArrow"] = "arrow target/with-updates are lifted by CodeRootEnumerator",
            ["ExampleBlock"] = "example assignments are literal fixtures, not walker-rooted code",
            ["VerifyBlock"] = "verify rows are lifted to a walker root by ExpressionRootEnumerator",
            ["VerifyAssertion"] = "verify inputs/expectation are lifted by ExpressionRootEnumerator",
            ["VerifyExpectation"] = "verify expectation values are lifted by ExpressionRootEnumerator",
            ["VerifyPatternItem"] = "verify pattern items are lifted by ExpressionRootEnumerator",
            ["ProofBlock"] = "proof rows are lifted to a walker root by ExpressionRootEnumerator",
            ["ConjectureBlock"] = "conjecture rows are lifted to a walker root by ExpressionRootEnumerator",
            ["ForallBinding"] = "quantifier binding type only; no expression body",
            ["CheckClause"] = "check condition/rejects-expr are lifted by CodeRootEnumerator",
            ["ImplementBlock"] = "trait field alias mappings carry no expression body",
            ["ProjectionDecl"] = "projection init/handlers are lifted by CodeRootEnumerator",
            ["WhenHandler"] = "handler body is lifted by CodeRootEnumerator",
            ["TypeRef"] = "type structure only; can never host walker-rooted code",
        };

    public static IEnumerable<object[]> Walkers()
    {
        yield return new object[] { "BoundSites.Visit" };
        yield return new object[] { "AstWalk.Children" };
        yield return new object[] { "SelfFieldNormalizer.Normalize" };
        yield return new object[] { "MatchBindingShadowRenamer.Rewrite" };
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
        };

    /// <summary>
    /// The second convergence axis, and the one the #616 review's blocking
    /// defect fell through. <see cref="CodeRootEnumerator"/> enumerates
    /// EXECUTABLE roots; specification blocks are deliberately not among them,
    /// yet <c>ManifestEmitter</c> lowers every <c>verify</c> row to C# through
    /// the same <c>ExpressionEmitter</c> as a function body.
    /// <see cref="ExpressionRootEnumerator"/> owns that wider set, so every
    /// declaration kind that can carry a <c>verify</c> / <c>proof</c> /
    /// <c>conjecture</c> block must have a case there — otherwise a binder
    /// inside it is invisible to <see cref="BoundNames"/> and the emitter
    /// silently re-binds a member path rooted at it.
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
        Assert.Contains(typeof(ProjectionDecl), handled);

        var unaccounted = holders
            .Where(t => !handled.Contains(t) && !SpecificationHoldersReachedByOwner.ContainsKey(t.Name))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "AstNode subtype(s) carry a verify/proof/conjecture block but have no "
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

    /// <summary>
    /// <see cref="BoundNames"/> must own NO traversal of its own: it reads
    /// roots from <see cref="ExpressionRootEnumerator"/> and interior binders
    /// from <see cref="BoundSites"/>, so a new binder kind is inherited rather
    /// than re-implemented. It previously hand-coded a switch over the
    /// binder-introducing node kinds, which drifted from
    /// <see cref="BoundSites"/> — the two even disagreed on how to read a
    /// match arm's bindings. The only AST types it may type-test are the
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
    // collection of VerifyBlock / ProofBlock / ConjectureBlock.
    private static bool HoldsSpecificationBlock(Type type)
    {
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            var element = EnumerableElement(prop.PropertyType);
            if (element == typeof(VerifyBlock)
                || element == typeof(ProofBlock)
                || element == typeof(ConjectureBlock))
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
        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode != OpCodes.Isinst && opcode != OpCodes.Castclass) continue;
            var resolved = module.ResolveType(operand, typeArgs, methodArgs);
            if (typeof(AstNode).IsAssignableFrom(resolved)) types.Add(resolved);
        }
        return types;
    }

    // Minimal but sound IL walk: yields each instruction's opcode and (for
    // 4-byte-token instructions) its operand token, skipping every
    // instruction's operand by the exact width the runtime's OpCode metadata
    // reports so a token byte is never mistaken for an opcode.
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
