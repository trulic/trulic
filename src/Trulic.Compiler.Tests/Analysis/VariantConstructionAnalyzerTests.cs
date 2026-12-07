using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="VariantConstructionAnalyzer"/> (ADR-0013, TRULIC2067):
/// a union/error variant with two or more payload fields must be constructed by
/// named record, not positionally.
/// </summary>
public class VariantConstructionAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        VariantConstructionAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    private const string Errors = """
        error OrderError {
          InvalidPayment(Expected: Integer, Received: Integer)
          NotFound
          Wrapped(Inner: Integer)
        }
        """;

    [Fact]
    public void PositionalConstruction_AtTwoFields_IsRejected_WithTRULIC2067()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment(10, 20)
            {
              return n;
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("InvalidPayment", d.Message);
        Assert.Contains("2 payload fields", d.Message);
        // The error locates the offending call, not the declaration.
        Assert.True(d.Location.Line > 1);
    }

    [Fact]
    public void NamedRecordConstruction_AtTwoFields_IsAccepted()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment { Expected: 10, Received: 20 }
            {
              return n;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PositionalConstruction_AtOneField_IsAccepted()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.Wrapped(10)
            {
              return n;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ZeroFieldVariant_ReferencedBare_IsAccepted()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.NotFound
            {
              return n;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void EveryPositionalSite_IsReported_NotJustTheFirst()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment(1, 2)
              check n < 100 rejects OrderError.InvalidPayment(3, 4)
            {
              return n;
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code));
    }

    [Fact]
    public void PositionalUnionConstruction_AtTwoFields_IsRejected()
    {
        var diags = Analyze("""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Make(n: Integer): Shape {
              return Shape.Rect(n, n);
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Contains("Rect", d.Message);
    }

    [Fact]
    public void ABareVariantNameTwoUnionsShare_IsTheCaseOfItsSlot()
    {
        // Two unions each declare a >=2-field variant named `Pair`. The
        // return slot is `A`, so the typing pass reads `Pair(n, n)` as `A.Pair`
        // and the positional form is refused for it. With no slot the name
        // has no case here, and TRULIC2133 refuses it.
        var diags = Analyze("""
            module Test
            union A { Pair(X: Integer, Y: Integer) }
            union B { Pair(P: Integer, Q: Integer) }
            pure Make(n: Integer): A {
              return Pair(n, n);
            }
            pure Loose(n: Integer): Boolean {
              let p = Pair(n, n);
              return true;
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Equal((5, 10), (d.Location.Line, d.Location.Column));
        Assert.StartsWith("Variant 'A.Pair' has 2 payload fields", d.Message);
    }

    [Fact]
    public void PositionalConstruction_InProjectionAndExample_IsReported()
    {
        var diags = Analyze("""
            module Test
            union Ev {
              Seen(Who: Integer, When: Integer)
            }
            shape Order {
              Total: Integer
              example Big { Total: 100 }
            }
            pure Emit(n: Integer): Ev {
              return Ev.Seen(n, n);
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
    }

    [Fact]
    public void ImportedVariant_ConstructedPositionally_IsRejected()
    {
        // ADR-0013 covers every VISIBLE variant: an imported ≥2-field variant
        // constructed positionally must still be flagged.
        var provider = TrulicParser.Parse("""
            module Lib.Errors
            error LibError {
              TwoField(A: Integer, B: Integer)
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App
            import Lib.Errors { LibError }
            pure Use(n: Integer): Integer
              rejects LibError
              check n > 0 rejects LibError.TwoField(1, 2)
            {
              return n;
            }
            """);

        var diags = VariantConstructionAnalyzer.Analyze(consumer, new[] { provider }).ToList();
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Contains("TwoField", d.Message);
    }

    /// <summary>A decorating block borrows its union's parameter tags, at the
    /// union module's places. A call borrowed so, at the line and column of
    /// a local call, takes no help from the local call's repair: the help is
    /// the repair of the call it is reported at.</summary>
    [Fact]
    public void ABorrowedCall_AtALocalCallsPlace_TakesNoHelpFromIt()
    {
        var domain = TrulicParser.Parse("""
            module Domain
            union Fig {
              Rect(W: Integer, H: Integer)
              Dot
            }
            tag Marked {
              Ok: Boolean
            }
            union OrderStatus {
              Draft
              Paid
              transitions {
                Pay(x: @Marked(Ok: Rect(1, 2) == Fig.Dot) Integer): Draft => Paid
              }
            }
            """);
        // `KeepOwn(1, 2)` stands at line 13, column 24: the place of `Rect(1, 2)` in Domain.
        var app = TrulicParser.Parse("""
            module App
            import Domain
            union Own {
              KeepOwn(A: Integer, B: Integer)
              Empty }
            error OrderError {
              Wrong
            }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Pay(amount: Integer)
                  check            KeepOwn(1, 2) != Own.Empty rejects OrderError.Wrong
              }
            }
            """);
        var positional = VariantConstructionAnalyzer.Analyze(app, [domain])
            .Where(d => d.Code == DiagnosticCodes.PositionalVariantConstruction).ToList();
        Assert.Equal("write `KeepOwn { A: 1, B: 2 }`", Assert.Single(positional, d => d.Message.Contains("KeepOwn", StringComparison.Ordinal)).Help);
        Assert.All(positional.Where(d => d.Message.Contains("Fig.Rect", StringComparison.Ordinal)), d => Assert.Null(d.Help));
        Assert.Contains(positional, d => d.Message.Contains("Fig.Rect", StringComparison.Ordinal) && d.Location == new Trulic.Compiler.Ast.SourceLocation(13, 24));
    }


    [Fact]
    public void BareNameSharedWithFunction_IsNotFlaggedAsPositionalVariant()
    {
        // A bare `Name(args)` where a function named `Name` exists is a real
        // function call, not a positional variant application — flagging it
        // would false-positive and `compile fix` would destructively rewrite
        // valid code. Only the qualified `E.Variant(...)` form is unambiguous.
        var diags = Analyze("""
            module Test
            union Ev {
              Pair(X: Integer, Y: Integer)
            }
            pure Pair(a: Integer, b: Integer): Integer {
              return a + b;
            }
            pure Use(n: Integer): Integer {
              return Pair(n, n);
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ABareCallAtAUnionSlot_IsTheSlotsVariant_WhateverShapeSharesItsName()
    {
        // A union variant and a shape share the bare name `Rect`. A call at a
        // `Shape` slot is the variant, as the typing pass reads it and the
        // emitter builds it (`Shape.Rect(n, n)`), so its positional form is
        // refused. A shape is built by braces, never called.
        var diags = Analyze("""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            shape Rect {
              Width: Integer
              Height: Integer
            }
            pure Make(n: Integer): Shape {
              return Rect(n, n);
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.StartsWith("Variant 'Shape.Rect' has 2 payload fields", d.Message);
    }

    [Fact]
    public void NamedConstruction_WithUnknownField_IsRejected_WithTRULIC2070()
    {
        var diags = Analyze("""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Make(n: Integer): Shape {
              return Shape.Rect { Width: n, Height: n, Depth: n };
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("Depth", d.Message);
        Assert.Contains("Rect", d.Message);
        Assert.True(d.Location.Line > 1);
    }

    [Fact]
    public void NamedConstruction_MissingField_IsRejected_WithTRULIC2070()
    {
        var diags = Analyze("""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Make(n: Integer): Shape {
              return Shape.Rect { Width: n };
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, d.Code);
        Assert.Contains("Height", d.Message);
    }

    [Fact]
    public void NamedConstruction_WithAllDeclaredFields_IsAccepted()
    {
        var diags = Analyze("""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Make(n: Integer): Shape {
              return Shape.Rect { Height: n, Width: n };
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void BareConstruction_SharedWithShape_SkipsVariantFieldValidation()
    {
        // `Rect { ... }` with a same-named shape builds the shape; its fields are
        // validated against the shape, not the union variant, so the variant
        // field-check must not fire (would be a false TRULIC2070).
        var diags = Analyze("""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            shape Rect {
              Side: Integer
            }
            pure Make(n: Integer): Rect {
              return Rect { Side: n };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.InvalidVariantConstructionField);
    }

    [Fact]
    public void PositionalDestructure_InMatchPattern_AtTwoFields_IsRejected()
    {
        // A match arm that destructures a >=2-field variant positionally is the
        // mirror-image swap bug patterns close (ADR-0013).
        var diags = Analyze($$"""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Area(s: Shape): Integer {
              return match s {
                Rect(w, h) => w * h,
                Dot => 0,
              };
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Contains("Rect", d.Message);
    }

    // -------------------------------------------------------------------------
    // TRULIC2096 — positional arity (#586). Positional application is legal at
    // 0–1 payload fields (TRULIC2067 owns arity >= 2), so THIS is where a wrong
    // argument count must be refused. Untreated it reached codegen and leaked a
    // raw Roslyn CS0246/CS1501 with nothing pointing at the Trulic cause.
    // -------------------------------------------------------------------------

    private const string ShapeUnion = """
        union Shape {
          Circle(Radius: Integer)
          Point
        }
        """;

    [Fact]
    public void PositionalPattern_TooManyArguments_ForOneFieldVariant_IsRejected()
    {
        var diags = Analyze($$"""
            module Test
            {{ShapeUnion}}
            pure Area(s: Shape): Integer {
              return match s {
                Circle(a, b) => 1,
                _ => 0,
              };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantArity, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        // Names the offending variant, its declared payload, and what was written.
        Assert.Contains("Shape.Circle", d.Message);
        Assert.Contains("1 payload field", d.Message);
        Assert.Contains("2 argument", d.Message);
        Assert.Contains("Radius", d.Message);
        // Locates the offending application: `Circle(a, b)` on line 8, column 5.
        Assert.Equal(8, d.Location.Line);
        Assert.Equal(5, d.Location.Column);
    }

    [Fact]
    public void PositionalPattern_ArgumentsOnUnitVariant_IsRejected()
    {
        var diags = Analyze($$"""
            module Test
            {{ShapeUnion}}
            pure Area(s: Shape): Integer {
              return match s {
                Point(x) => 1,
                _ => 0,
              };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantArity, d.Code);
        Assert.Contains("Shape.Point", d.Message);
        Assert.Contains("no payload", d.Message);
        Assert.Contains("1 argument", d.Message);
        Assert.Equal(8, d.Location.Line);
        Assert.Equal(5, d.Location.Column);
    }

    [Fact]
    public void PositionalConstruction_MissingArgument_IsRejected()
    {
        // The same rule holds in value position: `Shape.Circle()` builds nothing
        // the factory can accept.
        var diags = Analyze($$"""
            module Test
            {{ShapeUnion}}
            pure Make(): Shape {
              return Shape.Circle();
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantArity, d.Code);
        Assert.Contains("Shape.Circle", d.Message);
        Assert.Contains("1 payload field", d.Message);
        Assert.Contains("0 arguments", d.Message);
        Assert.Equal(7, d.Location.Line);
        Assert.Equal(10, d.Location.Column);
    }

    [Fact]
    public void EveryArityViolation_IsReported_NotJustTheFirst()
    {
        var diags = Analyze($$"""
            module Test
            {{ShapeUnion}}
            pure Area(s: Shape): Integer {
              return match s {
                Circle(a, b) => 1,
                Point(x) => 2,
                _ => 0,
              };
            }
            """);

        var arity = diags.Where(d => d.Code == DiagnosticCodes.PositionalVariantArity).ToList();
        Assert.Equal(2, arity.Count);
        Assert.Equal([8, 9], arity.Select(d => d.Location.Line).ToList());
    }

    [Fact]
    public void MatchingArity_IsAccepted_ForEveryLegalPositionalForm()
    {
        // Arity 1 bound / discarded / literal, arity 0 with empty parens, and the
        // qualified spellings — all legal, none may be flagged.
        var diags = Analyze($$"""
            module Test
            {{ShapeUnion}}
            pure Area(s: Shape): Integer {
              return match s {
                Circle(0) => 1,
                Circle(_) => 2,
                Shape.Circle(r) => r,
                Point() => 3,
                _ => 0,
              };
            }
            pure Make(n: Integer): Shape {
              return Shape.Circle(n);
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ArityViolation_AtTwoFields_ReportsOnlyTRULIC2067()
    {
        // A >=2-field variant applied positionally is already refused by
        // TRULIC2067, whose message tells the author to use the named form. A
        // second arity diagnostic would be noise pointing at the same fix.
        var diags = Analyze($$"""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Area(s: Shape): Integer {
              return match s {
                Rect(w) => w,
                Dot => 0,
              };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
    }

    [Fact]
    public void PositionalVariantArity_IsNonOverridable()
    {
        // Band membership is by numeric RANGE, not an explicit code list: only
        // the four deliberately-overridable band-2 codes are named in the
        // dogfooded ConfigSeverityPolicy, and everything else in band 2 falls
        // through its `(2, _) => false` row. Pinned here because the whole
        // point of the diagnostic is that uncompilable host code cannot be
        // silenced into shipping.
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(
                2, DiagnosticCodes.PositionalVariantArity));
    }

    [Fact]
    public void UnresolvableTarget_IsNotFlagged()
    {
        // A bare name shared with a function is a real call, and a name that is
        // no visible variant at all cannot be arity-checked. Both stay silent —
        // guessing would false-positive on an unresolved import.
        var diags = Analyze($$"""
            module Test
            {{ShapeUnion}}
            pure Circle(n: Integer): Integer {
              return n;
            }
            pure Use(n: Integer): Integer {
              return Circle(n) + Circle(n);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.PositionalVariantArity);
    }

    // -------------------------------------------------------------------------
    // BuildCallResolver — the owner's answer to "is this call target a variant
    // construction?", which codegen consults instead of re-deriving the question
    // from a bare-name registry (#655). The two directions are
    // one test each because a name test passes the first and fails the second.
    // -------------------------------------------------------------------------

    private const string CollidingScope = """
        module Test
        union Signal {
          Read(Level: Integer)
          Idle
        }
        contextual Read(n: Integer): Boolean
          using [Moment]
        {
          return n > 0;
        }
        pure Bare(n: Integer): Boolean {
          return Read(n);
        }
        pure Qualified(n: Integer): Signal {
          return Signal.Read(n);
        }
        pure Ambiguous(): Signal {
          return Idle;
        }
        """;

    private static Ast.CallExpr TargetIn(Ast.ModuleDecl module, string functionName)
    {
        var body = module.Declarations.OfType<Ast.FunctionDecl>()
            .Single(f => f.Name == functionName).Body!;
        return Descend(body).OfType<Ast.CallExpr>().First();
    }

    private static IEnumerable<Ast.AstNode> Descend(Ast.AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var d in Descend(child))
                yield return d;
    }

    [Fact]
    public void CallResolver_TreatsABareNameSharedWithAFunction_AsACall()
    {
        // `Read` names a variant of `Signal` AND a contextual function. The bare
        // spelling binds to the FUNCTION, so it is not a construction — the
        // question a name test over the variant registry gets wrong, dropping
        // the capability arguments the callee requires (CS7036).
        var module = TrulicParser.Parse(CollidingScope);
        var resolver = VariantConstructionAnalyzer.BuildCallResolver(module, [module]);

        Assert.False(resolver.IsVariantConstruction(TargetIn(module, "Bare").Target));
    }

    [Fact]
    public void CallResolver_TreatsTheQualifiedSpelling_AsAConstruction()
    {
        // The same collision, qualified. `Signal.Read(n)` resolves by OWNER and
        // is a construction, so capability threading must stay suppressed here.
        var module = TrulicParser.Parse(CollidingScope);
        var resolver = VariantConstructionAnalyzer.BuildCallResolver(module, [module]);

        Assert.True(resolver.IsVariantConstruction(TargetIn(module, "Qualified").Target));
    }

    [Fact]
    public void CallResolver_DeclinesANullTarget()
    {
        var module = TrulicParser.Parse(CollidingScope);
        var resolver = VariantConstructionAnalyzer.BuildCallResolver(module, [module]);

        Assert.False(resolver.IsVariantConstruction(null));
    }

    /// <summary>
    /// The totality exemption may not admit what nothing reads. An `emits`
    /// payload that reaches through a field by a PATH states a condition the
    /// run cannot pair with one declared field, so it is refused — in the same
    /// words a `rejects` payload draws it.
    /// </summary>
    [Fact]
    public void AnEmitsPayloadNamingAPath_IsReported()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Test.EmitsPath
            shape Details { Code: Integer }
            union Ev { Done(Info: Details) }
            contextual F(n: Integer): Integer
              verify "v" {
                (7) == 7 emits [ Ev.Done { Info.Code: 7 } ]
              }
            {
              emit Ev.Done { Info: Details { Code: n } };
              return n;
            }
            """));

        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, diagnostic.Code);
        Assert.Equal(
            "Variant 'Ev.Done' expectation names the path 'Info.Code'. A payload "
            + "expectation names one declared field of the member, not a path through it.",
            diagnostic.Message);
        Assert.Equal(6, diagnostic.Location.Line);
    }

    /// <summary>An expectation states one value per field, on the `emits`
    /// surface as on the `rejects` one. The rule for a field written twice in
    /// any list is <c>FieldNameAnalyzer</c>'s (#1353), so this rule says
    /// nothing more, and the analysis reports it once.</summary>
    [Fact]
    public void AnEmitsPayloadNamingAFieldTwice_IsTheFieldNameRules()
    {
        const string source = """
            module Test.EmitsTwice
            union Ev { Done(N: Integer) }
            contextual F(n: Integer): Integer
              verify "v" {
                (7) == 7 emits [ Ev.Done { N: 7, N: 8 } ]
              }
            {
              emit Ev.Done { N: n };
              return n;
            }
            """;
        Assert.Empty(Analyze(source));

        var diagnostic = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.DuplicateFieldName);
        Assert.StartsWith("This expectation names 'N' twice", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(5, diagnostic.Location.Line);
    }
}
