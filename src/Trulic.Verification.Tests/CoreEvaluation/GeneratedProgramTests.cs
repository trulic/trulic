using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Trulic.Verification.Smt.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

[Collection("Solver budget")]
public sealed class GeneratedProgramTests(ITestOutputHelper output)
{
    private sealed record Tariff(int Limit, int Fee, int Input, bool Reverse, bool Match)
    {
        public int Expected => Input == 0 && Match ? 0 : Input <= Limit ? 1 : Fee;

        public string Source(bool fault)
        {
            var high = fault ? Fee + 1 : Fee;
            var decision = Reverse ? $"n <= {Limit} ? 1 : {high}" : $"n > {Limit} ? {high} : 1";
            var expression = Match ? $"match n {{\n 0 => 0\n _ => {decision}\n}}" : decision;
            return $$"""
                module Control.Tariff
                error E { Negative }
                pure Cost(n:Integer): Integer
                  rejects E
                  check n >= 0 rejects E.Negative
                {
                  return {{expression}}
                  verify "bounds" {
                    (-1) rejects E.Negative
                    ({{Input}}) == {{Expected}}
                  }
                  verify "point" forall (n) where n == {{Input}} {
                    (n) == {{Expected}}
                  }
                }
                """;
        }

        public IEnumerable<Tariff> Smaller()
        {
            if (Match) yield return this with { Match = false };
            foreach (var n in new[] { 0, 1, Limit, Limit + 1 })
                if (n < Input) yield return this with { Input = n };
        }
    }

    private sealed record Observation(string Evaluator, string Emitted, string Proof)
    {
        public static Observation Correct(int fee) => new($"Verified Returned {fee}", $"Verified Returned {fee}", "Verified Confirmed");
    }

    private static readonly int? NightlySeed = int.TryParse(Environment.GetEnvironmentVariable("TRULIC_CONTROL_SEED"), out var seed)
        ? seed : null;

    private static int Seed => NightlySeed ?? 2032;

    [Fact]
    public async Task DecisionsAgreeWithTheTariffBeforeAndAfterFormat()
    {
        var random = new Random(Seed);
        for (var i = 0; i < (NightlySeed.HasValue ? 32 : 4); i++)
        {
            var limit = random.Next(2, 100);
            var input = (i % 4) switch { 0 => 0, 1 => limit, 2 => limit + 1, _ => limit + random.Next(2, 100) };
            var tariff = new Tariff(limit, random.Next(2, 100), input, i % 2 == 0, i % 3 != 1);
            output.WriteLine($"seed {Seed}, trial {i}, {tariff}\n{tariff.Source(false)}");
            await Task.Run(() => Check(tariff)).WaitAsync(HangGuard.Bound);
        }
    }

    private void Check(Tariff tariff)
    {
        var before = Observe(tariff, false, false);
        output.WriteLine($"Before {before}");
        var after = Observe(tariff, false, false, format: true);
        output.WriteLine($"After {after}");
        if (before != after || before != Observation.Correct(tariff.Expected))
        {
            var best = Reduce(tariff, t => Observe(t, false, false) == before && Observe(t, false, false, format: true) == after);
            output.WriteLine($"Reduced input {best.Input}\n{best.Source(false)}");
        }
        Assert.Equal(before, after);
        Assert.Equal(Observation.Correct(tariff.Expected), before);
    }

    [Theory]
    [InlineData(true, "Failed Returned 8")]
    [InlineData(false, "Verified Returned 7")]
    public void ReduceAChangedFeeWithoutChangingTheCause(bool shared, string evaluated)
    {
        var original = new Tariff(20, 7, 97, false, true);
        Observation Run(Tariff t) => Observe(t, shared, true);
        var observed = Run(original);
        Assert.Equal(new(evaluated, "Failed Returned 8", "Failed Confirmed"), observed);
        var best = Reduce(original, t => Run(t) == observed);
        Assert.Equal(original with { Match = false, Input = 21 }, best);
        Assert.Equal(observed, Run(best));
    }

    private static Tariff Reduce(Tariff best, Func<Tariff, bool> preserves)
    {
        while (best.Smaller().FirstOrDefault(t => t.Expected == best.Expected && preserves(t)) is { } next)
            best = next;
        return best;
    }

    private static Observation Observe(Tariff tariff, bool evaluatorFault, bool emittedFault, bool format = false)
    {
        string Program(bool fault)
        {
            var source = tariff.Source(fault);
            if (!format) return source;
            var formatted = Formatter.Format(source).Output;
            Assert.NotNull(formatted);
            Assert.Equal(formatted, Formatter.Format(formatted).Output);
            return formatted;
        }

        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        var agreed = InternalSolverStats.CrossCheckAgreed;
        var inconclusive = InternalSolverStats.CrossCheckInconclusive;
        var (compiled, files) = CoreEvaluatorDifferentialTests.Analyze([("Tariff.trulic", Program(emittedFault))]);
        var run = ExecutionStage.Run(compiled, files, null, VerificationPipeline.BuildReferences(), null, default);
        Assert.True(run.Executed, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("Tariff.trulic", Program(evaluatorFault))]);
        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, null), null, default);
        var proof = Assert.Single(ProofConjectureDispatcher.Run(compiled, files).Results);
        var prediction = proof.SampledCases is not null ? $"Sampled {proof.SolverRefusal}"
            : $"{proof.State} {proof.CrossCheck?.Kind.ToString() ?? proof.Reason?.ToString()}";
        if (InternalSolverStats.CrossCheckInconclusive != inconclusive) prediction += " inconclusive";
        if (InternalSolverStats.CrossCheckAgreed == agreed) prediction += " no internal answer";
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, run.Results.Count);
        Assert.Equal("Verified Rejected Negative", Read(run.Results[0]));
        Assert.Equal("Verified Rejected Negative", Read(rows[0].Result, rows[0].Refusal));
        return new(Read(rows[1].Result, rows[1].Refusal), Read(run.Results[1]), prediction);

        static string Read(VerificationResult? result, string? refusal = null)
        {
            if (refusal is not null) return $"Refused {refusal}";
            if (result?.Calls is not { Count: 1 } calls) return $"Lost {result?.Message}";
            return $"{result.State} {calls[0].Exit} {calls[0].Result}";
        }
    }

    [Fact]
    public async Task MalformedParametersStopWithADiagnostic()
    {
        var random = new Random(Seed);
        for (var i = 0; i < (NightlySeed.HasValue ? 64 : 4); i++)
        {
            var source = new Tariff(random.Next(2, 100), 7, 21, i % 3 == 0, i % 5 == 0).Source(false);
            var token = new[] { " ", "::", ",", "=" }[i % 4];
            var broken = i % 8 < 4
                ? source.Replace("n:Integer", $"n{token}Integer", StringComparison.Ordinal)
                : source.Replace("): Integer", $"){token} Integer", StringComparison.Ordinal);
            output.WriteLine($"seed {Seed}, trial {i}\n{broken}");
            var (module, diagnostics) = await Task.Run(() => TrulicParser.TryParse(broken)).WaitAsync(HangGuard.Bound);
            Assert.Null(module);
            Assert.Equal([DiagnosticCodes.UnexpectedToken], diagnostics.Select(d => d.Code));
        }
    }
}
