using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

internal static class ClaimCrossCheck
{
    internal static (CrossCheck Check, VerificationFailureReason? Reason) ReplayCounterexample(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, WitnessModel? witness)
    {
        if (Run(block, fn, hir, witness) is not { } run)
            return (new(CrossCheckKind.NotRun, "Z3's counterexample holds a value the interpreter cannot build"), null);
        return (OfCounterexample(run.Replay, run.Complete), run.Replay.Reason);
    }

    internal static CrossCheck OfCounterexample(ConjectureSampler.ReplayResult replay, bool complete) => replay.Reason == VerificationFailureReason.OperationalResourceFailure
        ? new(CrossCheckKind.NotRun, replay.Detail)
        : replay.Kind switch
    {
        ConjectureSampler.ReplayKind.Falsified => new(
            CrossCheckKind.Confirmed, $"Z3's counterexample fails when run: {replay.Detail}", Cases: 1),
        ConjectureSampler.ReplayKind.Held => new(
            CrossCheckKind.Disputed, $"Z3's counterexample holds when run: {replay.Detail}"),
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

    internal static (CrossCheck Check, VerificationFailureReason? Reason) CheckDomain(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir,
        ProofDischargeEngine.DomainInput domain, string sampleDetail)
    {
        if (domain.Answer == ProofDischargeEngine.DomainAnswer.Empty)
            return (new(CrossCheckKind.EmptyDomain,
                "no input satisfies the claim's domain (its `where` clause, its bindings' checks and a row's preconditions)"), null);
        if (domain.Answer == ProofDischargeEngine.DomainAnswer.Unknown)
            return (new(CrossCheckKind.NotRun,
                $"no sample ran in the claim's domain ({sampleDetail}), and Z3 could not find an input in it: {domain.Detail}"), domain.Transient ? domain.Reason : null);
        if (Run(block, fn, hir, domain.Witness) is not { } run)
            return (new(CrossCheckKind.NotRun, "Z3's domain input holds a value the interpreter cannot build"), null);
        return (OfDomainInput(run.Replay, run.Complete), run.Replay.Reason);
    }

    internal static CrossCheck OfDomainInput(ConjectureSampler.ReplayResult replay, bool complete) => replay.Reason == VerificationFailureReason.OperationalResourceFailure
        ? new(CrossCheckKind.NotRun, replay.Detail)
        : replay.Kind switch
    {
        ConjectureSampler.ReplayKind.Held => new(
            CrossCheckKind.Confirmed, $"no sample ran in the domain, and Z3's input holds when run: {replay.Detail}", Cases: 1),
        ConjectureSampler.ReplayKind.Falsified => new(
            CrossCheckKind.Disputed, $"Z3 proved the claim, and its domain input fails when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.OutsideDomain when complete => new(
            CrossCheckKind.Disputed, $"Z3's domain input is outside the claim's domain when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.Unreached when complete => new(
            CrossCheckKind.Disputed, $"every row rejects Z3's domain input when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.LandingThrew => LandingNotRun(replay.Detail),
        _ => new(CrossCheckKind.NotRun,
            $"no sample ran in the claim's domain, and the interpreter cannot judge Z3's input: {replay.Detail}"),
    };

    private static (ConjectureSampler.ReplayResult Replay, bool Complete)? Run(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, WitnessModel? witness)
    {
        var slots = block.Bindings.Select(binding => (binding.Name, hir.RangeOf(binding)!));
        var (values, complete) = EquivalenceWitness.Values(slots, hir.Analysis, witness);
        if (values is null) return null;
        return (ConjectureSampler.Replay(block, fn, hir, values), complete);
    }

    private static CrossCheck LandingNotRun(string detail) => new(
        CrossCheckKind.NotRun, $"a landing threw when run, and the landing gate, not the claim, answers for it: {detail}");

    internal static (CrossCheck Check, ConjectureSampler.Result Sample) SampleProof(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, ulong seed)
    {
        var sample = ConjectureSampler.Sample(block, fn, hir, seed);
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
