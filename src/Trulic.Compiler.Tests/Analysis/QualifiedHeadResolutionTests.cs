using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #636 — the HEAD of a dotted name is resolved, and TRULIC2002 fires when it
/// matches nothing at all. Before this, <c>UndefinedReferenceAnalyzer</c>
/// skipped every <c>QualifiedIdentifierExpr</c> outright, so
/// <c>Nonsense.Marker.Level</c> passed analysis and was emitted
/// verbatim into a raw CS0103.
/// <para>
/// The rule fires on <b>every dotted expression in every program</b>, so the
/// silence half of this class is the load-bearing half: a legal head can be a
/// binding, a field, a type, a function, a variant, or any of the three
/// spellings that name an import, and the refusal is a non-overridable band-2
/// error with no escape hatch. Every source the head resolver consults has a
/// silence test naming it, so removing one goes red here rather than in a
/// user's build.
/// </para>
/// </summary>
public class QualifiedHeadResolutionTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return UndefinedReferenceAnalyzer.Analyze(module, symbols);
    }

    /// <summary>Full pipeline, for the cases whose head resolves through the
    /// import closure — a bare <see cref="SymbolTable"/> has no imports.</summary>
    private static IReadOnlyList<Diagnostic> AnalyzeAll(params string[] sources) =>
        SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics;

    private static IReadOnlyList<Diagnostic> Undefined(IReadOnlyList<Diagnostic> diagnostics) =>
        [.. diagnostics.Where(d => d.Code == DiagnosticCodes.UndefinedSymbol)];

    // =========================================================================
    // Fires — the head resolves to nothing
    // =========================================================================

    /// <summary>The issue's verbatim repro.</summary>
    [Fact]
    public void UndefinedHead_InShapeCheck_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Probe.Ta4

            union Marker {
              Other
              Same
            }

            error HolderError {
              Bad(Why: String)
            }

            shape Holder {
              Level: Integer

              example Low {
                Level: 1
              }

              check Nonsense.Marker.Level == 0 rejects HolderError.Bad("nonsense")
            }
            """);

        var error = Assert.Single(Undefined(diags));
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("'Nonsense.Marker.Level'", error.Message);
        Assert.Contains("'Nonsense'", error.Message);
        // The category list names every source the admission set consults —
        // "variant" included: a head can root on a union/error
        // variant name, and a message that omits a consulted source sends the
        // author hunting in the wrong places.
        Assert.Contains(
            "names no binding, field, type, function, variant, or import",
            error.Message);
        Assert.Equal(19, error.Location.Line);
        Assert.Equal(9, error.Location.Column);
    }

    /// <summary>
    /// Segment count is not the axis — the analyzer stopped at three because it
    /// read a longer path as module-qualified, but two, four and five are the
    /// same question. Each depth carries a distinct head so the exact-set
    /// assertion names the depth that dropped out.
    /// </summary>
    [Fact]
    public void UndefinedHead_AtEveryDepth_ProducesOneDiagnosticEach()
    {
        var diags = Undefined(Analyze("""
            module Probe.Depth

            pure Sum(n: Integer): Integer {
              return Two.A + Three.A.B + Four.A.B.C + Five.A.B.C.D;
            }
            """));

        Assert.Equal(4, diags.Count);
        Assert.Equal(
            ["'Five.A.B.C.D'", "'Four.A.B.C'", "'Three.A.B'", "'Two.A'"],
            diags.Select(d => "'" + d.Message.Split('\'')[1] + "'").OrderBy(s => s, StringComparer.Ordinal));
    }

    /// <summary>
    /// Every position an emitter lowers a dotted name from, in one module — the
    /// three the analyzer's own walk reaches plus the three #616 made visible
    /// (a verify row, an <c>example</c> value, a <c>@Tag(…)</c> argument). All
    /// six are reported, not just the first, and each carries its own location.
    /// </summary>
    [Fact]
    public void UndefinedHead_InEveryLoweredPosition_IsReportedWithItsOwnLocation()
    {
        var diags = Undefined(AnalyzeAll("""
            module Probe.Positions

            tag Origin {
              Source: String
            }

            union State {
              Draft
              Active
            }

            error DocError {
              Bad(Why: String)
            }

            entity Doc(Id) {
              Id: Uuid
              @Origin(Source: NoTag.Where.From)
              Level: Integer
              Status: State

              example Low {
                Id: "00000000-0000-0000-0000-000000000001"
                Level: NoExample.Depth.Value
                Status: State.Draft
              }

              check NoShapeCheck.Guard.Value > 0 rejects DocError.Bad("nope")

              transitions on Status {
                Bump(amount: Integer) {
                  Draft => Active
                    check NoArrow.Guard.Value > 0 rejects DocError.Bad("nope")
                  Active => Active
                }
              }
            }

            pure Depth(n: Integer): Integer
              verify "depth" {
                (NoVerifyRow.Input.Value) == 1
              }
            {
              return NoBody.Deep.Nested.Value.Here;
            }
            """));

        Assert.Equal(
            [
                ("NoArrow", 33),
                ("NoBody", 44),
                ("NoExample", 24),
                ("NoShapeCheck", 28),
                ("NoTag", 18),
                ("NoVerifyRow", 41),
            ],
            diags
                .Select(d => (Head: d.Message.Split('\'')[3], d.Location.Line))
                .OrderBy(t => t.Head, StringComparer.Ordinal));
        Assert.All(diags, d => Assert.True(d.Location.Column > 0, $"no column on: {d.Message}"));
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    [Fact]
    public void UndefinedHead_NearAKnownName_CarriesASuggestion()
    {
        var diags = Undefined(Analyze("""
            module Probe.Typo

            union Marker {
              Other
            }

            pure Pick(n: Integer): Integer {
              return Markerr.Other.Rank;
            }
            """));

        var error = Assert.Single(diags);
        Assert.Contains("did you mean 'Marker'?", error.Message);
    }

    /// <summary>
    /// The suggestion pool is the ADMISSION set: a candidate the
    /// resolver would accept must be offerable, and an import's spellings are
    /// heads the resolver accepts that no symbol table registers. Deriving the
    /// pool separately from the admission set lets the two drift — a typo
    /// one letter off a legal import alias gets no suggestion at all.
    /// </summary>
    [Fact]
    public void UndefinedHead_NearAnImportSpelling_SuggestsIt()
    {
        var diags = Undefined(AnalyzeAll(EventLib, """
            module Consumer.Typo

            import Probe.Lib.Ev as Events

            pure Pick(n: Integer): Tick {
              return Eventz.Tick.Beat;
            }
            """));

        var error = Assert.Single(diags);
        Assert.Contains("did you mean 'Events'?", error.Message);
    }

    [Fact]
    public void UndefinedHead_WithNoCloseName_CarriesNoSuggestion()
    {
        var error = Assert.Single(Undefined(Analyze("""
            module Probe.NoTypo

            pure Pick(n: Integer): Integer {
              return Zzzzqqq.Other.Rank;
            }
            """)));

        Assert.DoesNotContain("did you mean", error.Message);
    }

    // =========================================================================
    // Silence — the head resolves, so no diagnostic (the over-fire corpus)
    // =========================================================================

    private const string EventLib = """
        module Probe.Lib.Ev

        union Tick {
          Beat
          Rest
        }
        """;

    /// <summary>
    /// The three spellings that name one import all root legal heads: the
    /// <c>as</c> alias, the module path's last segment, and the full dotted
    /// path. Only the last is a head the symbol table never registers.
    /// </summary>
    [Theory]
    [InlineData("L.Tick.Beat")]
    [InlineData("Ev.Tick.Beat")]
    [InlineData("Probe.Lib.Ev.Tick.Beat")]
    public void ImportSpellingHead_IsSilent(string reference)
    {
        // The consumer's own namespace root is DIFFERENT from the library's, so
        // `Probe.Lib.Ev.Tick.Beat` can only resolve through the import's full
        // path — not through the module's own name.
        var diags = AnalyzeAll(EventLib, $$"""
            module Consumer.App

            import Probe.Lib.Ev as L

            pure Pick(n: Integer): Tick {
              return {{reference}};
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// The terminal union of a VISIBLE alias's chain is a legal
    /// head even when every intermediate hop is hidden by the consumer's
    /// import filter. `Public: Mid: Status` under `import A.Lib { Public }`
    /// leaves `Mid` with no entry in the consumer's table, so one hop off each
    /// visible alias never reaches `Status` — the chain's end must come from
    /// the alias OWNER's walk, which continues in the DECLARING module's scope
    /// (#620). The one-hop shape is the `620-selective-alias-hidden-base`
    /// probe; this is its two-hop escalation (`636-hidden-alias-chain-head`).
    /// A case VALUE is the exception (D67): `Status` is not visible here, so
    /// `Status.Draft` in a row names nothing, and the message names the
    /// visible alias to write instead.
    /// </summary>
    [Fact]
    public void HiddenAliasChainTerminalHead_IsAPatternHead_ButNoCaseValueHead()
    {
        const string lib = """
            module A.Lib

            union Status {
              Draft
              Active(Level: Integer)
            }

            type Mid: Status

            type Public: Mid
            """;
        string Consumer(string draft, string active) => $$"""
            module Z.Consumer

            import A.Lib { Public }

            pure Bare(s: Public): Integer
              verify "smoke" {
                ({{draft}}) == 0
                ({{active}}) == 9
              }
            {
              return match s {
                Status.Draft => 0
                _ => 9
              };
            }
            """;

        Assert.Empty(Undefined(AnalyzeAll(lib, Consumer("Public.Draft", "Public.Active(3)"))));
        Assert.Equal(
            [
                "Qualified name 'Status.Draft' is not defined: 'Status' is not visible here; it is the union the "
                + "imported alias 'Public' renames. Write 'Public.Draft', or import 'Status' from 'A.Lib'",
                "Qualified name 'Status.Active' is not defined: 'Status' is not visible here; it is the union the "
                + "imported alias 'Public' renames. Write 'Public.Active', or import 'Status' from 'A.Lib'",
            ],
            Undefined(AnalyzeAll(lib, Consumer("Status.Draft", "Status.Active(3)"))).Select(d => d.Message));
    }

    /// <summary>
    /// The collision the emitter's strip exists for (#593/#616), read from the
    /// other side: `Contact.Address.Length` is textually identical whether
    /// `Contact` is a FIELD of this module or the last segment of
    /// `import Probe.Contact`. Both must stay silent, so neither reading may be
    /// assumed.
    /// </summary>
    [Fact]
    public void HeadThatIsBothAFieldNameAndAnImportName_IsSilent()
    {
        var contactLib = """
            module Probe.Contact

            shape Email {
              Address: String
            }
            """;

        var asField = AnalyzeAll("""
            module Probe.AsField

            error HolderError {
              Bad(Why: String)
            }

            shape Holder {
              Contact: String

              example Low {
                Contact: "a@b.c"
              }

              check Contact.Length > 0 rejects HolderError.Bad("empty")
            }
            """);
        Assert.Empty(Undefined(asField));

        var asImport = AnalyzeAll(contactLib, """
            module Probe.AsImport

            import Probe.Contact

            pure Where(e: Email): String {
              return Contact.Email.Address;
            }
            """);
        Assert.Empty(Undefined(asImport));
    }

    /// <summary>
    /// Heads rooted on a binder. A `let` name and a lambda parameter are
    /// lowercase by the grammar, so they can only ever root a
    /// <c>MemberAccessExpr</c> chain — the qualified-name path cannot reach
    /// them, and asserting it keeps that true. A match-arm payload binding and
    /// a table-row binding CAN be uppercase, so those are the ones the rule
    /// could actually refuse; all four come from the binder's module-wide
    /// <see cref="Compiler.Analysis.Binding.BoundNames"/> answer.
    /// </summary>
    [Fact]
    public void BinderRootedHead_IsSilent()
    {
        var diags = Analyze("""
            module Probe.Binders

            shape Address {
              City: String
            }

            shape Person {
              Home: Address
              Name: String
            }

            union Boxed {
              Full(Inner: Person)
              Empty
            }

            pure CityOfLet(p: Person): String {
              let local = p;
              return local.Home.City;
            }

            pure CityOfLambda(ps: List<Person>): List<String> {
              return ps.map(p => p.Home.City);
            }

            pure CityOfArm(b: Boxed): String {
              return match b {
                Full(held) => held.Home.City
                Empty => ""
              };
            }

            pure CityOfRow(b: Boxed, flag: Boolean): String {
              return table (b, flag) {
                (Full(held), true) => held.Home.City
                (_, _) => ""
              };
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// A binder inside a NON-EXECUTABLE root — a <c>match</c> arm in a verify
    /// row, an <c>example</c> value and a <c>@Tag(…)</c> argument — rooting a
    /// qualified name. These are the positions the analyzer's own positional
    /// walk never reaches, so the head resolver has no per-position scope to
    /// consult there and depends entirely on the binder's module-wide
    /// <see cref="Compiler.Analysis.Binding.BoundNames"/> answer. Dropping that
    /// source raises a false TRULIC2002 on all three.
    /// </summary>
    [Fact]
    public void BinderInsideANonExecutableRoot_IsSilent()
    {
        var diags = Analyze("""
            module Probe.RootBinders

            shape Address {
              City: String
            }

            tag Owner {
              Team: String
            }

            union Boxed {
              Full(Inner: Address)
              Empty
            }

            shape Holder {
              @Owner(Team: match Boxed.Full(Address { City: "Oslo" }) {
                Full(tagBinder) => tagBinder.City
                Empty => ""
              })
              Home: Address

              example Low {
                Home: match Boxed.Full(Address { City: "Oslo" }) {
                  Full(exampleBinder) => exampleBinder
                  Empty => Address { City: "" }
                }
              }
            }

            pure CityOf(b: Boxed): String
              verify "reads through a row binder" {
                (match Boxed.Full(Address { City: "Oslo" }) {
                  Full(rowBinder) => Boxed.Full(rowBinder)
                  Empty => Boxed.Empty
                }) == "Oslo"
              }
            {
              return match b {
                Full(held) => held.City
                Empty => ""
              };
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// A deep field path — four segments rooted on a field, which is the shape
    /// #633 is about and the shape a segment-count heuristic gets wrong.
    /// </summary>
    [Fact]
    public void DeepFieldPathHead_IsSilent()
    {
        var diags = Analyze("""
            module Probe.Deep

            shape Address {
              City: String
            }

            shape Email {
              Home: Address
            }

            error PersonError {
              Bad(Why: String)
            }

            shape Person {
              Contact: Email
              Name: String

              check Contact.Home.City.Length > 0 rejects PersonError.Bad("no city")
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// A module may name its own declarations FULLY QUALIFIED. There is no
    /// import to resolve the head against — it is the module's own path — and
    /// the reference emits as a namespace-qualified C# name, so it compiles.
    /// </summary>
    [Fact]
    public void SelfQualifiedHead_IsSilent()
    {
        var diags = Analyze("""
            module Probe.SelfQ

            union Marker {
              Other
              Same
            }

            pure Pick(n: Integer): Marker {
              return Probe.SelfQ.Marker.Same;
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// A head that names a declaration rather than a value: a union owner, an
    /// error owner, a shape used in a static position (its `example`), a
    /// projection, and a built-in generic. "Is not a value" would refuse every
    /// one of them.
    /// </summary>
    [Fact]
    public void DeclarationNameHead_IsSilent()
    {
        var diags = Analyze("""
            module Probe.Owners

            union State {
              Draft
              Active
            }

            error DocError {
              Bad(Why: String)
            }

            shape Doc {
              Status: State

              example Low {
                Status: State.Draft
              }
            }

            pure Owners(n: Integer): State {
              return match n {
                0 => State.Draft
                1 => Doc.Low.Status
                _ => State.Active
              };
            }

            pure Repeated(n: Integer): List<State> {
              return List.Repeat(State.Draft, n);
            }

            pure Fail(n: Integer): Integer
              rejects DocError
            {
              if (n == 0) {
                reject DocError.Bad("zero");
              }
              return n;
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// A `check`'s `rejects` form names an ERROR FORM, which Trulic allows
    /// undeclared — `rejects InvalidMoney("…")` appears in the repo's own
    /// examples — and its qualified spelling lowers to an error NAME, not to a
    /// C# expression. Refusing it would break working programs, so the
    /// rejection head keeps its exemption in every `check` position (shape,
    /// alias, function, transition arrow) and in a verify row's expectation.
    /// </summary>
    [Fact]
    public void UndeclaredRejectionFormHead_StaysExempt()
    {
        var diags = Analyze("""
            module Probe.Rejections

            type Positive: Integer
              check value > 0 rejects UndeclaredAlias.Bad("must be positive")

            shape Holder {
              Level: Integer

              example Low {
                Level: 1
              }

              check Level > 0 rejects UndeclaredShape.Bad("must be positive")
            }

            pure Classify(n: Integer): Integer
              check n > 0 rejects UndeclaredFn.Bad("must be positive")
            {
              return n;
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// An <c>is { … }</c> row roots on the SUBJECT'S RESULT, whose type may be
    /// declared in a module this one merely imports. Both spellings that put
    /// the result's field name in EXPRESSION position — the whole-subject
    /// predicate <c>Names.contains(…)</c> and the desugared comparison
    /// <c>Held.Depth &gt; 0</c> — must stay silent, and neither is reachable
    /// through the binder: the module binds nothing by those names. The
    /// colon-bound path (<c>Held.Depth: 1</c>) needs no help — it is stored as
    /// names, not as an expression.
    /// </summary>
    [Fact]
    public void VerifyRowOverAnImportedResultType_IsSilent()
    {
        var diags = AnalyzeAll("""
            module Probe.Foreign

            shape Inner {
              Depth: Integer
            }

            shape Outer {
              Held: Inner
              Names: List<String>
            }

            pure Build(n: Integer): Outer
              verify "builds" {
                (1) is { Held.Depth: 1 }
              }
            {
              return Outer { Held: Inner { Depth: n }, Names: ["a"] };
            }
            """, """
            module Consumer.RowPattern

            import Probe.Foreign

            pure Wrap(n: Integer): Outer
              verify "wraps" {
                (1) is {
                  Held.Depth: 1,
                  Held.Depth: > 0,
                  Names.contains("a"),
                }
              }
            {
              return Build(n);
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// An EXTERN module's exemption covers host-implemented
    /// BODIES — which do not exist in the AST at all — never the Trulic
    /// expressions the module still carries. An extern's <c>verify</c> rows are
    /// not merely legal but expected (a vector-less <c>public extern</c> warns,
    /// TRULIC3014) and <c>ManifestEmitter</c> lowers them through the same
    /// emitter as any other row, so an unresolvable head there reaches Roslyn
    /// exactly as it does from a function body.
    /// </summary>
    [Fact]
    public void UndefinedHead_InAnExternVerifyRow_ProducesTRULIC2002()
    {
        var error = Assert.Single(Undefined(Analyze("""
            extern module Probe.Ext impl "Probe.impl.cs"

            public extern Sha(data: Bytes): Bytes
              verify "vector" {
                (Bytes.Empty) == Nonsense.Value
              }
            """)));

        Assert.Contains("'Nonsense.Value'", error.Message);
        Assert.Contains("'Nonsense'", error.Message);
        Assert.Equal(5, error.Location.Line);
    }

    /// <summary>
    /// The silence twin, covering what the extern exemption was actually
    /// protecting: a bodyless extern contributes nothing, its <c>check</c>
    /// clauses resolve against its parameters, and a legal row's heads all
    /// resolve. Removing the blanket exemption must not cost any of that.
    /// </summary>
    [Fact]
    public void LegalExternRowsAndChecks_AreSilent()
    {
        var diags = Analyze("""
            extern module Probe.ExtOk impl "Probe.impl.cs"

            error CryptoError {
              Empty
            }

            union Mode {
              Fast
              Safe
            }

            public extern Hash(data: Bytes, mode: Mode): Result<Bytes, CryptoError>
              check data.Length > 0 rejects CryptoError.Empty
              verify "vector" {
                (Bytes.Empty, Mode.Fast) == Bytes.Empty
              }
            """);

        // The WHOLE diagnostic list, not the TRULIC2002 subset: this harness
        // runs only `UndefinedReferenceAnalyzer`, so "silent" means it produced
        // nothing at all, and filtering first would make the assertion weaker
        // than the name claims.
        Assert.Empty(diags);
    }

    /// <summary>
    /// The admission set must reach every COMPONENT of a
    /// reachable alias base, not only its head. <c>type Mid: List&lt;Foo&gt;</c>
    /// imported alone leaves <c>Foo</c> out of the consumer's table and the
    /// chain's head is the built-in <c>List</c> — but the emitted file's
    /// <c>using</c> for the declaring module is namespace-wide, so
    /// <c>Foo.Low</c> lowers and compiles exactly as it does when <c>Foo</c> is
    /// also named in the import list.
    /// </summary>
    [Fact]
    public void HeadNamedOnlyInsideAReachableAliasArgument_IsSilent()
    {
        var diags = AnalyzeAll("""
            module A.Gen

            shape Foo {
              N: Integer

              example Low {
                N: 1
              }
            }

            type Mid: List<Foo>
            """, """
            module Z.GenConsumer

            import A.Gen { Mid }

            pure First(m: Mid): Integer
              verify "reads the element type's example" {
                ([Foo.Low]) == 1
              }
            {
              return Foo.Low.N;
            }
            """);

        Assert.Empty(Undefined(diags));
    }

    /// <summary>
    /// The other half of the same row: a colon-bound item's VALUE is an
    /// ordinary value expression and IS resolved, so skipping the item whole to
    /// spare its path would lose a lowered position.
    /// </summary>
    [Fact]
    public void UndefinedHead_InAVerifyRowExpectedValue_ProducesTRULIC2002()
    {
        var error = Assert.Single(Undefined(Analyze("""
            module Probe.RowValue

            shape Outer {
              Depth: Integer
            }

            pure Wrap(n: Integer): Outer
              verify "wraps" {
                (1) is { Depth: Nonsense.Deep.Value }
              }
            {
              return Outer { Depth: n };
            }
            """)));

        Assert.Contains("'Nonsense'", error.Message);
        Assert.Equal(9, error.Location.Line);
    }

    /// <summary>
    /// The row-level half of the rejection exemption, pinned at the enumerator
    /// because no legal program can express it end to end: a function's
    /// <c>rejects</c> contract must name a declared type, so a row's undeclared
    /// rejection head cannot occur there, and a transition's ad-hoc rejection
    /// form fails to emit for reasons of its own. The exemption still has to
    /// hold — the bound-names walk wants every expression a row carries, while
    /// the head resolver must not read a rejection form as a value — so the two
    /// enumerations are asserted to differ by exactly that node.
    /// </summary>
    [Fact]
    public void VerifyRowRejectsForm_IsARootForBoundNamesButNotForHeadResolution()
    {
        var module = TrulicParser.Parse("""
            module Probe.RowRejects

            error DocError {
              Boom
            }

            pure Fire(n: Integer): Integer
              rejects DocError
              verify "fires" {
                (0) rejects DocError.Boom
                (1) == 1
              }
            {
              if (n == 0) {
                reject DocError.Boom;
              }
              return n;
            }
            """);

        static IReadOnlyList<string> QualifiedRoots(IEnumerable<Compiler.Analysis.Binding.ExpressionRoot> roots) =>
            [.. roots
                .Select(r => r.Node)
                .OfType<Compiler.Ast.QualifiedIdentifierExpr>()
                .Select(q => string.Join(".", q.Parts))
                .OrderBy(s => s, StringComparer.Ordinal)];

        Assert.Equal(
            ["DocError.Boom"],
            QualifiedRoots(Compiler.Analysis.Binding.ExpressionRootEnumerator.Enumerate(module)));
        Assert.Empty(
            QualifiedRoots(Compiler.Analysis.Binding.ExpressionRootEnumerator.EmittedNonExecutableValueRoots(module)));
    }
}
