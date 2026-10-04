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
    /// <summary>The element and value types crossed, and the key types. An
    /// integer literal takes the type of its slot, so the <c>Int32</c> and
    /// <c>Decimal</c> instantiations compile a literal there.</summary>
    private static readonly string[] SlotTypes = ["Integer", "Int32", "Decimal", "String"];
    private static readonly string[] KeyTypes = ["String", "Integer", "Int32"];

    private static readonly Dictionary<string, string[]> Declared = new(StringComparer.Ordinal)
    {
        ["String"] = ["String"],
        ["List"] = [.. SlotTypes.Select(element => $"List<{element}>")],
        ["Map"] = [.. from key in KeyTypes from value in SlotTypes select $"Map<{key}, {value}>"],
        ["Instant"] = ["Instant"],
        ["DateTime"] = ["DateTime"],
        ["Time"] = ["Time"],
        ["Duration"] = ["Duration"],
    };

    private static string[] TypeArguments(string declared) =>
        declared.IndexOf('<') is var open and > 0
            ? declared[(open + 1)..^1].Split(", ")
            : [];

    /// <summary>A fitting argument: a literal, or a parameter of the slot
    /// type.</summary>
    private static string Fitting(IntrinsicArgument argument, string declared, bool literal)
    {
        var type = argument.Kind switch
        {
            IntrinsicArgumentKind.Exact => argument.Type!,
            IntrinsicArgumentKind.Element or IntrinsicArgumentKind.MapKey => TypeArguments(declared)[0],
            IntrinsicArgumentKind.MapValue => TypeArguments(declared)[1],
            _ => throw new ArgumentOutOfRangeException(nameof(argument)),
        };
        return (type, literal) switch
        {
            ("Integer" or "Int32", true) => "-1",
            ("Decimal", true) => "1",
            ("Integer", false) => "i",
            ("Int32", false) => "n",
            ("Decimal", false) => "d",
            ("String", true) => "\"a\"",
            ("String", false) => "s",
            ("Locale", _) => "Locale.Invariant",
            ("Duration", _) => "dur",
            _ => throw new ArgumentOutOfRangeException(nameof(argument), type),
        };
    }

    public static TheoryData<string, string, bool> Instantiations()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var (kind, declared) in Declared.SelectMany(entry => entry.Value.Select(d => (entry.Key, d))))
        {
            data.Add(kind, declared, true);
            data.Add(kind, declared, false);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Instantiations))]
    public void EveryRowWithFittingArguments_Compiles(string kind, string declared, bool literal)
    {
        var calls = IntrinsicMemberCalls.All.Order(StringComparer.Ordinal)
            .Select(member => (member, arguments: IntrinsicCallSignatures.ArgumentsOf(kind, member)))
            .Where(row => row.arguments is not null)
            .Select((row, i) =>
                $"  let x{i} = r.{row.member}({string.Join(", ", row.arguments!.Select(a => Fitting(a, declared, literal)))});")
            .ToList();
        Assert.NotEmpty(calls);

        var source = $$"""
            module Probe.Fitting

            pure F(r: {{declared}}, dur: Duration, i: Integer, n: Int32, d: Decimal, s: String): Integer {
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
