using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Enumerates every emit path that HOSTS a <c>check</c> condition, crossed
/// with every name already CLAIMED in the scope that hosts it (#625 review
/// rounds 3 and 7). A <c>check</c> is inlined into more than one generated
/// method — a refined alias's into <c>Create</c>, <c>Validate</c> AND the
/// boundary parser's <c>ParseAt</c>; a shape/entity's into the instance
/// <c>Validate</c> AND <c>ParseAt</c> — so an arm binder must dodge the UNION
/// of their claimed names or the emitted C# fails with CS0136.
/// <para>
/// Two claimed-name categories are covered:
/// </para>
/// <list type="number">
///   <item><b>Generated locals</b> — the <c>errors</c> accumulator, the
///   <c>input</c>/<c>path</c>/<c>draft</c> parameters, the <c>map</c> binding,
///   the coerced <c>value</c>, and one local per field name. A binder sharing
///   one of these is renamed by <c>MatchBindingShadowRenamer</c>.</item>
///   <item><b>Enclosing TYPE PARAMETERS</b> of a generic shape / entity
///   (round 7). C# forbids a local that shares a name with its own METHOD's
///   type parameter (CS0412). C# permits one that shadows the enclosing
///   TYPE's. Which rule applies is per host. <c>Validate()</c> and
///   <c>ParseAt(object?, string, bool, Func&lt;…&gt;)</c> are members of the
///   generic type and declare no type parameters, so a binder named <c>T</c>
///   needs no rename there. A transition entry is emitted as a GENERIC METHOD
///   that carries the declaring type's parameters (#628), so CS0412 applies
///   to its claimed names. The cells below cross both.</item>
/// </list>
/// <para>
/// Three review rounds each found one missed member of this cross-product
/// (the shape/entity <c>errors</c>, the alias parser's, then the
/// type-parameter category), so the set is pinned as a matrix rather than as
/// one example: a new hosting path, generated local, or claimed-name category
/// shows up as a missing row here, and every cell must both analyse cleanly
/// AND compile.
/// </para>
/// </summary>
public class CheckHostScopeTests
{
    /// <summary>
    /// The plain-named locals the check-hosting methods declare, mirroring
    /// <c>MatchBindingShadowRenamer.GeneratedCheckLocals</c>. <c>__</c>-prefixed
    /// generated names are unreachable by a Trulic identifier and excluded by
    /// construction.
    /// </summary>
    public static TheoryData<string> GeneratedLocals()
    {
        var data = new TheoryData<string>();
        foreach (var name in new[] { "errors", "input", "path", "draft", "map", "value" })
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(GeneratedLocals))]
    public void AliasCheck_BinderNamedLikeAGeneratedLocal_Compiles(string local)
    {
        // Hosts: TypeEmitter Create(value) + Validate(value), and
        // ParserEmitter.EmitAlias ParseAt(input, path, draft) { var errors; ... value }.
        AssertClean($$"""
            module Test.HostAlias
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            type Score: Tier
              check match value {
                Gold({{local}}) => {{local}} >= 0
                _ => true
              } rejects "bad tier"
            """);
    }

    [Theory]
    [MemberData(nameof(GeneratedLocals))]
    public void ShapeCheck_BinderNamedLikeAGeneratedLocal_Compiles(string local)
    {
        // Hosts: ShapeEmitter Validate() { var errors; ... }, and
        // ParserEmitter.EmitShapeLike ParseAt(input, path, draft) { var errors; map; per-field locals }.
        AssertClean($$"""
            module Test.HostShape
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            shape Card {
              Level: Tier
              check match Level {
                Gold({{local}}) => {{local}} >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Theory]
    [MemberData(nameof(GeneratedLocals))]
    public void EntityCheck_BinderNamedLikeAGeneratedLocal_Compiles(string local)
    {
        AssertClean($$"""
            module Test.HostEntity
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            entity Account {
              Id: String
              Level: Tier
              check match Level {
                Gold({{local}}) => {{local}} >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Fact]
    public void ShapeCheck_BinderNamedLikeAField_Compiles()
    {
        // The parser's ParseAt declares one local PER FIELD NAME, so a binder
        // sharing a field's name collides there even though fields are
        // properties in Validate().
        AssertClean("""
            module Test.HostShapeField
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            shape Card {
              Level: Tier
              Owner: String
              check match Level {
                Gold(Owner) => Owner >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Fact]
    public void FunctionCheck_BinderCollidingWithBodyLet_Compiles()
    {
        // Host: FunctionEmitter — the guards share the method block with the
        // body, so the body's `let` names are part of the claim.
        AssertClean("""
            module Test.HostFunction
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            pure Rank(t: Tier): Integer
              verify "rank" {
                (Tier.Basic) == 5
              }
              check match t {
                Gold(r) => r > 0
                _ => true
              } rejects "bad tier"
            {
              let r = 5;
              return r;
            }
            """);
    }

    [Fact]
    public void TransitionArrowCheck_BinderCollidingWithAnEntryParam_Compiles()
    {
        // Host: TransitionEmitter — the entry method declares `self`, the
        // entry params, and the capability params.
        AssertClean("""
            module Test.HostTransition
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            union DoorState {
              Open
              Shut
            }
            error DoorError {
              Blocked
            }
            shape Door {
              Status: DoorState
              Level: Tier
              example Opened {
                Status: DoorState.Open
                Level: Tier.Basic
              }

              transitions on Status {
                verify "close" {
                  Close(Door.Opened, 1) is { Status: DoorState.Shut }
                }

                Close(limit: Integer) {
                  Open => Shut
                    check match Level {
                      Gold(limit) => limit >= 0
                      _ => true
                    } rejects DoorError.Blocked
                }
              }
            }
            """);
    }

    // ---- claimed-name category 2: enclosing TYPE PARAMETERS ----------------

    public static TheoryData<string, string> GenericShapeCells()
    {
        var data = new TheoryData<string, string>();
        // (declaration type params, the binder name — each type param in turn,
        // so a two-parameter declaration covers both positions.)
        data.Add("<T>", "T");
        data.Add("<K, V>", "K");
        data.Add("<K, V>", "V");
        return data;
    }

    [Theory]
    [MemberData(nameof(GenericShapeCells))]
    public void GenericShapeCheck_BinderNamedLikeATypeParam_Compiles(string typeParams, string binder)
    {
        // Hosts: the generic record's `Validate()` and its `ParseAt(...)` —
        // both MEMBERS of `Card<…>`, neither declaring type parameters of its
        // own, so `var T` legally shadows the enclosing type's parameter.
        AssertClean($$"""
            module Test.HostGenericShape
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            shape Card{{typeParams}} {
              Item: {{FirstParam(typeParams)}}
              Level: Tier
              check match Level {
                Gold({{binder}}) => {{binder}} >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Theory]
    [MemberData(nameof(GenericShapeCells))]
    public void GenericEntityCheck_BinderNamedLikeATypeParam_Compiles(string typeParams, string binder)
    {
        AssertClean($$"""
            module Test.HostGenericEntity
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            entity Crate{{typeParams}} {
              Id: String
              Item: {{FirstParam(typeParams)}}
              Level: Tier
              check match Level {
                Gold({{binder}}) => {{binder}} >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Fact]
    public void GenericShapeCheck_NonCollidingBinder_Compiles()
    {
        // The silence half: genericity alone must not provoke a rename.
        AssertClean("""
            module Test.HostGenericSilence
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            shape Card<T> {
              Item: T
              Level: Tier
              check match Level {
                Gold(pts) => pts >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    // ---- the transition host crossed with genericity (#628) ---------------

    [Theory]
    [MemberData(nameof(GenericShapeCells))]
    public void GenericShapeWithTransitions_Compiles(string typeParams, string binder)
    {
        // #628: the entry method mentions the declaring type three times — the
        // `self` parameter and both `Result` type arguments — so an entry on a
        // generic host only compiles when every mention carries type
        // arguments. The binder axis rides along: the entry method is the one
        // check host that is a GENERIC METHOD, where a local named after the
        // method's own type parameter IS CS0412, so each cell also names a
        // match binder after a type parameter of the declaring type.
        AssertClean($$"""
            module Test.HostGenericTransition
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            union DoorState {
              Open
              Shut
            }
            error DoorError {
              Blocked
            }
            shape Door{{typeParams}} {
              Payload: {{FirstParam(typeParams)}}
              Level: Tier
              Status: DoorState

              transitions on Status {
                verify "close" {
                  Close(Door { Payload: 1, Level: Tier.Basic, Status: DoorState.Open }, 1)
                    is { Status: DoorState.Shut }
                }

                Close(limit: Integer) {
                  Open => Shut
                    check match Level {
                      Gold({{binder}}) => {{binder}} >= 0
                      _ => true
                    } rejects DoorError.Blocked
                }
              }
            }
            """);
    }

    /// <summary>
    /// How one entry's parameter list touches a type parameter of the
    /// declaring type. A parameter NAMES it, so the emitted type parameter
    /// must move; a parameter is TYPED by it, so the emitted parameter type
    /// must follow the move; and both together, direct and nested inside
    /// <c>List&lt;…&gt;</c>. The two name spaces meet only in the last two,
    /// which is why they are crossed and not enumerated.
    /// </summary>
    public static TheoryData<string, string, string, string> EntryParamCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (typeParams, param) in new[] { ("<T>", "T"), ("<K, V>", "K"), ("<K, V>", "V") })
            foreach (var host in new[] { "shape", "entity" })
                foreach (var touch in new[] { "named", "typed", "named+typed", "named+nested" })
                    data.Add(typeParams, param, host, touch);
        return data;
    }

    [Theory]
    [MemberData(nameof(EntryParamCells))]
    public void GenericTransition_EntryParamTouchesATypeParam_Compiles(
        string typeParams, string param, string host, string touch)
    {
        // The entry's own PARAMETERS are locals of the same generic method,
        // and the shadow renamer never renames them — it renames binders
        // AGAINST them. So the emitted type parameter moves off a claimed
        // name, and every parameter TYPE that spells the same type parameter
        // moves with it. A parameter type left on the source name names
        // nothing (CS0246), which is what the `named+…` cells pin.
        AssertClean(EntryParamSource(typeParams, param, host, touch));
    }

    private static string EntryParamSource(
        string typeParams, string param, string host, string touch)
    {
        var guard = $"check {param} >= 0 rejects DoorError.Blocked";
        var (declared, args, arrow) = touch switch
        {
            "named" => ($"{param}: Integer", "1", guard),
            "typed" => ($"item: {param}", "2", "with { Payload: item }"),
            "named+typed" => ($"{param}: Integer, item: {param}", "1, 2",
                guard + "\n                    with { Payload: item }"),
            _ => ($"{param}: Integer, bag: List<{param}>", "1, []",
                guard + "\n                    with { Bag: bag }"),
        };
        var idField = host == "entity" ? "\n              Id: String" : "";
        var idArg = host == "entity" ? "Id: \"c1\", " : "";

        return $$"""
            module Test.HostGenericTransitionParams
            union DoorState {
              Open
              Shut
            }
            error DoorError {
              Blocked
            }
            {{host}} Door{{typeParams}} {{{idField}}
              Payload: {{param}}
              Bag: List<{{param}}>
              Status: DoorState

              transitions on Status {
                verify "close" {
                  Close(Door { {{idArg}}Payload: 1, Bag: [], Status: DoorState.Open }, {{args}})
                    is { Status: DoorState.Shut }
                }

                Close({{declared}}) {
                  Open => Shut
                    {{arrow}}
                }
              }
            }
            """;
    }

    [Fact]
    public void OnlyShapesEntitiesAndUnions_CarryTypeParameters()
    {
        // The structural half of the type-parameter axis: the cells above
        // cover the hosts that HAVE type parameters today. If a future
        // language change gives functions or refined aliases their own
        // (generic functions would emit a GENERIC METHOD, where a colliding
        // binder IS CS0412), this fails and forces the axis to be re-covered
        // rather than the gap reaching a review round.
        var withTypeParams = typeof(Trulic.Compiler.Ast.AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(Trulic.Compiler.Ast.AstNode).IsAssignableFrom(t))
            .Where(t => t.GetProperty("TypeParams") is not null)
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["EntityDecl", "ShapeDecl", "UnionDecl"], withTypeParams);
    }

    [Fact]
    public void GenericShapeWithTransitions_IsCleanThroughTheProjectPipeline()
    {
        // The #628 flip at the altitude the baselined cells below measure:
        // the whole project pipeline, through `EmitProject`. The
        // `AssertClean` cells above stop at `CSharpEmitter`.
        //
        // SCOPE: this fixture carries no `verify` row, so the project emits no
        // manifest and the compiled output holds no call to the entry method.
        // The cell therefore pins the DOMAIN CODE half only. The claim that a
        // call site infers the entry method's type parameters is not pinned
        // anywhere, and cannot be until #700 lands: every `verify` row over a
        // generic host is CS0305 through the two cells below. The design was
        // checked by hand against a patched #700 spelling, which emitted
        // `DoorTransitions.Close(new Door<long>(…), 1)`.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.GenericTransitionPipeline
                union DoorState {
                  Open
                  Shut
                }
                shape Door<T> {
                  Payload: T
                  Status: DoorState

                  transitions on Status {
                    Close() {
                      Open => Shut
                    }
                  }
                }
                """)]);

        Assert.Equal("clean", outcome.Status);
        Assert.Empty(outcome.DiagnosticCodes);
    }

    // ---- the OTHER type in the entry method's signature: the channel ------

    /// <summary>
    /// The declaration kinds a rejection target resolves to, crossed with the
    /// Roslyn break each one produced before TRULIC2103. Only <c>error</c>
    /// reaches a clean emit, so <c>error</c> is the grid's clean default and
    /// every other kind is one cell of the same decline.
    /// <para>
    /// The generic <c>union</c> cell is the one #628's review found: the
    /// entry method's fourth type mention is the CHANNEL, not the declaring
    /// type, and it was left bare exactly as the declaring type once was. It
    /// breaks on the NON-generic host below, so no generic host is needed to
    /// reach it.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string> RejectionChannelCells()
    {
        var data = new TheoryData<string, string, string>();
        data.Add("error", "error Bad {\n  Nope(Detail: String)\n  Other\n}", "clean");
        data.Add("union", "union Bad {\n  Nope(Detail: String)\n  Other\n}", "TRULIC2103");
        data.Add("generic union", "union Bad<E> {\n  Nope(Detail: E)\n  Other\n}", "TRULIC2103");
        data.Add("shape", "shape Bad {\n  Other: String\n}", "TRULIC2103");
        data.Add("entity", "entity Bad {\n  Id: String\n  Other: String\n}", "TRULIC2103");
        return data;
    }

    [Theory]
    [MemberData(nameof(RejectionChannelCells))]
    public void TransitionRejectionChannel_IsCleanOnlyForADeclaredError(
        string kind, string declaration, string expected)
    {
        Assert.NotEmpty(kind);
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", $$"""
                module Test.RejectionChannel
                union DoorState {
                  Open
                  Shut
                }
                {{declaration}}
                shape Door {
                  Limit: Integer
                  Status: DoorState

                  example Opened {
                    Limit: 5
                    Status: DoorState.Open
                  }

                  transitions on Status {
                    verify "close" {
                      Close(Door.Opened, 1) is { Status: DoorState.Shut }
                    }

                    Close(n: Integer) {
                      Open => Shut
                        check n >= 0 rejects Bad.Other
                    }
                  }
                }
                """)]);

        if (expected == "clean")
        {
            Assert.True(outcome.Status == "clean", outcome.Render() + "\n" + outcome.Detail);
            Assert.Empty(outcome.DiagnosticCodes);
        }
        else
        {
            Assert.Equal("rejected", outcome.Status);
            Assert.Equal([expected], outcome.DiagnosticCodes);
        }
    }

    [Fact]
    public void TypeParamNamedLikeAField_IsBaselinedOn709()
    {
        // BASELINED, both directions (#709). The same subject as the cells
        // above, one emitter over: a type parameter that an emitted name
        // claims. Here the claim is a FIELD, and a field reaches the record
        // HEADER rather than a method body, so the entry method's `__` rename
        // cannot reach it. A positional record parameter becomes a member, and
        // a member may not share the type's own type parameter name.
        //
        // The grid above crosses the binder axis with the type-parameter axis
        // and never crosses the FIELD-NAME axis with it, which is why it stays
        // green on this program.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.TypeParamFieldCollision
                shape Door<T> {
                  T: T
                  Label: String
                }
                """)]);

        Assert.Equal("invariant-violation", outcome.Status);
        Assert.Equal(["CS0102"], outcome.DiagnosticCodes);
    }

    [Fact]
    public void GenericDeclarationExample_IsBaselinedOn700()
    {
        // BASELINED, both directions (#700). An `example` on a generic
        // declaration emits its static field as the BARE type name
        // (`public static readonly Door Opened`). That is the same CS0305 from
        // a different emitter. A guard-bearing transition also needs a
        // happy-path verify (TRULIC3001), and its only two spellings are an
        // example or a constructor. The cell below is the constructor half.
        // Kept as a cell so it flips visibly when #700 lands.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.HostGenericTransition
                union DoorState {
                  Open
                  Shut
                }
                error DoorError {
                  Blocked
                }
                shape Door<T> {
                  Payload: T
                  Status: DoorState

                  example Opened {
                    Payload: 1
                    Status: DoorState.Open
                  }

                  transitions on Status {
                    verify "close" {
                      Close(Door.Opened, 1) is { Status: DoorState.Shut }
                    }

                    Close(limit: Integer) {
                      Open => Shut
                        check limit >= 0 rejects DoorError.Blocked
                    }
                  }
                }
                """)]);

        Assert.Equal("invariant-violation", outcome.Status);
        Assert.Equal(["CS0305"], outcome.DiagnosticCodes);
    }

    [Fact]
    public void GenericDeclarationConstructor_IsBaselinedOn700()
    {
        // BASELINED, both directions (#700): the second spelling of the same
        // defect. A constructor expression over a generic declaration emits
        // `new Door(…)`, the bare type name again. The verify row the guard
        // requires therefore stays uncompilable with no `example` in the
        // module. The manifest is the only emitted surface that lowers a
        // verify row. That is why the `AssertClean` cells above reach only
        // `CSharpEmitter` and stay green on the very same source.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.GenericTransitionCtor
                union DoorState {
                  Open
                  Shut
                }
                error DoorError {
                  Blocked
                }
                shape Door<T> {
                  Payload: T
                  Status: DoorState

                  transitions on Status {
                    verify "close" {
                      Close(Door { Payload: 1, Status: DoorState.Open }, 1)
                        is { Status: DoorState.Shut }
                    }

                    Close(limit: Integer) {
                      Open => Shut
                        check limit >= 0 rejects DoorError.Blocked
                    }
                  }
                }
                """)]);

        Assert.Equal("invariant-violation", outcome.Status);
        Assert.Equal(["CS0305"], outcome.DiagnosticCodes);
    }

    private static string FirstParam(string typeParams) =>
        typeParams.Trim('<', '>').Split(',')[0].Trim();

    private static void AssertClean(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Fixture failed analysis:\n" + string.Join("\n", analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "CheckHostScope_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A check-hosting scope emitted C# that does not compile");
    }
}
