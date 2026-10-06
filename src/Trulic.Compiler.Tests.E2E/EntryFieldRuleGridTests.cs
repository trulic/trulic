using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A rule that reads the declared base of an operand or a receiver
/// (<c>ExpressionTypes.BaseTypeOf</c> and the operand readings built on it)
/// judges a field of a map entry as it judges a value of the field's type
/// (#1136). A map entry has no name in a name-keyed scope, so only its bound
/// type types <c>kv.Key</c> and <c>kv.Value</c>.
/// <para>
/// The rule axis is the set of source files that read the declared base, found
/// by a scan of the compiler sources (<see cref="EveryReaderOfTheDeclaredBase_HasACell"/>).
/// Each reader has one or more templates over a receiver <c>X</c>. The
/// receiver axis is a parameter <c>probe</c> of the field's type, three
/// entry fields (<c>kv.Value</c> and <c>kv.Key</c> in a walk, and
/// <c>e.Value</c> in a <c>Some(e)</c> arm over <c>max</c>), and a conditional
/// over the parameter, which has no declared type either.
/// </para>
/// <para>
/// The parameter is the oracle. An entry field gets the parameter's
/// diagnostics, message for message with the receiver spelling replaced. A
/// clean cell compiles and runs to the parameter's result, which is
/// <c>true</c> for every clean template. <see cref="TheRefusals_ArePinned"/>
/// pins each refusal's whole message, so the two sides cannot move together.
/// </para>
/// </summary>
public sealed class EntryFieldRuleGridTests
{
    /// <summary>A literal of each field type.</summary>
    private static readonly Dictionary<string, string> Literals = new(StringComparer.Ordinal)
    {
        ["Boolean"] = "true",
        ["Date"] = "Date(\"2026-01-31\")",
        ["Decimal"] = "1.5",
        ["Duration"] = "Duration(\"PT1H\")",
        ["Instant"] = "Instant(\"2026-01-01T00:30:00Z\")",
        ["Integer"] = "1",
        ["String"] = "\"b\"",
    };

    /// <summary>One template: the reader it exercises, the field type, the
    /// Boolean expression over <c>X</c>, and the code it is refused with, or
    /// null for a clean template.</summary>
    private sealed record Template(string Reader, string Type, string Expression, string? Code);

    /// <summary>
    /// The templates, by name. A reader that only lowers or types has clean
    /// templates, and a reader that refuses has a refused one and, where its
    /// operation has a legal form, a clean one.
    /// </summary>
    private static readonly Dictionary<string, Template> Templates = new(StringComparer.Ordinal)
    {
        // The binder: the result of a time member on the field, and a member
        // on that result.
        ["binder-plusClamping-Month"] = new("ExpressionTypes", "Date",
            "X.plusClamping(CalendarDuration.Months(1)).Month == 2", null),
        ["binder-in-Date"] = new("ExpressionTypes", "Instant",
            "X.in(Zone.Utc).Date == Date(\"2026-01-01\")", null),
        // The lowering of a time member.
        ["members-plusClamping-text"] = new("TemporalMembers", "Date",
            "X.plusClamping(CalendarDuration.Months(1)).text.length == 10", null),
        ["members-daysUntil"] = new("TemporalMembers", "Date",
            "X.daysUntil(Date(\"2026-02-01\")) == 1", null),
        // A parenless time member, which the receiver spells as a dotted path.
        ["members-startOfMonth"] = new("TemporalMembers", "Date",
            "X.startOfMonth == Date(\"2026-01-01\")", null),
        ["members-Year"] = new("TemporalMembers", "Date", "X.Year == 2026", null),
        // The time member rule, on the receiver and on the argument.
        ["member-rule-receiver"] = new("TemporalMemberAnalyzer", "Date",
            "X.in(Zone.Utc) == X", DiagnosticCodes.TemporalMemberReceiver),
        ["member-rule-argument"] = new("TemporalMemberAnalyzer", "Integer",
            "Instant(\"2026-01-01T00:30:00Z\").in(X).Date == Date(\"2026-01-01\")",
            DiagnosticCodes.TemporalMemberArgument),
        // A time member that can reject.
        ["rejection-plus"] = new("TemporalRejectionSites", "Date",
            "X.plus(CalendarDuration.Months(1)) == X", DiagnosticCodes.UnhandledRejection),
        // A window times a count.
        ["scaling"] = new("TemporalScaling", "Duration", "X * 2 == Duration(\"PT2H\")", null),
        // Arithmetic and order over a scalar that carries neither.
        ["scalar-plus"] = new("ScalarArithmeticAnalyzer", "Boolean", "X + 1 == 2",
            DiagnosticCodes.UndefinedScalarArithmetic),
        ["scalar-order"] = new("ScalarArithmeticAnalyzer", "Boolean", "X < 1",
            DiagnosticCodes.UndefinedScalarArithmetic),
        ["scalar-negate"] = new("ScalarArithmeticAnalyzer", "Boolean", "-X == X",
            DiagnosticCodes.UndefinedScalarArithmetic),
        ["scalar-clean"] = new("ScalarArithmeticAnalyzer", "Integer", "X + 1 == 2", null),
        // An equality across two types.
        ["equality"] = new("ScalarEqualityAnalyzer", "String", "X == 1",
            DiagnosticCodes.MismatchedScalarEquality),
        // Time arithmetic.
        ["temporal-plus"] = new("TemporalArithmeticAnalyzer", "Instant", "X + 1 == X",
            DiagnosticCodes.UndefinedTemporalArithmetic),
        ["temporal-negate"] = new("TemporalArithmeticAnalyzer", "Duration", "-X == X",
            DiagnosticCodes.UndefinedTemporalArithmetic),
        ["temporal-clean"] = new("TemporalArithmeticAnalyzer", "Instant",
            "X + Duration(\"PT1H\") > X", null),
        // A concatenation that renders a value.
        ["render"] = new("ImplicitRenderingAnalyzer", "Integer", "\"a\" + X == \"a1\"",
            DiagnosticCodes.ImplicitRendering),
        ["render-clean"] = new("ImplicitRenderingAnalyzer", "String", "\"a\" + X == \"ab\"", null),
        // A literal that takes the other operand's type.
        ["literal-date"] = new("ScalarLiteralOperands", "Date", "X == \"2026-01-31\"", null),
        ["literal-decimal"] = new("ScalarLiteralOperands", "Decimal", "X > 1", null),
    };

