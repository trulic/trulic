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
    /// <summary>The element and value types the axis crosses.</summary>
    internal static readonly string[] SlotTypes = ["Integer", "Int32", "Decimal", "String"];

    /// <summary>The key types the axis crosses.</summary>
    internal static readonly string[] KeyTypes = ["String", "Integer", "Int32"];

    /// <summary>The declared types the probe gives each receiver kind. A kind
    /// with a policy row and no entry here fails <see cref="EveryRowKind_HasADeclaredType"/>.
    /// The element, key and value types are an axis, because an integer
    /// literal takes the type of its slot (§3), so a literal fits an
    /// <c>Int32</c> or a <c>Decimal</c> slot and a variable does not.</summary>
    internal static readonly Dictionary<string, string[]> Declared = new(StringComparer.Ordinal)
    {
        ["String"] = ["String"],
        ["List"] = [.. SlotTypes.Select(element => $"List<{element}>")],
        ["Map"] = [.. from key in KeyTypes from value in SlotTypes select $"Map<{key}, {value}>"],
        ["Instant"] = ["Instant"],
        ["DateTime"] = ["DateTime"],
        ["Time"] = ["Time"],
        ["Duration"] = ["Duration"],
    };

    /// <summary>The policy's rows, read over every kind the receiver table
    /// knows and every intrinsic name.</summary>
    internal static IEnumerable<(string Kind, string Member, IReadOnlyList<IntrinsicArgument> Arguments)> Rows() =>
        from kind in IntrinsicReceivers.JudgedKinds.Append(IntrinsicReceivers.Bytes).Distinct()
        from member in IntrinsicMemberCalls.All.Order(StringComparer.Ordinal)
        let arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)
        where arguments is not null
        select (kind, member, arguments);

    /// <summary>The type arguments of a declared receiver type:
    /// <c>Map&lt;Int32, String&gt;</c> gives <c>[Int32, String]</c>.</summary>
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
        ("Integer", "literal") or ("Int32", "literal") or ("Decimal", "literal") => "1",
        ("Integer", "negative") or ("Int32", "negative") => "-1",
        ("Decimal", "negative") => "-2.5",
        ("Integer", _) => "i",
        ("Int32", _) => "n",
        ("Decimal", _) => "d",
        ("String", "variable") => "s",
        ("String", _) => "\"a\"",
        ("Locale", _) => "Locale.Invariant",
        ("Duration", _) => "dur",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type),
    };

    /// <summary>The arguments that do not fit a slot of
    /// <paramref name="type"/>, each with the type the message names. An
    /// <c>Integer</c> variable and a fractional literal do not fit an
    /// <c>Int32</c>; a <c>Duration</c> literal is a string at an argument
    /// (§3.12).</summary>
    internal static (string Text, string Type)[] NotFitting(string type) => type switch
    {
        "Integer" or "Decimal" => [("\"a\"", "String")],
        "Int32" => [("\"a\"", "String"), ("i", "Integer"), ("2.5", "Decimal")],
        "Duration" => [("1", "Integer"), ("\"PT1H\"", "String")],
        _ => [("1", "Integer")],
    };

    internal static string Program(string declared, string call) => $$"""
        module Probe.Arguments

        pure F(r: {{declared}}, dur: Duration, i: Integer, n: Int32, d: Decimal, s: String): Integer {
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
            _ => $"{ScalarSlotFit.Describe(expected)} argument{position}",
        };
        return $"`{member}` on {ScalarSlotFit.Describe(kind)} takes {requirement}, and `{wrong}` has type `{wrongType}`.";
    }

    public static TheoryData<string, string, string, int, int> MismatchCells()
    {
        var data = new TheoryData<string, string, string, int, int>();
        foreach (var (kind, member, arguments) in Rows())
            foreach (var declared in Declared[kind])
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
        Assert.Equal(4, diagnostic.Location.Line);
        var column = "  let x = r.".Length + member.Length + 2
            + written.Take(slot).Sum(text => text.Length + 2);
        Assert.Equal(column, diagnostic.Location.Column);
        Assert.Equal(wrong.Length, diagnostic.Length);
    }

    public static TheoryData<string, string, string, string> RowCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (kind, member, _) in Rows())
            foreach (var declared in Declared[kind])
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
            data.Add(kind, member, arguments.Count - 1);
            data.Add(kind, member, arguments.Count + 1);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CountCells))]
    public void AWrongArgumentCount_IsRefused(string kind, string member, int count)
    {
        var arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)!;
        var declared = Declared[kind][0];
        var written = Enumerable.Range(0, count)
            .Select(i => Fitting(SlotType(arguments[Math.Min(i, arguments.Count - 1)], declared), "literal"));
        var call = $"{member}({string.Join(", ", written)})";

        var diagnostic = Assert.Single(Errors(Program(declared, call)));

        Assert.Equal(DiagnosticCodes.IntrinsicCallTypeMismatch, diagnostic.Code);
        Assert.Equal(
            $"`{member}` on {ScalarSlotFit.Describe(kind)} takes {arguments.Count} "
            + $"{(arguments.Count == 1 ? "argument" : "arguments")}, and this call passes {count}.",
            diagnostic.Message);
        Assert.Equal(4, diagnostic.Location.Line);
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
            where IntrinsicReceivers.CompletionsFor(member).Any(way => way.Arity > 0 && !way.Arguments.Contains("=>"))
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
        Assert.Equal(4, checkedSignatures);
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
            "'contains' is not a member of 'Map'. 'Map' carries all, any, containsKey, count, drop, every "
            + "and 18 more (the reference lists them). A map's element is an entry, which no expression builds, so a map takes no "
            + "'contains'; test a key with 'containsKey'.",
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
