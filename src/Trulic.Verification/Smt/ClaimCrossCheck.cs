using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

internal static class ClaimCrossCheck
{
    internal static ConfirmedDefect? DefectAt(BoundForall block, DefectKind? kind, bool inFilter)
    {
        if (kind is null) return null;
        var filter = inFilter ? block.Where?.Location : null;
        return new(kind.Value, filter?.Line, filter?.Column);
    }

    /// <summary>The answer of a run to a counterexample. <paramref name="Input"/> is the input that the run completed,
    /// where the solver names only a part of it.</summary>
    internal sealed record CounterexampleReplay(
        CrossCheck Check, VerificationFailureReason? Reason, ConfirmedDefect? Defect, string? Input = null)
    {
        internal object?[]? Arguments { get; init; }

        private const string Lead = "counter-example: ";

        /// <summary>The claim's <paramref name="detail"/> with the input that failed when run.</summary>
        internal string? Told(string? detail) =>
            Input is not null && detail?.IndexOf(Lead, StringComparison.Ordinal) is >= 0 and var at
                ? detail[..(at + Lead.Length)] + Input : detail;
    }

    internal static CounterexampleReplay ReplayCounterexample(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, WitnessModel? witness, string? unreadCheck = null)
    {
        using var workScope = VerificationWork.Current.Value?.Scope("counterexample");
        var read = Run(block, fn, hir, witness);
        if (read is { } own && (own.Complete || own.Replay.Reason is not null || own.Replay.Kind == ConjectureSampler.ReplayKind.Falsified))
            return Of(own.Replay, own.Complete);
        // A completed input is not the solver's own, so it can confirm the counterexample and nothing else. Without a
        // concrete input the claim did not fail (language reference §6.9.7).
        var completed = ConjectureSampler.CompleteInput(block, fn, hir, witness, falsify: true);
        if (completed.Kind == ConjectureSampler.ReplayKind.Falsified)
            return Of(completed, complete: false) with { Input = completed.Defect is null ? completed.Detail : null };
        return new(new(CrossCheckKind.NotRun, completed.Kind == ConjectureSampler.ReplayKind.Held
                ? "Z3 names a part of its counterexample only by a symbol, and the claim holds on each input that the run built from it"
                : "Z3's counterexample holds a value the interpreter cannot build"),
            completed.Reason ?? VerificationFailureReason.SolverIncomplete, null);

        CounterexampleReplay Of(ConjectureSampler.ReplayResult replay, bool complete) =>
            new(OfCounterexample(replay, complete, unreadCheck), replay.Reason, DefectAt(block, replay.Defect, replay.InFilter)) { Arguments = replay.Arguments };
    }

    internal static CrossCheck OfCounterexample(
        ConjectureSampler.ReplayResult replay, bool complete, string? unreadCheck = null) => replay.Reason == VerificationFailureReason.OperationalResourceFailure
        ? new(CrossCheckKind.NotRun, replay.Detail)
        : replay.Kind switch
    {
        ConjectureSampler.ReplayKind.Falsified => new(
            CrossCheckKind.Confirmed, $"Z3's counterexample fails when run: {replay.Detail}", Cases: 1),
        ConjectureSampler.ReplayKind.Held => new(
            CrossCheckKind.Disputed, $"Z3's counterexample holds when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.OutsideDomain or ConjectureSampler.ReplayKind.Unreached when unreadCheck is not null => new(
            CrossCheckKind.NotRun, $"the run rejects it: {replay.Detail}"),
        ConjectureSampler.ReplayKind.OutsideDomain when complete => new(
            CrossCheckKind.Disputed, $"Z3's counterexample is outside the claim's domain when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.Unreached when complete => new(
            CrossCheckKind.Disputed, $"every row rejects Z3's counterexample when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.OutsideDomain => new(
            CrossCheckKind.NotRun, $"a value Z3 left free took its zero, which is outside the domain: {replay.Detail}"),
        ConjectureSampler.ReplayKind.Unreached => new(
            CrossCheckKind.NotRun, $"a value Z3 left free took its zero, which every row rejects: {replay.Detail}"),
        ConjectureSampler.ReplayKind.LandingThrew => LandingNotRun(replay.Detail),
        _ => new(CrossCheckKind.NotRun, $"the interpreter cannot run Z3's counterexample: {replay.Detail}"),
    };

    internal static (CrossCheck Check, VerificationFailureReason? Loss, SampleMeasurement? Sample,
        IReadOnlyList<int>? SolverInputs) CheckProof(BoundForall block, BoundFunctionDecl fn, BoundModule hir, ulong seed)
    {
        using var workScope = VerificationWork.Current.Value?.Scope("proofCheck");
        var (check, sample) = SampleProof(block, fn, hir, seed);
        if (sample.Outcome == ConjectureSampler.Outcome.Failed || sample.Reason is not null)
            return (check, sample.LandingThrew ? VerificationFailureReason.SolverIncomplete : sample.Reason, sample.Measurement, null);
        if (sample.Outcome == ConjectureSampler.Outcome.Verified) return (check, null, sample.Measurement, null);

        List<int> replayed = [];
        var (result, loss) = CheckMissed(block, fn, hir, sample.AcceptedPerAssertion, replayed);
        return (result, loss, sample.Measurement, replayed.Count == 0 ? null : replayed);
    }

