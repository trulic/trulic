using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// The decline paths of the mutation generator: where an edit's validity
/// cannot be positively determined, the site generates NOTHING — asserted as
/// exact counts, because "contains no arithmetic swap" would pass even if a
/// stray variant were mis-bucketed under another op. The silence corpus for
/// the specification surface lives here too: a module whose only operators
/// sit in verify rows, example values, and tag arguments yields zero variants,
/// pinning that generation never leaves <c>CodeRootEnumerator</c>'s roots.
/// </summary>
public class MutationDeclineTests
{
    /// <summary>The variants of <paramref name="source"/>, less the
    /// parameter transpositions: these fixtures pin expression edits, and
    /// most pass two same-typed parameters to one operator.
    /// <c>MutationCatalogV2Tests</c> pins the transposition itself.</summary>
    private static List<MutationVariant> Generate(string source) =>
        MutationVariantGenerator.Generate(MutationVariantGoldenTests.ParseAnalysisClean(source))
            .Where(v => v.Op != MutationOp.ParameterTransposition)
            .ToList();

    [Fact]
    public void CollatedSort_ElidesOnlyTheDeclaredCapability()
    {
        var variants = Generate("""
            module Probe.CollationMutation

            contextual Sort(values: List<String>): List<String>
              using [Collation]
              verify "Swedish" { (["Åke", "Zed"], "sv-SE") == ["Zed", "Åke"] }
            {
              return values.sort(value => value, Collation);
            }
            """);

        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.CollationCapabilityElision, variant.Op);
        Assert.Equal("values.sort(value => value, Collation)", variant.Original);
        Assert.Equal("values.sort(value => value)", variant.Replacement);
    }

    // ---- Type-aware arithmetic declines ---------------------------------------

    [Fact]
    public void StringConcatenation_GeneratesNoArithmeticVariant()
    {
        // `+` over Strings is concatenation; `-` over Strings is type-invalid,
        // so the swap must not exist. The fixture contains no other operator,
        // so the whole output is empty — asserted exactly.
        var variants = Generate("""
            module Probe.StringConcat

            pure Join(a: String, b: String): String
              verify "joined" {
                ("a", "b") == "ab"
              }
            {
              return a + b;
            }
            """);
        Assert.Empty(variants);
    }

    [Fact]
    public void CollectionLambdaOperand_UsesTheElementType()
    {
        var variants = Generate("""
            module Probe.LambdaOperand

            pure Bump(xs: List<Integer>): List<Integer>
              verify "bumped" {
                ([1, 2]) == [2, 3]
              }
            {
              return xs.map(x => x + 1);
            }
            """);
        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.ArithmeticSwap, variant.Op);
        Assert.Equal("+", variant.Original);
        Assert.Equal("-", variant.Replacement);
    }

    [Fact]
    public void TypedOperands_StillGenerateTheArithmeticVariant()
    {
        // The positive control for the two declines above: the same shape of
        // expression over declared Integers yields exactly the swap.
        var variants = Generate("""
            module Probe.TypedOperand

            pure Bump(a: Integer): Integer
              verify "bumped" {
                (1) == 2
              }
            {
              return a + 1;
            }
            """);
        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.ArithmeticSwap, variant.Op);
        Assert.Equal("+", variant.Original);
        Assert.Equal("-", variant.Replacement);
        Assert.Equal("Probe.TypedOperand.Bump", variant.TargetFqn);
    }

    [Fact]
    public void DecimalBackedMoney_GeneratesTheArithmeticVariant_FromItsDeclaration()
    {
        var variants = Generate("""
            module Probe.DecimalMoney

            type Money: Rational

            pure Add(a: Money, b: Money): Money
              verify "added" { (1.0, 2.0) == 3.0 }
            {
              return a + b;
            }
            """);

        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.ArithmeticSwap, variant.Op);
        Assert.Equal("+", variant.Original);
        Assert.Equal("-", variant.Replacement);
    }

    [Fact]
    public void StringBackedMoney_GeneratesNoArithmeticVariant_FromItsSpelling()
    {
        var variants = Generate("""
            module Probe.StringMoney

            type Money: String

            pure Join(a: Money, b: Money): Money
              verify "joined" { ("a", "b") == "ab" }
            {
              return a + b;
            }
            """);

        Assert.Empty(variants);
    }

    [Fact]
    public void IntegerMultiplication_SwapsToASum_NotToADivision()
    {
        // Trulic's `/` never produces an Integer (TRULIC2076), so `*` -> `/`
        // over Integer operands would change the expression's TYPE — a
        // type-invalid edit that must not be generated. `*` -> `+` keeps it
        // (#1373). Exact counts.
        var variants = Generate("""
            module Probe.IntegerProduct

            pure Area(w: Integer, h: Integer): Integer
              verify "sized" {
                (2, 3) == 7
              }
            {
              return w * h + 1;
            }
            """);
        Assert.Equal(
            [(MutationOp.ArithmeticSwap, "+", "-"), (MutationOp.ArithmeticSwap, "*", "+")],
            variants.Select(variant => (variant.Op, variant.Original, variant.Replacement)));
    }

    // ---- The timeline pairs (#796) --------------------------------------------

    /// <summary>
    /// A window plus a window swaps. #796 retired the flat exclusion that
    /// answered "no" for every <c>Duration</c>. Over that pair <c>+</c> and
    /// <c>-</c> both denote a <c>Duration</c>. So the edit is type-invariant
    /// and the site is measurable.
    /// </summary>
    [Fact]
    public void TwoWindows_GenerateTheArithmeticVariant()
    {
        var variants = Generate("""
            module Probe.WindowSum

            pure Total(a: Duration, b: Duration): Duration
              verify "summed" {
                ("PT1H", "PT30M") == "PT1H30M"
              }
            {
              return a + b;
            }
            """);
        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.ArithmeticSwap, variant.Op);
        Assert.Equal("+", variant.Original);
        Assert.Equal("-", variant.Replacement);
    }

    /// <summary>
    /// An instant plus a window swaps for the same reason: both operators
    /// denote an <c>Instant</c>.
    /// </summary>
    [Fact]
    public void AnInstantAndAWindow_GenerateTheArithmeticVariant()
    {
        var variants = Generate("""
            module Probe.InstantWindow

            pure Back(at: Instant, w: Duration): Instant
              verify "earlier" {
                ("2026-08-01T00:00:00Z", "PT1H") == "2026-07-31T23:00:00Z"
              }
            {
              return at - w;
            }
            """);
        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.ArithmeticSwap, variant.Op);
        Assert.Equal("-", variant.Original);
        Assert.Equal("+", variant.Replacement);
    }

    /// <summary>
    /// Two instants do NOT swap. Their difference is a window and no instant
    /// adds to another, so the edit would change the expression's type. This is
    /// the pair that shows the rule reads the temporal table rather than a flat
    /// list of accepted names.
    /// </summary>
    [Fact]
    public void TwoInstants_DeclineTheArithmeticVariant()
    {
        var variants = Generate("""
            module Probe.InstantDifference

            pure Between(a: Instant, b: Instant): Duration
              verify "the window between" {
                ("2026-08-01T00:00:00Z", "2026-08-01T01:00:00Z") == "PT1H"
              }
            {
              return b - a;
            }
            """);
        Assert.Empty(variants);
    }

    /// <summary>
    /// A scaled window does not swap either. <c>Duration / Integer</c> is
    /// refused (TRULIC2107), so the edit produces a program the analyzer
    /// rejects.
    /// </summary>
    [Fact]
    public void AScaledWindow_DeclinesTheDivisionSwap()
    {
        var variants = Generate("""
            module Probe.ScaledWindow

            pure Scale(unit: Duration, count: Integer): Duration
              verify "scaled" {
                ("PT1H", 3) == "PT3H"
              }
            {
              return unit * count;
            }
            """);
        Assert.Empty(variants);
    }

    // ---- Specification roots are never mutated --------------------------------

    [Fact]
    public void SpecificationRoots_GenerateZeroVariants()
    {
        // Operators appear ONLY in specification positions: a verify row's
        // expectation, an example value, and a tag argument. None is a code
        // root, so the output is exactly empty — a variant here would be
        // mutating the oracle.
        var variants = Generate("""
            module Probe.SpecOnly

            tag Owner {
              Team: Integer
            }

            pure Add(a: Integer, b: Integer): Integer
              verify "adds" {
                (1, 2) == 1 + 2
              }
            {
              return a;
            }

            shape Holder {
              @Owner(Team: 1 + 2)
              Field: Integer

              example Sample {
                Field: 2 + 3
              }
            }
            """);
        Assert.Empty(variants);
    }

    // ---- Rejection-kind declines ----------------------------------------------

    [Fact]
    public void RejectionWithoutSameSignatureSibling_GeneratesNoSwap()
    {
        // `Only` has no sibling with an identical payload signature, so the
        // rejection kind cannot be substituted inside the declared closed set.
        // The check still derives its relational swap and operand drop. Their
        // exact set keeps the rejection decline from hiding behind either edit.
        var variants = Generate("""
            module Probe.LoneRejection

            error LoneError {
              Only(Reason: String)
              Different(Count: Integer)
            }

            pure Guarded(n: Integer): Integer
              rejects LoneError.Only
              check n > 0 rejects LoneError.Only("must be positive")
              verify "guarded" {
                (5) == 5
                (0) rejects LoneError.Only
              }
            {
              return n;
            }
            """);
        Assert.Equal(
            [MutationOp.RelationalSwap, MutationOp.CheckOperandDrop],
            variants.Select(variant => variant.Op).Order());
        Assert.Equal(0, variants.Count(v => v.Op == MutationOp.RejectionKindSwap));
    }

    [Fact]
    public void DottedNameWhoseHeadIsAValue_IsNeverTreatedAsAVariantReference()
    {
        // `carrier.Fallback` is a MEMBER PATH — its head is a parameter — yet
        // it parses to the same QualifiedIdentifierExpr as a `Union.Variant`
        // reference, and the union `Fallback` sits in even declares a variant
        // spelled like the FIELD's value. The resolver must read the binder
        // (the head is a value) and decline the cell flip, never step to a
        // "sibling" of a union the path never referenced.
        var variants = Generate("""
            module Probe.MemberPathCell

            union Fallbacks {
              Primary
              Backup
            }

            shape Carrier {
              Fallback: Fallbacks
            }

            pure Choose(carrier: Carrier, n: Integer): Fallbacks
              verify "chosen" {
                (Carrier { Fallback: Fallbacks.Primary }, -1) == Fallbacks.Primary
                (Carrier { Fallback: Fallbacks.Primary }, 1) == Fallbacks.Backup
              }
            {
              return table (n) {
                (< 0) => carrier.Fallback
                (_) => Fallbacks.Backup
              };
            }
            """);
        // The member-path cell declines; the literal `Fallbacks.Backup` cell
        // flips to its declared sibling, and the `<` pattern swaps. Exact.
        Assert.Equal(2, variants.Count);
        Assert.Equal(1, variants.Count(v => v.Op == MutationOp.RelationalSwap));
        var flip = Assert.Single(variants, v => v.Op == MutationOp.TableCellFlip);
        Assert.Equal("Fallbacks.Backup", flip.Original);
        Assert.Equal("Fallbacks.Primary", flip.Replacement);
    }

    // ---- Table-cell declines --------------------------------------------------

    [Fact]
    public void NonEnumerableTableCells_GenerateNoFlip()
    {
        // Numeric output cells are not enumerable, so no cell flips; the two
        // pattern comparisons still swap. Exact counts pin both directions.
        var variants = Generate("""
            module Probe.NumericTable

            pure Fee(n: Integer): Integer
              verify "fees" {
                (20) == 5
                (5) == 9
              }
            {
              return table (n) {
                (>= 10) => 5
                (_) => 9
              };
            }
            """);
        Assert.Equal(0, variants.Count(v => v.Op == MutationOp.TableCellFlip));
        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.RelationalSwap, variant.Op);
    }

    [Fact]
    public void PayloadCarryingVariantCell_DeclinesTheFlip()
    {
        // A payload-carrying result is not an enumerable value; only the two
        // zero-payload cells flip (to each other).
        var variants = Generate("""
            module Probe.PayloadCell

            union Outcome {
              Won
              Lost
              Scored(Points: Integer)
            }

            pure Judge(n: Integer): Outcome
              verify "judged" {
                (20) == Outcome.Won
                (5) == Outcome.Scored(5)
                (0) == Outcome.Lost
              }
            {
              return table (n) {
                (>= 10) => Outcome.Won
                (>= 1) => Outcome.Scored(n)
                (_) => Outcome.Lost
              };
            }
            """);
        var flips = variants.Where(v => v.Op == MutationOp.TableCellFlip).ToList();
        Assert.Equal(2, flips.Count);
        Assert.Equal("Outcome.Won -> Outcome.Lost",
            $"{flips[0].Original} -> {flips[0].Replacement}");
        Assert.Equal("Outcome.Lost -> Outcome.Won",
            $"{flips[1].Original} -> {flips[1].Replacement}");
    }

    [Fact]
    public void CollectionLambdaReceiver_ProducesNestedIntrinsicVariants()
    {
        var variants = Generate("""
            module Probe.CollectionLambdaReceiver

            pure Keep(values: List<String>): List<Boolean>
              verify "kept" { (["ab"]) == [true] }
            {
              return values.map(value => value.slice(0, 1).endsWith("a"));
            }
            """);

        Assert.Collection(
            variants.Where(variant => variant.Op == MutationOp.IntrinsicCallReplacement),
            variant =>
            {
                Assert.Equal("value.slice(0, 1).endsWith(\"a\")", variant.Original);
                Assert.Equal("value.slice(0, 1).startsWith(\"a\")", variant.Replacement);
            },
            variant =>
            {
                Assert.Equal("value.slice(0, 1)", variant.Original);
                Assert.Equal("value", variant.Replacement);
            });
    }

    [Fact]
    public void ConditionalReceiver_ProducesTheResolvedIntrinsicVariant()
    {
        var variants = Generate("""
            module Probe.ConditionalMutation

            pure HasPrefix(flag: Boolean): Boolean
              verify "both" {
                (true) == true
                (false) == false
              }
            {
              return (if (flag) { "alpha" } else { "beta" }).startsWith("a");
            }
            """);

        Assert.Equal(
            ["<IfExpr>.startsWith(\"a\") -> <IfExpr>.endsWith(\"a\")"],
            variants
                .Where(variant => variant.Op == MutationOp.IntrinsicCallReplacement)
                .Select(variant => $"{variant.Original} -> {variant.Replacement}")
                .ToList());
    }

    [Fact]
    public void MatchAndTableReceivers_ProduceResolvedIntrinsicVariants()
    {
        var variants = Generate("""
            module Probe.BranchMutation

            pure FromMatch(flag: Boolean): Boolean
              verify "both" {
                (true) == true
                (false) == false
              }
            {
              return (match flag { true => "alpha", false => "beta" }).startsWith("a");
            }
            pure FromTable(flag: Boolean): Boolean
              verify "both" {
                (true) == true
                (false) == false
              }
            {
              return (table (flag) { (true) => "alpha", (false) => "beta" }).startsWith("a");
            }
            """);

        Assert.Equal(
            [
                "<MatchExpr>.startsWith(\"a\") -> <MatchExpr>.endsWith(\"a\")",
                "<TableExpr>.startsWith(\"a\") -> <TableExpr>.endsWith(\"a\")",
            ],
            variants
                .Where(variant => variant.Op == MutationOp.IntrinsicCallReplacement)
                .Select(variant => $"{variant.Original} -> {variant.Replacement}")
                .ToList());
    }

    [Fact]
    public void NestedIntrinsicOperations_EachProduceOneVariant()
    {
        var variants = Generate("""
            module Probe.NestedIntrinsicOperations

            pure FinalUnique(values: List<Integer>): Option<Integer>
              verify "final unique" { ([1, 2, 1]) == Some(2) }
            {
              return values.Distinct.Last;
            }
            """);

        Assert.Collection(
            variants.Where(variant => variant.Op == MutationOp.IntrinsicCallReplacement),
            variant =>
            {
                Assert.Equal("values.Distinct.Last", variant.Original);
                Assert.Equal("values.Distinct.Head", variant.Replacement);
            },
            variant =>
            {
                Assert.Equal("values.Distinct", variant.Original);
                Assert.Equal("values", variant.Replacement);
            });
    }

    [Theory]
    [InlineData(
        "type Text: String\ntype Work: Text",
        "pure Change(value: Work): String verify \"change\" { (\"abc\") == \"b\" } { return value.slice(1, 1); }",
        "value.slice(1, 1)",
        "value.Value.Value")]
    [InlineData(
        "type Work: String",
        "pure Change(value: Work): String verify \"change\" { (\"abc\") == \"b\" } { return value.slice(1, 1); }",
        "value.slice(1, 1)",
        "value.Value")]
    [InlineData(
        "type Values: List<Integer>\ntype Work: Values",
        "pure Change(value: Work): List<Integer> verify \"change\" { ([1, 2, 1]) == [1, 2] } { return value.Distinct; }",
        "value.Distinct",
        "value.Value.Value")]
    [InlineData(
        "type Work: List<Integer>",
        "pure Change(value: Work): List<Integer> verify \"change\" { ([1, 2, 1]) == [1, 2] } { return value.Distinct; }",
        "value.Distinct",
        "value.Value")]
    [InlineData(
        "type Values: Map<String, Integer>\ntype Work: Values",
        "pure Change(value: Work): Map<String, Integer> verify \"change\" { (Map<String, Integer> { \"a\": 1 }) == Map<String, Integer> { } } { return value.remove(\"a\"); }",
        "value.remove(\"a\")",
        "value.Value.Value")]
    [InlineData(
        "type Work: Map<String, Integer>",
        "pure Change(value: Work): Map<String, Integer> verify \"change\" { (Map<String, Integer> { \"a\": 1 }) == Map<String, Integer> { } } { return value.remove(\"a\"); }",
        "value.remove(\"a\")",
        "value.Value")]
    public void ReceiverReplacement_PreservesEveryOwnedAliasHop(
        string aliases, string function, string original, string replacement)
    {
        var variants = Generate($$"""
            module Probe.AliasReceiverMutation

            {{aliases}}

            {{function}}
            """);

        var variant = Assert.Single(variants);
        Assert.Equal(MutationOp.IntrinsicCallReplacement, variant.Op);
        Assert.Equal(original, variant.Original);
        Assert.Equal(replacement, variant.Replacement);
    }

    [Fact]
    public void AggregateLambdaRoles_PreserveNestedIntrinsicMutationSites()
    {
        var variants = Generate("""
            module Probe.AggregateIntrinsicMutation

            pure Folded(values: List<String>): String
              verify "empty" { ([]) == "x" }
            {
              return values.fold("x", acc => item => acc.slice(0, 1) + item.slice(0, 1));
            }
            pure Reduced(values: List<String>): String
              verify "one" { (["x"]) == "x" }
            {
              return values.reduce(left => right => left.slice(0, 1) + right.slice(0, 1));
            }
            """);

        Assert.Equal(
            [
                "acc.slice(0, 1) -> acc",
                "item.slice(0, 1) -> item",
                "left.slice(0, 1) -> left",
                "right.slice(0, 1) -> right",
            ],
            variants
                .Where(variant => variant.Op == MutationOp.IntrinsicCallReplacement)
                .Select(variant => $"{variant.Original} -> {variant.Replacement}")
                .ToList());
    }
}
