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
    /// integer literal takes the type of its slot, so the <c>Decimal</c>
    /// instantiations compile a literal there.</summary>
    private static readonly string[] LiteralScalars =
        [.. CommonEmitter.StringLiteralScalarNames.Order(StringComparer.Ordinal)];
    private static readonly string[] SlotTypes = ["Integer", "Decimal", "Rational", "String", .. LiteralScalars];
    private static readonly string[] KeyTypes = ["String", "Integer"];

    private static readonly Dictionary<string, string[]> Declared = new(StringComparer.Ordinal)
    {
        ["String"] = ["String"],
        ["Integer"] = ["Integer"],
        ["Decimal"] = ["Decimal"],
        ["Rational"] = ["Rational"],
        ["List"] = [.. SlotTypes.Select(element => $"List<{element}>")],
        ["Map"] =
        [
            .. from key in KeyTypes from value in SlotTypes select $"Map<{key}, {value}>",
            .. LiteralScalars.Select(key => $"Map<{key}, Integer>"),
        ],
        ["Instant"] = ["Instant"],
        ["LocalDateTime"] = ["LocalDateTime"],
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
            (_, true) when LiteralText(type) is { } text => $"\"{text}\"",
            (_, false) when Variable(type) is { } variable => variable,
            ("Integer", true) => "-1",
            ("Decimal", true) => "1",
            ("Rational", true) => "1 / 3",
            ("Integer", false) => "i",
            ("Decimal", false) => "d",
            ("Rational", false) => "q",
            ("String", true) => "\"a\"",
            ("String", false) => "s",
            ("Locale", _) => "Locale.Invariant",
            _ => throw new ArgumentOutOfRangeException(nameof(argument), type),
        };
    }

    /// <summary>The text of a literal of each scalar a string literal
    /// spells, or null for another type. A scalar with no entry fails.</summary>
    private static string? LiteralText(string type) =>
        !LiteralScalars.Contains(type) ? null : type switch
        {
            "Uuid" => "11111111-1111-1111-1111-111111111111",
            "Instant" => "2026-01-01T00:00:00Z",
            "LocalDateTime" => "2026-01-01T09:30:00",
            "Date" => "2026-01-20",
            "Time" => "09:30:00",
            "Duration" => "PT1H",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type),
        };

    /// <summary>The parameter that has each literal scalar type.</summary>
    private static string? Variable(string type) => type switch
    {
        "Uuid" => "u",
        "Instant" => "at",
        "LocalDateTime" => "dt",
        "Date" => "day",
        "Time" => "tm",
        "Duration" => "dur",
        _ => null,
    };

    private const string Parameters =
        "dur: Duration, i: Integer, d: Decimal, q: Rational, s: String, "
        + "u: Uuid, at: Instant, dt: LocalDateTime, day: Date, tm: Time";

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
            // A `List<String>` member is its signature's TRULIC2120 on another element.
            .Where(row => row.arguments is not null
                && (!IntrinsicCallSignatures.Named(row.member).Any(s => s.ReceiverKind == IntrinsicReceiverKind.StringList)
                    || declared == "List<String>"))
            .Select((row, i) =>
                $"  let x{i} = r.{row.member}({string.Join(", ", row.arguments!.Select(a => Fitting(a, declared, literal)))});")
            .ToList();
        Assert.NotEmpty(calls);

        var source = $$"""
            module Probe.Fitting

            pure F(r: {{declared}}, {{Parameters}}): Integer {
              if (i == 0) { return 0; }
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

    /// <summary>A value of <paramref name="type"/> in a verify row, equal to
    /// the fitting literal and to the value <see cref="RowArguments"/> gives
    /// the parameter of that type.</summary>
    private static string RowValue(string type) => type switch
    {
        "Integer" => "0",
        "Decimal" => "1",
        "Rational" => "1 / 3",
        "String" => "\"a\"",
        _ when LiteralText(type) is { } text => $"{type}(\"{text}\")",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type),
    };

    private static string RowArguments =>
        string.Join(", ", new[] { "Duration", "Integer", "Decimal", "Rational", "String", "Uuid", "Instant", "LocalDateTime", "Date", "Time" }
            .Select(RowValue));

    private static string ReceiverValue(string declared)
    {
        var arguments = TypeArguments(declared);
        return declared.StartsWith("List<", StringComparison.Ordinal) ? $"[{RowValue(arguments[0])}]"
            : declared.StartsWith("Map<", StringComparison.Ordinal)
                ? $"{declared} {{ {RowValue(arguments[0])}: {RowValue(arguments[1])} }}"
                : RowValue(declared);
    }

    public static TheoryData<string, string> LiteralSlotInstantiations()
    {
        var data = new TheoryData<string, string>();
        foreach (var (kind, declared) in Declared.SelectMany(entry => entry.Value.Select(d => (entry.Key, d))))
            if (LiteralSlotCalls(kind, declared).Count > 0)
                data.Add(kind, declared);
        return data;
    }

    private static List<(string Member, IReadOnlyList<IntrinsicArgument> Arguments)> LiteralSlotCalls(
        string kind, string declared) =>
        [
            .. IntrinsicMemberCalls.All.Order(StringComparer.Ordinal)
                .Select(member => (member, arguments: IntrinsicCallSignatures.ArgumentsOf(kind, member)))
                .Where(row => row.arguments is { } arguments
                    && arguments.Any(a => LiteralScalars.Contains(SlotTypeOf(a, declared))))
                .Select(row => (row.member, row.arguments!)),
        ];

    private static string SlotTypeOf(IntrinsicArgument argument, string declared) => argument.Kind switch
    {
        IntrinsicArgumentKind.Exact => argument.Type!,
        IntrinsicArgumentKind.Element or IntrinsicArgumentKind.MapKey => TypeArguments(declared)[0],
        IntrinsicArgumentKind.MapValue => TypeArguments(declared)[1],
        _ => throw new ArgumentOutOfRangeException(nameof(argument)),
    };

    /// <summary>
    /// A string literal at a slot of a scalar it spells lowers to the value it
    /// names (#1115): each call with the literals gives what the same call
    /// with values of the slot types gives, and the rows run.
    /// </summary>
    [Theory]
    [MemberData(nameof(LiteralSlotInstantiations))]
    public void ALiteralAtAScalarSlot_LowersToTheValueItNames(string kind, string declared)
    {
        var functions = LiteralSlotCalls(kind, declared).Select((row, i) =>
        {
            // An index of 0, so `set` replaces the one element and the row runs.
            var literals = string.Join(", ", row.Arguments.Select(a =>
                SlotTypeOf(a, declared) is "Integer" ? "0" : Fitting(a, declared, literal: true)));
            var values = string.Join(", ", row.Arguments.Select(a => Fitting(a, declared, literal: false)));
            return $$"""
                pure F{{i}}(r: {{declared}}, {{Parameters}}): Boolean
                  verify "the literal names the value" { ({{ReceiverValue(declared)}}, {{RowArguments}}) == true }
                {
                  return r.{{row.Member}}({{literals}}) == r.{{row.Member}}({{values}});
                }
                """;
        }).ToList();

        BuiltInHeadE2ETests.AssertEveryRowPasses(
            functions.Count, "module Probe.LiteralSlot\n\n" + string.Join("\n\n", functions));
    }

    /// <summary>The probe that #1115 cites compiles and its row passes.</summary>
    [Fact]
    public void TheDurationLiteralProbe_Runs() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(1, File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes",
            "1082-a-duration-literal-at-an-argument", "Probe.trulic")));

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
