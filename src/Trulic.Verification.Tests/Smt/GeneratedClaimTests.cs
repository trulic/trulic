using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Trulic.Verification.Smt.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.Smt;

/// <summary>Asks random claims about random rules over two <c>Integer</c> inputs, a <c>Decimal</c> and a
/// <c>Boolean</c>. The solver that a build uses and Z3 must give each claim the same answer, and a run of the
/// rule must confirm it.</summary>
[Collection("Solver budget")]
public sealed class GeneratedClaimTests(ITestOutputHelper output)
{
    private static readonly int? NightlySeed =
        int.TryParse(Environment.GetEnvironmentVariable("TRULIC_CONTROL_SEED"), out var seed) ? seed : null;

    [Fact]
    public void EachClaim_GetsOneAnswerFromBothSolversAndFromARun()
    {
        var seed = NightlySeed ?? 2032;
        var claims = new ClaimSource(new Random(seed));
        var states = new Dictionary<VerificationState, int>();
        string? smallest = null;
        for (var i = 0; i < (NightlySeed.HasValue ? 5_000 : 500); i++)
        {
            var source = claims.Next();
            var (problem, state) = Ask(source);
            if (problem is not null && (smallest is null || source.Length < smallest.Length))
                smallest = $"{problem}\n{source}";
            if (state is { } answered)
                states[answered] = states.GetValueOrDefault(answered) + 1;
        }

        output.WriteLine($"seed {seed}: {string.Join(", ", states.OrderBy(s => s.Key).Select(s => $"{s.Value} {s.Key}"))}");
        Assert.True(smallest is null, $"seed {seed}: {smallest}");
        Assert.True(states.GetValueOrDefault(VerificationState.Failed) > 100, "too few claims fail");
        Assert.True(states.GetValueOrDefault(VerificationState.Verified) > 50, "too few claims hold");
    }

    private static (string? Problem, VerificationState? State) Ask(string source)
    {
        var (module, parseErrors) = TrulicParser.TryParse(source);
        if (module is null)
            return (parseErrors[0].Message, null);
        var analysis = SemanticAnalyzer.Analyze([module]);
        if (analysis.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
            return (error.Message, null);

        try
        {
            using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
            var result = Assert.Single(ProofConjectureDispatcher.Run(analysis.Modules.ToList(), ["Claim.trulic"]).Results);
            return (result.CrossCheck?.Kind == CrossCheckKind.Disputed ? result.Message : null, result.State);
        }
        catch (InvalidOperationException disagreement)
        {
            return (disagreement.Message.Split('\n')[0], null);
        }
    }

    private sealed class ClaimSource(Random random)
    {
        private static readonly string[] Integers = ["0", "1", "2", "3", "7", "10", "100", "250", "-1", "-5"];
        private static readonly string[] Decimals =
            ["0.5", "0.1", "1.5", "2.0", "0.25", "99.99", "3.0", "0.01", "-0.5", "0.9999999999999999999999999999"];
        // A divisor next to one gives counterexamples outside the `Integer` range, which no run can confirm.
        private static readonly string[] Divisors = ["2", "0.5", "0.25", "3.0", "-4.0"];
        private static readonly string[] Comparisons = ["==", "!=", "<", "<=", ">", ">="];

        // A random claim is mostly false, so one in four repeats the rule. The analyzer needs a row; nothing runs it.
        public string Next()
        {
            var rule = Condition(3);
            return $$"""
                module Generated.Claim

                pure Rule(a: Integer, b: Integer, x: Decimal, p: Boolean): Boolean {
                    return {{rule}}

                    verify "row" {
                        (1, 2, 0.5, true) == true
                    }

                    verify "claim" forall (a, b, x, p) where {{Condition(1)}} {
                        (a, b, x, p) == {{(random.Next(4) == 0 ? rule : Condition(1))}}
                    }
                }
                """;
        }

        private string Pick(string[] from) => from[random.Next(from.Length)];

        private string Number(int depth) => depth == 0 || random.Next(3) == 0
            ? random.Next(5) switch { 0 => "a", 1 => "b", 2 => "x", 3 => Pick(Integers), _ => Pick(Decimals) }
            : random.Next(5) switch
            {
                0 => $"({Number(depth - 1)} + {Number(depth - 1)})",
                1 => $"({Number(depth - 1)} - {Number(depth - 1)})",
                2 => $"({Pick(Integers)} * {Number(depth - 1)})",
                3 => $"({Number(depth - 1)} / {Pick(Divisors)})",
                _ => $"({Condition(depth - 1)} ? {Number(depth - 1)} : {Number(depth - 1)})",
            };

        private string Condition(int depth) => depth == 0 || random.Next(3) > 0
            ? $"({Number(depth)} {Pick(Comparisons)} {Number(depth)})"
            : random.Next(4) switch
            {
                0 => $"({Condition(depth - 1)} && {Condition(depth - 1)})",
                1 => $"({Condition(depth - 1)} || {Condition(depth - 1)})",
                2 => $"(!{Condition(depth - 1)})",
                _ => "p",
            };
    }
}
