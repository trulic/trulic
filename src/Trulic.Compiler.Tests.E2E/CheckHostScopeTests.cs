using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Enumerates every emit path that HOSTS a <c>check</c> condition, crossed
/// with every name already CLAIMED in the scope that hosts it. A
/// <c>check</c> is inlined into more than one generated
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
///   <item><b>Enclosing TYPE PARAMETERS</b> of a generic shape / entity.
///   C# forbids a local that shares a name with its own METHOD's
///   type parameter (CS0412). C# permits one that shadows the enclosing
///   TYPE's. Which rule applies is per host. <c>Validate()</c> and
///   <c>ParseAt(object?, string, bool, Func&lt;…&gt;)</c> are members of the
///   generic type and declare no type parameters, so a binder named <c>T</c>
///   needs no rename there. A transition entry is emitted as a GENERIC METHOD
///   that carries the declaring type's parameters (#628), so CS0412 applies
///   to its claimed names. The cells below cross both.</item>
/// </list>
/// <para>
/// Each member of this cross-product is easy to miss on its own (the
/// shape/entity <c>errors</c>, the alias parser's, the type-parameter
/// category), so the set is pinned as a matrix rather than as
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
              example Negative {
                Status: DoorState.Open
                Level: Tier.Gold(-1)
              }

              transitions on Status {
                verify "close" {
                  Close(Door.Opened, 1) is { Status: DoorState.Shut }
                  Close(Door.Negative, 1) rejects DoorError.Blocked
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
                  Close(Door{{Spelled(typeParams)}} { Payload: 1, Level: Tier.Basic, Status: DoorState.Open }, 1)
                    is { Status: DoorState.Shut }
                  Close(Door{{Spelled(typeParams)}} { Payload: 1, Level: Tier.Gold(-1), Status: DoorState.Open }, 1)
                    rejects DoorError.Blocked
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
        var spelled = Spelled(typeParams);
        // The guard-bearing cells owe the declared rejection a row that
        // produces it (#859): the same call with the guarded parameter
        // negative. The `typed` cell declares no guard and owes nothing.
        var rejectRow = touch == "typed"
            ? ""
            : $"\n                  Close(Door{spelled} {{ {idArg}Payload: 1, Bag: [], Status: DoorState.Open }}, "
                + $"{"-1" + args[1..]})\n                    rejects DoorError.Blocked";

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
                  Close(Door{{spelled}} { {{idArg}}Payload: 1, Bag: [], Status: DoorState.Open }, {{args}})
                    is { Status: DoorState.Shut }{{rejectRow}}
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
        // binder IS CS0412), this fails and forces the axis to be re-covered.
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
        // The cell therefore pins the DOMAIN CODE half only. That a call site
        // infers the entry method's type parameters is
        // `GenericDeclarationValue_SpelledWithTypeArguments_CompilesAndRuns`'s.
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
                    Close {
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
    /// One source spelling per declaration kind the SYMBOL TABLE can bind a
    /// type name to, each declaring a member named <c>Other</c> where the kind
    /// allows one. The axis itself is DERIVED from
    /// <see cref="BoundTypeDeclarationKinds"/>; this map only says how to
    /// write each kind, and <see cref="EveryBoundDeclarationKind_HasARejectionCell"/>
    /// fails when a new kind arrives without one.
    /// </summary>
    private static readonly Dictionary<string, string> RejectionTargetSpellings = new(StringComparer.Ordinal)
    {
        ["ErrorDecl"] = "error Bad {\n  Nope(Detail: String)\n  Other\n}",
        ["UnionDecl"] = "union Bad {\n  Nope(Detail: String)\n  Other\n}",
        ["EnumDecl"] = "enum Bad {\n  Nope\n  Other\n}",
        ["ShapeDecl"] = "shape Bad {\n  Other: String\n}",
        ["EntityDecl"] = "entity Bad {\n  Id: String\n  Other: String\n}",
        ["TraitDecl"] = "trait Bad {\n  Other: String\n}",
        ["TypeAliasDecl"] = "type Bad: String",
        ["TagDecl"] = "tag Bad",
    };

    /// <summary>
    /// The <see cref="Trulic.Compiler.Ast.AstNode"/> kinds
    /// <c>SymbolTable.Register</c> binds a TYPE name to, read out of its own
    /// IL. Deriving the axis is the point: a new declaration kind joins the
    /// grid by existing, not by being remembered here — which is how the
    /// hand-listed version of this grid missed <c>trait</c>, <c>type</c> and
    /// <c>tag</c>.
    /// </summary>
    private static List<string> BoundTypeDeclarationKinds()
    {
        var register = typeof(Trulic.Compiler.Analysis.SymbolTable)
            .GetMethod("Register", [typeof(Trulic.Compiler.Ast.ModuleDecl)])!;
        var registerType = typeof(Trulic.Compiler.Analysis.SymbolTable)
            .GetMethod("RegisterType", System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        // Only the kinds that reach RegisterType — FunctionDecl and
        // ProjectionDecl are dispatched in the same switch but bind FUNCTION
        // names, which a rejection target never resolves to.
        Assert.Contains(IlProbe.Callees(register), c => c.Name == registerType.Name);
        return IlProbe.DispatchedAstTypes(register)
            .Select(t => t.Name)
            .Where(n => !n.StartsWith("Function", StringComparison.Ordinal)
                && !n.StartsWith("Projection", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void EveryBoundDeclarationKind_HasARejectionCell()
    {
        // One side derived from the subject's IL, the other from the map the
        // grid below reads. A new declaration kind fails here first.
        var derived = BoundTypeDeclarationKinds();
        // Guards the vacuous pass: two empty lists compare equal.
        Assert.Contains("ErrorDecl", derived);
        Assert.Equal(
            derived,
            RejectionTargetSpellings.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Every declaration kind a rejection target can resolve to, crossed with
    /// the outcome. Only <c>error</c> reaches a clean emit, so it is the
    /// grid's clean default and every other kind is one cell of the same
    /// decline. The generic <c>union</c> rides along; it breaks on the
    /// NON-generic host below, so no generic host is needed to reach it.
    /// </summary>
    public static TheoryData<string, string, string> RejectionChannelCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (kind, declaration) in RejectionTargetSpellings)
            data.Add(kind, declaration, kind == "ErrorDecl" ? "clean" : "TRULIC2103");
        data.Add("UnionDecl (generic)", "union Bad<E> {\n  Nope(Detail: E)\n  Other\n}", "TRULIC2103");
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
                      Close(Door.Opened, -1) rejects Bad.Other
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

    // ---- the two TYPE names the entry method's body spells ----------------

    /// <summary>
    /// The entry method's body spells two ordinary C# type names: the state
    /// union (<c>{Union}.Variants.{X}</c>) and, on a block that rejects, the
    /// author's error union (<c>{Error}.{Variant}</c>). Either can be CAPTURED
    /// by a name in the method's scope, which is the reverse of the collision
    /// <c>RenamedTypeParams</c> handles. The block's own channel
    /// (<c>TransitionRejection</c>, #744) is spelled <c>global::</c>-qualified,
    /// so no name captures it; a control cell pins that.
    /// <para>
    /// The claimant axis is what can put a name into that scope and is
    /// upper-case initial, because a type name always is: an ENTRY PARAMETER
    /// (a local, so the capture needs no generics at all) and a TYPE
    /// PARAMETER of the declaring host. <c>self</c> and the capability
    /// references are lower-case initial and cannot reach it. A match arm
    /// binder is the third candidate and is carried as a control cell, since
    /// it is measured NOT to capture.
    /// </para>
    /// <para>
    /// Neither claimant can be moved. An entry parameter's name is the host
    /// API and the guard bodies reference it by source spelling; a type
    /// parameter that takes a type's name has already SHADOWED that type in
    /// Trulic, so re-spelling it would silently choose the other meaning.
    /// TRULIC2104 refuses instead.
    /// </para>
    /// <para>
    /// A capture is NOT automatic for an entry parameter. C# §12.8.7.1 (the
    /// "Color Color" rule) keeps <c>Name.StaticMember</c> resolving against
    /// the TYPE when a parameter's name equals its own type's name, so
    /// <c>Close(DoorState: DoorState)</c> compiles. That exemption is crossed
    /// by <see cref="EntryParamTypeRelationCells"/>, which is the axis this
    /// rule really keys on.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string> CapturedTypeNameCells()
    {
        var data = new TheoryData<string, string, string>();
        // The state union the body spells. The block below declares no
        // rejection, so the author's error union is not spelled here;
        // EntryParamNamedLikeTheDomainErrorChannel_IsRefused carries it.
        data.Add("entry parameter", "DoorState", "TRULIC2104");
        data.Add("type parameter", "DoorState", "TRULIC2104");
        // The block's own channel is spelled `global::`-qualified, so a name
        // that equals it captures nothing (#744).
        data.Add("entry parameter", "TransitionRejection", "clean");
        data.Add("type parameter", "TransitionRejection", "clean");
        // Controls: a name that captures neither, on each claimant.
        data.Add("entry parameter", "Untaken", "clean");
        data.Add("type parameter", "Untaken", "clean");
        // The BOUNDARY control. The body also spells the DECLARING type, but
        // only as a type argument and a parameter type, and a local does not
        // capture a name there. This cell fails if the rule widens to it.
        data.Add("entry parameter", "Door", "clean");
        return data;
    }

    [Theory]
    [MemberData(nameof(CapturedTypeNameCells))]
    public void ANameTheEntryBodySpells_CannotBeClaimed(
        string claimant, string claimed, string expected)
    {
        var typeParams = claimant == "type parameter" ? $"<{claimed}>" : "";
        var payload = claimant == "type parameter" ? claimed : "Integer";
        var param = claimant == "entry parameter" ? $"{claimed}: Integer" : "n: Integer";

        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", $$"""
                module Test.CapturedTypeName
                union DoorState {
                  Open
                  Shut
                }
                shape Door{{typeParams}} {
                  Payload: {{payload}}
                  Status: DoorState

                  transitions on Status {
                    Close({{param}}) {
                      Open => Shut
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
    public void EntryParamNamedLikeTheDomainErrorChannel_IsRefused()
    {
        // The grid above carries the state union on a generic host. This
        // cell carries the DOMAIN channel on a non-generic host: the
        // parameter shadows `OrderError`, so `OrderError.BadPay` resolves
        // against `long` (CS1061).
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.ParamShadowsDomainChannel
                error OrderError {
                  BadPay(Amount: Integer)
                }
                union Status {
                  Confirmed
                  Paid
                }
                shape Order {
                  Total: Integer
                  Status: Status

                  example Draft {
                    Total: 5
                    Status: Status.Confirmed
                  }

                  transitions on Status {
                    verify "pay" {
                      Pay(Order.Draft, 5) is { Status: Status.Paid }
                      Pay(Order.Draft, -1) rejects OrderError.BadPay
                    }

                    Pay(OrderError: Integer) {
                      Confirmed => Paid
                        check OrderError >= 0 rejects OrderError.BadPay(OrderError)
                    }
                  }
                }
                """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal(["TRULIC2104"], outcome.DiagnosticCodes);
    }

    /// <summary>
    /// How an entry parameter's declared TYPE relates to the name it takes.
    /// This is the axis TRULIC2104 keys on, because C#'s Color Color rule
    /// makes the capture legal in exactly one of these.
    /// </summary>
    public static TheoryData<string, string, string> EntryParamTypeRelationCells()
    {
        var data = new TheoryData<string, string, string>();
        // Color Color: the parameter's type IS the captured type, so
        // `DoorState.Variants.Open` still resolves against the type.
        data.Add("the captured type", "DoorState", "clean");
        // An alias RESOLVES to it but emits as its own C# type, which has no
        // `Variants` member.
        data.Add("an alias of it", "Handle", "TRULIC2104");
        data.Add("an unrelated type", "Integer", "TRULIC2104");
        return data;
    }

    [Theory]
    [MemberData(nameof(EntryParamTypeRelationCells))]
    public void EntryParamNamingItsOwnType_IsLegalColorColor(
        string relation, string paramType, string expected)
    {
        Assert.NotEmpty(relation);
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", $$"""
                module Test.ColorColor
                union DoorState {
                  Open
                  Shut
                }
                type Handle: DoorState
                shape Door {
                  Status: DoorState

                  transitions on Status {
                    Close(DoorState: {{paramType}}) {
                      Open => Shut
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

    /// <summary>
    /// The Color Color exemption must not depend on the host kind, on whether
    /// the entry carries a guard, or on which of the two spelled names is
    /// taken. Every cell is legal C# and must reach a clean emit.
    /// </summary>
    public static TheoryData<string, string> ColorColorHostCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var host in new[] { "shape", "entity" })
            foreach (var captured in new[] { "state union", "rejection channel" })
                data.Add(host, captured);
        return data;
    }

    [Theory]
    [MemberData(nameof(ColorColorHostCells))]
    public void EntryParamNamingItsOwnType_StaysCleanOnEveryHost(string host, string captured)
    {
        var idField = host == "entity" ? "\n                  Id: String" : "";
        var idValue = host == "entity" ? "\n                    Id: \"d1\"" : "";
        var (param, guard) = captured == "state union"
            ? ("DoorState: DoorState", "check Limit >= 0 rejects Bad.Blocked")
            : ("Bad: Bad", "check Limit >= 0 rejects Bad.Blocked");

        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", $$"""
                module Test.ColorColorHost
                union DoorState {
                  Open
                  Shut
                }
                error Bad {
                  Blocked
                }
                {{host}} Door {{{idField}}
                  Limit: Integer
                  Status: DoorState

                  example Opened {{{idValue}}
                    Limit: 5
                    Status: DoorState.Open
                  }

                  example Negative {{{idValue}}
                    Limit: -1
                    Status: DoorState.Open
                  }

                  transitions on Status {
                    verify "close" {
                      Close(Door.Opened, {{(captured == "state union" ? "DoorState.Open" : "Bad.Blocked")}})
                        is { Status: DoorState.Shut }
                      Close(Door.Negative, {{(captured == "state union" ? "DoorState.Open" : "Bad.Blocked")}})
                        rejects Bad.Blocked
                    }

                    Close({{param}}) {
                      Open => Shut
                        {{guard}}
                    }
                  }
                }
                """)]);

        Assert.True(outcome.Status == "clean", outcome.Render() + "\n" + outcome.Detail);
        Assert.Empty(outcome.DiagnosticCodes);
    }

    [Fact]
    public void MatchBinderNamedLikeTheErrorChannel_StaysClean()
    {
        // The control for the third claimant. An arm binder is renamed before
        // it reaches the emitted scope, so it never captures the channel. The
        // cell exists so a change to that renaming shows up here rather than
        // as a new capture.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.BinderNamedLikeChannel
                error Bad {
                  Blocked
                }
                union Tier {
                  Gold(Points: Integer)
                  Basic
                }
                union DoorState {
                  Open
                  Shut
                }
                shape Door {
                  Level: Tier
                  Status: DoorState

                  example One {
                    Level: Tier.Basic
                    Status: DoorState.Open
                  }

                  example Negative {
                    Level: Tier.Gold(-1)
                    Status: DoorState.Open
                  }

                  transitions on Status {
                    verify "close" {
                      Close(Door.One) is { Status: DoorState.Shut }
                      Close(Door.Negative) rejects Bad.Blocked
                    }

                    Close {
                      Open => Shut
                        check match Level {
                          Gold(Bad) => Bad >= 0
                          _ => true
                        } rejects Bad.Blocked
                    }
                  }
                }
                """)]);

        Assert.True(outcome.Status == "clean", outcome.Render() + "\n" + outcome.Detail);
    }

    [Fact]
    public void RejectionTargetNamingNothing_IsRefused()
    {
        // TRULIC2103 declines an UNRESOLVED target, because its message claims
        // the target is another kind. The undefined-type rule reports it
        // instead (#713), so the target never reaches Roslyn.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.AbsentRejectionTarget
                union DoorState {
                  Open
                  Shut
                }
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
                      Close(Door.Opened, -1) rejects Nowhere.Boom
                    }

                    Close(n: Integer) {
                      Open => Shut
                        check n >= 0 rejects Nowhere.Boom
                    }
                  }
                }
                """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal(["TRULIC2001"], outcome.DiagnosticCodes);
    }

    /// <summary>
    /// The six cross-module spellings of a rejection target that #713 measured
    /// in a whole-project compile. The undefined-type rule must stay silent on
    /// every one of them, and each must still compile.
    /// </summary>
    [Theory]
    [InlineData("import Probe.Shared", "OrderError.BadPay")]
    [InlineData("import Probe.Shared", "Shared.OrderError.BadPay")]
    [InlineData("import Probe.Shared { OrderError }", "OrderError.BadPay")]
    [InlineData("import Probe.Shared as S", "S.OrderError.BadPay")]
    [InlineData("import Probe.Shared as S { OrderError }", "S.OrderError.BadPay")]
    [InlineData("import Probe.Shared as S", "OrderError.BadPay")]
    public void RejectionTargetThroughAnImport_Compiles(string import, string target)
    {
        var outcome = InvariantClassifier.ClassifySources(
        [
            ("Shared.trulic", SharedOrderError),
            ("Host.trulic", RejectingHost(import, target)),
        ]);

        Assert.Equal("clean", outcome.Status);
        Assert.Empty(outcome.DiagnosticCodes);
    }

    /// <summary>
    /// Imports are not transitive (#469), so a target the host reaches only
    /// through a module that imports it names nothing in the host (#713).
    /// </summary>
    [Fact]
    public void RejectionTargetReachedOnlyThroughAReExport_IsRefused()
    {
        var outcome = InvariantClassifier.ClassifySources(
        [
            ("Shared.trulic", SharedOrderError),
            ("Mid.trulic", "module Probe.Mid\n\nimport Probe.Shared { OrderError }\n"),
            ("Host.trulic", RejectingHost("import Probe.Mid", "OrderError.BadPay")),
        ]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal(["TRULIC2001"], outcome.DiagnosticCodes);
    }

    private const string SharedOrderError = """
        module Probe.Shared

        error OrderError {
          BadPay(Why: String)
        }
        """;

    private static string RejectingHost(string import, string target) => $$"""
        module Probe.Host

        {{import}}

        union OrderState {
          Open
          Paid
        }

        shape Order {
          Total: Integer
          Status: OrderState

          example Opened {
            Total: 5
            Status: OrderState.Open
          }

          transitions on Status {
            verify "pay" {
              Pay(Order.Opened, 5) is { Status: OrderState.Paid }
              Pay(Order.Opened, 1) rejects {{target}}("short")
            }

            Pay(amount: Integer) {
              Open => Paid
                check amount == Total rejects {{target}}("short")
            }
          }
        }
        """;

    [Fact]
    public void TypeParamNamedLikeAField_Compiles()
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.TypeParamFieldCollision
                shape Door<T> {
                  T: T
                  Label: String
                }
                """)]);

        Assert.Equal("clean", outcome.Status);
        Assert.Empty(outcome.DiagnosticCodes);
    }

    /// <summary>A guard-bearing transition on a generic host, whose happy-path
    /// verify rows (TRULIC3001) are spelled through <paramref name="opened"/>
    /// and whose example block is <paramref name="example"/>.</summary>
    private static string GenericDoor(string example, string opened) => $$"""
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
        {{example}}
          transitions on Status {
            verify "close" {
              Close({{opened}}, 1) is { Status: DoorState.Shut }
              Close({{opened}}, -1) rejects DoorError.Blocked
            }

            Close(limit: Integer) {
              Open => Shut
                check limit >= 0 rejects DoorError.Blocked
            }
          }
        }
        """;

    private const string UnspelledExample = """

          example Opened {
            Payload: 1
            Status: DoorState.Open
          }

        """;

    private const string SpelledExample = """

          example Opened: Door<Integer> {
            Payload: 1
            Status: DoorState.Open
          }

        """;

    [Fact]
    public void GenericDeclarationExample_WithoutTypeArguments_IsRefused()
    {
        // An `example` on a generic declaration names no instantiation, and
        // nothing infers one, so the bare `Door` would reach the host (CS0305, #700).
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", GenericDoor(UnspelledExample, "Door.Opened"))]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal([Trulic.Compiler.Diagnostics.DiagnosticCodes.GenericTypeArgumentsNotSpelled], outcome.DiagnosticCodes);
    }

    [Fact]
    public void GenericDeclarationConstructor_WithoutTypeArguments_IsRefused()
    {
        // The second spelling of the same value: a construction over a generic
        // declaration without type arguments, here in a transition verify row.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", GenericDoor("", "Door { Payload: 1, Status: DoorState.Open }"))]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal([Trulic.Compiler.Diagnostics.DiagnosticCodes.GenericTypeArgumentsNotSpelled], outcome.DiagnosticCodes);
    }

    /// <summary>The spelled example and the spelled construction compile, and
    /// the call to the generic entry method infers its type argument: both
    /// rows run and pass.</summary>
    [Theory]
    [InlineData("example")]
    [InlineData("construction")]
    public void GenericDeclarationValue_SpelledWithTypeArguments_CompilesAndRuns(string spelling)
    {
        var source = spelling == "example"
            ? GenericDoor(SpelledExample, "Door.Opened")
            : GenericDoor("", "Door<Integer> { Payload: 1, Status: DoorState.Open }");

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    private static string FirstParam(string typeParams) =>
        typeParams.Trim('<', '>').Split(',')[0].Trim();

    /// <summary>The type arguments a construction of the generic host spells:
    /// <c>Integer</c> for each type parameter.</summary>
    private static string Spelled(string typeParams) =>
        "<" + string.Join(", ", typeParams.Trim('<', '>').Split(',').Select(_ => "Integer")) + ">";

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