    /// <summary>
    /// The readers with no cell, and why. Each reads the declared base in a
    /// tier this grid does not reach.
    /// </summary>
    private static readonly Dictionary<string, string> Omitted = new(StringComparer.Ordinal)
    {
        // A mutation keeps or swaps an operator by its operands' bases. A
        // missed base only withholds a variant, and no diagnostic or lowering
        // follows from it.
        ["MutationVariantGenerator"] = "mutation variants, no diagnostic or lowering",
        // A rounded division over an entry field is a proof refusal, which a
        // Verification.Tests fixture owns.
        ["ProofRefusalPredicate"] = "proof tier",
    };

    /// <summary>
    /// The receivers: the parameter oracle and the three entry fields. Each
    /// gives the declaration of <c>F</c> over a field type, the expression that
    /// replaces <c>X</c>, and the argument <c>Run</c> passes.
    /// </summary>
    private static (string Parameter, string Receiver, string Argument, string Body) Receiver(
        string receiver, string type)
    {
        var literal = Literals[type];
        return receiver switch
        {
            "parameter" => ($"probe: {type}", "probe", literal, "return T;"),
            "Value" => ($"m: Map<String, {type}>", "kv.Value", $"Map<String, {type}> {{ \"a\": {literal} }}",
                "return m.any(kv => T);"),
            "Key" => ($"m: Map<{type}, Integer>", "kv.Key", $"Map<{type}, Integer> {{ {literal}: 1 }}",
                "return m.any(kv => T);"),
            "arm" => ($"m: Map<String, {type}>", "e.Value", $"Map<String, {type}> {{ \"a\": {literal} }}",
                "return match m.max(kv => kv.Key) {\n    Some(e) => T\n    None => false\n  };"),
            // A receiver with no declared type that is no entry field.
            "conditional" => ($"probe: {type}", "(if (true) { probe } else { probe })", literal, "return T;"),
            _ => throw new ArgumentOutOfRangeException(nameof(receiver), receiver),
        };
    }

    private static readonly string[] EntryFields = ["Value", "Key", "arm", "conditional"];

    private static string Source(string module, string receiver, Template template)
    {
        var (parameter, spelled, argument, body) = Receiver(receiver, template.Type);
        var expression = template.Expression.Replace("X", spelled, StringComparison.Ordinal);
        return $$"""
            module Probe.{{module}}

            pure F({{parameter}}): Boolean {
              {{body.Replace("T", expression, StringComparison.Ordinal)}}
            }

            pure Run(): Boolean {
              return F({{argument}});
            }
            """;
    }

