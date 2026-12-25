using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>Module constants (#1674): the value the build computes, the refusals at the constant, and how an import
/// reaches a constant.</summary>
public sealed class ModuleConstantTests
{
    private static IReadOnlyList<Diagnostic> Errors(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
    }

    private static string Show(Diagnostic d) => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}";

    private const string Limits = """
        module Demo.Limits

        /// The limit that the thresholds derive from.
        const BaseLimit: Integer = 10

        const ApprovalLimit: Integer = Doubled(BaseLimit)

        private const Hidden: Integer = 5

        const Other: Integer = 1

        const Fig: Integer = 7

        pure Doubled(n: Integer): Integer
        {
          return n * 2

          verify "doubles" {
            (3) == 6
          }
        }
        """;

    [Fact]
    public void A_constant_computed_through_a_helper_and_another_constant_has_one_value()
    {
        var modules = new[] { TrulicParser.Parse(Limits) };
        Assert.Empty(Errors(Limits));
        var bound = HirBinder.Bind(modules)[0];

        Assert.True(bound.TryConstantValue(new BoundDeclarationSymbol("Demo.Limits", "ApprovalLimit"), out var value));
        Assert.Equal(20L, value);
    }

    [Fact]
    public void A_cycle_through_constants_or_a_helper_is_TRULIC2210_at_each_constant()
    {
        var errors = Errors("""
            module Demo.Cycles

            const A: Integer = B + 1

            const B: Integer = A + 1

            const ViaHelper: Integer = Helper()

            pure Helper(): Integer
            {
              return ViaHelper + 1

              verify "helper" {
                () == 1
              }
            }

            shape Band {
              Low: Integer
              High: Integer
            }

            const Wide: Band = Band { Low: 1, High: Wide.Low + 1 }
            """);

        Assert.Equal(
            [
                "TRULIC2210 3:1 Constant 'A' reads itself: A → B → A",
                "TRULIC2210 5:1 Constant 'B' reads itself: B → A → B",
                "TRULIC2210 7:1 Constant 'ViaHelper' reads itself: ViaHelper → Helper → ViaHelper",
                "TRULIC2210 23:1 Constant 'Wide' reads itself: Wide → Wide",
            ],
            errors.Where(d => d.Code is DiagnosticCodes.ConstantCycle or DiagnosticCodes.ConstantWithoutValue).Select(Show));
    }

    [Fact]
    public void A_constant_has_its_value_beside_a_row_that_rejects_what_is_no_error()
    {
        var errors = Errors("""
            module Demo.Limits

            const Limit: Integer = 10

            pure Doubled(n: Integer): Integer
            {
              return n * 2

              verify "doubles" {
                (11) == 22
                (12) rejects Integer { Max: >= 10 }
              }
            }
            """);

        Assert.Equal(
            [
                "TRULIC2152 11:18 'Integer' is not a shape or an entity, so '{ … }' cannot build it; a construction builds a shape, an entity or a variant with named fields",
                "TRULIC2007 11:18 Verify row rejects 'Integer', but function 'Doubled' declares no `rejects` clause, so it can only succeed.",
            ],
            errors.Select(Show));
    }

    [Fact]
    public void A_value_the_build_cannot_compute_is_TRULIC2211_and_names_no_value()
    {
        var errors = Errors("""
            module Demo.Refused

            type Small: Integer
              check value < 100 rejects TooBig

            error Problem { Fail }

            @Secret
            const Pin: Small = 4711

            const Zero: Integer = 0

            const Ratio: Rational = 7 / Zero

            const Escapes: Integer = MayFail(1)

            const Handled: Integer = match MayFail(1) {
              Problem.Fail => 0
              n => n
            }

            const WhenBuilt: Instant = Stamp()

            pure MayFail(n: Integer): Integer
              rejects Problem
              check n > 0 rejects Problem.Fail
            {
              return n

              verify "may fail" {
                (1) == 1
                (0) rejects Problem.Fail
              }
            }

            contextual Stamp(): Instant
              using [Moment]
            {
              return Moment

              verify "stamp" {
                () == "2026-01-01T00:00:00Z"
              }
            }

            tag Secret redacts
            """);

        Assert.Equal(
            [
                "TRULIC2211 9:20 Constant 'Pin' has no value: a value fails a check of its type and rejects Demo.Refused.Small.TooBig",
                "TRULIC2211 13:25 Constant 'Ratio' has no value: it divides by zero",
                "TRULIC2211 15:26 Constant 'Escapes' has no value: a rejection of 'MayFail' (Problem) escapes it; handle it with `match`",
                "TRULIC2211 22:28 Constant 'WhenBuilt' has no value: it calls the contextual function 'Stamp', which reads a capability",
            ],
            errors.Select(Show));
        Assert.DoesNotContain(errors, d => d.Message.Contains("4711", StringComparison.Ordinal));
    }

    [Fact]
    public void An_example_value_or_a_bypassed_transitions_block_is_refused_in_a_constant()
    {
        var errors = Errors("""
            module Demo.Governed

            union Status {
              Draft
              Paid
            }

            shape Card {
              Number: Integer

              example Sample {
                Number: 4
              }
            }

            shape Order {
              Status: Status

              transitions on Status {
                Pay: Draft => Paid
              }
            }

            union Deletion {
              NotAttempted
              Deleted

              transitions {
                init NotAttempted
                Complete: NotAttempted => Deleted
              }
            }

            const FromExample: Card = Card.Sample

            const ThroughAnother: Integer = FromExample.Number

            const Forged: Order = Order { Status: Status.Paid }

            const Done: Deletion = Deletion.Deleted

            const Start: Deletion = Deletion.NotAttempted
            """);

        Assert.Equal(
            [
                (DiagnosticCodes.ExampleReferencedInProduction, 34),
                (DiagnosticCodes.GovernedCreationNotAllowed, 38),
                (DiagnosticCodes.GovernedCreationStateNotInitial, 40),
            ],
            errors.Select(d => (d.Code, d.Location.Line)).OrderBy(e => e.Line));
    }

    [Fact]
    public void An_import_reaches_a_constant_through_each_spelling_it_declares()
    {
        var errors = Errors(Limits, """
            module Demo.Policy

            import Demo.Limits as L { ApprovalLimit, Fig }

            const Fig: Integer = 3

            pure Sum(): Integer
            {
              return ApprovalLimit + L.ApprovalLimit + Demo.Limits.ApprovalLimit + Fig + L.Fig

              verify "sum" {
                () == 20 + 20 + 20 + 3 + 7
              }
            }
            """);

        Assert.Empty(errors);
    }

    /// <summary>Each hop of a member path off a constant is typed as a hop off a value is, `.Value` of an alias and a
    /// member of `Bytes` included, also inside another constant's value.</summary>
    [Fact]
    public void A_member_path_off_a_constant_reads_through_an_alias_value()
    {
        var errors = Errors("""
            module Demo.Codes

            type Code: String

            const C: Code = "abc"

            const K: Bytes = Bytes.FromHex("0102ff")

            const Width: Integer = K.Reverse.Length

            pure Local(n: Integer): Boolean
            {
              return n == C.Value.Length && n == K.Reverse.Length && n == Width

              verify "local" {
                (3) == true
              }
            }
            """, """
            module Demo.Reads

            import Demo.Codes as K { C }

            pure Imported(n: Integer): Boolean
            {
              return n == K.C.Value.Length && n == Demo.Codes.C.Value.Length && n == C.Value.Length

              verify "imported" {
                (3) == true
              }
            }
            """);

        Assert.Empty(errors.Select(Show));
    }

    [Fact]
    public void A_left_out_or_private_constant_is_refused_on_every_spelling()
    {
        var errors = Errors(Limits, """
            module Demo.Bad

            import Demo.Limits as L { ApprovalLimit }

            pure LeftOut(): Integer
            {
              return L.Other + Other + Demo.Limits.Other

              verify "left out" {
                () == 3
              }
            }

            pure Private(): Integer
            {
              return L.Hidden + Hidden + Demo.Limits.Hidden

              verify "private" {
                () == 15
              }
            }
            """);

        Assert.Equal(
            [
                "TRULIC2002 16:10 'L.Hidden' names no constant: 'L' is a module qualifier, and the module it names declares no constant 'Hidden' this module can see, or the import's list does not name it.",
                "TRULIC2002 16:21 Value 'Hidden' is not defined",
                "TRULIC2002 16:30 'Demo.Limits.Hidden' names no constant: 'Demo.Limits' is a module qualifier, and the module it names declares no constant 'Hidden' this module can see, or the import's list does not name it.",
                "TRULIC2002 7:10 'L.Other' names no constant: 'L' is a module qualifier, and the module it names declares no constant 'Other' this module can see, or the import's list does not name it.",
                "TRULIC2002 7:20 Value 'Other' is not defined",
                "TRULIC2002 7:28 'Demo.Limits.Other' names no constant: 'Demo.Limits' is a module qualifier, and the module it names declares no constant 'Other' this module can see, or the import's list does not name it.",
            ],
            errors.Select(Show).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_listed_private_constant_is_TRULIC2176()
    {
        var errors = Errors(Limits, """
            module Demo.Lists

            import Demo.Limits { Hidden }
            """);

        Assert.Equal(
            ["TRULIC2176 3:1 'Hidden' is private to module 'Demo.Limits': another module cannot import it"],
            errors.Select(Show));
    }

    /// <summary>A local name keeps its meaning over an import spelling (ADR-0070), so a constant named like the alias
    /// reads its own members, and the refusal names the member the constant lacks, not the module.</summary>
    [Fact]
    public void A_constant_named_like_an_import_alias_reads_its_own_members()
    {
        var errors = Errors(Limits, """
            module Demo.Shadow

            import Demo.Limits as L

            shape Pair {
              Other: Integer
            }

            const L: Pair = Pair { Other: 100 }

            pure Reads(n: Integer): Boolean
            {
              return n < L.Other || n < L.BaseLimit

              verify "reads" {
                (1) == true
              }
            }
            """);

        Assert.Equal(
            ["TRULIC2123 13:31 Member 'BaseLimit' is not declared for this value"],
            errors.Select(Show));
    }

    [Fact]
    public void A_constant_and_a_function_cannot_share_a_name()
    {
        var errors = Errors("""
            module Demo.Clash

            const Limit: Integer = 1

            pure Limit(): Integer
            {
              return 1

              verify "limit" {
                () == 1
              }
            }
            """);

        Assert.Equal(
            ["TRULIC2003 5:1 Duplicate declaration 'Limit': a constant and a function share one namespace"],
            errors.Select(Show));
    }

    [Fact]
    public void A_value_of_the_wrong_type_is_refused()
    {
        var errors = Errors("""
            module Demo.Typed

            const Limit: Integer = "twenty"

            const Key: Bytes = Bytes.FromHex("01")

            const Raw: Integer = Bytes.FromHex("01")

            const Copy: Boolean = Key

            const Width: Integer = PlusOne(Key)

            const Zero: Integer = 0

            const Ratio: Rational = 7 / Zero

            pure PlusOne(n: Integer): Integer
            {
              return n + 1

              verify "adds one" {
                (2) == 3
              }
            }
            """);

        Assert.Equal(
            [
                "TRULIC2115 3:24 a `String` cannot fill the `Integer` slot required here by constant 'Limit': a `String` is not an `Integer`, and this language defines no conversion between them.",
                "TRULIC2115 7:22 a `Bytes` cannot fill the `Integer` slot required here by constant 'Raw': a `Bytes` is not an `Integer`, and this language defines no conversion between them.",
                "TRULIC2115 9:23 a `Bytes` cannot fill the `Boolean` slot required here by constant 'Copy': a `Bytes` is not a `Boolean`, and this language defines no conversion between them.",
                "TRULIC2115 11:32 a `Bytes` cannot fill the `Integer` slot required here by parameter 'n' of function 'PlusOne': a `Bytes` is not an `Integer`, and this language defines no conversion between them.",
                "TRULIC2211 15:25 Constant 'Ratio' has no value: it divides by zero",
            ],
            errors.Select(Show));
    }

    /// <summary>The evaluator runs a value that a function could not return, so the value obeys the rules of a function
    /// body first, and each mistake is one report.</summary>
    [Theory]
    [InlineData("Integer", "Missing", "TRULIC2002 21:24 Value 'Missing' is not defined")]
    [InlineData("Integer", "Twice(1, 2)", "TRULIC2128 21:24 'Twice' takes 1 argument, and this call passes 2.")]
    [InlineData("Boolean", "Score(1) == 1", "TRULIC2094 21:24 operator `==` compares `Score` with its base type `Integer`")]
    [InlineData("Integer", "Limit.Nope", "TRULIC2123 21:30 Member 'Nope' is not declared for this value")]
    [InlineData("Boolean", "!Limit", "TRULIC2004 21:25 The operand of `!` must be a `Boolean`")]
    [InlineData("Integer", "Limit(1)", "TRULIC2157 21:24 `Limit` names nothing callable here")]
    [InlineData("Integer", "Twice(1)(2)", "TRULIC2157 21:24 `Twice(1)` is a value, and only a function can be called")]
    [InlineData("Integer", "Row { N: 1 }.N", "TRULIC2001 21:24 Type 'Row' is not defined")]
    [InlineData("Integer", "Late(1)", "TRULIC2211 21:24 Constant 'Probe' has no value: it calls the contextual function 'Late'")]
    public void A_value_obeys_the_rules_of_a_function_body(string type, string value, string expected)
    {
        var error = Assert.Single(Errors($$"""
            module Demo.Rules

            type Score: Integer

            const Limit: Integer = 20

            pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "doubles" { (3) == 6 }
            }

            contextual Late(n: Integer): Integer
              using [Moment]
            {
              return Moment > "2026-01-01T00:00:00Z" ? n : 0

              verify "late" { (1) == 0 }
            }
            const Probe: {{type}} = {{value}}
            """));

        Assert.StartsWith(expected, Show(error), StringComparison.Ordinal);
    }

    /// <summary>The build computes a constant, so it needs no guard for a divisor or an option that it can read. A
    /// function that divides by a constant needs none either.</summary>
    [Fact]
    public void A_number_that_a_constant_writes_guards_a_division()
    {
        var errors = Errors("""
            module Demo.Divides

            const Pack: Integer = 20

            const None0: Integer = 0

            const Share: Rational = 7 / (Pack - 19)

            const First: Integer = [Pack].get(0).Value

            pure Packs(n: Integer): Rational
            {
              return n / Pack

              verify "packs" { (40) == 2 }
            }

            pure Broken(n: Integer): Rational
            {
              return n / None0

              verify "broken" { (40) == 2 }
            }
            """);

        Assert.Equal(
            ["TRULIC2053 20:14 divisor `None0` is not guaranteed to be non-zero, so this division can throw at runtime"],
            errors.Select(Show));
    }

    /// <summary>A constant holds a case of a generic union in each spelling, and a payload takes the instance's type.</summary>
    [Fact]
    public void A_case_of_a_generic_union_is_a_constant()
    {
        const string source = """
            module Demo.Slots

            error E { Zero }

            type Positive: Integer
              check value > 0 rejects E.Zero
              verify "zero" { (0) rejects E.Zero }

            union Slot<T> { Full(V: T), Empty }

            const Named: Slot<Integer> = Slot.Full { V: 1 }

            const Positional: Slot<Integer> = Slot.Full(1)

            const Bare: Slot<Integer> = Full(1)

            const Typed: Slot<Integer> = Slot<Integer>.Full(1)

            const Wider: Slot<Decimal> = Slot.Full(1)

            const Nested: Slot<Slot<Integer>> = Slot.Full(Slot.Full(1))

            const Items: List<Slot<Integer>> = [Slot.Full(1), Slot.Empty]

            const None0: Slot<Integer> = Slot.Empty
            """;
        Assert.Empty(Errors(source));
        var bound = HirBinder.Bind([TrulicParser.Parse(source)])[0];
        string? Value(string name) => bound.TryConstantValue(new BoundDeclarationSymbol("Demo.Slots", name), out var value)
            ? EvaluatedObject.Describe(value)
            : "no value";

        Assert.Equal(
            ["Full(1)", "Full(1)", "Full(1)", "Full(1)", "Full(1)", "Full(Full(1))", "[Full(1), Empty]", "Empty"],
            new[] { "Named", "Positional", "Bare", "Typed", "Wider", "Nested", "Items", "None0" }.Select(Value));

        Assert.Equal(
            ["TRULIC2211 11:33 Constant 'Refused' has no value: a value fails a check of its type and rejects Demo.Slots.E.Zero"],
            Errors(source[..source.IndexOf("const Named", StringComparison.Ordinal)]
                + "const Refused: Slot<Positive> = Slot.Full(0)\n").Select(Show));
    }

    [Fact]
    public void An_extern_module_holds_no_constant() =>
        Assert.Equal(
            ["TRULIC2040 3:1 'extern module' may contain only extern declarations, error types, and unions; 'Limit' is a constant declaration."],
            Errors("extern module Demo.Host impl \"Host.cs\"\n\nconst Limit: Integer = 20\n").Select(Show));

    [Fact]
    public void A_constant_without_its_type_or_its_value_is_a_parse_error_that_shows_the_form()
    {
        var (module, diagnostics) = TrulicParser.TryParse("module Demo.Bad\n\nconst NoType = 1\n\nconst NoValue: Integer\n");
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.Null(module);

        Assert.Equal(
            [
                "TRULIC1001 3:14 expected `:` after the constant name `NoType`, found `=`",
                "TRULIC1001 5:23 expected `=` to give the constant `NoValue` its value, found end of line",
            ],
            errors.Select(Show));
        Assert.All(errors, d => Assert.Equal("constants are written `const Name: Type = value`", d.Help));
    }

    [Fact]
    public void The_formatter_writes_a_constant_in_canonical_form()
    {
        const string written = "module Demo.Format\n\n/// The limit.\nprivate   const Limit :Integer=   10*2\n@PII\nconst  Contact: String =\"a\"\n";

        Assert.Equal(
            "module Demo.Format\n\n/// The limit.\nprivate const Limit: Integer = 10 * 2\n\n@PII\nconst Contact: String = \"a\"\n",
            Trulic.Compiler.Formatting.Formatter.Format(written).Output);
    }
}
