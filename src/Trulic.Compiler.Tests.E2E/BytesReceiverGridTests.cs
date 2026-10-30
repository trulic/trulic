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

    /// <summary>Derived from the SPELLING set, not from the names crossed with
    /// both spellings: a time member is refused in the parenless spelling only,
    /// and crossing names would leave those cells uncommitted.</summary>
    public static TheoryData<string, string> RefusedBySpelling()
    {
        var data = new TheoryData<string, string>();
        foreach (var (member, spelling) in BytesMembers.RefusedSpellings)
            data.Add(member, spelling);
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
    [InlineData("List<Integer>", "xs.map(x => x + 1).Length", "[1, 2]", "2")]
    [InlineData("List<Integer>", "xs.filter(x => x > 0).Length", "[1, 2]", "2")]
    [InlineData("List<Integer>", "xs.fold(0, acc => x => acc + x)", "[1, 2]", "3")]
    [InlineData("List<Integer>", "xs.sort(x => x).Length", "[2, 1]", "2")]
    [InlineData("String", "xs.split(\",\").Length", "\"a,b\"", "2")]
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
    /// A cyclic alias in front of the hop walk. TRULIC2127 refuses the cycle, but
    /// analysis continues, so the walk's own record of the names it reached is
    /// what ends it. The cell asks first that analysis RETURNS — a walk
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
    /// A chain rooted in a shape `check`'s bare name. The root hop and every
    /// hop after it must be the same member path to the binder: reading only
    /// the member-access spelling typed the root and lost the rest, so the
    /// outer member took the collection lowering on a program analysis
    /// accepted.
    /// <para>
    /// The reach is one member deep PER SEGMENT, which is what the emitter can
    /// key a lowering on: `Data.take(1).Reverse` is three nodes with three
    /// spans, and `Data.Reverse.Length` is one three-segment name with no
    /// node for its prefix. The second is
    /// probes/961-parenless-hop-in-a-check-chain, whose manifest keys to this
    /// pull request and whose mechanism is #810's member fallthrough.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Data.take(1).Reverse.Length > 0")]
    [InlineData("Data.Reverse.take(1).Length > 0")]
    [InlineData("Data.take(1).Length > 0")]
    public void AChainOnACheckClauseRoot_IsSilentAndCompiles(string condition)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.CheckChain

            error BadBlob {
              Empty
            }

            shape Blob {
              Data: Bytes

              check {{condition}} rejects BadBlob.Empty

              example E { Data: Bytes.FromHex("0102") }
            }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        CompileOrFail(module, $"`{condition}` in a check clause does not compile");
    }

    /// <summary>The refusal half: a member a byte string does not carry, on the
    /// RESULT of one it does, inside the same root.</summary>
    [Fact]
    public void ARefusedMemberChainedOnACheckClauseRoot_IsRefused()
    {
        var diagnostics = Analyze("""
            module Probe.CheckChainRefusal

            error BadBlob {
              Empty
            }

            shape Blob {
              Data: Bytes

              check Data.Reverse.fold(0, acc => b => acc + b) > 0 rejects BadBlob.Empty

              example E { Data: Bytes.FromHex("0102") }
            }
            """);

        var refusal = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);
        Assert.Contains("'fold'", refusal.Message, StringComparison.Ordinal);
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
              return d.take(1).Reverse;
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
    [InlineData("d.drop(d.Length)")]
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
    /// One receiver node KIND, and what the rule does with it. A kind is
    /// <c>typed</c> when the binder resolves a byte string through it,
    /// <c>untyped</c> when it does not (baselined against #810),
    /// <c>refused</c> when the language rejects the spelling before the
    /// receiver question arises, <c>not-a-byte-string</c> when the kind can
    /// never carry one, and <c>not-spellable</c> when the grammar admits no
    /// receiver of that kind at all.
    /// </summary>
    /// <param name="StopsAt">
    /// For a <c>not-spellable</c> cell only: the token the parser stops on. The
    /// arm asserts the refusal lands THERE, at the receiver's own line — "the
    /// fixture does not parse" is satisfied by any typo, and three cells passed
    /// on one.
    /// </param>
    /// <param name="Refusal">
    /// For a <c>not-a-byte-string</c> cell that analysis refuses: the one
    /// diagnostic, code and whole message. TRULIC2122 when the receiver's own
    /// type carries no such member; TRULIC2115 when it carries the member and
    /// the typed result is no <c>Bytes</c> (<c>"ab".take(1)</c> is a
    /// <c>String</c>, #1084). Null for a cell analysis passes and the host
    /// refuses.
    /// </param>
    private sealed record ReceiverKind(
        string Classification, string Reason, string Fixture, string StopsAt = "",
        (string Code, string Message)? Refusal = null);

    /// <summary>
    /// Every expression kind the emitter lowers, classified as a receiver of a
    /// byte string's member. The POPULATION is derived, not written here —
    /// <see cref="EveryReceiverKindTheEmitterLowers_IsClassifiedWithAReason"/>
    /// reads it out of <c>ExpressionEmitter.Emit</c>'s IL, the same read
    /// <see cref="ExpressionKindTypingConvergenceTests"/> uses for the sibling
    /// resolver, so a kind added to the language arrives here unclassified
    /// rather than unnoticed. What is enumerated is the CLASSIFICATION of each
    /// derived kind, which is a measurement per kind and cannot be derived.
    /// </summary>
    private static readonly Dictionary<string, ReceiverKind> ReceiverKinds =
        new(StringComparer.Ordinal)
        {
            ["IdentifierExpr"] = new("typed",
                "a bound name — a parameter or a `let`. The declared type follows a typed "
                + "initializer, including an indexed element.",
                """
                module Probe.KindIdentifier

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.FromHex("0102")) == Bytes.FromHex("01") }
                {
                  return d.take(1);
                }
                """),
            ["MemberAccessExpr"] = new("typed",
                "a field hop. The field's declared type answers, where the subject it stands on "
                + "is itself typed.",
                """
                module Probe.KindMember

                shape Holder {
                  Data: Bytes

                  example E { Data: Bytes.FromHex("0102") }
                }

                pure F(h: Holder): Bytes
                  verify "v" { (Holder.E) == Bytes.FromHex("01") }
                {
                  return h.Data.take(1);
                }
                """),
            ["CallExpr"] = new("typed",
                "a call result. The callee's DECLARED return type answers, so this is the one "
                + "inheriting form that survives an untyped argument.",
                """
                module Probe.KindCall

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
                """),
            ["IndexExpr"] = new("typed",
                "an index into a declared List. The binder carries the collection's "
                + "element type (probes/961-receiver-from-an-index).",
                """
                module Probe.KindIndex

                pure F(xs: List<Bytes>): Bytes
                  verify "v" { ([Bytes.FromHex("0102")]) == Bytes.FromHex("01") }
                {
                  return xs[0].take(1);
                }
                """),
            ["WithExpr"] = new("typed",
                "a `with` result. The binder preserves its base's full owned type, including "
                + "the type of a field hop off that result.",
                """
                module Probe.KindWith

                shape Holder {
                  Data: Bytes

                  example E { Data: Bytes.FromHex("0102") }
                }

                pure F(h: Holder): Bytes
                  verify "v" { (Holder.E) == Bytes.FromHex("01") }
                {
                  return (h with { Data: h.Data }).Data.take(1);
                }
                """),
            ["IfExpr"] = new("typed",
                "an `if` result (probes/961-receiver-from-an-if-result). The binder joins two "
                + "branches only when their full owned types agree.",
                """
                module Probe.KindIf

                pure F(d: Bytes, n: Integer): Bytes
                  verify "v" { (Bytes.FromHex("0102"), 1) == Bytes.FromHex("01") }
                {
                  let e = if (n > 0) { d } else { d };
                  return e.take(1);
                }
                """),
            ["QualifiedIdentifierExpr"] = new("typed",
                "a qualified name, including the built-in constructor `Bytes.Empty`. Each "
                + "segment types over the path before it, and the byte-string sites key a "
                + "segment by the path and its index (#1036).",
                """
                module Probe.KindQualified

                pure F(): Bytes
                  verify "v" { () == Bytes.Empty }
                {
                  return Bytes.Empty.take(1);
                }
                """),
            ["BinaryExpr"] = new("refused",
                "the language declares no operator over a byte string, so TRULIC2117 refuses the "
                + "spelling before a receiver exists to judge.",
                """
                module Probe.KindBinary

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.Empty) == Bytes.Empty }
                {
                  return (d + d).take(1);
                }
                """),
            ["UnaryExpr"] = new("refused",
                "no unary operator over a byte string either; TRULIC2117 for the same reason.",
                """
                module Probe.KindUnary

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.Empty) == Bytes.Empty }
                {
                  return (-d).take(1);
                }
                """),
            ["ItExpr"] = new("refused",
                "`it` names the subject of a check clause and TRULIC2069 refuses it in a "
                + "function body, so it reaches no receiver position here.",
                """
                module Probe.KindIt

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.Empty) == Bytes.Empty }
                {
                  return it.take(1);
                }
                """),
            ["ListExpr"] = new("not-a-byte-string",
                "a list literal is target-typed into a `Bytes` SLOT, and a receiver position "
                + "gives it no target, so the receiver is a list. The `List<Integer>` result fills "
                + "no `Bytes` slot (#1143).",
                """
                module Probe.KindList

                pure F(): Bytes
                  verify "v" { () == Bytes.Empty }
                {
                  return [0x00, 0xff].take(1);
                }
                """,
                Refusal: (DiagnosticCodes.ScalarSlotTypeMismatch,
                    "a value of type `List<Integer>` cannot fill the `Bytes` slot required here: a value of "
                    + "type `List<Integer>` is not a `Bytes`, and this language defines no conversion "
                    + "between them.")),
            ["SomeExpr"] = new("not-a-byte-string",
                "an `Option` around a byte string is an `Option`, and the members it carries "
                + "are the option's; the payload reaches this rule through an arm binding.",
                """
                module Probe.KindSome

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.Empty) == Bytes.Empty }
                {
                  return Some(d).take(1);
                }
                """,
                // `Some(d)` is an `Option<Bytes>` (#1131), so the receiver rule
                // answers for it.
                Refusal: (DiagnosticCodes.IntrinsicMemberReceiver,
                    "'take' is not a member of 'Option'. 'Option' carries no intrinsic member; every "
                    + "value carries 'Text'.")),
            ["NoneExpr"] = new("not-a-byte-string",
                "an empty `Option`, whatever the slot around it declares; the same reason its "
                + "`Some` sibling carries none of a byte string's members.",
                """
                module Probe.KindNone

                pure F(): Bytes
                  verify "v" { () == Bytes.Empty }
                {
                  return None.take(1);
                }
                """,
                // No slot types the `None`, so the typing pass refuses it
                // before any receiver rule reads it (#1241).
                Refusal: (DiagnosticCodes.TypeNotInferred, "the type of `None` cannot be inferred here")),
            ["ConstructExpr"] = new("not-a-byte-string",
                "a construction builds a shape or an entity, never a scalar.",
                """
                module Probe.KindConstruct

                shape Holder {
                  Data: Bytes

                  example E { Data: Bytes.Empty }
                }

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.Empty) == Bytes.Empty }
                {
                  return (Holder { Data: d }).take(1);
                }
                """,
                // A `Holder` carries no `take`, so the call has no type and
                // the typing pass refuses it (#1241).
                Refusal: (DiagnosticCodes.TypeNotInferred,
                    "the type of `Holder { Data: d }.take(1)` cannot be inferred here")),
            ["LiteralExpr"] = new("not-a-byte-string",
                "a byte string has no literal spelling (§10.1), so a literal receiver is some "
                + "other scalar.",
                """
                module Probe.KindLiteral

                pure F(): Bytes
                  verify "v" { () == Bytes.Empty }
                {
                  return "ab".take(1);
                }
                """,
                Refusal: (DiagnosticCodes.ScalarSlotTypeMismatch,
                    "a `String` cannot fill the `Bytes` slot required here: a `String` is not a "
                    + "`Bytes`, and this language defines no conversion between them.")),
            ["RoundedExpr"] = new("not-a-byte-string",
                "a rounded term answers a number, so the receiver is a number. Spelled "
                + "`a / b rounded HalfUp to n`, as `ExpressionKindTypingConvergenceTests.Kinds` "
                + "carries it.",
                """
                module Probe.KindRounded

                pure F(a: Decimal): Bytes
                  verify "v" { (2.0) == Bytes.Empty }
                {
                  return (a / 2.0 rounded HalfUp to 2).take(1);
                }
                """,
                // The binder types a rounded term where it stands (#749), so
                // the receiver rule answers for it.
                Refusal: (DiagnosticCodes.IntrinsicMemberReceiver,
                    "'take' is not a member of 'Decimal'. 'Decimal' carries no intrinsic member; every "
                    + "value carries 'Text'.")),
            ["MatchExpr"] = new("typed",
                "a `match` result whose arms all resolve to the same owned `Bytes` type "
                + "(probes/961-receiver-from-a-match-result); its ARM BINDING is a separate "
                + "root on the axis below. Arms are newline-separated, which is the spelling "
                + "`ExpressionKindTypingConvergenceTests.Kinds` carries.",
                """
                module Probe.KindMatch

                pure F(o: Option<Bytes>): Bytes
                  verify "v" { (Some(Bytes.FromHex("0102"))) == Bytes.FromHex("01") }
                {
                  return (match o {
                    Some(b) => b
                    None => Bytes.Empty
                  }).take(1);
                }
                """),
            ["LambdaExpr"] = new("not-spellable",
                "a lambda is an argument, not an operand a member hangs off; its PARAMETER is "
                + "a root on the axis below.",
                """
                module Probe.KindLambda

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.Empty) == Bytes.Empty }
                {
                  return (b => b).take(1);
                }
                """, StopsAt: "=>"),
            ["TableExpr"] = new("typed",
                "a decision-table result whose rows all resolve to the same owned `Bytes` type "
                + "(probes/961-receiver-from-a-table-result). A row is `(pattern) => result`, "
                + "the spelling `ExpressionKindTypingConvergenceTests.Kinds` carries.",
                """
                module Probe.KindTable

                pure F(d: Bytes, n: Integer): Bytes
                  verify "v" { (Bytes.FromHex("0102"), 1) == Bytes.FromHex("01") }
                {
                  return (table (n) {
                    (_) => d
                  }).take(1);
                }
                """),
            ["ExprStatement"] = new("not-spellable",
                "statement scaffolding; the grammar admits no statement in an operand "
                + "position.",
                """
                module Probe.KindExprStatement

                pure F(d: Bytes): Bytes
                  verify "v" { (Bytes.Empty) == Bytes.Empty }
                {
                  return (d;).take(1);
                }
                """, StopsAt: ";"),
            ["FieldAssignment"] = new("not-spellable",
                "an assignment inside a construction or a `with`, never an operand of its "
                + "own.",
                """
                module Probe.KindFieldAssignment

                shape Holder {
                  Data: Bytes

                  example E { Data: Bytes.Empty }
                }

                pure F(h: Holder): Bytes
                  verify "v" { (Holder.E) == Bytes.Empty }
                {
                  return (Data: h.Data).take(1);
                }
                """, StopsAt: ":"),
        };

    /// <summary>
    /// The token sequence each kind's fixture must contain, read off the
    /// spelling `ExpressionKindTypingConvergenceTests.Kinds` carries for the
    /// same kind. Only the kinds whose spelling a reviewer can get wrong —
    /// a bare `/.`, one-line `match` arms and a `| e |` table row each read as
    /// a grammar refusal while refusing nothing.
    /// </summary>
    private static readonly (string Kind, string Spelling)[] SiblingReceiverSpellings =
    [
        ("RoundedExpr", "rounded HalfUp to"),
        ("MatchExpr", "=> b None =>"),
        ("TableExpr", "(_) => d"),
        ("LambdaExpr", "b => b"),
    ];

    /// <summary>
    /// The gate. The population is read out of the emitter, so an expression
    /// kind the language gains arrives here as a failure rather than as a
    /// silence — the hazard this axis was hand-listed into for two rounds,
    /// where a `with` result and an `if` result declined exactly as the
    /// baselined forms did and no cell noticed.
    /// </summary>
    [Fact]
    public void EveryReceiverKindTheEmitterLowers_IsClassifiedWithAReason()
    {
        var lowered = ExpressionKindTypingConvergenceTests.EmitterExpressionKinds();

        // Non-vacuity: an IL read that stops seeing the switch would otherwise
        // pass this over an empty population.
        Assert.Contains("IndexExpr", lowered);
        Assert.Contains("WithExpr", lowered);
        Assert.True(lowered.Count >= 20, $"Derived only {lowered.Count} expression kinds.");

        var unclassified = lowered.Where(k => !ReceiverKinds.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(unclassified.Count == 0,
            "Expression kind(s) the emitter lowers have no receiver classification. Each must be "
            + "typed, untyped (baselined against #" + EmitterFallthroughIssue + "), refused, "
            + "not-a-byte-string or not-spellable, with a reason and a fixture: "
            + string.Join(", ", unclassified));

        var stale = ReceiverKinds.Keys.Where(k => !lowered.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "A receiver classification outlived the kind it excuses: " + string.Join(", ", stale));

        foreach (var (kind, cell) in ReceiverKinds)
        {
            Assert.True(cell.Reason.Length >= 40, $"'{kind}' carries no reason.");
            Assert.NotEmpty(cell.Fixture);
        }

        // The spelling itself, asserted rather than described. Each reason says
        // the fixture uses the spelling the sibling table carries; without this
        // that is a claim with no executable counterpart, and a fixture that
        // MISSPELLS its construct then reads as a grammar refusal it never
        // earned — which is what three cells did for a round.
        foreach (var (kind, spelling) in SiblingReceiverSpellings)
        {
            var flattened = System.Text.RegularExpressions.Regex.Replace(
                ReceiverKinds[kind].Fixture, @"\s+", " ");
            Assert.True(
                flattened.Contains(spelling, StringComparison.Ordinal),
                $"'{kind}' does not spell its construct the way "
                + "`ExpressionKindTypingConvergenceTests.Kinds` does. A misspelled fixture is "
                + "refused for a reason that has nothing to do with a receiver position, and "
                + $"the cell then proves nothing. Expected to contain: {spelling}");
        }
    }

    public static TheoryData<string> ReceiverKindCells()
    {
        var data = new TheoryData<string>();
        foreach (var kind in ExpressionKindTypingConvergenceTests.EmitterExpressionKinds()
                     .OrderBy(k => k, StringComparer.Ordinal))
        {
            data.Add(kind);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ReceiverKindCells))]
    public void AReceiverKind_BehavesAsItIsClassified(string kind)
    {
        var cell = ReceiverKinds[kind];

        if (cell.Classification == "not-spellable")
        {
            // WHERE the parser stops, not merely THAT it stops. "The fixture
            // does not parse" is satisfied by any typo, and a mis-spelled
            // construct then reads as a grammar refusal it never earned.
            var (parsed, parseDiagnostics) = TrulicParser.TryParse(cell.Fixture);
            Assert.Null(parsed);

            var receiverLine = 1 + Array.FindIndex(
                cell.Fixture.Split('\n'),
                l => l.Contains(".take(1)", StringComparison.Ordinal));
            // The FIRST refusal on that line: a parser recovers and reports a
            // cascade, and it is where it first stopped that says the grammar
            // refused this construct rather than something after it.
            var refusal = parseDiagnostics.FirstOrDefault(d => d.Location.Line == receiverLine);
            Assert.True(refusal is not null,
                $"'{kind}' reports no parse error on the receiver's own line {receiverLine}, so "
                + "the fixture is malformed somewhere else and the cell proves nothing. "
                + "Reported: " + string.Join("; ", parseDiagnostics.Select(d => d.Message)));
            Assert.Equal(DiagnosticCodes.UnexpectedToken, refusal!.Code);
            // The `found` clause, not the whole message: every refusal here opens
            // with "expected `)` to close the parenthesized expression", so a
            // bare `Contains` is satisfied by `)` — a token no fixture stops on
            // and the likeliest one to arrive by copy-paste.
            Assert.Contains(
                $"found `{cell.StopsAt}`", refusal.Message, StringComparison.Ordinal);
            return;
        }

        Assert.Equal("", cell.StopsAt);

        var module = TrulicParser.Parse(cell.Fixture);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        if (cell.Classification == "refused")
        {
            Assert.NotEmpty(errors);
            return;
        }

        // Every remaining classification says the RULE does not fire: typed
        // spellings are legal programs, and the other two carry no byte string.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.BytesMemberReceiver);

        if (cell.Classification == "typed")
        {
            Assert.Empty(errors);
            CompileOrFail(module, $"A `{kind}` receiver's member does not compile");
            return;
        }

        // A receiver that is not a byte string is refused in analysis when its
        // own type answers the member: TRULIC2122 or TRULIC2115, named per
        // cell with the whole message. That refusal answers the cell in full:
        // the byte-string rule stayed silent, asserted above, and the receiver
        // never reaches the host for the delta below to read.
        if (cell.Classification == "not-a-byte-string" && cell.Refusal is { } expected)
        {
            var only = Assert.Single(errors);
            Assert.True((only.Code, only.Message) == expected,
                $"'{kind}' expects {expected.Code} \"{expected.Message}\" and analysis gives "
                + $"{only.Code} \"{only.Message}\".");
            return;
        }
        Assert.True(errors.Count == 0,
            $"'{kind}' names no refusal and analysis gives: "
            + string.Join("; ", errors.Select(d => $"{d.Code} \"{d.Message}\"")));
        Assert.Empty(errors);

        // The two remaining classifications differ in WHAT the host refuses,
        // and that difference is their whole content: `untyped` says a byte
        // string is present and the rule did not see it, `not-a-byte-string`
        // says none is there. Asserting only "does not compile" makes them one
        // cell, and this delta moves kinds across exactly that seam.
        var failures = HostFailures(module);
        Assert.NotEmpty(failures);

        var onAByteString = failures.Any(
            m => m.Contains("'TrulicBytes'", StringComparison.Ordinal));
        if (cell.Classification == "untyped")
        {
            Assert.True(onAByteString,
                $"'{kind}' is classified untyped, so the receiver reaching the host must be a "
                + $"byte string. Issue #{EmitterFallthroughIssue} owns the lowering; if the "
                + "receiver is some other type the kind is `not-a-byte-string`. Host said: "
                + string.Join("; ", failures));
            return;
        }

        Assert.False(onAByteString,
            $"'{kind}' is classified not-a-byte-string, but the host refuses a member on a "
            + "`TrulicBytes` — the receiver IS a byte string, so the kind is `untyped` and "
            + $"belongs on the #{EmitterFallthroughIssue} baseline. Host said: "
            + string.Join("; ", failures));
    }

    /// <summary>
    /// Where the receiver COMES FROM. The rule reads a receiver
    /// <c>ExpressionTypes</c> types, and that binder types some spellings and
    /// not others — so what bounds the site set is the receiver's provenance,
    /// not the member table. A form the binder does not type records no site
    /// and draws no refusal, which is the correct decline: this rule
    /// determines positively or says nothing. What answers such a site instead
    /// is the emitter's own positive lowering, which writes the Trulic name
    /// into C#; issue #810 owns that mechanism for the remaining untyped forms.
    /// <para>
    /// Two axes, because two different things decide. <see cref="ReceiverKinds"/>
    /// is the receiver's node KIND, and its population is DERIVED from the
    /// kinds <c>ExpressionEmitter.Emit</c> lowers, so a kind added to the
    /// language arrives here unclassified rather than unnoticed. The lists
    /// below are the ROOT of a receiver's provenance, which the kind cannot
    /// answer: typedness is INHERITED, so a `let` or a field hop is typed only
    /// where the value beneath it is.
    /// </para>
    /// </summary>
    public static readonly string[] TypedProvenances =
    [
        "parameter", "let", "field", "call-result", "alias-chain", "check-clause",
        "lambda-parameter", "index", "let-over-index", "field-over-index", "if-result",
        "match-result", "table-result", "with-result", "qualified-name",
        // A `Some(x)` arm over a subject the binder types, a field here
        // (#1103).
        "arm-binding",
    ];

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

    /// <summary>
    /// The whole axis: every form this grid names has a fixture, and a form
    /// named twice would be classified twice. A provenance added with no
    /// fixture fails here rather than passing silently.
    /// </summary>
    [Fact]
    public void TheProvenanceAxis_ClassifiesEveryFormItCarries()
    {
        var all = TypedProvenances.ToList();

        Assert.Equal(all.Count, all.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(16, TypedProvenances.Length);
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
                Some(b) => b.Reverse
                None => Bytes.Empty
              };
            }
            """,
        "with-result" => """
            module Probe.ProvWith

            shape Holder {
              Data: Bytes

              example E { Data: Bytes.FromHex("0102") }
            }

            pure F(h: Holder): Bytes
              verify "v" { (Holder.E) == Bytes.FromHex("01") }
            {
              return (h with { Data: h.Data }).Data.take(1);
            }
            """,
        "if-result" => """
            module Probe.ProvIf

            pure F(d: Bytes, n: Integer): Bytes
              verify "v" { (Bytes.FromHex("0102"), 1) == Bytes.FromHex("01") }
            {
              let e = if (n > 0) { d } else { d };
              return e.take(1);
            }
            """,
        "qualified-name" => """
            module Probe.ProvQualified

            pure F(): Bytes
              verify "v" { () == Bytes.Empty }
            {
              return Bytes.Empty.take(1);
            }
            """,
        "let-over-index" => """
            module Probe.ProvLetOverIndex

            pure F(xs: List<Bytes>): Bytes
              verify "v" { ([Bytes.FromHex("0102")]) == Bytes.FromHex("01") }
            {
              let e = xs[0];
              return e.take(1);
            }
            """,
        // A shape's own `check` reads its field by BARE NAME, which parses as a
        // two-segment qualified name rather than a member access. Reading only
        // the member-access spelling left every VC root unjudged while the same
        // member on the same field was refused in a body.
        "check-clause" => """
            module Probe.ProvCheck

            error BadBlob {
              Empty
            }

            shape Blob {
              Data: Bytes

              check Data.Reverse.Length > 0 rejects BadBlob.Empty

              example E { Data: Bytes.FromHex("0102") }
            }
            """,
        "match-result" => """
            module Probe.ProvMatchResult

            pure F(o: Option<Bytes>): Bytes
              verify "v" { (Some(Bytes.FromHex("0102"))) == Bytes.FromHex("01") }
            {
              return (match o {
                Some(b) => b
                None => Bytes.Empty
              }).take(1);
            }
            """,
        "table-result" => """
            module Probe.ProvTableResult

            pure F(d: Bytes, n: Integer): Bytes
              verify "v" { (Bytes.FromHex("0102"), 1) == Bytes.FromHex("01") }
            {
              return (table (n) {
                (_) => d
              }).take(1);
            }
            """,
        "field-over-index" => """
            module Probe.ProvFieldOverIndex

            shape Holder {
              Data: Bytes

              example E { Data: Bytes.FromHex("0102") }
            }

            pure F(hs: List<Holder>): Bytes
              verify "v" { ([Holder.E]) == Bytes.FromHex("01") }
            {
              return hs[0].Data.take(1);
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
              return d.take(2).Reverse;
            }

            pure ParenlessChain(d: Bytes): Integer
              verify "the reversal has the same length" {
                (Bytes.FromHex("00ff7f")) == 3
              }
            {
              return d.Reverse.Length;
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

    /// <summary>
    /// A value member given an argument is one report, the spelling rule's
    /// (#1249): it is a value, and it takes no argument. The arity rule above
    /// does not report it a second time.
    /// </summary>
    [Fact]
    public void AValueMemberGivenAnArgument_IsTheSpellingRulesAlone()
    {
        var diagnostics = Analyze("""
            module Probe.BytesArity

            pure F(d: Bytes): Bytes {
              let x = d.Reverse(1);
              return d;
            }
            """).Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);

        var refusal = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.MemberSpelling, refusal.Code);
        Assert.Equal(
            "`Reverse` is a value, not a call: write `.Reverse` without parentheses. It takes no argument.",
            refusal.Message);
        Assert.Equal((4, 13), (refusal.Location.Line, refusal.Location.Column));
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

    /// <summary>The host's refusals of the module's emitted C#, empty when it
    /// builds. The receiver TYPE each message names is what separates an
    /// untyped byte string from a receiver that never was one.</summary>
    private static List<string> HostFailures(Trulic.Compiler.Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "BytesGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        return compilation.Emit(peStream).Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.GetMessage())
            .ToList();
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
        "Length" => ("Integer", "d.Length", "2"),
        "get" => ("Option<Integer>", "d.get(0)", "Some(0)"),
        "contains" => ("Boolean", "d.contains(0)", "true"),
        "take" => ("Bytes", "d.take(1)", "Bytes.FromHex(\"00\")"),
        "drop" => ("Bytes", "d.drop(1)", "Bytes.FromHex(\"ff\")"),
        "Reverse" => ("Bytes", "d.Reverse", "Bytes.FromHex(\"ff00\")"),
        _ => throw new ArgumentOutOfRangeException(
            nameof(member), member,
            "BytesMembers gained a member with no spelling in this grid."),
    };

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
}
