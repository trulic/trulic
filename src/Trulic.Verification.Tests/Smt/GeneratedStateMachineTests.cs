using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.Smt;

/// <summary>Builds random state machines and compares each proof, claim and row with a <see cref="StateMachineProgram"/>
/// that tries every input. A proof of something false is unsound. A failure of something true refuses a valid machine.</summary>
[Collection("Solver budget")]
public sealed class GeneratedStateMachineTests(ITestOutputHelper output)
{
    private sealed record Answer(string Question, bool? Truth, VerificationState State);

    private static readonly int? NightlySeed =
        int.TryParse(Environment.GetEnvironmentVariable("TRULIC_CONTROL_SEED"), out var seed) ? seed : null;

    private readonly Dictionary<Answer, int> _answers = [];
    private readonly SortedDictionary<string, int> _refused = new(StringComparer.Ordinal);

    [Fact]
    public async Task EachProofClaimAndRow_AgreesWithTheModel()
    {
        var seed = NightlySeed ?? 2032;
        var random = new Random(seed);
        var machines = NightlySeed.HasValue ? 500 : 40;
        string? problem = null;
        string? smallest = null;
        for (var i = 0; i < machines; i++)
        {
            var program = new StateMachineProgram(random);
            var found = await Task.Run(() => Problem(program)).WaitAsync(HangGuard.Bound).ContinueWith(
                check => check.IsFaulted ? check.Exception.GetBaseException().ToString() : check.Result, TaskScheduler.Default);
            if (found is not null && (smallest is null || program.Source.Length < smallest.Length))
                (problem, smallest) = (found, program.Source);
        }

        Report(seed, machines);
        Assert.True(smallest is null, $"seed {seed}: {problem}\n{smallest}");
        string[] questions = ["claim", $"{ModuleVcClaim.AliasLanding}", $"{ModuleVcClaim.InvariantPreservation}",
            $"{ModuleVcClaim.TransitionArrowReachability}", $"{ModuleVcClaim.TransitionFallthrough}"];
        foreach (var question in questions)
        {
            Assert.True(_answers.GetValueOrDefault(new(question, true, VerificationState.Verified)) > 5, $"too few true answers: {question}");
            Assert.True(_answers.GetValueOrDefault(new(question, false, VerificationState.Failed)) > 5, $"too few false answers: {question}");
        }
    }

    private string? Problem(StateMachineProgram program)
    {
        var (module, parseErrors) = TrulicParser.TryParse(program.Source);
        if (module is null)
            return parseErrors[0].Message;
        var analysis = SemanticAnalyzer.Analyze([module]);
        if (analysis.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            _refused[error.Code] = _refused.GetValueOrDefault(error.Code) + 1;
            // A value that no input can make valid is the one error that a random machine holds.
            return error.Code == DiagnosticCodes.SureLandingFailure ? null : $"{error.Code}: {error.Message}";
        }

        string? problem = null;
        void Judge(string question, VerificationResult result, bool? truth, string? note = null)
        {
            var answer = new Answer(question, truth, result.State);
            _answers[answer] = _answers.GetValueOrDefault(answer) + 1;
            // Each claim is one that Z3 or the sampler can answer, so a refusal is a wrong answer too.
            if (result.State is VerificationState.Verified or VerificationState.Failed && truth != (result.State == VerificationState.Verified)
                || question == "claim" && result.State == VerificationState.Refused)
                problem ??= $"{result.EntryName} at line {result.Line} is {result.State}: {result.Message} {note}";
        }

        string[] paths = ["Machine.trulic"];
        var modules = analysis.Modules.ToList();
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        foreach (var proof in ModuleVcGenerator.Run(modules, paths).Results)
            Judge(proof.Claim.ToString(), proof, program.MustHold(proof));
        foreach (var claim in ProofConjectureDispatcher.Run(modules, paths).Results)
        {
            var truth = program.Claims.Single(c => claim.EntryName.EndsWith("_" + c.Key, StringComparison.Ordinal)).Value;
            Judge("claim", claim, truth.Reached ? truth.Holds : null, truth.Broken);
        }
        foreach (var row in CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default))
            Judge("row", row.Result!, truth: true);

        var emitted = CoreEvaluatorParity.Compare(modules, paths, config: null);
        return problem ?? (emitted.Ran && emitted.Mismatches.Count == 0 ? null : emitted.Report);
    }

    private void Report(int seed, int machines)
    {
        int Count(string question, Func<Answer, bool> which) => _answers.Where(a => a.Key.Question == question && which(a.Key)).Sum(a => a.Value);
        var rows = _answers.Keys.Select(answer => answer.Question).Distinct().Order(StringComparer.Ordinal).Select(question =>
            $"| {question} | {Count(question, a => a.State == VerificationState.Verified)} | {Count(question, a => a.State == VerificationState.Failed)} "
            + $"| {Count(question, a => a.State is VerificationState.Unverified or VerificationState.Refused)} |");
        ControlReport.Write(output, $"""
            ### Random state machines, seed {seed}

            {machines} machines, {_refused.Values.Sum()} refused ({string.Join(", ", _refused.Select(r => $"{r.Value} {r.Key}"))}).

            | Question | True | False | No answer |
            | --- | ---: | ---: | ---: |
            {string.Join("\n", rows)}
            """);
    }
}
