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

    [Fact]
    public void TheGrid_CoversTheWholeVocabulary() =>
        Assert.Equal(
            IntrinsicMemberCalls.All.Count,
            BytesMembers.Names.Count
                + BytesMembers.RefusedNames.Count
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

        var refusals = diagnostics
            .Where(d => d.Code == DiagnosticCodes.BytesMemberReceiver)
            .ToList();

        Assert.Single(refusals);
        Assert.Equal(DiagnosticSeverity.Error, refusals[0].Severity);
        Assert.Contains($"'{member}'", refusals[0].Message, StringComparison.Ordinal);
        Assert.Contains("'Bytes'", refusals[0].Message, StringComparison.Ordinal);
        Assert.Equal(4, refusals[0].Location.Line);
        Assert.True(refusals[0].Location.Column > 0);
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

    [Theory]
    [MemberData(nameof(Carried))]
    public void AMemberAByteStringCarries_IsSilentAndCompiles(string member)
    {
        var (result, apply, expected) = Spelling(member);
        var source = $$"""
            module Probe.BytesSilence

            pure F(d: Bytes): {{result}}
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
            $"A `Bytes` receiver's `{member}` emitted C# that does not compile");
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
