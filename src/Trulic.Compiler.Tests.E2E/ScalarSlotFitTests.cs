using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value of one built-in scalar written where a slot of a different one is
/// declared is refused (#835, TRULIC2115).
/// <para>
/// The worst pair is <c>DateTime</c> in an <c>Instant</c> slot, and it is worst
/// because it COMPILED. The host defines an implicit
/// <c>DateTime</c>-to-<c>DateTimeOffset</c> conversion that reads
/// <c>TimeZoneInfo.Local</c>, so the value gained the machine's offset and its
/// ticks moved, with no diagnostic on either side.
/// <see cref="TheZoneInventingConversion_MovesTheTicks"/> measures that against
/// the host rather than asserting it, so the reason this pair is refused is a
/// fact the suite re-takes.
/// </para>
/// <para>
/// Every other refused pair was already broken — CS0029, CS1503 or CS0266 from
/// generated code — so this rule replaces a C# error naming a C# type with a
/// Trulic one naming the types the author wrote. Only the zone-inventing pair
/// changes what a program DOES.
/// </para>
/// </summary>
public class ScalarSlotFitTests
{
    /// <summary>
    /// The positions that carry a DECLARED scalar slot. <c>branch-merge</c> is
    /// not one — an unannotated <c>let</c> over an if-expression is typed by
    /// the host's common-type rule, not by a declaration — and
    /// <c>row-operator</c> answers through one generic equality (#789).
    /// <c>where-clause</c> reaches nothing this classifier compiles.
    /// </summary>
    private static readonly string[] SlotPositions =
    [
        "callee-return", "body-let", "callee-argument", "verify-row-slot",
        "construction-field", "example-value", "transition-update",
    ];

    // -------------------------------------------------------------------------
    // The acceptance that was the defect
    // -------------------------------------------------------------------------

