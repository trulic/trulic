using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2119 (#655 last paragraph, #657): a function calls a
/// <c>contextual</c> function whose declared capabilities its own scope does
/// not cover.
/// <para>
/// One code, two quantifiers. A <c>pure</c> caller holds no capability at all;
/// a <c>contextual</c> caller holds exactly its <c>using [...]</c> list. Both
/// leave <c>ExpressionEmitter</c> nothing to thread, and the emitted call then
/// reached Roslyn as CS7036 on a program analysis accepted.
/// </para>
/// <para>
/// The silence half of this class is not decoration. A non-overridable error
/// that fires on a legal program cannot even be suppressed, so every relation
/// the rule must stay quiet on is asserted beside the ones it refuses, and the
/// silent cells assert a clean EMIT as well as a clean analysis.
/// </para>
/// </summary>
public class CallCapabilityAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> Analyze(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return CallCapabilityAnalyzer.Analyze(modules[0], modules);
    }

    private static IReadOnlyList<Diagnostic> AnalyzeSecond(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return CallCapabilityAnalyzer.Analyze(modules[1], modules);
    }

    // ---------------------------------------------------------------------
    // Fires
    // ---------------------------------------------------------------------

    /// <summary>
    /// #655's last paragraph: the pure caller has nowhere to get the
    /// capability from, so the call is refused at check.
    /// </summary>
    [Fact]
    public void PureCallerOfContextualCallee_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            contextual Stamp(s: String): String
              using [Moment]
            {
              return s;
            }

            pure Caller(s: String): String
            {
              return Stamp(s);
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(
            "Function 'Caller' calls contextual function 'Stamp', which requires capability "
            + "'Moment'. A pure function holds no capability.",
            error.Message);
        Assert.Equal(
            "Declare 'Caller' as `contextual` with `using [Moment]`, or call a function that "
            + "requires no capability.",
            error.Help);
        // The call, not the declaration: the author reads the line the call is on.
        Assert.Equal(11, error.Location.Line);
        Assert.Equal(10, error.Location.Column);
    }

    /// <summary>#657: the contextual caller holds one of the two.</summary>
    [Fact]
    public void ContextualCallerMissingOneCapability_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            contextual Read(n: Integer): Boolean
              using [Moment, CauseId]
            {
              return n > 0;
            }

            contextual Pick(n: Integer): Integer
              using [Moment]
            {
              return match Read(n) {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Equal(
            "Function 'Pick' calls contextual function 'Read', which requires capability "
            + "'CauseId'. 'Pick' declares `using [Moment]`.",
            error.Message);
        Assert.Equal(
            "Add 'CauseId' to the `using [...]` clause of 'Pick', or call a function that "
            + "requires no capability.",
            error.Help);
        Assert.Equal(12, error.Location.Line);
    }

    /// <summary>
    /// Every capability the caller cannot supply is named, in the callee's
    /// declared order. Naming one of two would send the author round the loop
    /// a second time.
    /// </summary>
    [Fact]
    public void EveryMissingCapability_IsNamed()
    {
        var diagnostics = Analyze("""
            module Probe

            contextual Read(n: Integer): Boolean
              using [Moment, CauseId]
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match Read(n) {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal(
            "Function 'Pick' calls contextual function 'Read', which requires capabilities "
            + "'Moment' and 'CauseId'. A pure function holds no capability.",
            error.Message);
        Assert.Equal(
            "Declare 'Pick' as `contextual` with `using [Moment, CauseId]`, or call a function "
            + "that requires no capability.",
            error.Help);
    }

    /// <summary>
    /// Each offending call is reported. One report per call site, not one per
    /// function: the author fixes call sites.
    /// </summary>
    [Fact]
    public void EveryOffendingCallSite_IsReported()
    {
        var diagnostics = Analyze("""
            module Probe

            contextual Stamp(s: String): String
              using [Moment]
            {
              return s;
            }

            pure Caller(s: String): String
            {
              let a = Stamp(s);
              let b = Stamp(a);
              return b;
            }
            """);

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal("TRULIC2119", d.Code));
        Assert.Equal([11, 12], diagnostics.Select(d => d.Location.Line).ToArray());
    }

    /// <summary>
    /// A <c>check</c> precondition lowers into the same emitted method as the
    /// body, under the same capability scope, so it is the same call site.
    /// </summary>
    [Fact]
    public void CallInACheckClause_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            error PickError {
              NotReady
            }

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
              rejects PickError
              check Ready(n)
                rejects PickError.NotReady
            {
              return n;
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Equal(15, error.Location.Line);
    }

    /// <summary>
    /// The UFCS spelling over a shape receiver. A contextual callee is not
    /// lowered — it emits as an extension method — so the call arrives at the
    /// emitter as a member access and needs the identical threading.
    /// </summary>
    [Fact]
    public void UfcsSpellingOverAShapeReceiver_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            shape Settings {
              N: Integer
            }

            contextual Read(s: Settings): Boolean
              using [Moment]
            {
              return s.N > 0;
            }

            pure Pick(s: Settings): Integer
            {
              return match s.Read() {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Read'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The UFCS spelling over a primitive receiver, which <c>UfcsRewriter</c>
    /// lowers to a plain static call. The rule reads the same relation either
    /// side of that lowering, so the analyzer answers before it and after it.
    /// </summary>
    [Fact]
    public void UfcsSpellingOverAPrimitiveReceiver_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            contextual Read(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match n.Read() {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Read'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A call written through an import qualifier.</summary>
    [Fact]
    public void QualifiedCallToAnImportedContextualCallee_IsRefused()
    {
        var diagnostics = AnalyzeSecond(
            """
            module Probe.Lib

            contextual Stamp(s: String): String
              using [Moment]
            {
              return s;
            }
            """,
            """
            module Probe.App

            import Probe.Lib

            pure Caller(s: String): String
            {
              return Lib.Stamp(s);
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Stamp'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A call inside a lambda body is a call in the enclosing
    /// function's capability scope, because that is where it is lowered.</summary>
    [Fact]
    public void CallInsideALambdaBody_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            contextual Bump(n: Integer): Integer
              using [Moment]
            {
              return n + 1;
            }

            pure All(xs: List<Integer>): List<Integer>
            {
              return xs.map(x => Bump(x));
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Bump'", error.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------
    // Silence
    // ---------------------------------------------------------------------

    [Fact]
    public void ContextualCallerCoveringTheCallee_IsSilent()
    {
        Assert.Empty(Analyze("""
            module Probe

            contextual Read(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            contextual Pick(n: Integer): Integer
              using [Moment, CauseId]
            {
              return match Read(n) {
                true => 1
                false => 2
              };
            }
            """));
    }

    [Fact]
    public void PureCallingPure_IsSilent()
    {
        Assert.Empty(Analyze("""
            module Probe

            pure Read(n: Integer): Boolean
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match Read(n) {
                true => 1
                false => 2
              };
            }
            """));
    }

    [Fact]
    public void ContextualCallingPure_IsSilent()
    {
        Assert.Empty(Analyze("""
            module Probe

            pure Read(n: Integer): Boolean
            {
              return n > 0;
            }

            contextual Pick(n: Integer): Integer
              using [Moment]
            {
              return match Read(n) {
                true => 1
                false => 2
              };
            }
            """));
    }

    /// <summary>
    /// A <c>contextual</c> callee that declares no capability emits no
    /// capability parameter, so a pure caller can call it. Without this cell
    /// the rule could pass while refusing every contextual callee.
    /// </summary>
    [Fact]
    public void ContextualCalleeDeclaringNoCapability_IsSilent()
    {
        Assert.Empty(Analyze("""
            module Probe

            contextual Read(n: Integer): Boolean
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match Read(n) {
                true => 1
                false => 2
              };
            }
            """));
    }

    /// <summary>
    /// A variant construction is not a call and takes no capability argument
    /// (ADR-0030). The rule asks which declaration the spelling RESOLVES to,
    /// so a union variant sharing a contextual function's name is silent while
    /// the same bare name under the shadowing rule is still a call.
    /// </summary>
    [Fact]
    public void QualifiedVariantConstructionSharingTheCalleeName_IsSilent()
    {
        Assert.Empty(Analyze("""
            module Probe

            union Signal {
              Read
              Idle
            }

            contextual Read(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            pure Which(n: Integer): Signal
            {
              return Signal.Read;
            }
            """));
    }

    /// <summary>
    /// A spelling two visible functions claim with DIFFERENT capability lists
    /// answers nothing, so this rule says nothing about it. That costs no
    /// diagnostic: the same program is already TRULIC2003 ("Imported function
    /// 'Stamp' conflicts with an existing declaration"), measured on this
    /// source. Declining is the safe direction anyway — the alternative is a
    /// non-overridable error decided by declaration order.
    /// </summary>
    [Fact]
    public void ASpellingTwoVisibleFunctionsClaimDifferently_IsDeclined()
    {
        Assert.Empty(AnalyzeSecond(
            """
            module Probe.Lib

            contextual Stamp(s: String): String
              using [Moment]
            {
              return s;
            }
            """,
            """
            module Probe.App

            import Probe.Lib

            pure Stamp(s: String): String
            {
              return s;
            }

            pure Caller(s: String): String
            {
              return Stamp(s);
            }
            """));
    }

    /// <summary>
    /// An intrinsic member call is the language's own operation, never a call
    /// to a declared function — <see cref="IntrinsicMemberCalls"/> owns the
    /// vocabulary, and <c>UfcsRewriter</c> refuses to lower a user function
    /// that shares one of those names.
    /// </summary>
    [Fact]
    public void AnIntrinsicMemberCall_IsSilent()
    {
        Assert.Empty(Analyze("""
            module Probe

            pure Sizes(xs: List<String>): List<Integer>
            {
              return xs.map(x => x.Length);
            }
            """));
    }

    /// <summary>
    /// A <c>contextual</c> caller may declare no capability at all, and it has
    /// no <c>using [...]</c> clause to name when it does not. The holder clause
    /// says what it holds instead of printing an empty list the source never
    /// wrote.
    /// </summary>
    [Fact]
    public void AContextualCallerDeclaringNoCapability_IsNamedByWhatItHolds()
    {
        var diagnostics = Analyze("""
            module Probe

            contextual Read(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            contextual Pick(n: Integer): Integer
            {
              return match Read(n) {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal(
            "Function 'Pick' calls contextual function 'Read', which requires capability "
            + "'Moment'. 'Pick' is contextual and declares no capability.",
            error.Message);
        Assert.DoesNotContain("using []", error.Message, StringComparison.Ordinal);
        Assert.Equal(
            "Add 'Moment' to the `using [...]` clause of 'Pick', or call a function that "
            + "requires no capability.",
            error.Help);
    }

    /// <summary>
    /// A member spelling that a transition entry also claims is reported as the
    /// CALL, because the emitter binds it as one: the capability map is keyed by
    /// bare name and carries no receiver test.
    /// <para>
    /// This is a TRADE, not a fix. The message names a contextual function where
    /// the author wrote an entry — but the program does not compile either way
    /// (CS1061, since a transition entry emits as
    /// <c>ItemTransitions.Go(Item self)</c> and no extension method exists), and
    /// silence here costs a call the emitter does lower.
    /// `probes/979-a-member-call-a-transition-entry-owns` records it.
    /// </para>
    /// </summary>
    [Fact]
    public void AMemberCallATransitionEntryAlsoClaims_IsReportedAsTheCall()
    {
        var diagnostics = Analyze("""
            module Probe

            union Status {
              Draft
              Live
            }

            contextual Go(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            entity Item {
              Id: Uuid
              Status: Status

              transitions on Status {
                Go {
                  Draft => Live
                }
              }
            }

            pure Advance(i: Item): Item
            {
              return i.Go();
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Go'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A genuine member call whose name an UNRELATED type's transition entry
    /// also claims. The receiver's own type declares no such entry, so the call
    /// is a call and the rule answers.
    /// <para>
    /// The direction matters more than the case. A decline here is the side
    /// that ships CS7036 on a program analysis accepted, which is the
    /// invariant this rule exists to hold — so the receiver must be resolved,
    /// never the name alone.
    /// </para>
    /// </summary>
    [Fact]
    public void AGenuineMemberCallWhoseNameAnUnrelatedEntryClaims_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            union Status {
              Draft
              Live
            }

            entity Ledger {
              Id: Uuid
              Status: Status

              transitions on Status {
                Read {
                  Draft => Live
                }
              }
            }

            shape Settings {
              N: Integer
            }

            contextual Read(s: Settings): Boolean
              using [Moment]
            {
              return s.N > 0;
            }

            pure Pick(s: Settings): Integer
            {
              return match s.Read() {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Read'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same collision through a selective import that does not even admit
    /// the entity. A module-wide name set reached across that boundary and
    /// silenced the call; the entry is not a name this consumer can write.
    /// </summary>
    [Fact]
    public void AGenuineMemberCallAcrossASelectiveImportThatHidesTheEntry_IsRefused()
    {
        var diagnostics = AnalyzeSecond(
            """
            module Probe.Lib

            union Status {
              Draft
              Live
            }

            entity Ledger {
              Id: Uuid
              Status: Status

              transitions on Status {
                Read {
                  Draft => Live
                }
              }
            }

            shape Marker {
              M: Integer
            }
            """,
            """
            module Probe.App

            import Probe.Lib { Marker }

            shape Settings {
              N: Integer
            }

            contextual Read(s: Settings): Boolean
              using [Moment]
            {
              return s.N > 0;
            }

            pure Pick(s: Settings): Integer
            {
              return match s.Read() {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Read'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A spelling two visible functions claim with the same capability list and
    /// DIFFERENT signatures. The capability axis agrees, so only the signature
    /// axis can decline it — and the accessor states that it answers for
    /// exactly one function, which is false the moment one axis is dropped.
    /// </summary>
    [Fact]
    public void ASpellingTwoVisibleFunctionsClaimAtDifferentSignatures_IsDeclined()
    {
        Assert.Empty(AnalyzeSecond(
            """
            module Probe.Lib

            contextual Stamp(s: String): String
              using [Moment]
            {
              return s;
            }
            """,
            """
            module Probe.App

            import Probe.Lib

            contextual Stamp(n: Integer): String
              using [Moment]
            {
              return "x";
            }

            pure Caller(n: Integer): String
            {
              return Stamp(n);
            }
            """));
    }

    /// <summary>
    /// A same-named entry on the receiver's own type does not change the answer:
    /// the emitter binds the member spelling by bare name and threads the
    /// capability, so the rule reports it.
    /// </summary>
    [Fact]
    public void AMemberCallTheEmitterLowersDespiteASameNamedEntry_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe

            union Status {
              Draft
              Live
            }

            contextual Read(i: Item): Boolean
              using [Moment]
            {
              return i.N > 0;
            }

            entity Item {
              Id: Uuid
              N: Integer
              Status: Status

              transitions on Status {
                Read {
                  Draft => Live
                }
              }
            }

            pure Pick(i: Item): Integer
            {
              return match i.Read() {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Contains("'Read'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A `let`-bound receiver reads the same as a parameter. Nothing about the
    /// binding reaches the answer, which is the point.
    /// </summary>
    [Fact]
    public void AReceiverBoundByALet_IsReported()
    {
        var diagnostics = Analyze("""
            module Probe

            shape Settings {
              N: Integer
            }

            contextual Read(s: Settings): Boolean
              using [Moment]
            {
              return s.N > 0;
            }

            pure Pick(s: Settings): Integer
            {
              let t = s;
              return match t.Read() {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
    }

    /// <summary>
    /// A receiver whose name an inner binding shadows is reported like any
    /// other. Shadowing is an axis of the RECEIVER, and the emitted call has
    /// no receiver test to shadow.
    /// </summary>
    [Fact]
    public void AReceiverShadowedByAMatchBinding_IsReported()
    {
        var diagnostics = Analyze("""
            module Probe

            shape Settings {
              N: Integer
            }

            union Wrapper {
              Wrapped(Inner: Settings)
              Empty
            }

            contextual Read(s: Settings): Boolean
              using [Moment]
            {
              return s.N > 0;
            }

            pure Pick(s: Wrapper): Integer
            {
              return match s {
                Wrapped(s) => match s.Read() {
                  true => 1
                  false => 2
                }
                Empty => 0
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
    }

    /// <summary>
    /// A member spelling whose receiver the callee does not take in its first
    /// slot is still reported, because the emitter still binds it: for a
    /// <c>contextual</c> callee <c>TryRewriteUfcsCall</c> returns at its KIND
    /// gate, before it looks at any receiver, and the emitted call carries the
    /// capability arguments regardless.
    /// <para>
    /// A rule that declined here would be more precise than the emitter, and
    /// the program would reach the host with the capability argument missing.
    /// </para>
    /// </summary>
    [Fact]
    public void AMemberCallWhoseReceiverTheCalleeCannotTake_IsStillReported()
    {
        var diagnostics = Analyze("""
            module Probe

            shape Settings {
              N: Integer
            }

            shape Widget {
              W: Integer
            }

            contextual Read(s: Settings): Boolean
              using [Moment]
            {
              return s.N > 0;
            }

            pure Pick(other: Widget): Integer
            {
              return match other.Read() {
                true => 1
                false => 2
              };
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
    }

    /// <summary>
    /// An <c>extern</c> caller holds no capability either, and it is not a pure
    /// function: the remedy that turns a caller <c>contextual</c> would take its
    /// host-implementation contract away (ADR-0005), so the message names what
    /// it is and the remedy stops at the call.
    /// <para>
    /// The fixture is one the whole pipeline accepts — an extern module that
    /// imports its callee, and a <c>Result</c> return its <c>check</c> clause
    /// can reject into. A fixture refused for two other reasons would let this
    /// pin pass on a program analysis never judges;
    /// <c>ExternCallerPipelineTests</c> is the altitude that holds that.
    /// </para>
    /// </summary>
    [Fact]
    public void AnExternCaller_IsNamedByWhatItIs()
    {
        var diagnostics = AnalyzeSecond(
            """
            module Probe.Lib

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }
            """,
            """
            extern module Probe.Host impl "Host.impl.cs"

            import Probe.Lib

            error HostError {
              NotReady
            }

            public extern Hash(n: Integer): Result<Bytes, HostError>
              check Ready(n)
                rejects HostError.NotReady
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
        Assert.Equal(
            "Function 'Hash' calls contextual function 'Ready', which requires capability "
            + "'Moment'. An extern function holds no capability.",
            error.Message);
        Assert.Equal(
            "Call a function that requires no capability. An extern function cannot declare "
            + "one without losing its host implementation.",
            error.Help);
    }

    /// <summary>
    /// The receiver's SHAPE is not an axis of the answer, because it is not an
    /// axis of the emitted call: the capability map is keyed by the member's
    /// bare name. A lambda parameter and a call result read the same as a
    /// parameter, and each reaches the host with the capability argument
    /// missing when this rule is silent.
    /// </summary>
    [Theory]
    [InlineData("a lambda parameter", """
          return xs.map(s => s.Read());
        """)]
    [InlineData("a call result", """
          return [Echo(one).Read()];
        """)]
    public void AnyReceiverShape_IsReported(string _, string body)
    {
        var diagnostics = Analyze($$"""
            module Probe

            shape Settings {
              N: Integer
            }

            contextual Read(s: Settings): Boolean
              using [Moment]
            {
              return s.N > 0;
            }

            pure Echo(s: Settings): Settings
            {
              return s;
            }

            pure All(xs: List<Settings>, one: Settings): List<Boolean>
            {
            {{body}}
            }
            """);

        var error = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2119", error.Code);
    }

    /// <summary>
    /// A pattern head is a BINDER, not a call site, whatever construct carries
    /// it. `Ready(v) =&gt;` parses as a <see cref="CallExpr"/> identical to a
    /// call, so a rule that reasons about EVALUATED code rides
    /// <see cref="AstWalk.EvaluatedChildren"/>; asking about the pattern head
    /// resolves it against whatever function shares the variant's name.
    /// <para>
    /// The payload matters. A payload-LESS variant never parses as a
    /// <see cref="CallExpr"/> at all, so a silence cell written with one cannot
    /// see this and cannot go red.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(PatternPositions))]
    public void APatternHeadSpelledLikeAContextualFunction_IsSilent(string _, string body)
    {
        Assert.Empty(Analyze($$"""
            module Probe

            union Signal {
              Ready(Amount: Integer)
              Idle
            }

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            pure Fold(s: Signal, flag: Boolean): Integer
            {
            {{body}}
            }
            """));
    }

    public static TheoryData<string, string> PatternPositions()
    {
        var data = new TheoryData<string, string>();

        data.Add("a match arm", """
              return match s {
                Ready(a) => a
                Idle => 0
              };
            """);

        data.Add("a nested match pattern", """
              return match s {
                Ready(Ready(a)) => a
                Ready(a) => a
                Idle => 0
              };
            """);

        data.Add("a table row", """
              return table (s, flag) {
                (Ready(a), true) => a
                (Ready(a), _) => a
                (Idle, _) => 0
              };
            """);

        return data;
    }

    /// <summary>
    /// The other side of the same walk: an arm's BODY and a row's RESULT are
    /// evaluated, so a call there is a call. Without this the pattern fix could
    /// be a blanket "skip everything under a match".
    /// </summary>
    [Theory]
    [InlineData("a match arm body", """
          return match s {
            Ready(a) => Ready(a)
            Idle => false
          };
        """)]
    [InlineData("a match guard", """
          return match s {
            Ready(a) when Ready(a) => true
            _ => false
          };
        """)]
    [InlineData("a table row result", """
          return table (s, flag) {
            (Ready(a), true) => Ready(a)
            (Ready(a), _) => false
            (Idle, _) => false
          };
        """)]
    public void ACallInAnEvaluatedPositionUnderAPattern_IsRefused(string _, string body)
    {
        var diagnostics = Analyze($$"""
            module Probe

            union Signal {
              Ready(Amount: Integer)
              Idle
            }

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            pure Fold(s: Signal, flag: Boolean): Boolean
            {
            {{body}}
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal("TRULIC2119", d.Code));
    }

    /// <summary>
    /// A <c>verify … forall</c> row is not lowered to C#: it is encoded for
    /// the SMT solver, and evaluated by the sampler when Z3 refuses it,
    /// neither through <c>ExpressionEmitter</c>. This rule holds the
    /// check-versus-emit invariant, so it says nothing about a row no emitter
    /// lowers — the claim below emits and runs today.
    /// </summary>
    [Fact]
    public void ACallInAConjectureRow_IsSilent()
    {
        Assert.Empty(Analyze("""
            module Probe

            contextual Bump(n: Integer): Integer
              using [Moment]
            {
              return n + 1;
            }

            pure Id(n: Integer): Integer
              verify "bumped" forall (n: Integer) {
                (n) < Bump(n)
              }
            {
              return n;
            }
            """));
    }

    // -----------------------------------------------------------------------
    // A read model's fold (#744). `Initial`, `Apply` and `Replay` take the
    // record and the facts and nothing else, so a fact and the record seed
    // hold no capability even where the block declares one: the block's
    // `using [...]` threads into its commands only. Before this, a fact's call
    // under a declared capability passed analysis and the host refused the
    // emitted C# (TRULIC0001, CS7036).
    // -----------------------------------------------------------------------

    private static string ReadModel(string capabilities, string init, string fact) => $$"""
        module Probe

        contextual Bump(n: Integer): Integer
          using [Moment]
        {
          return n + 1;
        }

        union Ev {
          Tick(N: Integer)
        }

        shape Counter {
          Total: Integer

          transitions {
            {{capabilities}}
            init { Total: {{init}} }

            Ev {
              {{fact}}
            }
          }
        }
        """;

    [Fact]
    public void AFactsCall_IsRefused_EvenWhereTheBlockHoldsTheCapability()
    {
        var error = Assert.Single(Analyze(ReadModel(
            "using [Moment]", "0", "Tick: _ => with { Total: Bump(Total) }")));

        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.Equal(
            "Fact 'Tick' of shape 'Counter' calls contextual function 'Bump', which requires capability 'Moment'. "
                + "A fact holds no capability: `Apply` and `Replay` take only the record and its facts.",
            error.Message);
        Assert.Equal(
            "Call a function that requires no capability; a fact reads its payload and the record.",
            error.Help);
    }

    [Fact]
    public void AFactsCall_IsRefused_WhereTheBlockHoldsNoCapability()
    {
        var error = Assert.Single(Analyze(ReadModel(
            "", "0", "Tick evt: _ => with { Total: Bump(evt.N) }")));

        Assert.StartsWith("Fact 'Tick' of shape 'Counter' calls contextual function 'Bump'", error.Message);
    }

    [Fact]
    public void ARecordSeedsCall_IsRefused_EvenWhereTheBlockHoldsTheCapability()
    {
        var error = Assert.Single(Analyze(ReadModel(
            "using [Moment]", "Bump(0)", "Tick: _ => unchanged")));

        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.Equal(
            "The `init` of shape 'Counter' calls contextual function 'Bump', which requires capability 'Moment'. "
                + "The record seed holds no capability: `Initial` takes no argument.",
            error.Message);
    }

    [Fact]
    public void AWholeRecordBlocksCommand_IsNamedByItsHost()
    {
        // A block that names no field writes no `.Field` after its host.
        var error = Assert.Single(Analyze("""
            module Probe

            contextual Bump(n: Integer): Integer
              using [Moment]
            {
              return n + 1;
            }

            shape Counter {
              Total: Integer

              transitions {
                Add: _ => with { Total: Bump(Total) }
              }
            }
            """));

        Assert.StartsWith("Transitions on 'Counter' call contextual function 'Bump'", error.Message);
        Assert.StartsWith("Add 'Moment' to the `using [...]` clause of 'Counter',", error.Help);
    }

    private const string RowCallee = """
        contextual Bump(n: Integer): Integer
          using [Moment]
        {
          return n + 1;
        }
        """;

    private const string RowHolder =
        "A row holds no capability: the run passes capabilities only to the subject the row applies.";

    private const string RowHelp =
        "Write the value the call returns, or state the claim with `it(…)` in a verify row of the function it calls.";

    /// <summary>
    /// A verify row and an example value hold no capability (#1374): the
    /// manifest passes capabilities only to the subject a row applies, and an
    /// example is built in a static initializer. Each is refused at the call,
    /// with the place named; the generated code reached the host as CS7036
    /// before. <c>RowContextualCallGridTests</c> crosses the row positions.
    /// </summary>
    [Theory]
    [MemberData(nameof(PlacesThatHoldNoCapability))]
    public void ACallFromAPlaceThatHoldsNoCapability_IsRefusedAtTheCall(
        string _, string source, string subject, string holder, string help, int line, int column)
    {
        var error = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(
            $"{subject} contextual function 'Bump', which requires capability 'Moment'. {holder}",
            error.Message);
        Assert.Equal(help, error.Help);
        Assert.Equal((line, column), (error.Location.Line, error.Location.Column));
    }

    /// <summary>
    /// Another module's function of the subject's name is not the subject:
    /// an imported <c>L.Bump(1)</c> in the local <c>Bump</c>'s own row gets
    /// the help for a call of another function, not the <c>it(…)</c> help.
    /// </summary>
    [Fact]
    public void AnImportedNamesakeOfTheSubject_GetsTheHelpForAnotherFunction()
    {
        var error = Assert.Single(Analyze("""
            module Probe

            import Lib as L

            contextual Bump(n: Integer): Integer
              using [Moment]
              verify "bump" {
                (1) == L.Bump(1)
              }
            {
              return n + 1;
            }
            """, $$"""
            module Lib

            {{RowCallee}}
            """));
        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.Equal(
            $"A verify row of function 'Bump' calls contextual function 'Bump', which requires capability 'Moment'. {RowHolder}",
            error.Message);
        Assert.Equal(RowHelp, error.Help);
        Assert.Equal((8, 12), (error.Location.Line, error.Location.Column));
    }

    public static TheoryData<string, string, string, string, string, int, int> PlacesThatHoldNoCapability()
    {
        var data = new TheoryData<string, string, string, string, string, int, int>();

        // probes/979-a-contextual-call-in-a-verify-row
        data.Add("a function row's expected value", $$"""
            module Probe

            {{RowCallee}}

            pure Id(n: Integer): Integer
              verify "id" {
                (1) == Bump(1)
              }
            {
              return n;
            }
            """, "A verify row of function 'Id' calls", RowHolder, RowHelp, 11, 12);

        data.Add("a function row's input", $$"""
            module Probe

            {{RowCallee}}

            pure Id(n: Integer): Integer
              verify "id" {
                (Bump(1)) == 2
              }
            {
              return n;
            }
            """, "A verify row of function 'Id' calls", RowHolder, RowHelp, 11, 6);

        data.Add("the subject named in its own row", """
            module Probe

            contextual Bump(n: Integer): Integer
              using [Moment]
              verify "bump" {
                (1) == Bump(1)
              }
            {
              return n + 1;
            }
            """, "A verify row of function 'Bump' calls", RowHolder,
            "Write `it(…)` to apply 'Bump': a value past its parameters supplies a capability, "
            + "and a capability it leaves out takes the run's default.", 6, 12);

        data.Add("the subject named in its own row through its module", """
            module Probe

            contextual Bump(n: Integer): Integer
              using [Moment]
              verify "bump" {
                (1) == Probe.Bump(1)
              }
            {
              return n + 1;
            }
            """, "A verify row of function 'Bump' calls", RowHolder,
            "Write `it(…)` to apply 'Bump': a value past its parameters supplies a capability, "
            + "and a capability it leaves out takes the run's default.", 6, 12);

        data.Add("the subject named in its own row as a receiver call", """
            module Probe

            contextual Bump(n: Integer): Integer
              using [Moment]
              verify "bump" {
                (2) == 1.Bump()
              }
            {
              return n + 1;
            }
            """, "A verify row of function 'Bump' calls", RowHolder,
            "Write `it(…)` to apply 'Bump': a value past its parameters supplies a capability, "
            + "and a capability it leaves out takes the run's default.", 6, 12);

        data.Add("a rejects row's payload", $$"""
            module Probe

            {{RowCallee}}

            error E {
              Big(Max: Integer)
            }

            pure Cap(n: Integer): Integer
              rejects E
              check n < 10 rejects E.Big(10)
              verify "cap" {
                (11) rejects E.Big(Bump(9))
              }
            {
              return n;
            }
            """, "A verify row of function 'Cap' calls", RowHolder, RowHelp, 17, 24);

        data.Add("an emitted event's payload", $$"""
            module Probe

            {{RowCallee}}

            union Ev {
              Seen(N: Integer)
            }

            pure Emit(n: Integer): Integer
              verify "e" {
                (1) == 0 emits [Ev.Seen(Bump(0))]
              }
            {
              emit Ev.Seen(n);
              return 0;
            }
            """, "A verify row of function 'Emit' calls", RowHolder, RowHelp, 15, 29);

        data.Add("an alias row", $$"""
            module Probe

            {{RowCallee}}

            type Small: Integer
              check value < 100 rejects TooBig("too big")
              verify "range" {
                (Bump(1)) == 2
              }
            """, "A verify row of type 'Small' calls", RowHolder, RowHelp, 12, 6);

        data.Add("a transition row", $$"""
            module Probe

            {{RowCallee}}

            shape Counter {
              Total: Integer

              transitions {
                Add(n: Integer): _ => with { Total: Total + n }

                verify "adds" {
                  Add(Counter { Total: 1 }, Bump(1)) is { Total: 3 }
                }
              }
            }
            """, "A verify row of shape 'Counter' calls", RowHolder, RowHelp, 16, 33);

        // probes/979-a-contextual-call-in-an-example-value
        data.Add("an example value", $$"""
            module Probe

            {{RowCallee}}

            shape Item {
              N: Integer

              example One {
                N: Bump(1)
              }
            }
            """, "An example of shape 'Item' calls",
            "An example holds no capability: it is built once, where none is passed.",
            "Write the value the call returns, or call a function that requires no capability.", 13, 8);

        // Retired with projections (#744, D5): "a projection handler" sat
        // outside the rule. A read model's fact is inside it, refused with
        // no capability held; see AFactsCall_IsRefused_* above.

        return data;
    }

    /// <summary>
    /// A <c>verify … forall</c> row is not emitted, and runs on the frozen
    /// capability values (language reference §4.4), so a call there stays
    /// outside the rule. So does a capability-free callee, and the subject
    /// applied with <c>it(…)</c>, which takes its capability by position.
    /// </summary>
    [Theory]
    [MemberData(nameof(RowCallsTheRuleLeavesAlone))]
    public void ARowCallThatNeedsNoCapabilityPassed_IsSilent(string _, string source)
    {
        Assert.Empty(Analyze(source));
    }

    public static TheoryData<string, string> RowCallsTheRuleLeavesAlone()
    {
        var data = new TheoryData<string, string>();
        data.Add("a forall row", $$"""
            module Probe

            {{RowCallee}}

            pure Id(n: Integer): Integer
              verify "law" forall (n) where n >= 0 && n <= 10 {
                (n) < Bump(n)
              }
            {
              return n;
            }
            """);
        data.Add("a contextual callee that declares no capability", """
            module Probe

            contextual Bump(n: Integer): Integer {
              return n + 1;
            }

            pure Id(n: Integer): Integer
              verify "id" {
                (2) == Bump(1)
              }
            {
              return n;
            }
            """);
        data.Add("a rejects head that shares a contextual function's name", $$"""
            module Probe

            {{RowCallee}}

            error E {
              Bump(Why: String)
            }

            pure Cap(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Bump("low")
              verify "cap" {
                (1) == 1
                (0) rejects Bump("low")
              }
            {
              return n;
            }
            """);
        data.Add("the subject applied with it", """
            module Probe

            contextual Bump(n: Integer): Integer
              using [Moment]
              verify "bump" {
                (1) == it(1, "2026-01-01T00:00:00Z")
              }
            {
              return n + 1;
            }
            """);
        return data;
    }

    /// <summary>
    /// A declaration's own <c>check</c> holds no capability: it runs wherever a
    /// value of the type is built (#979). The message names the declaration.
    /// </summary>
    [Theory]
    [MemberData(nameof(DeclarationChecks))]
    public void ADeclarationsCheck_CallingACapabilityBearingCallee_IsRefused(string _, string source, string subject)
    {
        var error = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.Equal(
            $"{subject} contextual function 'Ready', which requires capability 'Moment'. "
            + "A check holds no capability: it runs wherever a value of the type is built.",
            error.Message);
        Assert.Equal(
            "Call a function that requires no capability, or check the value where the capability is held.",
            error.Help);
    }

    public static TheoryData<string, string, string> DeclarationChecks()
    {
        var data = new TheoryData<string, string, string>();
        // probes/979-a-contextual-call-in-a-shape-check
        data.Add("a shape's declaration check", """
            module Probe

            error ItemError {
              NotReady
            }

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            shape Item {
              N: Integer

              check Ready(N)
                rejects ItemError.NotReady
            }
            """, "A check of shape 'Item' calls");

        // A field written as the receiver of the call: `N.Ready()` is `Ready(N)`.
        data.Add("a shape's declaration check on a field receiver", """
            module Probe

            error ItemError {
              NotReady
            }

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            shape Item {
              N: Integer

              check N.Ready()
                rejects ItemError.NotReady
            }
            """, "A check of shape 'Item' calls");

        data.Add("an entity's declaration check", """
            module Probe

            error ItemError {
              NotReady
            }

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            entity Item {
              Id: Uuid
              N: Integer

              check Ready(N)
                rejects ItemError.NotReady
            }
            """, "A check of entity 'Item' calls");

        // probes/979-a-contextual-call-in-an-alias-check
        data.Add("a refined alias's check", """
            module Probe

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            type Positive: Integer
              check Ready(value) rejects InvalidPositive("value must be ready")
            """, "A check of type 'Positive' calls");

        return data;
    }

    /// <summary>
    /// A declaration keeps its own capability scope when a FUNCTION
    /// shares its name. <c>shape Guard</c> and <c>pure Guard</c> both exist
    /// and both answer to the same fully-qualified spelling; the caller of a
    /// call is the declaration that contains it, never the one that spells the
    /// same.
    /// <para>
    /// The cross is complete on both axes. Every declaration kind that MAY
    /// carry a function's name is a row — a shape, an entity, a refined alias,
    /// and a transition whose own capability set covers the call. The
    /// twin is written both ways, so neither an empty capability set nor a
    /// mismatched one lends itself to the check: a declaration's check is
    /// refused at the declaration, and the transition, which holds the
    /// capability itself, is silent.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(OutsideScopesWithAFunctionOfTheSameName))]
    public void AScopeWhoseNameAFunctionShares_KeepsItsOwnScope(string _, string source, string? subject)
    {
        var diagnostics = Analyze(source);
        if (subject is null)
        {
            Assert.Empty(diagnostics);
            return;
        }
        var error = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.StartsWith($"{subject} contextual function 'Ready'", error.Message);
    }

    public static TheoryData<string, string, string?> OutsideScopesWithAFunctionOfTheSameName()
    {
        const string preamble = """
            error GuardError {
              NotReady
            }

            contextual Ready(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }
            """;

        // The twin is written both ways on every scope, because a name is not
        // an identity in either direction: a `pure` function holds nothing,
        // and a `contextual` one holds a capability that is not the one the
        // check needs. Neither lends its capability set to the check.
        const string pureTwin = """
            pure Guard(n: Integer): Integer
            {
              return n;
            }
            """;
        const string holderTwin = """
            contextual Guard(n: Integer): Integer
              using [CauseId]
            {
              return n;
            }
            """;

        var data = new TheoryData<string, string, string?>();

        foreach (var (kind, twin) in new[] { ("a pure", pureTwin), ("a differently-capable", holderTwin) })
        {
            data.Add($"a shape's check, {kind} function of that name", $$"""
                module Probe

                {{preamble}}

                shape Guard {
                  N: Integer

                  check Ready(N)
                    rejects GuardError.NotReady
                }

                {{twin}}
                """, "A check of shape 'Guard' calls");

            data.Add($"an entity's check, {kind} function of that name", $$"""
                module Probe

                {{preamble}}

                entity Guard {
                  Id: Uuid
                  N: Integer

                  check Ready(N)
                    rejects GuardError.NotReady
                }

                {{twin}}
                """, "A check of entity 'Guard' calls");

            data.Add($"a refined alias's check, {kind} function of that name", $$"""
                module Probe

                {{preamble}}

                type Guard: Integer
                  check Ready(value) rejects InvalidGuard("value must be ready")

                {{twin}}
                """, "A check of type 'Guard' calls");

            // The transition must read its own capability set despite the
            // same-named function holding a different set.
            data.Add($"a transition arrow's check, {kind} function of that name", $$"""
                module Probe

                {{preamble}}

                union Status {
                  Draft
                  Live
                }

                entity Guard {
                  Id: Uuid
                  N: Integer
                  Status: Status

                  transitions on Status {
                    using [Moment]

                    Go {
                      Draft => Live
                        check Ready(N)
                          rejects GuardError.NotReady
                    }
                  }
                }

                {{twin}}
                """, null);
        }

        return data;
    }

    /// <summary>
    /// The rule reads the same relation on the raw AST and on the AST
    /// <c>UfcsRewriter</c> produces. Running it on the wrong tier would change
    /// which spellings it sees, and the primitive-receiver UFCS call is the
    /// spelling that moves between them.
    /// </summary>
    [Fact]
    public void TheRuleAnswersTheSameOnBothBinderTiers()
    {
        const string source = """
            module Probe

            contextual Read(n: Integer): Boolean
              using [Moment]
            {
              return n > 0;
            }

            pure Pick(n: Integer): Integer
            {
              return match n.Read() {
                true => 1
                false => 2
              };
            }
            """;

        var raw = TrulicParser.Parse(source);
        var rewritten = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules[0];

        var onRaw = CallCapabilityAnalyzer.Analyze(raw, [raw]);
        var onRewritten = CallCapabilityAnalyzer.Analyze(rewritten, [rewritten]);

        Assert.Equal(
            onRaw.Select(d => (d.Code, d.Message)).ToArray(),
            onRewritten.Select(d => (d.Code, d.Message)).ToArray());
        Assert.Single(onRaw);
    }

    /// <summary>
    /// The band-2 range is non-overridable by fallthrough
    /// (<c>ConfigSeverityPolicy.trulic</c>), and this code must stay in it: a
    /// project that switched the rule off would get the CS7036 back, which is
    /// the failure the code exists to replace.
    /// <para>
    /// Asked through the LOADER, which derives the band from the code itself.
    /// A hard-coded band would keep answering "false" after a renumber out of
    /// 2xxx, which is exactly the edit the pin exists to notice.
    /// </para>
    /// </summary>
    [Fact]
    public void TheCodeIsNonOverridable()
    {
        var json = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".json");
        File.WriteAllText(json, $$"""
            {
              "diagnostics": {
                "{{DiagnosticCodes.CallerLacksCalleeCapability}}": "none"
              }
            }
            """);
        try
        {
            var (config, diagnostics) = Trulic.Compiler.Config.TrulicProjectConfigLoader.Load(json);

            var refusal = Assert.Single(diagnostics);
            Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, refusal.Code);
            Assert.Empty(config.Diagnostics);
        }
        finally
        {
            File.Delete(json);
        }
    }
}
