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
    /// <summary>The declared type the probe gives each receiver kind. A kind
    /// with a policy row and no entry here fails <see cref="EveryRowKind_HasADeclaredType"/>.</summary>
    internal static readonly Dictionary<string, string> Declared = new(StringComparer.Ordinal)
    {
        ["String"] = "String",
        ["List"] = "List<Integer>",
        ["Map"] = "Map<String, Integer>",
        ["Instant"] = "Instant",
        ["DateTime"] = "DateTime",
        ["Time"] = "Time",
        ["Duration"] = "Duration",
    };

    /// <summary>The policy's rows, read over every kind the receiver table
    /// knows and every intrinsic name.</summary>
    internal static IEnumerable<(string Kind, string Member, IReadOnlyList<IntrinsicArgument> Arguments)> Rows() =>
        from kind in IntrinsicReceivers.JudgedKinds.Append(IntrinsicReceivers.Bytes).Distinct()
        from member in IntrinsicMemberCalls.All.Order(StringComparer.Ordinal)
        let arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)
        where arguments is not null
        select (kind, member, arguments);

    /// <summary>The slot's type on the probe's receiver: the type a fitting
    /// argument has, and what the message names.</summary>
    internal static string SlotType(IntrinsicArgument argument) => argument.Kind switch
    {
        IntrinsicArgumentKind.Exact => argument.Type!,
        IntrinsicArgumentKind.Element => "Integer",
        IntrinsicArgumentKind.MapKey => "String",
        IntrinsicArgumentKind.MapValue => "Integer",
        _ => throw new ArgumentOutOfRangeException(nameof(argument)),
    };

    /// <summary>An expression of each slot type, and one that fits none of
    /// the slots that type is not.</summary>
    internal static string Fitting(string type) => type switch
    {
        "Integer" => "1",
        "String" => "\"a\"",
        "Locale" => "Locale.Invariant",
        "Duration" => "dur",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type),
    };

    private static (string Text, string Type) NotFitting(string type) =>
        type == "Integer" ? ("\"a\"", "String") : ("1", "Integer");

    internal static string Program(string kind, string call) => $$"""
        module Probe.Arguments

        pure F(r: {{Declared[kind]}}, dur: Duration): Integer {
          let x = r.{{call}};
          return 0;
        }
        """;

    public static TheoryData<string, string, int> MismatchCells()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var (kind, member, arguments) in Rows())
            for (var slot = 0; slot < arguments.Count; slot++)
                data.Add(kind, member, slot);
        return data;
    }

    [Theory]
    [MemberData(nameof(MismatchCells))]
    public void AnArgumentThatDoesNotFit_IsRefused(string kind, string member, int slot)
    {
        var arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)!;
        var written = arguments.Select(argument => Fitting(SlotType(argument))).ToList();
        var (wrong, wrongType) = NotFitting(SlotType(arguments[slot]));
        written[slot] = wrong;
        var call = $"{member}({string.Join(", ", written)})";

        var diagnostic = Assert.Single(Errors(Program(kind, call)));

        var expected = SlotType(arguments[slot]);
        var position = arguments.Count > 1 ? $" at position {slot + 1}" : "";
        var requirement = arguments[slot].Kind switch
        {
            IntrinsicArgumentKind.MapKey => $"a key of type `{expected}`{position}",
            IntrinsicArgumentKind.MapValue => $"a value of type `{expected}`{position}",
            IntrinsicArgumentKind.Element => $"an element of type `{expected}`{position}",
            _ => $"{ScalarSlotFit.Describe(expected)} argument{position}",
        };
        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, diagnostic.Code);
        Assert.Equal(
            $"`{member}` on a `{kind}` takes {requirement}, and `{wrong}` has type `{wrongType}`.",
            diagnostic.Message);
        Assert.Equal(4, diagnostic.Location.Line);
        var column = "  let x = r.".Length + member.Length + 2
            + written.Take(slot).Sum(text => text.Length + 2);
        Assert.Equal(column, diagnostic.Location.Column);
    }

    public static TheoryData<string, string> RowCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (kind, member, _) in Rows()) data.Add(kind, member);
        return data;
    }

    [Theory]
    [MemberData(nameof(RowCells))]
    public void FittingArguments_AreSilent(string kind, string member)
    {
        var arguments = IntrinsicCallSignatures.ArgumentsOf(kind, member)!;
        var call = $"{member}({string.Join(", ", arguments.Select(argument => Fitting(SlotType(argument))))})";
        Assert.Empty(Errors(Program(kind, call)));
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
        var diagnostic = Assert.Single(Errors(Program("Map", "contains(\"a\")")));
        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, diagnostic.Code);
        Assert.Equal(
            "'contains' is not a member of 'Map'. 'Map' carries all, any, containsKey, count, drop, every "
            + "and 18 more (the reference lists them). A map's entry has no Trulic type, so a map takes no "
            + "`contains`; test a key with `containsKey` (#1099).",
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