    /// <summary>
    /// The host conversion this rule exists to refuse, measured. A
    /// <c>System.DateTime</c> widens to a <c>DateTimeOffset</c> by reading
    /// <c>TimeZoneInfo.Local</c>, so the ticks move by the machine's offset
    /// wherever that offset is not zero. Asserted as the host's own behaviour so
    /// the rule's reason cannot go stale.
    /// </summary>
    [Fact]
    public void TheZoneInventingConversion_MovesTheTicks()
    {
        var naive = new DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Unspecified);
        DateTimeOffset widened = naive;

        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(naive), widened.Offset);
        Assert.Equal(naive, widened.DateTime);
    }

    [Theory]
    [MemberData(nameof(ZoneInventingCells))]
    public void ADateTimeInAnInstantSlot_WasAcceptedAndIsNowRefused(string position, string feed)
    {
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, "DateTime", "Instant", feed));

        Assert.True(
            outcome.Render() == $"rejected [{DiagnosticCodes.ScalarSlotTypeMismatch}]",
            $"A `DateTime` in an `Instant` slot at {position}|{feed} is '{outcome.Render()}'. "
            + "This pair compiled through a conversion that reads TimeZoneInfo.Local, so it is "
            + "the one cell of this rule where the refusal changes what a program DOES rather "
            + "than which diagnostic reports it.\n" + outcome.Detail);
    }

    public static TheoryData<string, string> ZoneInventingCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var position in SlotPositions)
        foreach (var feed in OperandTypeGrid.FeedsFor(position))
            data.Add(position, feed);
        return data;
    }

    /// <summary>
    /// The refusal names the two types the author WROTE and the conversion the
    /// language does define, so following it lands on a program that compiles.
    /// </summary>
    [Fact]
    public void TheRefusal_NamesBothTypesAndTheConversionThatWorks()
    {
        var hit = Assert.Single(
            Diagnostics("""
                module Test.SlotMessage
                pure Op(d: DateTime): Instant { return d; }
                """),
            x => x.Code == DiagnosticCodes.ScalarSlotTypeMismatch);

        Assert.Contains("`DateTime`", hit.Message, StringComparison.Ordinal);
        Assert.Contains("`Instant`", hit.Message, StringComparison.Ordinal);
        Assert.Contains(".at(zone)", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
    }

    // -------------------------------------------------------------------------
    // The whole relation, crossed against the pipeline
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every governed name pair at every declared-slot position, fed by a
    /// non-literal route. The expected side comes from
    /// <see cref="ScalarSlotFit"/> and the actual side from the pipeline, so
    /// neither reads the other.
    /// <para>
    /// The <c>literal</c> feed is excluded here and crossed on its own below: a
    /// bare literal TARGET-TYPES to the slot, so its own type is not the
    /// question this rule asks.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string> SlotCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var position in SlotPositions)
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
            data.Add(position, left, right);
        return data;
    }

    [Theory]
    [MemberData(nameof(SlotCells))]
    public void EveryPairAtADeclaredSlot_LandsWhereTheFitOwnerSays(
        string position, string left, string right)
    {
        // `call` is a route every position admits, and it never target-types.
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, left, right, "call"));

        var accepted = ScalarSlotFit.Accepts(left, right);
        var expected = accepted
            ? "clean"
            : $"rejected [{DiagnosticCodes.ScalarSlotTypeMismatch}]";

        Assert.True(string.Equals(expected, outcome.Render(), StringComparison.Ordinal),
            $"`{left}` at a `{right}` slot ({position}) is '{outcome.Render()}' but the fit "
            + $"owner says '{expected}'.\n" + outcome.Detail);
    }

    /// <summary>
    /// A bare literal is NOT this rule's question, at any slot. It target-types,
    /// so `42` at a `Decimal` slot reads as a number and `"2026-01-20"` at a
    /// `Date` slot reads as a day. A rule that read the literal's own type would
    /// refuse every one of them.
    /// </summary>
    [Theory]
    [InlineData("Integer", "Decimal", "clean")]
    [InlineData("Integer", "Int64", "clean")]
    [InlineData("String", "Date", "clean")]
    [InlineData("String", "Time", "clean")]
    [InlineData("String", "Uuid", "clean")]
    [InlineData("String", "Instant", "clean")]
    [InlineData("String", "Duration", "clean")]
    public void ABareLiteral_TargetTypesAndIsNotJudgedHere(
        string left, string right, string _)
    {
        var sample = left == "String" ? SampleTextFor(right) : "42";
        var files = OperandTypeGrid.Build("example-value", left, right, "literal")
            .Select(f => (f.Name,
                f.Source.Replace(OperandTypeGrid.Sample(left), sample, StringComparison.Ordinal)))
            .ToList();

        var outcome = InvariantClassifier.ClassifySources(files);

        Assert.True(outcome.Render() == "clean",
            $"A bare `{left}` literal at a `{right}` slot is '{outcome.Render()}'. A literal "
            + "target-types, so TRULIC2115 must not read its own declared type.\n"
            + outcome.Detail);
    }

    /// <summary>
    /// A NEGATED constant, and constant arithmetic over one. Both target-type
    /// the same way a bare literal does, and neither is a <c>LiteralExpr</c>
    /// node: <c>-42</c> parses as a unary minus over one.
    /// <para>
    /// This is a measured over-fire, not a hypothetical. The first cut of this
    /// rule asked "is this node a literal" and refused <c>W: -42</c> at an
    /// <c>Int32</c> field — the shape <c>ExplicitTextProjectionTests</c>' own
    /// fixture carries, which is how it was caught. A non-overridable error on
    /// that program cannot be suppressed.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Int32", "-42")]
    [InlineData("Int32", "42")]
    [InlineData("Int64", "-42")]
    [InlineData("Decimal", "-1234.5")]
    [InlineData("Decimal", "-42")]
    [InlineData("Int32", "-40 - 2")]
    [InlineData("Int32", "2 * -21")]
    public void ANegatedOrComputedConstant_TargetTypesLikeABareLiteral(
        string slotType, string constant)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.ConstantSlot

            shape Row {
              F: {{slotType}}

              example Only {
                F: {{constant}}
              }
            }

            pure Op(): Boolean
              verify "the slot, not the value" {
                () == true
              }
            {
              let slot: {{slotType}} = {{constant}};
              return slot == slot;
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"`{constant}` at a `{slotType}` slot is '{outcome.Render()}'. A constant "
            + "target-types, so TRULIC2115 must not read the type the binder gives it.\n"
            + outcome.Detail);
    }

    private static string SampleTextFor(string type) => type switch
    {
        "Date" => "\"2026-01-20\"",
        "Time" => "\"12:00:00\"",
        "Uuid" => "\"11111111-1111-1111-1111-111111111111\"",
        "Instant" => "\"2026-01-20T12:00:00Z\"",
        "Duration" => "\"P180D\"",
        _ => "\"abc\"",
    };

    // -------------------------------------------------------------------------
    // Silence. A non-overridable refusal over every scalar slot in the language
    // gets no evidence from the corpus, which holds only code written before it.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The shapes this rule must never reach: a name with no ABI row, a refined
    /// alias over a governed name, a generic slot, a collection element and a
    /// union payload. Each declines because one side is not a governed scalar,
    /// and each is a program that must stay legal.
    /// </summary>
    [Theory]
    [InlineData("alias-to-base", """
        module Test.Silence
        type Quantity: Integer
        pure Op(q: Quantity): Integer { return q; }
        """)]
    [InlineData("base-to-alias", """
        module Test.Silence
        type Quantity: Integer
        pure Op(n: Integer): Quantity { return n; }
        """)]
    [InlineData("generic-slot", """
        module Test.Silence
        shape Box<T> {
          Item: T
        }
        pure Op(n: Integer): Box<Integer> { return Box<Integer> { Item: n }; }
        """)]
    [InlineData("collection-element", """
        module Test.Silence
        pure Op(xs: List<Integer>): List<Integer> { return xs; }
        """)]
    [InlineData("union-payload", """
        module Test.Silence
        union Status {
          Ready(Count: Integer)
          Idle
        }
        pure Op(n: Integer): Status { return Status.Ready(n); }
        """)]
    [InlineData("option-slot", """
        module Test.Silence
        pure Op(n: Integer): Option<Integer> { return Some(n); }
        """)]
    public void TheRuleDeclinesWhereItCannotDetermine(string id, string source)
    {
        var codes = Codes(source);
        Assert.True(
            !codes.Contains(DiagnosticCodes.ScalarSlotTypeMismatch, StringComparer.Ordinal),
            $"Silence row '{id}' drew TRULIC2115. This rule answers only where BOTH sides "
            + "ARE a governed built-in scalar; anything else must decline.");
    }

    /// <summary>
    /// The second measured over-fire: an ARITHMETIC value. The binder's answer
    /// for one is a widening GUESS, not a declared type — with one operand
    /// untypeable, <c>ResolveDeclaredType</c> falls back to
    /// <c>leftBase ?? rightBase</c>. So an instant shifted by a window, where
    /// the instant arrives through an if-expression the binder does not type,
    /// answers <c>Duration</c>; an <c>Instant</c> return would be refused on a
    /// program that is correct and discharges.
    /// <para>
    /// Caught by <c>TemporalDomainTests</c>' if-fed shift row, which is a
    /// PROOF that discharges. Pinned here so the decline is a rule with a test
    /// rather than a line in a commit message.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Instant", "at: Instant, other: Instant, a: Instant, b: Instant",
        "(if (a <= b) { at } else { other }) + (b - a)")]
    [InlineData("Instant", "at: Instant, b: Instant, a: Instant", "at + (b - a)")]
    [InlineData("Integer", "n: Integer, m: Integer", "n + m")]
    public void AnArithmeticValue_IsNotJudgedHere(
        string returnType, string parameters, string body)
    {
        var codes = Codes($$"""
            module Test.ArithmeticSlot
            pure Op({{parameters}}): {{returnType}} { return {{body}}; }
            """);

        Assert.True(
            !codes.Contains(DiagnosticCodes.ScalarSlotTypeMismatch, StringComparer.Ordinal),
            $"`{body}` at a `{returnType}` slot drew TRULIC2115. The binder's type for an "
            + "arithmetic expression is a widening guess, so this rule must decline on one.");
    }

    /// <summary>
    /// The over-fire the corpus caught, and the residual that avoiding it
    /// leaves. An ALIAS-typed slot is not checked, so a `Sku` (a `String`) in a
    /// `Quantity` (an `Integer`) slot still reaches the host.
    /// <para>
    /// The rule cannot unfold an alias to decide. <c>ResolveBaseTypeName</c>
    /// answers in the CONSUMING module's scope, and a chain whose intermediate
    /// link is shadowed by an unrelated same-named alias there resolves to the
    /// wrong primitive — <c>probes/602-alias-chain-intermediate-collision</c>
    /// is a legal program where it answers `Integer` for a `Boolean` field, and
    /// the first cut of this rule refused it. A wrong answer is worse than no
    /// answer for a refusal nothing can suppress, so the rule declines and this
    /// row records what that costs.
    /// </para>
    /// <para>
    /// Asserted as the HOST error, so the day the alias question is settled
    /// this fails and asks to be moved into the refusing theory rather than
    /// sitting here as a stale carve-out.
    /// </para>
    /// </summary>
    [Fact]
    public void AnAliasTypedSlot_IsNotCheckedAndSaysSo()
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", """
            module Test.AliasSlot

            type Sku: String
            type Quantity: Integer

            pure Op(s: Sku): Quantity
              verify "the slot, not the value" {
                ("abc") == 1
              }
            {
              return s;
            }
            """)]);

        Assert.True(outcome.Render() == "invariant-violation [CS0029]",
            $"An alias-typed slot is '{outcome.Render()}'. If TRULIC2115 now reaches it, the "
            + "alias question was settled and this row belongs with the refusals.\n"
            + outcome.Detail);
    }

    /// <summary>
    /// The whole accepted relation, run end to end at one position. Every pair
    /// the owner accepts must analyse clean AND emit-compile — an accepted pair
    /// that does not compile would mean the rule permits what the host refuses,
    /// which is the failure a message-only change would hide.
    /// </summary>
    [Fact]
    public void EveryAcceptedPair_EmitCompiles()
    {
        var broken = new List<string>();
        foreach (var (value, slot) in ScalarSlotFit.AcceptedPairs())
        {
            var outcome = InvariantClassifier.ClassifySources(
                OperandTypeGrid.Build("callee-return", value, slot, "call"));
            if (outcome.Render() != "clean")
                broken.Add($"{value} -> {slot} = {outcome.Render()}");
        }

        Assert.True(broken.Count == 0,
            "Pair(s) the fit owner accepts that do not compile:\n  "
            + string.Join("\n  ", broken));
    }

    /// <summary>
    /// The relation's own shape, so a rule change that quietly widened or
    /// narrowed it fails with a count rather than passing pair by pair.
    /// <para>
    /// Fifteen governed names give 15 identity pairs; the numeric widenings add
    /// <c>Int32</c> to three wider slots, <c>Int64</c> and <c>Integer</c> to
    /// each other and to <c>Decimal</c>. That is 15 + 3 + 2 + 2 = 22.
    /// </para>
    /// </summary>
    [Fact]
    public void TheAcceptedRelation_HasExactlyThisShape()
    {
        var pairs = ScalarSlotFit.AcceptedPairs()
            .Select(p => $"{p.Value}|{p.Slot}")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(22, pairs.Count);
        Assert.DoesNotContain("DateTime|Instant", pairs);
        Assert.DoesNotContain("Instant|DateTime", pairs);
        Assert.Contains("Int32|Decimal", pairs);
        Assert.Contains("Integer|Int64", pairs);
        Assert.Contains("Int64|Integer", pairs);
        Assert.DoesNotContain("Integer|Int32", pairs);
        Assert.DoesNotContain("Decimal|Integer", pairs);
    }

    private static IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string[] Codes(string source) =>
        Diagnostics(source)
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
