using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Sends each rounding mode's decision point through Z3 (#1261). Random
/// samples almost never land on a tie, so a wrong tie rule in
/// <c>SmtExprEncoder.EncodeRounded</c> would prove a false claim unseen. Each
/// cell states a claim over a half-interval whose closed end is the decision
/// point: the true claim on the side whose inputs round as the decision point
/// does, the false claim on the other side, where it fails only at that point.
/// The expected values come from <see cref="Reference"/>, which rounds with
/// <see cref="decimal"/> arithmetic, not from the encoder or the runtime.
/// </summary>
public sealed partial class RoundingTieGridTests
{
    // §4.8.6, in its order.
    private static readonly string[] Modes = ["HalfUp", "HalfEven", "HalfDown", "Truncate", "Floor", "Ceiling", "Away"];

    private static readonly int[] Signs = [1, -1];

    public enum GridForm
    {
        /// <summary><c>rounded M to 2</c>.</summary>
        To,

        /// <summary><c>rounded M by inc</c>: 0.05 over a fractional operand, 10 over an Integer.</summary>
        By,
    }

    public enum Operand
    {
        /// <summary>A <c>Decimal</c> parameter.</summary>
        DecimalInput,

        /// <summary>An <c>Integer</c> parameter (#749).</summary>
        IntegerInput,

        /// <summary><c>a / b</c> over an <c>Integer</c> and a positive <c>Integer</c>.</summary>
        Quotient,
    }

    public enum Claim
    {
        True,
        False,
    }

    /// <summary>
    /// The axis combinations no cell can state, with the reason. An Integer is
    /// on every 1/10ᴺ grid, so `to N` over an Integer takes the encoder's
    /// shortcut and has no tie: <see cref="AShortcutPath_SkipsTheTieLogic"/>
    /// covers that path.
    /// </summary>
    private static string? NotExpressible(GridForm grid, Operand operand) =>
        (grid, operand) is (GridForm.To, Operand.IntegerInput)
            ? "an Integer is on every 1/10^N grid: the Integer shortcut, not a tie"
            : null;

    private static bool IsHalfMode(string mode) => mode.StartsWith("Half", StringComparison.Ordinal);

