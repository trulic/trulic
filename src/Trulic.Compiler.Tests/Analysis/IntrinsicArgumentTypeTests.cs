using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An argument of an intrinsic call that does not fit the type the member
/// takes on its receiver kind is refused with <c>TRULIC2132</c> (#1082,
/// #1099). The cells are derived from the dogfooded policy keyed by receiver
/// kind and member (<see cref="IntrinsicCallSignatures.ArgumentsOf"/>): every
/// row × every argument slot × a fitting and a non-fitting argument.
/// <c>IntrinsicArgumentTypeE2ETests</c> compiles the fitting calls.
/// </summary>
public sealed class IntrinsicArgumentTypeTests
{
    /// <summary>The scalars a string literal spells (§3.1), from the
    /// lowering's own table. A literal fits a slot of one of them (#1115).</summary>
    internal static readonly string[] LiteralScalars =
        [.. Trulic.Compiler.CodeGen.CommonEmitter.StringLiteralScalarNames.Order(StringComparer.Ordinal)];

    /// <summary>The element and value types the axis crosses.</summary>
    internal static readonly string[] SlotTypes = ["Integer", "Decimal", "Rational", "String", .. LiteralScalars];

    /// <summary>The key types the axis crosses. A literal scalar is a key
    /// over one value type, so the map axis does not square.</summary>
    internal static readonly string[] KeyTypes = ["String", "Integer"];

    /// <summary>The declared types the probe gives each receiver kind. A kind
    /// with a policy row and no entry here fails <see cref="EveryRowKind_HasADeclaredType"/>.
    /// The element, key and value types are an axis, because an integer
    /// literal takes the type of its slot (§3), so a literal fits an
    /// <c>Integer</c> or a <c>Decimal</c> slot.</summary>
    internal static readonly Dictionary<string, string[]> Declared = new(StringComparer.Ordinal)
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

    /// <summary>The declared receivers a row crosses. A member whose named
    /// signature takes a <c>List&lt;String&gt;</c> crosses that one alone: another
    /// element is the signature's TRULIC2120, not an argument mistake.</summary>
    internal static IEnumerable<string> DeclaredFor(string kind, string member) =>
        Declared[kind].Where(declared => ReceiverAdmits(member, declared));

    internal static bool ReceiverAdmits(string member, string declared) =>
        !IntrinsicCallSignatures.Named(member).Any(signature => signature.ReceiverKind == IntrinsicReceiverKind.StringList)
        || declared == "List<String>";

