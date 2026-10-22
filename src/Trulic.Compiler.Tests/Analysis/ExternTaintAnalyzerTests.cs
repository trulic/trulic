using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="ExternTaintAnalyzer"/>. A <c>verify … forall</c> claim on a function
/// whose call graph transitively reaches an <c>extern</c> can never be
/// discharged symbolically, so the analyzer must identify exactly those
/// functions — across module boundaries, via resolved imports — without
/// over-tainting functions that merely call an imported <em>pure</em> helper.
/// </summary>
public class ExternTaintAnalyzerTests
{
    private static ExternTaintAnalyzer Analyze(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return ExternTaintAnalyzer.Analyze(modules);
    }

    private const string CryptoLib = """
        extern module Lib.Crypto impl "Crypto.impl.cs"
        public extern Hash(data: Bytes): Bytes
        """;

    [Fact]
    public void DirectCallToImportedExtern_TaintsCaller_AndNamesTheExtern()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes { return Hash(d); }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Digest"));
        Assert.Equal("Lib.Crypto.Hash", taint.ReachedExtern("App.Core.Digest"));
    }

    [Fact]
    public void TransitiveCallToImportedExtern_TaintsEveryFunctionOnThePath()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Inner(d: Bytes): Bytes { return Hash(d); }
            pure Outer(d: Bytes): Bytes { return Inner(d); }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Inner"));
        Assert.True(taint.ReachesExtern("App.Core.Outer"));
        Assert.Equal("Lib.Crypto.Hash", taint.ReachedExtern("App.Core.Outer"));
    }

    [Fact]
    public void ImportedPureFunction_DoesNotTaintCaller()
    {
        var taint = Analyze("""
            module Lib.Util
            pure Inc(x: Integer): Integer { return x + 1; }
            """, """
            module App.Core
            import Lib.Util
            pure Bump(x: Integer): Integer { return Inc(x); }
            """);

        Assert.False(taint.ReachesExtern("App.Core.Bump"));
        Assert.Null(taint.ReachedExtern("App.Core.Bump"));
        Assert.Empty(taint.TaintedFunctions);
    }

    [Fact]
    public void FunctionReachingNoExtern_IsNotTainted_EvenAlongsideOneThatDoes()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Pure(x: Integer): Integer { return x + 1; }
            pure Tainted(d: Bytes): Bytes { return Hash(d); }
            """);

        Assert.False(taint.ReachesExtern("App.Core.Pure"));
        Assert.True(taint.ReachesExtern("App.Core.Tainted"));
        Assert.Single(taint.TaintedFunctions);
    }

    [Fact]
    public void ExternCallOnlyInVerifyBlock_DoesNotTaintTheFunction()
    {
        // A verify block is a test fixture, not executable semantics: the SMT
        // encoder never sees it, so an extern called only from a verify input
        // or expectation must not taint the function under test.
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Identity(d: Bytes): Bytes
              verify "fixture built by calling the extern" {
                (Hash(Bytes.Empty)) == Hash(Bytes.Empty)
              }
            {
              return d;
            }
            """);

        Assert.False(taint.ReachesExtern("App.Core.Identity"));
        Assert.Null(taint.ReachedExtern("App.Core.Identity"));
        Assert.Empty(taint.TaintedFunctions);
    }

    [Fact]
    public void ExternCallInBody_StillTaints_WhenVerifyBlockAlsoPresent()
    {
        // The inverse control: the verify-edge exclusion must not eat
        // genuine body edges of a function that also has verify blocks.
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes
              verify "fixture" {
                (Bytes.Empty) == Bytes.Empty
              }
            {
              return Hash(d);
            }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Digest"));
        Assert.Equal("Lib.Crypto.Hash", taint.ReachedExtern("App.Core.Digest"));
    }

    [Fact]
    public void ExternNode_ItselfIsNotReportedAsTainted()
    {
        // The extern is the boundary, not a function that crosses it.
        var taint = Analyze(CryptoLib);
        Assert.False(taint.ReachesExtern("Lib.Crypto.Hash"));
        Assert.Empty(taint.TaintedFunctions);
    }

    /// <summary>
    /// A match-arm pattern is a BINDER, not a call site. `Hash(d) =&gt;` parses
    /// as a call over `Hash` and destructures the subject, so the emitted
    /// switch calls nothing — the pattern head resolves from the subject's
    /// type, never from a same-named function (AGENTS.md, ADR-0030). An edge
    /// consumer that descends it claims a boundary crossing the code does not
    /// make, which is the same defect the emits inference carried (#979).
    /// </summary>
    [Fact]
    public void AnExternSpelledInAMatchArmPattern_DoesNotTaintTheFunction()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Classify(d: Bytes): Integer
            {
              return match d {
                Hash(d) => 1
                _ => 0
              };
            }
            """);

        Assert.False(taint.ReachesExtern("App.Core.Classify"));
    }

    /// <summary>
    /// The fire case: an arm BODY is evaluated code, so the same spelling
    /// there is a call and still taints. Without this the row above could pass
    /// by reading nothing at all.
    /// </summary>
    [Fact]
    public void AnExternCalledFromAMatchArmBody_TaintsTheFunction()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Classify(d: Bytes): Bytes
            {
              return match d {
                _ => Hash(d)
              };
            }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Classify"));
        Assert.Equal("Lib.Crypto.Hash", taint.ReachedExtern("App.Core.Classify"));
    }

    [Fact]
    public void EquidistantExterns_NamedDeterministically_LexicographicTieBreak()
    {
        // App.Core.Both reaches two externs at the same distance. The recorded
        // name must be the lexicographically smallest — structurally guaranteed
        // by sorted BFS seeds + sorted reverse-adjacency lists, not an artifact
        // of hash-randomized dictionary iteration order. Module order in the
        // input deliberately lists Zeta first.
        var taint = Analyze("""
            extern module Lib.Zeta impl "Z.impl.cs"
            public extern ZetaHash(data: Bytes): Bytes
            """, """
            extern module Lib.Alpha impl "A.impl.cs"
            public extern AlphaHash(data: Bytes): Bytes
            """, """
            module App.Core
            import Lib.Zeta
            import Lib.Alpha
            pure Both(d: Bytes): Bytes {
              let z = ZetaHash(d);
              return AlphaHash(z);
            }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Both"));
        Assert.Equal("Lib.Alpha.AlphaHash", taint.ReachedExtern("App.Core.Both"));
    }

    [Fact]
    public void BodylessNonExternFunction_DoesNotSeedExternTaint()
    {
        // A degenerate bodyless *pure* function (only constructible via AST —
        // the parser requires a body) is a sink node but not an extern:
        // callers must classify as out-of-module downstream, not be
        // mislabelled as crossing the extern boundary.
        var loc = new SourceLocation(1, 1);
        var bodyless = new FunctionDecl(FunctionKind.Pure, "Ghost",
            System.Array.Empty<ParamDecl>(), TypeRef.Simple("Integer"), null,
            System.Array.Empty<string>(), System.Array.Empty<CheckClause>(),
            System.Array.Empty<VerifyBlock>(), null, null, System.Array.Empty<string>(), loc);
        var callGhost = new CallExpr(new IdentifierExpr("Ghost", loc), System.Array.Empty<AstNode>(), loc);
        var caller = new FunctionDecl(FunctionKind.Pure, "Caller",
            System.Array.Empty<ParamDecl>(), TypeRef.Simple("Integer"), null,
            System.Array.Empty<string>(), System.Array.Empty<CheckClause>(),
            System.Array.Empty<VerifyBlock>(),
            new Block(System.Array.Empty<AstNode>(), callGhost, loc),
            null, System.Array.Empty<string>(), loc);
        var module = new ModuleDecl("M", System.Array.Empty<ImportDecl>(),
            new AstNode[] { bodyless, caller }, null, loc);

        var taint = ExternTaintAnalyzer.Analyze(new[] { module });
        Assert.False(taint.ReachesExtern("M.Caller"));
        Assert.Null(taint.ReachedExtern("M.Caller"));
        Assert.Empty(taint.TaintedFunctions);
    }

    [Fact]
    public void QualifiedCallToExtern_ResolvesThroughImportAlias()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto as C
            pure Digest(d: Bytes): Bytes { return C.Hash(d); }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Digest"));
    }

    [Fact]
    public void CallReachedThroughEveryExpressionNodeKind_TaintsTheFunction()
    {
        // Build the body via AST so a call to the extern is reachable through
        // every node form the call-graph walker descends — list, index, with,
        // indexed-field-assignment, construct, match (subject/guard/body),
        // table, lambda, some, rounded division, if-expression, binary/unary,
        // member access, qualified/closure targets — plus each statement kind.
        var loc = new SourceLocation(1, 1);
        CallExpr Hash() => new(new IdentifierExpr("Hash", loc), new AstNode[] { new IdentifierExpr("d", loc) }, loc);
        var lit = new LiteralExpr(LiteralKind.Integer, "1", loc);
        var id = new IdentifierExpr("x", loc);

        var values = new AstNode[]
        {
            new BinaryExpr(Hash(), "+", lit, loc),
            new UnaryExpr("-", Hash(), loc),
            new SomeExpr(Hash(), loc),
            new IfExpr(Hash(), Hash(), Hash(), loc),
            new ListExpr(new AstNode[] { Hash() }, loc),
            new IndexExpr(Hash(), Hash(), loc),
            new MemberAccessExpr(Hash(), "f", loc),
            new WithExpr(id, new AstNode[] { new FieldAssignment(new[] { "f" }, Hash(), loc) }, loc),
            new WithExpr(id, new AstNode[]
            {
                new IndexedFieldAssignment(new[] { new PathSegment("items", Hash(), loc) }, Hash(), loc),
            }, loc),
            new ConstructExpr(TypeRef.Simple("T"), new[] { new FieldAssignment(new[] { "f" }, Hash(), loc) }, loc),
            new MatchExpr(Hash(), new[] { new MatchArm(id, Hash(), Hash(), loc) }, loc),
            new TableExpr(new AstNode[] { Hash() }, new[] { new TableRow(new AstNode[] { id }, Hash(), loc) }, loc),
            new LambdaExpr("z", Hash(), loc),
            new RoundedExpr(new BinaryExpr(Hash(), "/", Hash(), loc), "HalfUp", 2, loc),
            new CallExpr(new QualifiedIdentifierExpr(new[] { "Hash" }, loc), new AstNode[] { id }, loc),
            new CallExpr(Hash(), System.Array.Empty<AstNode>(), loc),
        };

        var statements = new List<AstNode>();
        foreach (var v in values)
            statements.Add(new LetStatement("v", null, v, loc));
        statements.Add(new IfStatement(Hash(),
            new Block(new AstNode[] { new ReturnStatement(Hash(), loc) }, null, loc),
            new Block(new AstNode[] { new ExprStatement(Hash(), loc) }, null, loc), loc));
        statements.Add(new RejectStatement(Hash(), loc));
        statements.Add(new EmitStatement(Hash(), loc));
        var body = new Block(statements, Hash(), loc);

        var hashExtern = new FunctionDecl(FunctionKind.Extern, "Hash",
            System.Array.Empty<ParamDecl>(), TypeRef.Simple("Bytes"), null,
            System.Array.Empty<string>(), System.Array.Empty<CheckClause>(),
            System.Array.Empty<VerifyBlock>(), null, null, System.Array.Empty<string>(), loc);
        var reach = new FunctionDecl(FunctionKind.Pure, "Reach",
            System.Array.Empty<ParamDecl>(), TypeRef.Simple("Bytes"), null,
            System.Array.Empty<string>(), System.Array.Empty<CheckClause>(),
            System.Array.Empty<VerifyBlock>(), body, null, System.Array.Empty<string>(), loc);
        var module = new ModuleDecl("M", System.Array.Empty<ImportDecl>(),
            new AstNode[] { hashExtern, reach }, null, loc, IsExtern: true);

        var taint = ExternTaintAnalyzer.Analyze(new[] { module });
        Assert.True(taint.ReachesExtern("M.Reach"));
        Assert.Equal("M.Hash", taint.ReachedExtern("M.Reach"));
    }
}