    /// <summary>
    /// The grid point a value of <paramref name="units"/> grid steps rounds
    /// to, in grid steps, by the §4.8.6 table. Independent of the encoder
    /// and of the runtime: <see cref="decimal"/> rounding where .NET names
    /// the rule, and the table's words where it does not.
    /// </summary>
    internal static decimal Reference(string mode, decimal units) => mode switch
    {
        "HalfUp" => decimal.Round(units, MidpointRounding.AwayFromZero),
        "HalfEven" => decimal.Round(units, MidpointRounding.ToEven),
        "HalfDown" => Math.Abs(units - decimal.Truncate(units)) == 0.5m
            ? decimal.Truncate(units)
            : decimal.Round(units, MidpointRounding.AwayFromZero),
        "Truncate" => decimal.Truncate(units),
        "Floor" => decimal.Floor(units),
        "Ceiling" => decimal.Ceiling(units),
        "Away" => units >= 0 ? decimal.Ceiling(units) : decimal.Floor(units),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "not a §4.8.6 mode"),
    };

    /// <summary>One cell, with everything derived from its axes.</summary>
    internal sealed record Cell(string Mode, int Sign, GridForm Grid, Operand Operand, Claim Claim)
    {
        /// <summary>The grid step.</summary>
        public decimal Step => (Grid, Operand) switch
        {
            (GridForm.To, _) => 0.01m,
            (_, Operand.IntegerInput) => 10m,
            _ => 0.05m,
        };

        public string GridText => Grid == GridForm.To ? "to 2" : $"by {Text(Step)}";

        /// <summary>
        /// The decision point in grid steps. A half mode decides at a tie
        /// (3.5 or 2.5 steps, so HalfEven meets an odd and an even floor). A
        /// directed mode rounds a tie as it rounds its neighbours, so it
        /// decides at a grid point, where Ceiling and Away must not step.
        /// </summary>
        public decimal Units
        {
            get
            {
                var whole = Grid == GridForm.By && Operand != Operand.IntegerInput ? 2m : 3m;
                return Sign * (IsHalfMode(Mode) ? whole + 0.5m : whole);
            }
        }

        /// <summary>The decision point as a value.</summary>
        public decimal Point => Units * Step;

        /// <summary>Where the decision point rounds, as a value.</summary>
        public decimal AtPoint => Reference(Mode, Units) * Step;

        // A quarter step holds no other tie or grid point, so each side rounds to one value.
        private decimal Below => Reference(Mode, Units - 0.25m) * Step;

        private decimal Above => Reference(Mode, Units + 0.25m) * Step;

        /// <summary>Whether the decision point rounds as the inputs below it do.</summary>
        public bool PointJoinsBelow => AtPoint == Below;

        /// <summary>The claim's domain: the quarter step on one side of the decision point, both ends closed.</summary>
        public (decimal Low, decimal High) Domain
        {
            get
            {
                var below = (Point - 0.25m * Step, Point);
                var above = (Point, Point + 0.25m * Step);
                return (Claim == Claim.True) == PointJoinsBelow ? below : above;
            }
        }

        /// <summary>The value the claim states: right everywhere for the true claim, and wrong only at the decision point for the false claim.</summary>
        public decimal Expected => Claim == Claim.True ? AtPoint : PointJoinsBelow ? Above : Below;

        public string Label => Claim == Claim.True ? "holds: tie" : "fails: tie";

        public string Source
        {
            get
            {
                var (low, high) = Domain;
                return Operand switch
                {
                    Operand.DecimalInput => $$"""
                        module Probes.Ties

                        pure F(x: Decimal): Rational
                          verify "the decision point" { ({{Text(Point)}}) == {{Text(AtPoint)}} }
                          verify "{{Label}}" forall (x) where x >= {{Text(low)}} && x <= {{Text(high)}} { (x) == {{Text(Expected)}} }
                        { return x rounded {{Mode}} {{GridText}}; }
                        """,
                    // Integer bounds round inward, so the domain holds the same integers.
                    Operand.IntegerInput => $$"""
                        module Probes.Ties

                        pure F(n: Integer): Rational
                          verify "the decision point" { ({{Text(Point)}}) == {{Text(AtPoint)}} }
                          verify "{{Label}}" forall (n) where n >= {{Text(decimal.Ceiling(low))}} && n <= {{Text(decimal.Floor(high))}} { (n) == {{Text(Expected)}} }
                        { return n rounded {{Mode}} {{GridText}}; }
                        """,
                    _ => $$"""
                        module Probes.Ties

                        type Positive: Integer check value > 0 rejects NotPositive

                        pure F(a: Integer, b: Positive): Rational
                          verify "the decision point" { ({{Text(Point * 1000)}}, 1000) == {{Text(AtPoint)}} }
                          verify "{{Label}}" forall (a, b) where b <= 1000 && a >= {{Text(low)}} * b && a <= {{Text(high)}} * b { (a, b) == {{Text(Expected)}} }
                        { return a / b rounded {{Mode}} {{GridText}}; }
                        """,
                };
            }
        }

        /// <summary>The value the claim's inputs give the rounded operand.</summary>
        public Q OperandValue(IReadOnlyDictionary<string, Q> inputs) => Operand switch
        {
            Operand.DecimalInput => inputs["x"],
            Operand.IntegerInput => inputs["n"],
            _ => inputs["a"] / inputs["b"],
        };

        public string[] InputNames => Operand switch
        {
            Operand.DecimalInput => ["x"],
            Operand.IntegerInput => ["n"],
            _ => ["a", "b"],
        };
    }

    private static IEnumerable<Cell> AllCells() =>
        from mode in Modes
        from sign in Signs
        from grid in Enum.GetValues<GridForm>()
        from operand in Enum.GetValues<Operand>()
        from claim in Enum.GetValues<Claim>()
        select new Cell(mode, sign, grid, operand, claim);

    public static TheoryData<string, int, GridForm, Operand, Claim> Cells()
    {
        var data = new TheoryData<string, int, GridForm, Operand, Claim>();
        foreach (var cell in AllCells().Where(c => NotExpressible(c.Grid, c.Operand) is null))
            data.Add(cell.Mode, cell.Sign, cell.Grid, cell.Operand, cell.Claim);
        return data;
    }

    [Fact]
    public void TheGrid_IsTheFullCross_LessTheNamedCombination()
    {
        var all = AllCells().ToList();
        Assert.Equal(7 * 2 * 2 * 3 * 2, all.Count);
        var unstated = all.Where(c => NotExpressible(c.Grid, c.Operand) is not null).ToList();
        Assert.Equal(7 * 2 * 1 * 1 * 2, unstated.Count);
        Assert.All(unstated, c => Assert.Equal((GridForm.To, Operand.IntegerInput), (c.Grid, c.Operand)));
        Assert.Equal(140, Cells().Count);
        Assert.Equal(70, Cells().Count(row => (Claim)row[4] == Claim.True));
        Assert.Equal(56, Cells().Count(row => (Operand)row[3] == Operand.DecimalInput));
        Assert.Equal(28, Cells().Count(row => (Operand)row[3] == Operand.IntegerInput));
        Assert.Equal(56, Cells().Count(row => (Operand)row[3] == Operand.Quotient));

        // The decision point rounds as exactly one side does, so the false
        // claim is wrong at that point and nowhere else.
        Assert.All(all, c => Assert.NotEqual(c.PointJoinsBelow, c.AtPoint == Reference(c.Mode, c.Units + 0.25m) * c.Step));
    }

    [Fact]
    public void TheReference_AgreesWithTheModeTable()
    {
        // §4.8.6 at ±3.5 and ±2.5 steps, written out: the oracle's own check.
        string[] rows =
        [
            "HalfUp 3.5 4", "HalfUp -3.5 -4", "HalfUp 2.5 3", "HalfUp -2.5 -3",
            "HalfEven 3.5 4", "HalfEven -3.5 -4", "HalfEven 2.5 2", "HalfEven -2.5 -2",
            "HalfDown 3.5 3", "HalfDown -3.5 -3", "HalfDown 2.5 2", "HalfDown -2.5 -2",
            "Truncate 3.5 3", "Truncate -3.5 -3", "Floor 3.5 3", "Floor -3.5 -4",
            "Ceiling 3.5 4", "Ceiling -3.5 -3", "Away 3.5 4", "Away -3.5 -4",
            "Floor 3 3", "Ceiling 3 3", "Away -3 -3", "Truncate -3 -3",
        ];
        foreach (var row in rows)
        {
            var parts = row.Split(' ');
            Assert.True(
                decimal.Parse(parts[2], CultureInfo.InvariantCulture) == Reference(parts[0], decimal.Parse(parts[1], CultureInfo.InvariantCulture)),
                row);
        }
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ADecisionPoint_ThroughZ3_AgreesWithTheReference(string mode, int sign, GridForm grid, Operand operand, Claim claim)
    {
        var cell = new Cell(mode, sign, grid, operand, claim);
        var (output, result) = RunSingle(cell.Source);
        Assert.Equal("forall_F_" + (claim == Claim.True ? "holds" : "fails") + "__tie", result.EntryName);
        Assert.Empty(output.Diagnostics);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        var (low, high) = cell.Domain;

        if (claim == Claim.True)
        {
            Assert.True(result.State == VerificationState.Verified, $"{result.State} {result.Reason}: {result.Message}\n{cell.Source}");
            Assert.Null(result.Reason);
            Assert.Null(result.Message);
            Assert.Null(result.Witness);
            Assert.Null(result.SampledCases);
            Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
            if (SampledDetail().Match(check.Detail) is { Success: true } sampled)
            {
                Assert.Equal(int.Parse(sampled.Groups[1].Value, CultureInfo.InvariantCulture), check.Cases);
            }
            else
            {
                // No sample landed in the quarter step, so the run took Z3's input.
                var input = DomainInputDetail().Match(check.Detail);
                Assert.True(input.Success, check.Detail);
                Assert.Equal(1, check.Cases);
                var value = cell.OperandValue(Bindings(input.Groups[1].Value, cell.InputNames));
                Assert.True(value >= Q.Of(low) && value <= Q.Of(high), $"{check.Detail} is outside [{low}, {high}]");
            }
            return;
        }

        // The false claim is wrong only at the decision point, so Z3's
        // counterexample must be that point, and the run must fail there.
        Assert.True(result.State == VerificationState.Failed, $"{result.State} {result.Reason}: {result.Message}\n{cell.Source}");
        Assert.Equal(VerificationFailureReason.ProofDisproven, result.Reason);
        var message = FailedMessage().Match(result.Message ?? "");
        Assert.True(message.Success, result.Message);
        Assert.Equal(RowLine(cell.Source), int.Parse(message.Groups[1].Value, CultureInfo.InvariantCulture));
        var shown = Bindings(message.Groups[2].Value, cell.InputNames);
        Assert.Equal(Q.Of(cell.Point), cell.OperandValue(shown));

        var witness = Assert.IsType<WitnessModel>(result.Witness);
        Assert.Equal(cell.InputNames.Order(StringComparer.Ordinal), witness.Fields!.Keys.Order(StringComparer.Ordinal));
        Assert.All(cell.InputNames, name => Assert.Equal(shown[name], Q.Parse(witness.Fields![name].PrimitiveValue!)));

        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal(1, check.Cases);
        var replay = ReplayDetail().Match(check.Detail);
        Assert.True(replay.Success, check.Detail);
        Assert.Equal(shown, Bindings(replay.Groups[1].Value, cell.InputNames));
    }

    /// <summary>
    /// Each path that returns the operand without the tie logic. The grid is
    /// 1/10^2000, past the encoder's 1024-place numeral budget, so a cell goes
    /// operational Unverified if its shortcut stops applying.
    /// </summary>
    public static TheoryData<string, string> Shortcuts() => new()
    {
        { "an Integer operand at `to N`", """
            module Probes.Shortcuts

            pure F(n: Integer): Rational
              verify "base" { (3) == 3 }
              verify "holds: shortcut" forall (n) { (n) == n }
            { return n rounded HalfUp to 2000; }
            """ },
        { "a Decimal input at N >= 28", """
            module Probes.Shortcuts

            pure F(x: Decimal): Rational
              verify "base" { (3.5) == 3.5 }
              verify "holds: shortcut" forall (x) { (x) == x }
            { return x rounded HalfUp to 2000; }
            """ },
        { "a constant already on the grid", """
            module Probes.Shortcuts

            pure F(n: Integer): Rational
              verify "base" { (3) == 3.125 }
              verify "holds: shortcut" forall (n) where n >= -1000 && n <= 1000 { (n) == n + 0.125 }
            { return n + (1 / 8 rounded Ceiling to 2000); }
            """ },
    };

    [Theory]
    [MemberData(nameof(Shortcuts))]
    public void AShortcutPath_SkipsTheTieLogic(string path, string source)
    {
        var (output, result) = RunSingle(source);
        Assert.True(result.State == VerificationState.Verified, $"{path}: {result.State} {result.Reason}: {result.Message}");
        Assert.Null(result.Reason);
        Assert.Null(result.Message);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Matches(SampledDetail(), check.Detail);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void ADecimalInputAt27Places_StillMeetsItsTie()
    {
        // 5e-28 is a Decimal, and half of the 1e-27 grid: the Decimal
        // shortcut starts at 28 places, so this tie takes the tie logic.
        var output = Run("""
            module Probes.Shortcuts

            pure F(x: Decimal): Rational
              verify "base" { (0.0000000000000000000000000005) == 0.000000000000000000000000001 }
              verify "holds: tie" forall (x) where x >= 0.0000000000000000000000000005 && x <= 0.00000000000000000000000000075 { (x) == 0.000000000000000000000000001 }
              verify "fails: tie" forall (x) where x >= 0.00000000000000000000000000025 && x <= 0.0000000000000000000000000005 { (x) == 0 }
            { return x rounded HalfUp to 27; }
            """);
        Assert.Empty(output.Diagnostics);
        Assert.Equal(["forall_F_holds__tie", "forall_F_fails__tie"], output.Results.Select(r => r.EntryName));
        Assert.Equal(VerificationState.Verified, output.Results[0].State);
        Assert.Equal(CrossCheckKind.Confirmed, output.Results[0].CrossCheck!.Kind);
        var failed = output.Results[1];
        Assert.Equal(VerificationState.Failed, failed.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, failed.Reason);
        var message = FailedMessage().Match(failed.Message ?? "");
        Assert.True(message.Success, failed.Message);
        Assert.Equal(Q.Of(0.0000000000000000000000000005m), Bindings(message.Groups[2].Value, ["x"])["x"]);
        Assert.Equal(new CrossCheck(CrossCheckKind.Confirmed, "Z3's counterexample fails when run: x = 0.0000000000000000000000000005", 1), failed.CrossCheck);
    }

    /// <summary>
    /// An exact conversion over a rounded value. On a bounded domain Z3 proves
    /// the claim and the conversion's definedness.
    /// </summary>
    public static TheoryData<string, string> BoundedConversions() => new()
    {
        { "toDecimalExact", """
            module Probes.Conversions

            pure F(r: Rational): Decimal
              verify "base" { (0.035) == 0.04 }
              verify "holds: bounded" forall (r) where r >= -1000 && r <= 1000 { (r) <= r + 0.005 }
            { return (r rounded HalfEven to 2).toDecimalExact(); }
            """ },
        { "toIntegerExact", """
            module Probes.Conversions

            pure F(x: Decimal): Integer
              verify "base" { (2.5) == 2 }
              verify "holds: bounded" forall (x) where x >= -1000.0 && x <= 1000.0 { (x) <= x + 0.5 }
            { return (x rounded HalfEven to 0).toIntegerExact(); }
            """ },
    };

    [Theory]
    [MemberData(nameof(BoundedConversions))]
    public void ABoundedConversionOfARoundedValue_IsVerified(string conversion, string source)
    {
        var (output, result) = RunSingle(source);
        Assert.True(result.State == VerificationState.Verified, $"{conversion}: {result.State} {result.Reason}: {result.Message}");
        Assert.Null(result.Reason);
        Assert.Null(result.SampledCases);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Matches(SampledDetail(), check.Detail);
        Assert.Empty(output.Diagnostics);
    }

    /// <summary>
    /// A defect Z3 can reach: the definedness check finds a model, the run
    /// replays it, and the claim fails with Z3's input when the run meets the
    /// same defect there. The narrow domains are ones no sample reaches.
    /// </summary>
    public static TheoryData<string, string, string, string> ReachableDefects() => new()
    {
        { "toDecimalExact, unbounded", "non-representable conversion", "r", """
            module Probes.Conversions

            pure F(r: Rational): Decimal
              verify "base" { (0.035) == 0.04 }
              verify "fails: unbounded" forall (r) { (r) <= r + 0.005 }
            { return (r rounded HalfEven to 2).toDecimalExact(); }
            """ },
        { "toIntegerExact, unbounded", "non-representable conversion", "x", """
            module Probes.Conversions

            pure F(x: Decimal): Integer
              verify "base" { (2.5) == 2 }
              verify "fails: unbounded" forall (x) { (x) <= x + 0.5 }
            { return (x rounded HalfEven to 0).toIntegerExact(); }
            """ },
        { "toIntegerExact, past every sample", "non-representable conversion", "x", """
            module Probes.Conversions

            pure F(x: Decimal): Integer
              verify "base" { (2.5) == 2 }
              verify "fails: narrow" forall (x) where x >= 9223372036854775000.0 && x <= 9223372036854777000.0 { (x) <= x + 0.5 }
            { return (x rounded HalfEven to 0).toIntegerExact(); }
            """ },
        { "Integer overflow, past every sample", "arithmetic overflow", "n", """
            module Probes.Conversions

            pure F(n: Integer): Integer
              verify "base" { (2) == 4 }
              verify "fails: narrow" forall (n) where n >= 4611686018427387000 && n <= 4611686018427388000 { (n) >= n }
            { return n * 2; }
            """ },
    };

    [Theory]
    [MemberData(nameof(ReachableDefects))]
    public void AReachableDefect_IsFailedByZ3_AndTheRunConfirmsIt(string cell, string defect, string name, string source)
    {
        var output = Run(source);
        var failed = Assert.Single(output.Results);
        Assert.True(failed.State == VerificationState.Failed, $"{cell}: {failed.State} {failed.Reason}: {failed.Message}");
        Assert.Equal(VerificationFailureReason.ProofDisproven, failed.Reason);
        Assert.Null(failed.SampledCases);
        var message = Regex.Match(failed.Message ?? "", $@"^{Regex.Escape(defect)} is reachable — counter-example: {name} = (\S+)$");
        Assert.True(message.Success, failed.Message);
        var input = Q.Parse(message.Groups[1].Value);
        var witness = Assert.IsType<WitnessModel>(failed.Witness);
        Assert.Equal([name], witness.Fields!.Keys);
        Assert.Equal(input, Q.Parse(witness.Fields[name].PrimitiveValue!));
        var check = Assert.IsType<CrossCheck>(failed.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal(1, check.Cases);
        var replay = Regex.Match(check.Detail, $@"^Z3's counterexample fails when run: defect \({Regex.Escape(defect)}\): [^;]+; {name} = (\S+)$");
        Assert.True(replay.Success, check.Detail);
        Assert.Equal(input, Q.Parse(replay.Groups[1].Value));
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void AZ3DefectTheRunDoesNotMeet_KeepsTheRefusal_AndTheSamplerAnswers()
    {
        // The seeded fault encodes `*` as `+`, so Z3 reports `n + 1`
        // overflowing at n = MAX where the run computes `n * 1`. The run holds
        // there, so Z3's witness fails nothing: the claim goes to the sampler
        // with Z3's refusal, as before.
        const string Holds = """
            module Probes.Conversions

            pure F(n: Integer): Integer
              verify "base" { (3) == 3 }
              verify "holds: never below" forall (n) { (n) >= n }
            { return n * 1; }
            """;
        Assert.Equal(VerificationState.Verified, Assert.Single(Run(Holds).Results).State);
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(Holds);
        var sampled = Assert.Single(output.Results);
        Assert.Equal(VerificationState.Verified, sampled.State);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, sampled.Reason);
        Assert.Null(sampled.CrossCheck);
        Assert.Matches(
            @"^sampled \d+ cases, seed 0x[0-9A-F]{8,16}, no counter-example \(Z3 refused to prove it: arithmetic overflow is reachable — the Integer range obligation fails over the quantified domain; bound the input with a `where` clause on the claim or a `check` precondition so `Verified` can promise defect-freedom \(ADR-0009\)\)$",
            sampled.Message);

        // A real defect elsewhere (n - 10 below MIN) is the sampler's to find,
        // and its failure keeps Z3's refusal beside it.
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run("""
                module Probes.Conversions

                pure F(n: Integer): Integer
                  verify "base" { (13) == 3 }
                  verify "fails: below the range" forall (n) { (n) <= n }
                { return n * 1 - 10; }
                """);
        var failed = Assert.Single(output.Results);
        Assert.Equal(VerificationState.Failed, failed.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, failed.Reason);
        Assert.NotNull(failed.SampledCases);
        Assert.Null(failed.CrossCheck);
        Assert.Matches(
            @"^defect \(arithmetic overflow\) at case \d+: [^;]+; n = -\d+ \(Z3 refused to prove it: arithmetic overflow is reachable — the Integer range obligation fails over the quantified domain; bound the input with a `where` clause on the claim or a `check` precondition so `Verified` can promise defect-freedom \(ADR-0009\)\)$",
            failed.Message);
    }

    [Fact]
    public void AZ3DefectWhereTheRunFailsForAnotherReason_IsNotReportedAsThatDefect()
    {
        // Under the seeded fault Z3 reads `n * 1` as `n + 1`: the claim holds
        // for Z3, and its overflow model is n = MAX. The run computes `n * 1`,
        // meets no overflow there, and fails the row instead. A failure at
        // Z3's input on another ground does not confirm the defect Z3 named,
        // so the claim takes the refusal route and the sampler fails it.
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run("""
                module Probes.Conversions

                pure F(n: Integer): Integer
                  verify "base" { (3) == 3 }
                  verify "fails: above itself" forall (n) { (n) > n }
                { return n * 1; }
                """);
        var failed = Assert.Single(output.Results);
        Assert.True(failed.State == VerificationState.Failed, $"{failed.State} {failed.Reason}: {failed.Message}");
        Assert.Equal(VerificationFailureReason.ProofDisproven, failed.Reason);
        Assert.NotNull(failed.SampledCases);
        Assert.Null(failed.CrossCheck);
        Assert.Matches(
            @"^.+ \(Z3 refused to prove it: arithmetic overflow is reachable — the Integer range obligation fails over the quantified domain; bound the input with a `where` clause on the claim or a `check` precondition so `Verified` can promise defect-freedom \(ADR-0009\)\)$",
            failed.Message);
        Assert.DoesNotMatch("^arithmetic overflow is reachable", failed.Message);
    }

    [Fact]
    public void AVariableDivisorCounterexample_NamesOnlyTheInputs()
    {
        // Z3's model of `a / b` carries its own value for a division by zero
        // (`/0`). It is no input, so the counterexample leaves it out.
        var output = Run("""
            module Probes.Ties

            type Positive: Integer check value > 0 rejects NotPositive

            pure F(a: Integer, b: Positive): Rational
              verify "base" { (35, 1000) == 0.04 }
              verify "fails: tie" forall (a, b) where b <= 1000 && a >= 0.0325 * b && a <= 0.035 * b { (a, b) == 0.03 }
            { return a / b rounded HalfUp to 2; }
            """);
        var failed = Assert.Single(output.Results);
        Assert.Equal(VerificationState.Failed, failed.State);
        var message = FailedMessage().Match(failed.Message ?? "");
        Assert.True(message.Success, failed.Message);
        var shown = Bindings(message.Groups[2].Value, ["a", "b"]);
        Assert.Equal(Q.Of(0.035m), shown["a"] / shown["b"]);
        Assert.Equal(["a", "b"], failed.Witness!.Fields!.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(CrossCheckKind.Confirmed, failed.CrossCheck!.Kind);
        Assert.Empty(output.Diagnostics);
    }

    private static ProofConjectureDispatcher.Output Run(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.True(module is not null, string.Join("; ", diagnostics) + "\n" + source);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("; ", errors) + "\n" + source);
        return ProofConjectureDispatcher.Run([module], ["ties.trulic"]);
    }

    private static (ProofConjectureDispatcher.Output Output, VerificationResult Result) RunSingle(string source)
    {
        var output = Run(source);
        return (output, Assert.Single(output.Results));
    }

    private static int RowLine(string source) =>
        source.Split('\n').Select((line, index) => (line, index)).Single(l => l.line.Contains("forall", StringComparison.Ordinal)).index + 1;

    /// <summary>The named values of a binding list, exactly the
    /// <paramref name="names"/> in order: <c>a = 35, b = 1000</c>.</summary>
    private static Dictionary<string, Q> Bindings(string text, string[] names)
    {
        var parts = text.Split(", ");
        Assert.Equal(names, parts.Select(part => part.Split(" = ")[0]));
        return parts.ToDictionary(part => part.Split(" = ")[0], part => Q.Parse(part.Split(" = ", 2)[1]), StringComparer.Ordinal);
    }

    // Trailing zeros dropped, so a whole value reads as an Integer literal.
    private static string Text(decimal value) => (value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^sampled (\d+) cases, seed 0x[0-9A-F]{8,16}, no counter-example$")]
    private static partial Regex SampledDetail();

    [GeneratedRegex(@"^no sample ran in the domain, and Z3's input holds when run: (.+)$")]
    private static partial Regex DomainInputDetail();

    [GeneratedRegex(@"^assertion row 1 \(line (\d+)\) is falsifiable — counter-example: (.+)$")]
    private static partial Regex FailedMessage();

    [GeneratedRegex(@"^Z3's counterexample fails when run: (.+)$")]
    private static partial Regex ReplayDetail();

    /// <summary>An exact rational in lowest terms, denominator positive.</summary>
    internal readonly record struct Q : IComparable<Q>
    {
        public Q(BigInteger num, BigInteger den)
        {
            if (den.IsZero) throw new DivideByZeroException();
            if (den.Sign < 0) (num, den) = (-num, -den);
            var gcd = BigInteger.GreatestCommonDivisor(num, den);
            (Num, Den) = gcd.IsOne || gcd.IsZero ? (num, den) : (num / gcd, den / gcd);
        }

        public BigInteger Num { get; }

        public BigInteger Den { get; }

        public static Q Of(decimal value)
        {
            var bits = decimal.GetBits(value);
            var mantissa = new BigInteger((uint)bits[0]) | (new BigInteger((uint)bits[1]) << 32) | (new BigInteger((uint)bits[2]) << 64);
            if (bits[3] < 0) mantissa = -mantissa;
            return new Q(mantissa, BigInteger.Pow(10, (bits[3] >> 16) & 0xFF));
        }

        /// <summary>A value as a counterexample prints it: <c>35</c>, <c>-0.035</c> or <c>-7/200</c>.</summary>
        public static Q Parse(string text)
        {
            var slash = text.IndexOf('/', StringComparison.Ordinal);
            if (slash > 0)
                return Parse(text[..slash]) / Parse(text[(slash + 1)..]);
            var negative = text.StartsWith('-');
            var digits = negative ? text[1..] : text;
            Assert.Matches(@"^\d+(\.\d+)?$", digits);
            var point = digits.IndexOf('.', StringComparison.Ordinal);
            var whole = BigInteger.Parse(digits.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
            var den = point < 0 ? BigInteger.One : BigInteger.Pow(10, digits.Length - point - 1);
            return new Q(negative ? -whole : whole, den);
        }

        public static Q operator /(Q a, Q b) => new(a.Num * b.Den, a.Den * b.Num);

        public int CompareTo(Q other) => (Num * other.Den).CompareTo(other.Num * Den);

        public static bool operator <=(Q a, Q b) => a.CompareTo(b) <= 0;

        public static bool operator >=(Q a, Q b) => a.CompareTo(b) >= 0;

        public static bool operator <(Q a, Q b) => a.CompareTo(b) < 0;

        public static bool operator >(Q a, Q b) => a.CompareTo(b) > 0;

        public override string ToString() => Den.IsOne ? Num.ToString(CultureInfo.InvariantCulture) : $"{Num}/{Den}";
    }
}
