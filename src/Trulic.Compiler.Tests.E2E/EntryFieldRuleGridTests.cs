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
        ["Int32"] = "1",
        ["Price"] = "1.5",
        ["Status"] = "Status.Online",
        ["Bytes"] = "Bytes.FromHex(\"0102\")",
        ["Pt"] = "Pt { St: Status.Online }",
    };

    // A conditional at a parameter slot places each branch there, and the
    // narrowing rule refuses each branch, so the `narrowing` template skips
    // the conditional receiver: two diagnostics for two branches are not one
    // fault twice.

    /// <summary>The field types a map literal cannot key: a byte string is
    /// not orderable, and a construction is no key spelling. Their templates
    /// skip the <c>kv.Key</c> receiver.</summary>
    private static readonly HashSet<string> Unkeyed = new(StringComparer.Ordinal) { "Bytes", "Pt" };

    /// <summary>The declarations every probe module carries, for the
    /// templates over an alias, a union and a shape.</summary>
    private const string Declarations = """
        type Price: Decimal

        type Money: Decimal

        union Status {
          Online
          Offline
        }

        union Color {
          Red
          Blue
        }

        shape Pt {
          St: Status
        }

        pure Cost(): Money {
          return 1.5;
        }

        pure Plain(): Decimal {
          return 1.5;
        }

        pure Spend(x: Money): Boolean {
          return true;
        }

        pure Narrow(n: Int32): Boolean {
          return n > 0;
        }
        """;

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
        // The readers of the declared NAME (#1144 review): each judges or
        // lowers a value through `TypeNameOf`.
        ["string-order"] = new("StringOrdering", "String", "X < \"c\"", null),
        ["alias-mix-equality"] = new("AliasMixingAnalyzer", "Price", "X == Cost()",
            DiagnosticCodes.DistinctAliasMixing),
        ["alias-mix-decimal"] = new("ScalarEqualityAnalyzer", "Price", "X == Plain()",
            DiagnosticCodes.AliasBaseComparison),
        ["alias-mix-argument"] = new("AliasMixingAnalyzer", "Price", "Spend(X)",
            DiagnosticCodes.DistinctAliasMixing),
        ["narrowing"] = new("NumericNarrowingAnalyzer", "Integer", "Narrow(X)",
            DiagnosticCodes.ScalarSlotTypeMismatch),
        ["foreign-variant"] = new("ForeignVariantPatternAnalyzer", "Status",
            "match X {\n      Color.Red => true\n      _ => false\n    }", DiagnosticCodes.ForeignUnionVariantPattern),
        ["bytes-member"] = new("BytesMembers", "Bytes", "X.take(1).length == 1", null),
        ["with-variant"] = new("TypeChecker.ForeignVariantValues", "Pt",
            "(X with { St: Color.Red }).St == Status.Online",
            DiagnosticCodes.ForeignUnionVariantValue),
        ["receiver-rule"] = new("IntrinsicReceivers", "Integer", "X.keys.length > 0",
            DiagnosticCodes.IntrinsicMemberReceiver),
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
        ["ProofRefusalPredicate"] = "proof tier; ProofRefusalPredicateTests holds map fields",
        // The walk itself: a table column and a match subject read the plain
        // scope the walk is building, which carries no bound types yet.
        ["BoundSites"] = "the binder's own walk, over the scope it is building",
        // A verify row holds no walk, so it holds no receiver without a
        // declared type.
        ["ClaimRowComparison"] = "a verify row, which holds no walk",
        // A table over a receiver with no declared type yields no VC, which
        // is the safe direction; typing it moves VCs and their fingerprints.
        ["DecisionTableGenerator"] = "proof tier: the table declines",
        // The range rule judges a `check` clause, and its code is a warning,
        // which this grid does not read. IntegerRangeAnalyzerTests holds an
        // entry field and an element in each callback position (#1150).
        ["IntegerRangeAnalyzer"] = "a warning on a check clause; IntegerRangeAnalyzerTests holds the callbacks",
        // A match subject's domain is read from its bound type first; the
        // name is the flat-scope fallback. ForeignVariantPatternAnalyzer's
        // template crosses a match subject.
        ["TransitionAnalyzer"] = "reads the bound type before the name",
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
            // The whole entry, which is no value of the field's type (#1143).
            "entry" => ($"m: Map<String, {type}>", "kv", $"Map<String, {type}> {{ \"a\": {literal} }}",
                "return m.any(kv => T);"),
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

            {{Declarations}}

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
                .Replace("if (…)", "probe", StringComparison.Ordinal)
                .Replace("if (true) { probe } else { probe }", "probe", StringComparison.Ordinal)}")
            .Order(StringComparer.Ordinal)
            .ToList();

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var template in Templates.Keys.Order(StringComparer.Ordinal))
            foreach (var receiver in EntryFields)
                if ((receiver != "Key" || !Unkeyed.Contains(Templates[template].Type))
                    && (receiver != "conditional" || template != "narrowing"))
                    data.Add(template, receiver);
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(31 * 4 - 3, Cells().Count);

    /// <summary>
    /// The rule axis is every file that reads the declared base, found by a
    /// scan of the sources that is independent of the templates: a new reader
    /// fails here until it has a template or an omission reason.
    /// </summary>
    [Fact]
    public void EveryReaderOfTheDeclaredBase_HasACell()
    {
        var root = GoldenFile.RepoRoot();
        // The cause of #1136 is the name-keyed declared reading, so a reader
        // of either the base or the declared name is in the population.
        var call = new Regex(
            @"\b(ExpressionTypes\.)?(BaseTypeOf|BaseOrAggregateName|OperandBaseTypes|ArithmeticOperands?|TargetTypedLiteralOperand"
            + @"|ResolveDeclaredType|TypeNameOf)\(",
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
            .Select(name => name!)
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
        "alias-mix-argument TRULIC2093: argument 1 of `Spend` has type `Price`, but parameter `x` is "
            + "declared `Money` — distinct constrained aliases never coerce to each other",
        "alias-mix-decimal TRULIC2094: operator `==` compares `Price` with its base type `Decimal` — the "
            + "base operand has not passed `Price`'s validation, so the comparison crosses the alias's nominal "
            + "boundary",
        "alias-mix-equality TRULIC2093: operator `==` mixes distinct constrained aliases `Price` and "
            + "`Money` — sibling aliases are nominally distinct even when they share a base type, so comparing "
            + "them defeats the distinction the aliases exist to create",
        "equality TRULIC2116: `String == Integer` is not an equality this language defines. A `String` "
            + "is not an `Integer`, and this language defines no conversion between them.",
        "foreign-variant TRULIC2098: Pattern 'Red' is a variant of 'Color', not of 'Status' — the "
            + "declared union of match subject 'probe'. The arm can never match; name a variant of 'Status' or "
            + "remove it.",
        "member-rule-argument TRULIC2113: `.in` takes a `Zone`, and `probe` is an `Integer`.",
        "member-rule-receiver TRULIC2111: `.in` is defined on an `Instant`, and `probe` is a `Date`. A "
            + "`Date`, a `Time` and a `DateTime` carry no zone already, so they need no projection.",
        "narrowing TRULIC2115: an `Integer` cannot fill the `Int32` slot required here by parameter 'n' "
            + "of function 'Narrow': an `Integer` holds values an `Int32` cannot. Narrowing is never implicit "
            + "here — declare the value as an `Int32` (a `let` takes an annotation), or widen the slot.",
        "receiver-rule TRULIC2122: 'keys' is not a member of 'Integer'. 'Integer' carries no intrinsic "
            + "member; every value carries 'text'.",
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
        "with-variant TRULIC2099: Value 'Red' is a variant of 'Color', not of 'Status' — the declared "
            + "union of field 'St' of 'Pt'. The value can never be a 'Status'; use a variant of 'Status'.",
    ];

    public static TheoryData<string> WholeEntryCells()
    {
        var data = new TheoryData<string>();
        foreach (var template in Templates.Keys.Order(StringComparer.Ordinal))
            data.Add(template);
        return data;
    }

    /// <summary>
    /// The whole entry <c>kv</c> as the receiver of each template (#1143). An
    /// entry is no value of the field's type, so every template is refused in
    /// Trulic vocabulary, and no cell reaches the host. Each cell pins its
    /// whole errors.
    /// </summary>
    [Theory]
    [MemberData(nameof(WholeEntryCells))]
    public void AWholeEntry_IsRefusedInTrulicVocabulary(string name)
    {
        var source = Source("WholeEntry", "entry", Templates[name]);
        var actual = string.Join(" | ", SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .Order(StringComparer.Ordinal));
        Assert.True(WholeEntryRefusals.TryGetValue(name, out var expected) && expected == actual,
            $"`{Templates[name].Expression}` over a whole entry gives\n[\"{name}\"] = \"{actual}\",\n{source}");
    }

    [Fact]
    public void EveryTemplate_HasAWholeEntryPin() =>
        Assert.Equal(Templates.Keys.Order(StringComparer.Ordinal), WholeEntryRefusals.Keys.Order(StringComparer.Ordinal));

    private static readonly Dictionary<string, string> WholeEntryRefusals = new(StringComparer.Ordinal)
    {
        ["alias-mix-argument"] =
            "TRULIC2115: an entry of a `Map<String, Price>` cannot fill the `Money` slot required here by "
            + "parameter 'x' of function 'Spend': an entry of a `Map<String, Price>` is not a value of type "
            + "`Money`, and this language defines no conversion between them.",
        ["alias-mix-decimal"] =
            "TRULIC2116: `==` over an entry of a `Map<String, Price>` and a `Decimal` is not an equality "
            + "this language defines. An entry of a `Map<String, Price>` is not a `Decimal`, and this "
            + "language defines no conversion between them.",
        ["alias-mix-equality"] =
            "TRULIC2116: `==` over an entry of a `Map<String, Price>` and a value of type `Money` is not an "
            + "equality this language defines. An entry of a `Map<String, Price>` is not a value of type "
            + "`Money`, and this language defines no conversion between them.",
        ["binder-in-Date"] =
            "TRULIC2111: `.in` is defined on an `Instant`, and `kv` is an entry of a `Map<String, "
            + "Instant>`. A `Date`, a `Time` and a `DateTime` carry no zone already, so they need no "
            + "projection. | TRULIC2123: Member 'Date' is not declared for this value",
        ["binder-plusClamping-Month"] =
            "TRULIC2111: `.plusClamping` is defined on a `Date` and a `DateTime`, and `kv` is an entry of a "
            + "`Map<String, Date>`. | TRULIC2123: Member 'Month' is not declared for this value",
        ["bytes-member"] =
            "TRULIC2122: 'take' is not a member of an entry of a 'Map<String, Bytes>'. An entry carries no "
            + "intrinsic member; every value carries 'text'.",
        ["equality"] =
            "TRULIC2116: `==` over an entry of a `Map<String, String>` and an `Integer` is not an equality "
            + "this language defines. An entry of a `Map<String, String>` is not an `Integer`, and this "
            + "language defines no conversion between them.",
        ["foreign-variant"] =
            "TRULIC2131: Pattern 'Color.Red' is not a variant of the match subject 'kv', which is an entry "
            + "of a 'Map<String, Status>' and has no variants. A pattern over an entry is only `_`; compare "
            + "with a value in an `if` instead.",
        ["literal-date"] =
            "TRULIC2116: `==` over an entry of a `Map<String, Date>` and a `String` is not an equality this "
            + "language defines. An entry of a `Map<String, Date>` is not a `String`, and this language "
            + "defines no conversion between them.",
        ["literal-decimal"] =
            "TRULIC2126: `>` requires scalar operands. An entry of a `Map<String, Decimal>` and `Integer` "
            + "are not a scalar pair.",
        ["member-rule-argument"] =
            "TRULIC2113: `.in` takes a `Zone`, and `kv` is an entry of a `Map<String, Integer>`.",
        ["member-rule-receiver"] =
            "TRULIC2111: `.in` is defined on an `Instant`, and `kv` is an entry of a `Map<String, Date>`. A "
            + "`Date`, a `Time` and a `DateTime` carry no zone already, so they need no projection.",
        ["members-Year"] =
            "TRULIC2122: 'Year' is not a member of an entry of a 'Map<String, Date>'. An entry carries only "
            + "'Key' and 'Value', and every value carries 'text'.",
        ["members-daysUntil"] =
            "TRULIC2111: `.daysUntil` is defined on a `Date`, and `kv` is an entry of a `Map<String, "
            + "Date>`. Two calendar days count the days between them. Subtract two `Instant` values for the "
            + "window between them.",
        ["members-plusClamping-text"] =
            "TRULIC2111: `.plusClamping` is defined on a `Date` and a `DateTime`, and `kv` is an entry of a "
            + "`Map<String, Date>`.",
        ["members-startOfMonth"] =
            "TRULIC2122: 'startOfMonth' is not a member of an entry of a 'Map<String, Date>'. An entry "
            + "carries only 'Key' and 'Value', and every value carries 'text'.",
        ["narrowing"] =
            "TRULIC2115: an entry of a `Map<String, Integer>` cannot fill the `Int32` slot required here by "
            + "parameter 'n' of function 'Narrow': an entry of a `Map<String, Integer>` is not an `Int32`, "
            + "and this language defines no conversion between them.",
        ["receiver-rule"] =
            "TRULIC2122: 'keys' is not a member of an entry of a 'Map<String, Integer>'. An entry carries "
            + "no intrinsic member; every value carries 'text'.",
        ["rejection-plus"] =
            "TRULIC2111: `.plus` is defined on a `Date` and a `DateTime`, and `kv` is an entry of a "
            + "`Map<String, Date>`.",
        ["render"] =
            "TRULIC2106: `+` over a `String` and an entry of a `Map<String, Integer>` renders it with a "
            + "format the domain never chose. The emitted concatenation calls the host's `ToString()` under "
            + "the ambient culture, so one value produces different text on different machines. Concatenate "
            + "`String` with `String`, and state the format where the text is built.",
        ["render-clean"] =
            "TRULIC2106: `+` over a `String` and an entry of a `Map<String, String>` renders it with a "
            + "format the domain never chose. The emitted concatenation calls the host's `ToString()` under "
            + "the ambient culture, so one value produces different text on different machines. Concatenate "
            + "`String` with `String`, and state the format where the text is built.",
        ["scalar-clean"] =
            "TRULIC2117: `+` over an entry of a `Map<String, Integer>` and an `Integer` is not an operation "
            + "this language defines. `+` takes scalar operands, and an entry of a `Map<String, Integer>` is "
            + "not one.",
        ["scalar-negate"] =
            "TRULIC2117: `-` over an entry of a `Map<String, Boolean>` is not an operation this language "
            + "defines. `-` takes a scalar operand, and an entry of a `Map<String, Boolean>` is not one.",
        ["scalar-order"] =
            "TRULIC2126: `<` requires scalar operands. An entry of a `Map<String, Boolean>` and `Integer` "
            + "are not a scalar pair.",
        ["scalar-plus"] =
            "TRULIC2117: `+` over an entry of a `Map<String, Boolean>` and an `Integer` is not an operation "
            + "this language defines. `+` takes scalar operands, and an entry of a `Map<String, Boolean>` is "
            + "not one.",
        ["scaling"] =
            "TRULIC2116: `Integer == Duration` is not an equality this language defines. An `Integer` and a "
            + "`Duration` denote different things, and this language defines no conversion between them. | "
            + "TRULIC2117: `*` over an entry of a `Map<String, Duration>` and an `Integer` is not an "
            + "operation this language defines. `*` takes scalar operands, and an entry of a `Map<String, "
            + "Duration>` is not one.",
        ["string-order"] =
            "TRULIC2126: `<` requires scalar operands. An entry of a `Map<String, String>` and `String` are "
            + "not a scalar pair.",
        ["temporal-clean"] =
            "TRULIC2107: `+` over an entry of a `Map<String, Instant>` and a `Duration` is not an operation "
            + "this language defines. The defined operations are `Instant + Duration`, `Instant - Duration`, "
            + "`Duration + Duration`, `Duration - Duration`, `Instant - Instant` and `Duration * Integer`. | "
            + "TRULIC2107: `>` over a `Duration` and an entry of a `Map<String, Instant>` is not an operation "
            + "this language defines. A `Duration` and an entry of a `Map<String, Instant>` are not on one "
            + "scale. Compare two `Duration` values.",
        ["temporal-negate"] =
            "TRULIC2117: `-` over an entry of a `Map<String, Duration>` is not an operation this language "
            + "defines. `-` takes a scalar operand, and an entry of a `Map<String, Duration>` is not one.",
        ["temporal-plus"] =
            "TRULIC2117: `+` over an entry of a `Map<String, Instant>` and an `Integer` is not an operation "
            + "this language defines. `+` takes scalar operands, and an entry of a `Map<String, Instant>` is "
            + "not one.",
        ["with-variant"] =
            "TRULIC2122: 'St' is not a member of an entry of a 'Map<String, Pt>'. An entry carries only 'Key' "
            + "and 'Value', and every value carries 'text'.",
    };

    /// <summary>
    /// The base of an entry field comes from its bound type, not from its name
    /// read in this module (#1144 review). <c>Shared.Quantity</c> is an
    /// <c>Integer</c>; this module declares its own <c>Quantity</c> over a
    /// <c>String</c> and imports only <c>Box</c> and <c>Make</c>.
    /// <c>kv.Value + 1</c> is <c>Integer</c> arithmetic and runs.
    /// </summary>
    [Fact]
    public void AnEntryFieldOfAnImportedAlias_IsNotReadAsALocalNamesake()
    {
        var shared = TrulicParser.Parse("""
            module Probe.Shared

            type Quantity: Integer

            shape Box {
              Items: Map<String, Quantity>
            }

            pure Make(): Box {
              return Box { Items: Map<String, Quantity> { "a": 1 } };
            }
            """);
        var app = TrulicParser.Parse("""
            module Probe.Collision

            import Probe.Shared { Box, Make }

            type Quantity: String

            pure Run(): Boolean {
              return Make().Items.any(kv => kv.Value + 1 == 2);
            }
            """);
        List<Trulic.Compiler.Ast.ModuleDecl> modules = [shared, app];
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Message}")
            .ToList();
        Assert.Empty(errors);
        Assert.True(RunOf(modules, "Collision"));
    }

    /// <summary>
    /// A time member called on a receiver with no declared type, in an
    /// unannotated <c>let</c> or a <c>Some(…)</c>: the bound reading types the
    /// result, so it compares with <c>Some("2026-02-28")</c> and runs (#1144
    /// review). The receivers are a conditional and an entry field.
    /// </summary>
    [Theory]
    [InlineData("let d = Date(\"2026-01-31\");\n  let o = Some((if (true) { d } else { d }).plusClamping(CalendarDuration.Months(1)));\n  return o == Some(\"2026-02-28\");")]
    [InlineData("let m = Map<String, Date> { \"a\": Date(\"2026-01-31\") };\n  return m.any(kv => Some(kv.Value.plusClamping(CalendarDuration.Months(1))) == Some(\"2026-02-28\"));")]
    public void ATimeMemberResultWithNoDeclaredReceiver_IsTyped(string body)
    {
        var module = TrulicParser.Parse($"module Probe.TimeResult\n\npure Run(): Boolean {{\n  {body}\n}}\n");
        Assert.Empty(Errors(module, "probe"));
        Assert.True(RunOf(module, "TimeResult"));
    }

    private static bool RunOf(Trulic.Compiler.Ast.ModuleDecl module, string name) => RunOf([module], name);

    private static bool RunOf(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules, string name)
    {
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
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
