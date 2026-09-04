using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The whole intrinsic vocabulary crossed against a <c>Bytes</c> receiver.
/// The axis is DERIVED from <see cref="IntrinsicMemberCalls.All"/>, so a name
/// added to the vocabulary crosses this grid with no edit here: it either
/// joins <see cref="BytesMembers"/> and gets a lowering, or it is refused.
/// <para>
/// The two halves are the fire corpus and the silence corpus of TRULIC2118.
/// The members a byte string carries run all the way through Roslyn in
/// <see cref="BytesValueSemanticsE2ETests.TheBytesMembers_CompileAndRunOverAByteString"/>;
/// here they must draw no diagnostic at all.
/// </para>
/// </summary>
public sealed class BytesReceiverGridTests
{
    public static TheoryData<string> Refused()
    {
        var data = new TheoryData<string>();
        foreach (var name in BytesMembers.RefusedNames) data.Add(name);
        return data;
    }

    public static TheoryData<string> Carried()
    {
        var data = new TheoryData<string>();
        foreach (var name in BytesMembers.Names) data.Add(name);
        return data;
    }

    /// <summary>
    /// Every reserved name lands in exactly one bucket: carried, refused here,
    /// a projection every value has, or a time member whose own analyzer
    /// refuses it. A name added to the vocabulary joins one of the four, and
    /// this sum is what says it joined none.
    /// </summary>
    [Fact]
    public void TheGrid_CoversTheWholeVocabulary() =>
        Assert.Equal(
            IntrinsicMemberCalls.All.Count,
            BytesMembers.Names.Count
                + BytesMembers.RefusedNames.Count
                + BytesMembers.DeferredToTimeMembers.Count
                + IntrinsicMemberCalls.UniversalProjectionNames.Count);

    /// <summary>How the member is SPELLED. A name a byte string does not carry
    /// names no operation on one in either spelling, and the emitter writes the
    /// Trulic name straight into C# for both — so the refusal is an axis of the
    /// spelling, not only of the name.</summary>
    public static readonly string[] Spellings = ["call", "parenless"];

