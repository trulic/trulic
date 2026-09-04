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

    [Theory]
    [MemberData(nameof(Refused))]
    public void AMemberAByteStringDoesNotCarry_IsRefusedOnce(string member)
    {
        var diagnostics = Analyze($$"""
            module Probe.BytesRefusal

            pure F(d: Bytes): Integer {
              let x = d.{{member}}();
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
    /// The receiver decides, not the member's name: the same member on a list
    /// receiver is legal, so the rule must stay silent on it.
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
    /// A chain far deeper than anyone writes. The walk that counts the alias
    /// hops has no depth cap, because a cap needs a second answer for "I
    /// stopped counting" — and a caller reading one answer for two facts loses
    /// the byte string silently past it: no refusal, no shape, and the host
    /// meets the author. Forty hops is well past the 32 the capped walk
    /// admitted.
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
            $"'{member}' on a 'Bytes' takes {Count(takes)}; this call passes {Count(passes)}.",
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