    /// <summary>The policy's rows, read over every kind the receiver table
    /// knows and every intrinsic name.</summary>
    internal static IEnumerable<(string Kind, string Member, IReadOnlyList<IntrinsicArgument> Arguments)> Rows() =>
        from kind in IntrinsicReceivers.JudgedKinds.Append(IntrinsicReceivers.Bytes).Distinct()
        from member in IntrinsicMemberCalls.All.Order(StringComparer.Ordinal)
        let arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)
        where arguments is not null
        select (kind, member, arguments);

    /// <summary>The type arguments of a declared receiver type:
    /// <c>Map&lt;Integer, String&gt;</c> gives <c>[Integer, String]</c>.</summary>
    private static string[] TypeArguments(string declared) =>
        declared.IndexOf('<') is var open and > 0
            ? declared[(open + 1)..^1].Split(", ")
            : [];

    /// <summary>The slot's type on the probe's receiver: the type a fitting
    /// argument has, and what the message names.</summary>
    internal static string SlotType(IntrinsicArgument argument, string declared) => argument.Kind switch
    {
        IntrinsicArgumentKind.Exact => argument.Type!,
        IntrinsicArgumentKind.Element => TypeArguments(declared)[0],
        IntrinsicArgumentKind.MapKey => TypeArguments(declared)[0],
        IntrinsicArgumentKind.MapValue => TypeArguments(declared)[1],
        _ => throw new ArgumentOutOfRangeException(nameof(argument)),
    };

    /// <summary>How a fitting argument is written: a literal, a negative
    /// literal, or a parameter of the slot type.</summary>
    internal static readonly string[] Writings = ["literal", "negative", "variable"];

    /// <summary>A fitting expression of <paramref name="type"/>, written
    /// the way <paramref name="writing"/> names.</summary>
    internal static string Fitting(string type, string writing) => (type, writing) switch
    {
        (_, "variable") when Variable(type) is { } variable => variable,
        _ when LiteralText(type) is { } text => $"\"{text}\"",
        ("Integer", "literal") or ("Decimal", "literal") or ("Rational", "literal") => "1",
        ("Integer", "negative") => "-1",
        ("Decimal", "negative") or ("Rational", "negative") => "-2.5",
        ("Integer", _) => "i",
        ("Decimal", _) => "d",
        ("Rational", _) => "q",
        ("String", "variable") => "s",
        ("String", _) => "\"a\"",
        ("Locale", _) => "Locale.Invariant",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type),
    };

    /// <summary>The text of a literal of each scalar a string literal
    /// spells, or null for another type. A scalar with no entry fails.</summary>
    internal static string? LiteralText(string type) =>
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

    /// <summary>The parameter of <see cref="Program"/> that has each literal
    /// scalar type.</summary>
    internal static string? Variable(string type) => type switch
    {
        "Uuid" => "u",
        "Instant" => "at",
        "LocalDateTime" => "dt",
        "Date" => "day",
        "Time" => "tm",
        "Duration" => "dur",
        _ => null,
    };

    /// <summary>A literal whose text names no value of the scalar.</summary>
    internal static string MalformedText(string type) => type == "Duration" ? "P1M" : "x";

    /// <summary>The arguments that do not fit a slot of
    /// <paramref name="type"/>, each with the type the message names. A
    /// fractional literal and a <c>Decimal</c> variable do not fit an
    /// <c>Integer</c>. At a slot of a scalar that a string literal spells, a
    /// malformed literal, a <c>String</c> value and a <c>+</c> of strings do
    /// not fit: only a bare literal spells the scalar (§3.12), also when the
    /// parts join to a legal text.</summary>
    internal static (string Text, string Type)[] NotFitting(string type) => type switch
    {
        "Integer" => [("\"a\"", "String"), ("d", "Decimal"), ("2.5", "Rational")],
        "Decimal" => [("\"a\"", "String"), ("q", "Rational")],
        "Rational" => [("\"a\"", "String")],
        _ when LiteralText(type) is { } text =>
        [
            ("1", "Integer"), ($"\"{MalformedText(type)}\"", "String"), ("s", "String"),
            ($"\"{text[..2]}\" + \"{text[2..]}\"", "String"), ("\"x\" + \"y\"", "String"),
        ],
        _ => [("1", "Integer")],
    };

    /// <summary>
    /// The sentence the text rule adds for <see cref="MalformedText"/> at a
    /// slot of each scalar, written here and not read from
    /// <see cref="ScalarLiteralTextRules.Check"/>.
    /// </summary>
    internal static string MalformedSentence(string type, string member)
    {
        var at = $"the argument of `{member}`";
        return type switch
        {
            "Duration" =>
                $"Literal \"P1M\" cannot be a `Duration` — {at}. A `Duration` is a fixed number of ticks: a year "
                + "and a month are not fixed lengths — a month is 28, 29, 30 or 31 days depending on where it "
                + "starts — so write the span in days, hours, minutes or seconds.",
            "Date" => Unreadable("Date", "a calendar day, as in '2026-01-20'", at),
            "Time" => Unreadable("Time", "a time of day, as in '09:30:00'", at),
            "Uuid" => Unreadable(
                "Uuid", "thirty-two hexadecimal digits, as in '11111111-1111-1111-1111-111111111111'", at),
            "Instant" =>
                $"Literal \"x\" cannot be an `Instant` — {at}. An `Instant` is one exact instant and takes its "
                + "offset from the value: it is outside the accepted ISO 8601 instant formats — write a date, "
                + "a time, and a zone, as in '2026-01-01T00:00:00Z'.",
            "LocalDateTime" =>
                $"Literal \"x\" cannot be a `LocalDateTime` — {at}. A `LocalDateTime` is a `Date` and a `Time` with no "
                + "zone: it is outside the accepted ISO 8601 zoneless formats — write a date and a time with no "
                + "zone, as in '2026-01-01T09:30:00'.",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type),
        };
    }

    private static string Unreadable(string type, string shape, string at) =>
        $"Literal \"x\" cannot be a `{type}` — {at}. A `{type}` names {shape}: this text names no such "
        + "value, and reading it at run time would throw out of a function that declares no rejection.";

    /// <summary>Each scalar a string literal spells has a pinned sentence.</summary>
    [Fact]
    public void EveryLiteralScalar_HasAPinnedSentence() =>
        Assert.All(LiteralScalars, type => Assert.NotEmpty(MalformedSentence(type, "add")));

    internal static string Program(string declared, string call) => $$"""
        module Probe.Arguments

        pure F(r: {{declared}}, dur: Duration, i: Integer, d: Decimal, q: Rational, s: String, u: Uuid, at: Instant, dt: LocalDateTime, day: Date, tm: Time): Integer {
          if (i == 0) { return 0; }
          let x = r.{{call}};
          return 0;
        }
        """;

    /// <summary>The whole TRULIC2132 message for a wrong argument at
    /// <paramref name="slot"/>.</summary>
    internal static string MismatchMessage(
        string kind, string member, IReadOnlyList<IntrinsicArgument> arguments, int slot,
        string expected, string wrong, string wrongType)
    {
        var position = arguments.Count > 1 ? $" at position {slot + 1}" : "";
        var requirement = arguments[slot].Kind switch
        {
            IntrinsicArgumentKind.MapKey => $"a key of type `{expected}`{position}",
            IntrinsicArgumentKind.MapValue => $"a value of type `{expected}`{position}",
            IntrinsicArgumentKind.Element => $"an element of type `{expected}`{position}",
            _ => $"{TypeProse.Describe(expected)} argument{position}",
        };
        // A malformed bare literal of a scalar that a string literal spells:
        // the text is the reason, so the text rule's sentence replaces the type.
        return wrong == $"\"{MalformedText(expected)}\"" && LiteralScalars.Contains(expected)
            ? $"`{member}` on {TypeProse.Describe(kind)} takes {requirement}. {MalformedSentence(expected, member)}"
            : $"`{member}` on {TypeProse.Describe(kind)} takes {requirement}, and `{wrong}` has type `{wrongType}`.";
    }

    public static TheoryData<string, string, string, int, int> MismatchCells()
    {
        var data = new TheoryData<string, string, string, int, int>();
        foreach (var (kind, member, arguments) in Rows())
            foreach (var declared in DeclaredFor(kind, member))
                for (var slot = 0; slot < arguments.Count; slot++)
                    for (var wrong = 0; wrong < NotFitting(SlotType(arguments[slot], declared)).Length; wrong++)
                        data.Add(kind, declared, member, slot, wrong);
        return data;
    }

    [Theory]
    [MemberData(nameof(MismatchCells))]
    public void AnArgumentThatDoesNotFit_IsRefused(string kind, string declared, string member, int slot, int wrongIndex)
    {
        var arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)!;
        var written = arguments.Select(argument => Fitting(SlotType(argument, declared), "literal")).ToList();
        var expected = SlotType(arguments[slot], declared);
        var (wrong, wrongType) = NotFitting(expected)[wrongIndex];
        written[slot] = wrong;
        var call = $"{member}({string.Join(", ", written)})";

        var diagnostic = Assert.Single(Errors(Program(declared, call)));

        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, diagnostic.Code);
        Assert.Equal(MismatchMessage(kind, member, arguments, slot, expected, wrong, wrongType), diagnostic.Message);
        Assert.Equal(5, diagnostic.Location.Line);
        var column = "  let x = r.".Length + member.Length + 2
            + written.Take(slot).Sum(text => text.Length + 2);
        Assert.Equal(column, diagnostic.Location.Column);
        Assert.Equal(wrong.Length, diagnostic.Length);
    }

    public static TheoryData<string, string, string, string> RowCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (kind, member, _) in Rows())
            foreach (var declared in DeclaredFor(kind, member))
                foreach (var writing in Writings)
                    data.Add(kind, declared, member, writing);
        return data;
    }

    [Theory]
    [MemberData(nameof(RowCells))]
    public void FittingArguments_AreSilent(string kind, string declared, string member, string writing)
    {
        var arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)!;
        var call = $"{member}({string.Join(", ", arguments.Select(argument => Fitting(SlotType(argument, declared), writing)))})";
        Assert.Empty(Errors(Program(declared, call)));
    }

    /// <summary>
    /// The policy row holds the argument count too. A call with one argument
    /// fewer or one more than the row gets one <c>TRULIC2120</c> that names
    /// the member, the receiver kind and both counts.
    /// </summary>
    public static TheoryData<string, string, int> CountCells()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var (kind, member, arguments) in Rows())
        {
            if (arguments.Count > 0) data.Add(kind, member, arguments.Count - 1);
            data.Add(kind, member, arguments.Count + 1);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CountCells))]
    public void AWrongArgumentCount_IsRefused(string kind, string member, int count)
    {
        var arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)!;
        var declared = DeclaredFor(kind, member).First();
        var written = Enumerable.Range(0, count)
            .Select(i => arguments.Count == 0 ? "1" : Fitting(SlotType(arguments[Math.Min(i, arguments.Count - 1)], declared), "literal"));
        var call = $"{member}({string.Join(", ", written)})";

        var diagnostic = Assert.Single(Errors(Program(declared, call)));

        Assert.Equal(DiagnosticCodes.IntrinsicCallTypeMismatch, diagnostic.Code);
        Assert.Equal(
            $"`{member}` on {TypeProse.Describe(kind)} takes {arguments.Count} "
            + $"{(arguments.Count == 1 ? "argument" : "arguments")}, and this call passes {count}.",
            diagnostic.Message);
        Assert.Equal(5, diagnostic.Location.Line);
    }

    /// <summary>
    /// The policy and the receiver table describe one surface. Every member a
    /// kind carries that takes an argument and no callback has a row, and
    /// every row is a member the kind carries. A time member's argument is
    /// <c>TemporalMembers</c>' (TRULIC2113), and a byte string's members are
    /// TRULIC2118's, so neither has a row.
    /// </summary>
    [Fact]
    public void ThePolicyRows_AreTheArgumentTakingMembersTheTableAdmits()
    {
        var admitted = (
            from kind in IntrinsicReceivers.JudgedKinds
            where IntrinsicReceivers.NotJudgedBecause(kind) is null
            from member in IntrinsicReceivers.MembersOf(kind)
            where TemporalMembers.Of(kind, member) is null
            where IntrinsicReceivers.CompletionsFor(member).Any(way => (way.Arity > 0 || member is "toDecimalExact" or "toIntegerExact") && !way.Arguments.Contains("=>"))
            select $"{kind}.{member}").Order(StringComparer.Ordinal).ToList();
        var rows = Rows().Select(row => $"{row.Kind}.{row.Member}").Order(StringComparer.Ordinal).ToList();

        Assert.Equal(admitted, rows);
    }

    [Fact]
    public void EveryRowKind_HasADeclaredType() =>
        Assert.All(Rows(), row => Assert.True(Declared.ContainsKey(row.Kind), row.Kind));

    /// <summary>
    /// A member with a named signature states its arguments there too, for
    /// the lowering. The two statements agree.
    /// </summary>
    [Fact]
    public void TheNamedSignatures_AgreeWithTheKeyedRows()
    {
        var checkedSignatures = 0;
        foreach (var member in IntrinsicMemberCalls.All)
        foreach (var signature in IntrinsicCallSignatures.Named(member))
        {
            if (signature.Arguments.Count == 0) continue;
            var kind = signature.ReceiverKind switch
            {
                IntrinsicReceiverKind.Exact => signature.ReceiverType,
                IntrinsicReceiverKind.Map => "Map",
                _ => "List",
            };
            Assert.Equal(signature.Arguments, IntrinsicCallSignatures.ArgumentsOf(kind, member));
            checkedSignatures++;
        }
        Assert.Equal(9, checkedSignatures);
    }

    /// <summary>
    /// A map's element is an entry, which no Trulic type names, so a map takes
    /// no <c>contains</c> (Decision #1099). The refusal names the migration.
    /// </summary>
    [Fact]
    public void ContainsOnAMap_IsRefusedWithTheMigration()
    {
        var diagnostic = Assert.Single(Errors(Program("Map<String, Integer>", "contains(\"a\")")));
        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, diagnostic.Code);
        Assert.Equal(
            "'contains' is not a member of 'Map'. 'Map' carries Keys, Length, Values, all, any, containsKey "
            + "and 18 more (the reference lists them). A map's element is an entry, which no expression builds, so a map takes no "
            + "'contains'; test a key with 'containsKey'.",
            diagnostic.Message);
    }

    /// <summary>
    /// A <c>Duration</c> literal at a <c>Duration</c> slot is legal (#1115),
    /// as it is at a <c>let</c>. A calendar span is no <c>Duration</c>, so
    /// <c>"P1M"</c> stays TRULIC2132, and the message says why.
    /// </summary>
    [Fact]
    public void ACalendarSpanAtADurationSlot_IsRefusedWithTheReason()
    {
        Assert.Empty(Errors(Program("Instant", "add(\"PT1H\")")));
        var diagnostic = Assert.Single(Errors(Program("Instant", "add(\"P1M\")")));
        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, diagnostic.Code);
        Assert.Equal(
            "`add` on an `Instant` takes a `Duration` argument. "
            + "Literal \"P1M\" cannot be a `Duration` — the argument of `add`. A `Duration` is a fixed "
            + "number of ticks: a year and a month are not fixed lengths — a month is 28, 29, 30 or 31 "
            + "days depending on where it starts — so write the span in days, hours, minutes or seconds.",
            diagnostic.Message);
    }

    [Fact]
    public void TheMismatchCode_IsNonOverridable()
    {
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, DiagnosticCodes.IntrinsicArgumentType));
        Assert.StartsWith("TRULIC2", DiagnosticCodes.IntrinsicArgumentType, StringComparison.Ordinal);
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
}