    public static TheoryData<string, string> RefusedBySpelling()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in BytesMembers.RefusedNames)
            foreach (var spelling in Spellings)
                data.Add(name, spelling);
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusedBySpelling))]
    public void AMemberAByteStringDoesNotCarry_IsRefusedOnce(string member, string spelling)
    {
        var applied = spelling == "call" ? $"{member}()" : member;
        var diagnostics = Analyze($$"""
            module Probe.BytesRefusal

            pure F(d: Bytes): Integer {
              let x = d.{{applied}};
              return 0;
            }
            """);

        // Every diagnostic AT THE SITE, not only this rule's. One mistake earns
        // one report: a second rule firing on the same line and column is two
        // errors for one fault, and the narrower observable cannot see it.
        var atSite = diagnostics
            .Where(d => d.Location.Line == 4 && d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var refusal = Assert.Single(atSite);
        Assert.Equal(DiagnosticCodes.BytesMemberReceiver, refusal.Code);
        Assert.Contains($"'{member}'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("'Bytes'", refusal.Message, StringComparison.Ordinal);
        Assert.True(refusal.Location.Column > 0);
    }

    /// <summary>
    /// The receiver decides, not the member's name. The spelling is the fire
    /// corpus's own, character for character, with the receiver swapped — so
    /// the receiver is the only variable between the two theories, and a name
    /// that fires on a byte string is silent here. The spelling is not a legal
    /// list call at this arity; that is the control, not an oversight, and
    /// <see cref="ALegalMemberOnANonBytesReceiver_IsSilentAndCompiles"/> holds
    /// the legal half.
    /// </summary>
    [Theory]
    [MemberData(nameof(Refused))]
    public void TheSameMemberOnAListReceiver_DrawsNoRefusal(string member)
    {
        var diagnostics = Analyze($$"""
            module Probe.ListSilence

            pure F(xs: List<Integer>): Integer {
              let x = xs.{{member}}();
              return 0;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);
    }

    /// <summary>
    /// The silence the theory above cannot state: a program that is legal, that
    /// the emitter lowers, and that Roslyn accepts. The rule must not reach any
    /// of it. A legal spelling for every refused name would need an arity and a
    /// receiver for each, which the language does not carry anywhere — so this
    /// is a corpus rather than the derived axis beside it.
    /// </summary>
    [Theory]
    [InlineData("List<Integer>", "xs.map(x => x + 1).length", "[1, 2]", "2")]
    [InlineData("List<Integer>", "xs.filter(x => x > 0).length", "[1, 2]", "2")]
    [InlineData("List<Integer>", "xs.fold(0, acc => x => acc + x)", "[1, 2]", "3")]
    [InlineData("List<Integer>", "xs.sort(x => x).length", "[2, 1]", "2")]
    [InlineData("String", "xs.split(\",\").length", "\"a,b\"", "2")]
    public void ALegalMemberOnANonBytesReceiver_IsSilentAndCompiles(
        string declared, string apply, string argument, string expected)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.LegalSilence

            pure F(xs: {{declared}}): Integer
              verify "a legal spelling on a receiver that is not a byte string" {
                ({{argument}}) == {{expected}}
              }
            {
              return {{apply}};
            }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        CompileOrFail(module, $"`{apply}` on a `{declared}` does not compile");
    }

    /// <summary>
    /// A cyclic alias in front of the hop walk. Nothing above the walk refuses
    /// the cycle, so the walk's own record of the names it reached is the only
    /// thing that ends it. The cell asks first that analysis RETURNS — a walk
    /// that spins is a hang, the one failure with no diagnostic and no stack —
    /// and then that a receiver with no base draws no refusal.
    /// </summary>
    [Fact]
    public async Task ACyclicAliasReceiver_TerminatesAndDrawsNoRefusal()
    {
        var walk = Task.Run(() => Analyze("""
            module Probe.CyclicAlias

            type A: B
            type B: A

            pure F(d: A): Integer {
              let x = d.map(b => b);
              return 0;
            }
            """));

        Assert.Same(
            walk,
            await Task.WhenAny(walk, Task.Delay(TimeSpan.FromSeconds(30))));
        Assert.DoesNotContain(
            await walk, d => d.Code == DiagnosticCodes.BytesMemberReceiver);
    }

    /// <summary>How the receiver is DECLARED. A receiver whose type is an
    /// alias over <c>Bytes</c> carries the same members, and the emitted
    /// receiver is a record-struct wrapper C# applies no conversion to — so
    /// the alias is an axis of the carried half, not only of the refused
    /// one.</summary>
    public static readonly string[] Receivers = ["Bytes", "alias", "alias-chain"];

    public static TheoryData<string, string> CarriedByReceiver()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in BytesMembers.Names)
            foreach (var receiver in Receivers)
                data.Add(name, receiver);
        return data;
    }

    [Theory]
    [MemberData(nameof(CarriedByReceiver))]
    public void AMemberAByteStringCarries_IsSilentAndCompiles(string member, string receiver)
    {
        var (result, apply, expected) = Spelling(member);
        var (declared, aliases) = Receiver(receiver);
        var source = $$"""
            module Probe.BytesSilence
            {{aliases}}
            pure F(d: {{declared}}): {{result}}
              verify "the member answers" {
                (Bytes.FromHex("00ff")) == {{expected}}
              }
            {
              return {{apply}};
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            analysis.Diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "BytesSilence_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            $"A `{receiver}` receiver's `{member}` emitted C# that does not compile");
    }

    /// <summary>
    /// A chain far deeper than anyone writes. <see cref="BytesMembers"/> states
    /// why its hop walk takes no depth cap; this cell holds the depth, and it
    /// asks both halves of the table — the refusal and the lowering — because a
    /// walk that gives up loses both at once.
    /// </summary>
    [Fact]
    public void AByteStringAtTheBottomOfADeepChain_IsStillAByteString()
    {
        var aliases = string.Join(
            "\n", Enumerable.Range(1, 40).Select(i => $"type A{i}: A{i - 1}"));

        var refused = Analyze($$"""
            module Probe.DeepRefusal

            type A0: Bytes
            {{aliases}}

            pure F(d: A40): Integer {
              let x = d.map(b => b);
              return 0;
            }
            """);
        Assert.Single(refused, d => d.Code == DiagnosticCodes.BytesMemberReceiver);

        var module = TrulicParser.Parse($$"""
            module Probe.DeepCarried

            type A0: Bytes
            {{aliases}}

            pure F(d: A40): Bytes
              verify "the first byte, forty hops down" {
                (Bytes.FromHex("00ff")) == Bytes.FromHex("00")
              }
            {
              return d.take(1);
            }
            """);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        CompileOrFail(module, "A member forty alias hops above `Bytes` does not compile");
    }

    /// <summary>
    /// The chain the deep-hop cell above does not reach: a member applied to
    /// the RESULT of another, forty hops down. The outer member reads the
    /// inner one's type from the binder, so the binder's own alias walk must
    /// count as far as the table's — a shallower one loses the receiver and
    /// takes the collection lowering.
    /// </summary>
    [Fact]
    public void AChainedMemberAtTheBottomOfADeepChain_IsStillAByteString()
    {
        var aliases = string.Join(
            "\n", Enumerable.Range(1, 40).Select(i => $"type A{i}: A{i - 1}"));

        var module = TrulicParser.Parse($$"""
            module Probe.DeepChained

            type A0: Bytes
            {{aliases}}

            pure F(d: A40): Bytes
              verify "chained, forty hops down" {
                (Bytes.FromHex("00ff7f")) == Bytes.FromHex("00")
              }
            {
              return d.take(1).reverse();
            }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        CompileOrFail(module, "A chained member forty alias hops above `Bytes` does not compile");
    }

    /// <summary>
    /// The argument's TYPE, not only its count. Each carried member that takes
    /// one takes an <c>Integer</c>, and a `Decimal` reaching the slot compiles
    /// to a `decimal` the runtime call refuses. The rule that owns numeric
    /// narrowing states the fault; this cell asks that the slot is visible to
    /// it at all.
    /// </summary>
    [Theory]
    [InlineData("d.take(1 / 2)", "Bytes", DiagnosticCodes.DivisionResultRequiresExplicitRounding)]
    [InlineData("d.drop(1 / 2)", "Bytes", DiagnosticCodes.DivisionResultRequiresExplicitRounding)]
    [InlineData("d.get(1 / 2)", "Bytes", DiagnosticCodes.DivisionResultRequiresExplicitRounding)]
    [InlineData("d.contains(1 / 2)", "Bytes",
        DiagnosticCodes.DivisionResultRequiresExplicitRounding)]
    [InlineData("d.take(w)", "Bytes", DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("d.drop(w)", "Bytes", DiagnosticCodes.ScalarSlotTypeMismatch)]
    // The depth axis, crossed with this one: the arm reads its receiver through
    // its OWN call to `ReceiverIsAByteString`, a different site from the ones
    // the depth cells exercise, so a walk narrowed there would go silent past
    // the old cap while every other cell stayed green.
    [InlineData("d.take(1 / 2)", "A40", DiagnosticCodes.DivisionResultRequiresExplicitRounding)]
    [InlineData("d.take(w)", "A40", DiagnosticCodes.ScalarSlotTypeMismatch)]
    public void ACarriedMemberGivenANonIntegerArgument_IsRefused(
        string apply, string receiver, string expected)
    {
        var aliases = receiver == "Bytes"
            ? ""
            : "\ntype A0: Bytes\n"
              + string.Join("\n", Enumerable.Range(1, 40).Select(i => $"type A{i}: A{i - 1}"))
              + "\n";

        var source = $$"""
            module Probe.BytesArgument
            {{aliases}}
            pure F(d: {{receiver}}, w: Decimal): Integer {
              let x = {{apply}};
              return 0;
            }
            """;
        // Read the site's line from the fixture rather than counting it: the
        // alias block moves it, and a hard-coded number silently lands on the
        // declaration instead.
        var line = 1 + Array.FindIndex(
            source.Split('\n'), l => l.Contains("let x", StringComparison.Ordinal));

        var diagnostics = Analyze(source);

        // The sibling theory's standard: one mistake earns one report, and the
        // code says which rule answered. A regression that turned this into an
        // arity refusal would keep a bare "some error here" green.
        var refusal = Assert.Single(
            diagnostics, d => d.Location.Line == line && d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(expected, refusal.Code);
    }

    /// <summary>The silence beside it: an Integer argument, however it is
    /// spelled, reaches the slot and compiles.</summary>
    [Theory]
    [InlineData("d.take(1 + 1)")]
    [InlineData("d.drop(d.length)")]
    [InlineData("d.get(2 * 1)")]
    public void ACarriedMemberGivenAnIntegerArgument_IsSilent(string apply)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.BytesGoodArgument

            pure F(d: Bytes): Integer
              verify "an integer argument" {
                (Bytes.FromHex("00ff7f")) == 0
              }
            {
              let x = {{apply}};
              return 0;
            }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        CompileOrFail(module, $"`{apply}` does not compile");
    }

    /// <summary>An alias over <c>Bytes</c> resolves to <c>Bytes</c>, so the
    /// rule reads the base type rather than the spelling.</summary>
    [Fact]
    public void AnAliasOverBytes_IsRefusedLikeTheRawValue()
    {
        var diagnostics = Analyze("""
            module Probe.AliasRefusal

            type Digest: Bytes

            pure F(d: Digest): Integer {
              let x = d.map(b => b);
              return 0;
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);
    }

    /// <summary>A receiver the binder cannot type draws nothing: the rule
    /// determines positively or declines.</summary>
    [Fact]
    public void AReceiverTheBinderCannotType_DrawsNoRefusal()
    {
        var diagnostics = Analyze("""
            module Probe.Undetermined

            pure F(xs: List<Integer>): Integer {
              return xs.map(x => x).fold(0, acc => v => acc + v);
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);
    }

    /// <summary>
    /// Where the receiver COMES FROM. The rule reads a receiver
    /// <c>ExpressionTypes</c> types, and that binder types some spellings and
    /// not others — so what bounds the site set is the receiver's provenance,
    /// not the member table. A form the binder does not type records no site
    /// and draws no refusal, which is the correct decline: this rule
    /// determines positively or says nothing. What answers such a site instead
    /// is the emitter's own positive lowering, which writes the Trulic name
    /// into C#; that mechanism is issue #810 and it is not this change's.
    /// </summary>
    public static readonly string[] TypedProvenances =
        ["parameter", "let", "field", "call-result", "alias-chain"];

    /// <summary>The provenance forms the binder does not type. Baselined, not
    /// accepted: each cell asserts the emitted C# does NOT compile, so closing
    /// #810 for a form turns its cell red and moves it to the list above.
    /// </summary>
    public static readonly string[] UntypedProvenances =
        ["lambda-parameter", "index", "arm-binding"];

    /// <summary>The issue that owns the lowering a declined site falls to.
    /// Data rather than prose, so the baseline names what would close it.
    /// </summary>
    private const int EmitterFallthroughIssue = 810;

    public static TheoryData<string> TypedProvenanceCells()
    {
        var data = new TheoryData<string>();
        foreach (var name in TypedProvenances) data.Add(name);
        return data;
    }

    public static TheoryData<string> UntypedProvenanceCells()
    {
        var data = new TheoryData<string>();
        foreach (var name in UntypedProvenances) data.Add(name);
        return data;
    }

    /// <summary>
    /// Both halves of the axis, and nothing between them: every form this grid
    /// names has a fixture, and a form named twice would be classified twice.
    /// A provenance added to either list with no fixture fails here rather
    /// than passing silently in whichever half it was put.
    /// </summary>
    [Fact]
    public void TheProvenanceAxis_ClassifiesEveryFormItCarries()
    {
        var all = TypedProvenances.Concat(UntypedProvenances).ToList();

        Assert.Equal(all.Count, all.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(5, TypedProvenances.Length);
        Assert.Equal(3, UntypedProvenances.Length);
        foreach (var provenance in all) Assert.NotNull(ProvenanceFixture(provenance));
    }

    [Theory]
    [MemberData(nameof(TypedProvenanceCells))]
    public void AReceiverTheBinderTypes_IsSilentAndCompiles(string provenance)
    {
        var module = TrulicParser.Parse(ProvenanceFixture(provenance));

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        CompileOrFail(module, $"A `{provenance}` receiver's member does not compile");
    }

    [Theory]
    [MemberData(nameof(UntypedProvenanceCells))]
    public void AReceiverTheBinderDoesNotType_IsBaselinedAgainstItsOwnIssue(string provenance)
    {
        var module = TrulicParser.Parse(ProvenanceFixture(provenance));
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);
        Assert.False(
            Compiles(module),
            $"A `{provenance}` receiver now compiles. Issue #{EmitterFallthroughIssue} is "
            + "closed for this form: move it to `TypedProvenances`.");
    }

    /// <summary>One module per provenance, each spelling a member of a byte
    /// string on a receiver that reaches the rule a different way.</summary>
    private static string ProvenanceFixture(string provenance) => provenance switch
    {
        "parameter" => """
            module Probe.ProvParameter

            pure F(d: Bytes): Bytes
              verify "v" { (Bytes.FromHex("0102")) == Bytes.FromHex("01") }
            {
              return d.take(1);
            }
            """,
        "let" => """
            module Probe.ProvLet

            pure F(d: Bytes): Bytes
              verify "v" { (Bytes.FromHex("0102")) == Bytes.FromHex("01") }
            {
              let e = d;
              return e.take(1);
            }
            """,
        "field" => """
            module Probe.ProvField

            shape Holder {
              Data: Bytes

              example E { Data: Bytes.FromHex("0102") }
            }

            pure F(h: Holder): Bytes
              verify "v" { (Holder.E) == Bytes.FromHex("01") }
            {
              return h.Data.take(1);
            }
            """,
        "call-result" => """
            module Probe.ProvCall

            pure H(d: Bytes): Bytes
              verify "v" { (Bytes.FromHex("01")) == Bytes.FromHex("01") }
            {
              return d;
            }

            pure F(d: Bytes): Bytes
              verify "v" { (Bytes.FromHex("0102")) == Bytes.FromHex("01") }
            {
              return H(d).take(1);
            }
            """,
        "alias-chain" => """
            module Probe.ProvAlias

            type Digest: Bytes

            type Fingerprint: Digest

            pure F(d: Fingerprint): Bytes
              verify "v" { (Bytes.FromHex("0102")) == Bytes.FromHex("01") }
            {
              return d.take(1);
            }
            """,
        "lambda-parameter" => """
            module Probe.ProvLambda

            pure F(xs: List<Bytes>): List<Bytes>
              verify "v" { ([Bytes.FromHex("0102")]) == [Bytes.FromHex("01")] }
            {
              return xs.map(b => b.take(1));
            }
            """,
        "index" => """
            module Probe.ProvIndex

            pure F(xs: List<Bytes>): Bytes
              verify "v" { ([Bytes.FromHex("0102")]) == Bytes.FromHex("01") }
            {
              return xs[0].take(1);
            }
            """,
        "arm-binding" => """
            module Probe.ProvArm

            shape Holder {
              Maybe: Option<Bytes>

              example E { Maybe: Some(Bytes.FromHex("0102")) }
            }

            pure F(h: Holder): Bytes
              verify "v" { (Holder.E) == Bytes.FromHex("0201") }
            {
              return match h.Maybe {
                Some(b) => b.reverse
                None => Bytes.Empty
              };
            }
            """,
        _ => throw new ArgumentOutOfRangeException(
            nameof(provenance), provenance,
            "The provenance axis gained a form with no fixture."),
    };

    /// <summary>The declared receiver type and the alias declarations it
    /// needs. Every hop wraps the value in one more record struct.</summary>
    private static (string Declared, string Aliases) Receiver(string receiver) => receiver switch
    {
        "Bytes" => ("Bytes", ""),
        "alias" => ("Digest", "\ntype Digest: Bytes\n"),
        "alias-chain" => ("Fingerprint", "\ntype Digest: Bytes\ntype Fingerprint: Digest\n"),
        _ => throw new ArgumentOutOfRangeException(
            nameof(receiver), receiver, "unknown receiver axis value"),
    };

    /// <summary>
    /// A member applied to the RESULT of another. The inner member's type comes
    /// from the binder, and the outer member reads it to know its own receiver
    /// is still a byte string.
    /// </summary>
    [Fact]
    public void AMemberAppliedToAnotherMembersResult_IsSilentAndCompiles()
    {
        var module = TrulicParser.Parse("""
            module Probe.BytesChain

            pure Chain(d: Bytes): Bytes
              verify "the prefix, reversed" {
                (Bytes.FromHex("00ff7f")) == Bytes.FromHex("ff00")
              }
            {
              return d.take(2).reverse();
            }

            pure ParenlessChain(d: Bytes): Integer
              verify "the reversal has the same length" {
                (Bytes.FromHex("00ff7f")) == 3
              }
            {
              return d.reverse.length;
            }
            """);

        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        CompileOrFail(module, "A chained `Bytes` member emitted C# that does not compile");
    }

    /// <summary>
    /// A member the table CARRIES, spelled with an arity it does not take. The
    /// name alone is not the question, so the refusal reads the argument count
    /// beside it — in either spelling, because a parenless <c>d.take</c> is the
    /// same member at zero arguments.
    /// </summary>
    [Theory]
    [InlineData("d.take(1, 2)", "take", 1, 2)]
    [InlineData("d.drop()", "drop", 1, 0)]
    [InlineData("d.reverse(1)", "reverse", 0, 1)]
    [InlineData("d.get(0, 1)", "get", 1, 2)]
    [InlineData("d.contains()", "contains", 1, 0)]
    [InlineData("d.take", "take", 1, 0)]
    [InlineData("d.drop", "drop", 1, 0)]
    [InlineData("d.get", "get", 1, 0)]
    [InlineData("d.contains", "contains", 1, 0)]
    public void ACarriedMemberAtTheWrongArity_IsRefused(
        string apply, string member, int takes, int passes)
    {
        var diagnostics = Analyze($$"""
            module Probe.BytesArity

            pure F(d: Bytes): Bytes {
              let x = {{apply}};
              return d;
            }
            """);

        var refusal = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        Assert.Equal(
            $"'{member}' on a 'Bytes' takes {Count(takes)}; this spelling passes {Count(passes)}.",
            refusal.Message);
        Assert.Equal(4, refusal.Location.Line);
    }

    private static string Count(int n) => n == 1 ? "1 argument" : $"{n} arguments";

    /// <summary>
    /// A call-spelled time member on a byte string. `TemporalMemberAnalyzer`
    /// owns those names and says where the member DOES live, so this rule
    /// subtracts them: one mistake, one report.
    /// </summary>
    [Fact]
    public void ATimeMemberOnAByteString_IsRefusedOnceByItsOwner()
    {
        var diagnostics = Analyze("""
            module Probe.BytesTemporal

            pure F(d: Bytes): Integer {
              let x = d.plus(1);
              return 0;
            }
            """);

        var atSite = diagnostics
            .Where(d => d.Location.Line == 4 && d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var refusal = Assert.Single(atSite);
        Assert.Equal(DiagnosticCodes.TemporalMemberReceiver, refusal.Code);
    }

    /// <summary>Whether the module's emitted C# builds. The baselined half of
    /// the provenance axis reads this rather than failing on it.</summary>
    private static bool Compiles(Trulic.Compiler.Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "BytesGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        return compilation.Emit(peStream).Success;
    }

    private static void CompileOrFail(Trulic.Compiler.Ast.ModuleDecl module, string because)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "BytesGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, because);
    }

    private static (string Result, string Apply, string Expected) Spelling(string member) => member switch
    {
        "length" => ("Integer", "d.length", "2"),
        "get" => ("Option<Byte>", "d.get(0)", "Some(0)"),
        "contains" => ("Boolean", "d.contains(0)", "true"),
        "take" => ("Bytes", "d.take(1)", "Bytes.FromHex(\"00\")"),
        "drop" => ("Bytes", "d.drop(1)", "Bytes.FromHex(\"ff\")"),
        "reverse" => ("Bytes", "d.reverse()", "Bytes.FromHex(\"ff00\")"),
        _ => throw new ArgumentOutOfRangeException(
            nameof(member), member,
            "BytesMembers gained a member with no spelling in this grid."),
    };

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
}
