using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence half of <c>TRULIC2132</c> (#1082): every row of the policy
/// keyed by receiver kind and member, called with arguments that fit, is
/// analysis-clean and its emitted C# compiles. The rows are read from
/// <see cref="IntrinsicCallSignatures.ArgumentsOf"/>, and one program per
/// receiver kind holds them all. <c>IntrinsicArgumentTypeTests</c> holds the
/// refusal half.
/// </summary>
public sealed class IntrinsicArgumentTypeE2ETests
{
    private static readonly Dictionary<string, string> Declared = new(StringComparer.Ordinal)
    {
        ["String"] = "String",
        ["List"] = "List<Integer>",
        ["Map"] = "Map<String, Integer>",
        ["Instant"] = "Instant",
        ["DateTime"] = "DateTime",
        ["Time"] = "Time",
        ["Duration"] = "Duration",
    };

    private static string Fitting(IntrinsicArgument argument) => argument.Kind switch
    {
        IntrinsicArgumentKind.Exact => argument.Type switch
        {
            "Integer" => "1",
            "String" => "\"a\"",
            "Locale" => "Locale.Invariant",
            "Duration" => "dur",
            var other => throw new ArgumentOutOfRangeException(nameof(argument), other),
        },
        IntrinsicArgumentKind.Element or IntrinsicArgumentKind.MapValue => "1",
        IntrinsicArgumentKind.MapKey => "\"a\"",
        _ => throw new ArgumentOutOfRangeException(nameof(argument)),
    };

    public static TheoryData<string> Kinds()
    {
        var data = new TheoryData<string>();
        foreach (var kind in Declared.Keys) data.Add(kind);
        return data;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryRowWithFittingArguments_Compiles(string kind)
    {
        var calls = IntrinsicMemberCalls.All.Order(StringComparer.Ordinal)
            .Select(member => (member, arguments: IntrinsicCallSignatures.ArgumentsOf(kind, member)))
            .Where(row => row.arguments is not null)
            .Select((row, i) =>
                $"  let x{i} = r.{row.member}({string.Join(", ", row.arguments!.Select(Fitting))});")
            .ToList();
        Assert.NotEmpty(calls);

        var source = $$"""
            module Probe.Fitting

            pure F(r: {{Declared[kind]}}, dur: Duration): Integer {
            {{string.Join("\n", calls)}}
              return 0;
            }
            """;
        var parsed = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([parsed]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis reported errors:\n" + string.Join("\n", errors) + "\n" + source);

        var emitted = CSharpEmitter.Emit(parsed, [parsed]).ToList();
        var compilation = CSharpCompilation.Create(
            "Fitting_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "the emitted C# does not compile");
    }

    /// <summary>Every kind with a policy row is a kind this grid compiles.</summary>
    [Fact]
    public void EveryRowKind_IsCompiled() =>
        Assert.Empty(
            from kind in IntrinsicReceivers.JudgedKinds.Append(IntrinsicReceivers.Bytes).Distinct()
            from member in IntrinsicMemberCalls.All
            where IntrinsicCallSignatures.ArgumentsOf(kind, member) is not null
            where !Declared.ContainsKey(kind)
            select $"{kind}.{member}");
}