    /// <summary>Each error, as its code and its message with the receiver
    /// named <c>probe</c>: its spelling, or the words a message uses for a
    /// conditional.</summary>
    private static List<string> Errors(Trulic.Compiler.Ast.ModuleDecl module, string spelled) =>
        SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message.Replace(spelled, "probe", StringComparison.Ordinal)
                .Replace("if (…)", "probe", StringComparison.Ordinal)}")
            .Order(StringComparer.Ordinal)
            .ToList();

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var template in Templates.Keys.Order(StringComparer.Ordinal))
            foreach (var receiver in EntryFields)
                data.Add(template, receiver);
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(22 * 4, Cells().Count);

    /// <summary>
    /// The rule axis is every file that reads the declared base, found by a
    /// scan of the sources that is independent of the templates: a new reader
    /// fails here until it has a template or an omission reason.
    /// </summary>
    [Fact]
    public void EveryReaderOfTheDeclaredBase_HasACell()
    {
        var root = GoldenFile.RepoRoot();
        var call = new Regex(
            @"\b(ExpressionTypes\.)?(BaseTypeOf|OperandBaseTypes|ArithmeticOperands?|TargetTypedLiteralOperand)\(",
            RegexOptions.CultureInvariant);
        var readers = new[] { "Trulic.Compiler", "Trulic.Verification", "Trulic.Lsp", "Trulic.Cli" }
            .SelectMany(project => Directory.EnumerateFiles(
                Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
            .Where(path => File.ReadLines(path).Any(line =>
                !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                && call.Matches(line).Any(m => m.Groups[1].Success
                    || Path.GetFileName(path) == "ExpressionTypes.cs")))
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(
            Templates.Values.Select(t => t.Reader).Concat(Omitted.Keys).Distinct().Order(StringComparer.Ordinal),
            readers);
    }

    /// <summary>
    /// An entry field is judged as the parameter is judged, and a clean cell
    /// runs to the parameter's result.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void AnEntryField_IsJudgedAndRunsAsAValue(string name, string receiver)
    {
        var template = Templates[name];
        var oracleSource = Source("FieldOracle", "parameter", template);
        var oracle = TrulicParser.Parse(oracleSource);
        var expected = Errors(oracle, "probe");
        Assert.Equal(template.Code is null ? [] : [template.Code],
            expected.Select(e => e[..e.IndexOf(':', StringComparison.Ordinal)]).ToList());

        var source = Source("EntryField", receiver, template);
        var module = TrulicParser.Parse(source);
        var actual = Errors(module, Receiver(receiver, template.Type).Receiver);
        Assert.True(expected.SequenceEqual(actual),
            $"`{template.Expression}` over {receiver}: analysis gives\n  {string.Join("\n  ", actual)}\n"
            + $"and the parameter gives\n  {string.Join("\n  ", expected)}\n{source}");
        if (template.Code is not null) return;

        Assert.True(RunOf(oracle, "FieldOracle"));
        Assert.True(RunOf(module, "EntryField"), $"`{template.Expression}` over {receiver} runs to false.\n{source}");
    }

    /// <summary>The whole message of each refusal on the parameter, which an
    /// entry field must equal.</summary>
    [Fact]
    public void TheRefusals_ArePinned()
    {
        var messages = Templates
            .Where(pair => pair.Value.Code is not null)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key + " " + string.Join(" | ",
                Errors(TrulicParser.Parse(Source("FieldOracle", "parameter", pair.Value)), "probe")))
            .ToList();
        Assert.True(PinnedRefusals.SequenceEqual(messages),
            "The refusals are now:\n" + string.Join("\n", messages));
    }

    private static readonly string[] PinnedRefusals =
    [
        "equality TRULIC2116: `String == Integer` is not an equality this language defines. A `String` "
            + "is not an `Integer`, and this language defines no conversion between them.",
        "member-rule-argument TRULIC2113: `.in` takes a `Zone`, and `probe` is an `Integer`.",
        "member-rule-receiver TRULIC2111: `.in` is defined on an `Instant`, and `probe` is a `Date`. A "
            + "`Date`, a `Time` and a `DateTime` carry no zone already, so they need no projection.",
        "rejection-plus TRULIC2027: Function 'F' calls `.plus(CalendarDuration)` on a `Date`, which "
            + "rejects 'CalendarShiftFault', but 'F' does not declare a rejects clause. "
            + "`.plusClamping(CalendarDuration)` is total",
        "render TRULIC2106: `String + Integer` renders the `Integer` with a format the domain never "
            + "chose. The emitted concatenation calls the host's `ToString()` under the ambient culture, so "
            + "one value produces different text on different machines. Concatenate `String` with `String`, "
            + "and state the format where the text is built.",
        "scalar-negate TRULIC2117: `-Boolean` is not an operation this language defines. A `Boolean` is "
            + "not a quantity, so it has no sign to flip.",
        "scalar-order TRULIC2117: `Boolean < Integer` is not an operation this language defines. A "
            + "`Boolean` is not a quantity, so it does not combine with an `Integer`. A `Boolean` compares "
            + "with `==` and `!=` and nothing else.",
        "scalar-plus TRULIC2117: `Boolean + Integer` is not an operation this language defines. A "
            + "`Boolean` is not a quantity, so it does not combine with an `Integer`. A `Boolean` compares "
            + "with `==` and `!=` and nothing else.",
        "temporal-negate TRULIC2107: `-Duration` is not an operation this language defines. A window is "
            + "not signed here. Subtract the shorter `Duration` from the longer one.",
        "temporal-plus TRULIC2107: `Instant + Integer` is not an operation this language defines. The "
            + "defined operations are `Instant + Duration`, `Instant - Duration`, `Duration + Duration`, "
            + "`Duration - Duration`, `Instant - Instant` and `Duration * Integer`.",
    ];

    private static bool RunOf(Trulic.Compiler.Ast.ModuleDecl module, string name)
    {
        var emitted = CSharpEmitter.Emit(module, [module]).ToList();
        var compilation = CSharpCompilation.Create(
            "EntryField_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, $"Probe.{name} does not compile");
        return (bool)Assembly.Load(pe.ToArray())
            .GetType($"Probe.{name}.{name}Functions")!
            .GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [])!;
    }
}
