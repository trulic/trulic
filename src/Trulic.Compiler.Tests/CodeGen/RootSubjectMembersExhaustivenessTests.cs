using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Fail-closed guard for <see cref="ManifestEmitter.RootSubjectMembers"/> (#340).
/// The rewriter switches over every AST node it can meet in a verify predicate
/// and roots bare member accesses at the subject. A <c>default: return
/// node</c> would turn "forgot a case" into a node that silently passes through
/// unrooted.
/// <para>
/// This test enumerates every concrete <see cref="AstNode"/> subtype, skips the
/// maintained <see cref="NonPredicateNodes"/> denylist (nodes that cannot appear
/// directly in a predicate — declarations, blocks, statements, and structural
/// sub-nodes that their parent handles), and runs each remaining type through
/// the rewriter, asserting it does not throw. A newly added expression node that
/// the rewriter forgets to handle is not on the denylist, so it gets run and
/// trips the throwing default — turning the omission into a red test instead of
/// wrong generated C#. Classifying a new node as "intentionally not rooted"
/// means adding it (with a reason) to the denylist.
/// </para>
/// </summary>
public class RootSubjectMembersExhaustivenessTests
{
    private static readonly SourceLocation Loc = new(1, 1);

    /// <summary>
    /// AST nodes that never reach <see cref="ManifestEmitter.RootSubjectMembers"/>
    /// directly in a well-formed verify predicate, each with the reason it is
    /// excluded. Adding a node here is a deliberate classification decision.
    /// </summary>
    private static readonly IReadOnlyDictionary<Type, string> NonPredicateNodes =
        new Dictionary<Type, string>
        {
            // Declarations — a predicate is an expression, never a declaration.
            [typeof(ModuleDecl)] = "declaration",
            [typeof(ShapeDecl)] = "declaration",
            [typeof(EntityDecl)] = "declaration",
            [typeof(TraitDecl)] = "declaration",
            [typeof(UnionDecl)] = "declaration",
            [typeof(UnionVariant)] = "declaration member",
            [typeof(ErrorDecl)] = "declaration",
            [typeof(EnumDecl)] = "declaration",
            [typeof(EnumMember)] = "declaration member",
            [typeof(FunctionDecl)] = "declaration",
            [typeof(ProjectionDecl)] = "declaration",
            [typeof(TypeAliasDecl)] = "declaration",
            [typeof(TagDecl)] = "declaration",
            [typeof(ImportDecl)] = "declaration",
            [typeof(FieldDecl)] = "declaration member",
            [typeof(ParamDecl)] = "declaration member",

            // Spec / clause / block nodes — predicate containers, not predicates.
            [typeof(CheckClause)] = "contract clause",
            [typeof(VerifyBlock)] = "spec block",
            [typeof(VerifyAssertion)] = "spec block member",
            [typeof(VerifyExpectation)] = "spec block member",
            [typeof(VerifyPatternItem)] = "spec block member (holds the predicate, not is one)",
            [typeof(ForallBlock)] = "spec block",
            [typeof(ForallBlock)] = "spec block",
            [typeof(RationaleBlock)] = "spec block",
            [typeof(ExampleBlock)] = "spec block",
            [typeof(ImplementBlock)] = "spec block",
            [typeof(ForallBinding)] = "spec block member",
            [typeof(WhenHandler)] = "spec block member",
            [typeof(TransitionsBlock)] = "declaration member",
            [typeof(TransitionEntry)] = "declaration member",
            [typeof(TransitionArrow)] = "declaration member",
            [typeof(HandlesGroup)] = "declaration member",
            [typeof(NeverTransitionEntry)] = "declaration member",
            [typeof(FieldAliasMapping)] = "declaration member",
            [typeof(TagApplication)] = "declaration member",

            // Statements that are not expression-emittable: rejected upstream by
            // TRULIC2050 before reaching codegen, so never in a valid predicate.
            [typeof(Block)] = "block — not expression-emittable (TRULIC2050)",
            [typeof(LetStatement)] = "statement — not expression-emittable (TRULIC2050)",
            [typeof(IfStatement)] = "statement — not expression-emittable (TRULIC2050)",
            [typeof(EmitStatement)] = "statement — not expression-emittable (TRULIC2050)",
            [typeof(RejectStatement)] = "statement — not expression-emittable (TRULIC2050)",

            // Structural sub-nodes the rewriter handles via their parent
            // (with/construct assignments, match arms, table rows), never on
            // their own — RootAssignment / the Match/Table cases recurse in.
            [typeof(FieldAssignment)] = "handled via with/construct assignment",
            [typeof(IndexedFieldAssignment)] = "handled via with assignment",
            [typeof(PathSegment)] = "handled via indexed assignment",
            [typeof(MatchArm)] = "handled via MatchExpr",
            [typeof(TableRow)] = "handled via TableExpr",
            // Pattern-only nodes (#1241, D16): the Match/Table cases leave
            // arm and row patterns unrooted, so neither reaches the rewriter.
            [typeof(BindingPattern)] = "pattern only; MatchExpr/TableExpr leave patterns unrooted",
            [typeof(TypeCasePattern)] = "pattern only; MatchExpr/TableExpr leave patterns unrooted",

            // Type references and doc comments carry no subject members.
            [typeof(TypeRef)] = "type reference, not an expression",
            [typeof(DocComment)] = "documentation, not an expression",

            // Synthetic symbol-table sentinel for built-in types; never parsed
            // into source, so it cannot appear in a predicate.
            [typeof(Trulic.Compiler.Analysis.BuiltInMarker)] = "symbol-table sentinel",
        };

    private static IEnumerable<Type> ConcreteAstNodeTypes() =>
        typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t))
            .OrderBy(t => t.Name, StringComparer.Ordinal);

    [Fact]
    public void Denylist_ContainsOnlyRealAstNodeTypes()
    {
        var all = ConcreteAstNodeTypes().ToHashSet();
        var stale = NonPredicateNodes.Keys.Where(t => !all.Contains(t)).ToList();
        Assert.True(stale.Count == 0,
            "Denylist references types that are not concrete AstNode subtypes: "
            + string.Join(", ", stale.Select(t => t.Name)));
    }

    [Fact]
    public void EveryConcreteAstNode_IsClassified()
    {
        // Sanity that reflection actually discovered the AST surface; if this
        // ever collapses the per-type theory below would silently cover nothing.
        var all = ConcreteAstNodeTypes().ToList();
        Assert.True(all.Count >= 60,
            $"Expected the AST to have many node types; found only {all.Count}.");
    }

    public static TheoryData<Type> PredicatePositionNodes()
    {
        var data = new TheoryData<Type>();
        foreach (var t in typeof(AstNode).Assembly.GetTypes()
                     .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t))
                     .Where(t => !NonPredicateNodes.ContainsKey(t))
                     .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            data.Add(t);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(PredicatePositionNodes))]
    public void RootSubjectMembers_HandlesEveryPredicatePositionNode(Type nodeType)
    {
        var node = (AstNode)Build(nodeType);
        var ctx = RewriteWith(node);

        var ex = Record.Exception(() => ManifestEmitter.RootSubjectMembers(node, ctx));

        Assert.True(ex is null,
            $"RootSubjectMembers threw on {nodeType.Name}; either add a case for it "
            + $"or, if it cannot appear in a predicate, add it to NonPredicateNodes. ({ex})");
    }

    private static ManifestEmitter.PredicateRewrite RewriteWith(
        AstNode root,
        params string[] subjectFields)
    {
        var module = TrulicParser.Parse("module Test.SubjectMembers");
        var fields = subjectFields.ToDictionary(
            field => field, field => TypeRef.Simple("Integer"), StringComparer.Ordinal);
        return new ManifestEmitter.PredicateRewrite(
            "__value",
            new HashSet<string>(StringComparer.Ordinal),
            "TestFunctions",
            SubjectMemberBindings.Collect(root, fields, ModuleAnalysis.Build(module)));
    }

    [Fact]
    public void RootSubjectMembers_RootsSubjectFieldIdentifier()
    {
        var identifier = new IdentifierExpr("Total", Loc);
        var rooted = ManifestEmitter.RootSubjectMembers(identifier, RewriteWith(identifier, "Total"));

        var ma = Assert.IsType<MemberAccessExpr>(rooted);
        Assert.Equal("Total", ma.MemberName);
        Assert.Equal("__value", Assert.IsType<IdentifierExpr>(ma.Object).Name);
    }

    [Fact]
    public void RootSubjectMembers_LeavesNonSubjectLeavesUnchanged()
    {
        // A non-subject identifier (local / variant ref) and a literal carry no
        // subject members — they pass through the explicit leaf cases unchanged,
        // NOT the throwing default.
        var ident = new IdentifierExpr("other", Loc);
        Assert.Same(ident, ManifestEmitter.RootSubjectMembers(ident, RewriteWith(ident, "Total")));

        var literal = new LiteralExpr(LiteralKind.Integer, "1", Loc);
        Assert.Same(literal, ManifestEmitter.RootSubjectMembers(literal, RewriteWith(literal, "Total")));

        var none = new NoneExpr(Loc);
        Assert.Same(none, ManifestEmitter.RootSubjectMembers(none, RewriteWith(none, "Total")));
    }

    [Fact]
    public void RootSubjectMembers_FailsClosed_OnNonPredicateNode()
    {
        // A block-bodied arm is rejected by TRULIC2050 upstream; if one ever
        // reaches the rewriter it must throw, not pass through unrooted.
        var block = new Block(Array.Empty<AstNode>(), null, Loc);
        var ex = Assert.Throws<InvalidOperationException>(
            () => ManifestEmitter.RootSubjectMembers(block, RewriteWith(block)));
        Assert.Contains("Block", ex.Message, StringComparison.Ordinal);
    }

    // -- Generic minimal-instance builder -----------------------------------

    /// <summary>
    /// Builds a minimal instance of any AST node (or constructor parameter type)
    /// via its widest constructor. AstNode-typed parameters get a benign leaf
    /// placeholder; lists are empty; scalars get type-appropriate defaults. The
    /// rewriter only dispatches on node kind and maps over children, so empty
    /// lists and a placeholder child are enough to exercise the switch arm.
    /// </summary>
    private static object Build(Type type)
    {
        if (type == typeof(TypeRef))
            return TypeRef.Simple("Foo", Loc);

        var ctor = type.GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .First();

        var args = ctor.GetParameters().Select(p => BuildValue(p.ParameterType)).ToArray();
        return ctor.Invoke(args)!;
    }

    private static object? BuildValue(Type type)
    {
        if (type == typeof(SourceLocation)) return Loc;
        if (type == typeof(string)) return "x";
        if (type == typeof(bool)) return false;
        if (type == typeof(int)) return 0;
        if (type == typeof(long?)) return null; // an enum member without a written discriminant
        if (type.IsEnum) return Enum.GetValues(type).GetValue(0);
        if (type == typeof(TypeRef)) return TypeRef.Simple("Foo", Loc);

        // A parameter typed as the abstract AstNode (or a nullable AstNode) gets
        // a benign leaf the rewriter passes through unchanged.
        if (type == typeof(AstNode)) return new IdentifierExpr("x", Loc);

        // A parameter typed as a concrete AstNode subtype is built recursively.
        if (typeof(AstNode).IsAssignableFrom(type)) return Build(type);

        // Lists / sequences: empty collection of the element type.
        var enumerable = type.GetInterfaces()
            .Concat(type.IsInterface ? new[] { type } : Array.Empty<Type>())
            .FirstOrDefault(i => i.IsGenericType
                && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable is not null)
        {
            var elementType = enumerable.GetGenericArguments()[0];
            return Array.CreateInstance(elementType, 0);
        }

        throw new global::System.InvalidOperationException(
            $"AST instance builder has no rule for parameter type {type}. "
            + "Extend BuildValue to cover it.");
    }
}