    private static (CrossCheck Check, VerificationFailureReason? Loss) CheckMissed(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, IReadOnlyList<int>? counts, List<int> replayed)
    {
        var summary = counts is { Count: > 1 } ? ConjectureSampler.Counts(counts) + "; " : "";
        CrossCheck? missing = null;
        CrossCheck? uncheckedInput = null;
        for (var index = 0; index < block.Rows.Length; index++)
        {
            if (counts?[index] > 0) continue;
            var domain = ProofDischargeEngine.FindDomainInput(block, fn, hir, index);
            var row = $"assertion {index + 1}";
            if (domain.Answer == ProofDischargeEngine.DomainAnswer.Empty)
                return (new(CrossCheckKind.EmptyDomain, $"{summary}no input reaches {row}"), null);
            if (domain.Answer == ProofDischargeEngine.DomainAnswer.Unknown)
            {
                var unknown = new CrossCheck(CrossCheckKind.NotRun, $"{summary}Z3 could not establish an input for {row}: {domain.Detail}");
                if (domain.Transient) return (unknown, domain.Reason);
                missing ??= unknown;
                continue;
            }

            var (replay, loss) = CheckDomain(block, fn, hir, domain, index);
            if (replay.Kind == CrossCheckKind.Disputed || loss == VerificationFailureReason.OperationalResourceFailure)
                return (replay, loss);
            if (loss is not null)
                missing ??= new(CrossCheckKind.NotRun, $"{summary}no representable input was confirmed for {row}: {replay.Detail}");
            else if (replay.Kind == CrossCheckKind.NotRun)
                uncheckedInput ??= block.Rows.Length == 1 ? replay : replay with { Detail = $"{summary}{row}: {replay.Detail}" };
            else
                replayed.Add(index + 1);
        }

        if (missing is not null) return (missing, VerificationFailureReason.SolverIncomplete);
        if (uncheckedInput is not null) return (uncheckedInput, null);
        var inputs = replayed.Count == 1 ? $"input for assertion {replayed[0]}" : $"inputs for assertions {string.Join(", ", replayed)}";
        return (new(CrossCheckKind.Confirmed, $"{summary}the run confirmed Z3's {inputs}",
            Cases: block.Rows.Length == 1 ? 1 : null), null);
    }

    private static (CrossCheck Check, VerificationFailureReason? Loss) CheckDomain(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, ProofDischargeEngine.DomainInput domain, int index)
    {
        var run = Run(block, fn, hir, domain.Witness, index);
        var replay = run is { } input
            ? OfDomainInput(input.Replay, input.Complete && domain.UnreadCheck is null)
            : new CrossCheck(CrossCheckKind.NotRun, "Z3's domain input holds a value the interpreter cannot build");
        if (replay.Kind != CrossCheckKind.NotRun || run?.Replay.Reason is not null
            || domain.Concrete && run?.Replay.Kind == ConjectureSampler.ReplayKind.Unknown)
            return (replay, run?.Replay.Reason);

        var completion = ConjectureSampler.CompleteInput(block, fn, hir, domain.Witness, falsify: false, index);
        return completion.Kind switch
        {
            ConjectureSampler.ReplayKind.Falsified => (new(CrossCheckKind.Disputed, completion.Detail), null),
            ConjectureSampler.ReplayKind.Held => (new(CrossCheckKind.Confirmed, $"Z3's input holds when run: {completion.Detail}", Cases: 1), null),
            _ => (new(CrossCheckKind.NotRun, completion.Detail), completion.Reason ?? VerificationFailureReason.SolverIncomplete),
        };
    }

    internal static CrossCheck OfDomainInput(ConjectureSampler.ReplayResult replay, bool complete) => replay.Reason == VerificationFailureReason.OperationalResourceFailure
        ? new(CrossCheckKind.NotRun, replay.Detail)
        : replay.Kind switch
    {
        ConjectureSampler.ReplayKind.Held => new(
            CrossCheckKind.Confirmed, $"Z3's input holds when run: {replay.Detail}", Cases: 1),
        ConjectureSampler.ReplayKind.Falsified => new(
            CrossCheckKind.Disputed, $"Z3 proved the claim, and its domain input fails when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.OutsideDomain when complete => new(
            CrossCheckKind.Disputed, $"Z3's domain input is outside the claim's domain when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.Unreached when complete => new(
            CrossCheckKind.Disputed, $"the assertion rejects Z3's domain input when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.LandingThrew => LandingNotRun(replay.Detail),
        _ => new(CrossCheckKind.NotRun,
            $"the interpreter cannot judge Z3's input: {replay.Detail}"),
    };

    private static (ConjectureSampler.ReplayResult Replay, bool Complete)? Run(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, WitnessModel? witness, int? assertion = null)
    {
        var slots = block.Bindings.Select(binding => (binding.Name, hir.RangeOf(binding)!));
        var (values, complete) = EquivalenceWitness.Values(slots, hir.Analysis, witness);
        if (values is null) return null;
        return (ConjectureSampler.Replay(block, fn, hir, values, assertion), complete);
    }

    private static CrossCheck LandingNotRun(string detail) => new(
        CrossCheckKind.NotRun, $"a landing threw when run, and the landing gate, not the claim, answers for it: {detail}");

    internal static (CrossCheck Check, ConjectureSampler.Result Sample) SampleProof(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, ulong seed)
    {
        var sample = ConjectureSampler.Sample(block, fn, hir, seed, reuse: false);
        var check = sample.Outcome switch
        {
            ConjectureSampler.Outcome.Verified => new CrossCheck(
                CrossCheckKind.Confirmed, sample.Detail, Cases: sample.CasesRun),
            ConjectureSampler.Outcome.Failed when sample.LandingThrew => LandingNotRun(sample.Detail),
            ConjectureSampler.Outcome.Failed => new CrossCheck(
                CrossCheckKind.Disputed, $"Z3 proved the claim, and the run falsifies it: {sample.Detail}"),
            _ => new CrossCheck(CrossCheckKind.NotRun, sample.Detail),
        };
        return (check, sample);
    }
}
