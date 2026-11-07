using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

/// <summary>
/// Checks Z3's answer to a forall claim against the sampler's interpreter
/// (#1049): a counterexample Z3 found is run, and a claim Z3 proved is
/// sampled. Z3 answers from the encoding and the interpreter from the
/// program, so a disagreement is a toolchain defect (<c>TRULIC3024</c>).
/// </summary>
internal static class ClaimCrossCheck
{
    /// <summary>
    /// Replays Z3's counterexample. It is confirmed when the run fails the
    /// claim too, and disputed when the run holds, or when the run puts a
    /// value Z3 chose wholly outside the domain or past every row.
    /// </summary>
    internal static CrossCheck ReplayCounterexample(
        ForallBlock block, FunctionDecl fn, ModuleAnalysis analysis, WitnessModel? witness)
    {
        if (Run(block, fn, analysis, witness) is not { } run)
            return NotBuilt(block, analysis, "Z3's counterexample");
        return OfCounterexample(run.Replay, run.Complete);
    }

    /// <summary>What a run of Z3's counterexample says about it. A value Z3
    /// chose that the run puts outside the domain or past every row disputes
    /// Z3 only when the model gave every value (<paramref name="complete"/>).</summary>
    internal static CrossCheck OfCounterexample(ConjectureSampler.ReplayResult replay, bool complete) => replay.Kind switch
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
        ConjectureSampler.ReplayKind.LandingThrew => LandingNotRun(replay),
        _ => new(CrossCheckKind.NotRun, $"the interpreter cannot run Z3's counterexample: {replay.Detail}"),
    };

    /// <summary>
    /// Checks a proven claim no sample reached (#1049, D5) against Z3's answer
    /// about its domain. When Z3 finds an input, the input is run: it is
    /// confirmed when the claim holds there, and disputed when the claim fails
    /// there or the run puts the input outside the domain. When Z3 finds none,
    /// the claim holds vacuously (<c>TRULIC3025</c>).
    /// </summary>
    internal static CrossCheck CheckDomain(
        ForallBlock block, FunctionDecl fn, ModuleAnalysis analysis,
        ProofDischargeEngine.DomainInput domain, string sampleDetail)
    {
        if (domain.Answer == ProofDischargeEngine.DomainAnswer.Empty)
            return new(CrossCheckKind.EmptyDomain,
                "no input satisfies the claim's domain (its `where` clause, its bindings' checks and a row's preconditions)");
        if (domain.Answer == ProofDischargeEngine.DomainAnswer.Unknown)
            return new(CrossCheckKind.NotRun,
                $"no sample reached the claim's domain ({sampleDetail}), and Z3 could not find an input in it: {domain.Detail}");
        if (Run(block, fn, analysis, domain.Witness) is not { } run)
            return NotBuilt(block, analysis, "Z3's domain input");
        return OfDomainInput(run.Replay, run.Complete);
    }

    /// <summary>What a run of Z3's domain input says about a proof no sample
    /// reached.</summary>
    internal static CrossCheck OfDomainInput(ConjectureSampler.ReplayResult replay, bool complete) => replay.Kind switch
    {
        ConjectureSampler.ReplayKind.Held => new(
            CrossCheckKind.Confirmed, $"no sample reached the domain, and Z3's input holds when run: {replay.Detail}", Cases: 1),
        ConjectureSampler.ReplayKind.Falsified => new(
            CrossCheckKind.Disputed, $"Z3 proved the claim, and its domain input fails when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.OutsideDomain when complete => new(
            CrossCheckKind.Disputed, $"Z3's domain input is outside the claim's domain when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.Unreached when complete => new(
            CrossCheckKind.Disputed, $"every row rejects Z3's domain input when run: {replay.Detail}"),
        ConjectureSampler.ReplayKind.LandingThrew => LandingNotRun(replay),
        _ => new(CrossCheckKind.NotRun,
            $"no sample reached the claim's domain, and the interpreter cannot judge Z3's input: {replay.Detail}"),
    };

    /// <summary>Runs the claim on Z3's assignment; null when a binding's type
    /// does not resolve or the interpreter cannot build a value.</summary>
    private static (ConjectureSampler.ReplayResult Replay, bool Complete)? Run(
        ForallBlock block, FunctionDecl fn, ModuleAnalysis analysis, WitnessModel? witness)
    {
        var slots = new List<(string Name, TypeRef Type)>();
        foreach (var binding in block.Bindings)
        {
            if (ForallBindingTypes.Resolved(binding, analysis.Typed) is not { } type) return null;
            slots.Add((binding.Name, type));
        }
        var (values, complete) = EquivalenceWitness.Values(slots, analysis, witness);
        if (values is null) return null;
        return (ConjectureSampler.Replay(block, fn, analysis, values, handlingForms: null), complete);
    }

    private static CrossCheck LandingNotRun(ConjectureSampler.ReplayResult replay) => new(
        CrossCheckKind.NotRun, $"a landing threw when run, and the landing gate, not the claim, answers for it: {replay.Detail}");

    private static CrossCheck NotBuilt(ForallBlock block, ModuleAnalysis analysis, string what) =>
        block.Bindings.FirstOrDefault(binding => ForallBindingTypes.Resolved(binding, analysis.Typed) is null) is { } unresolved
            ? new(CrossCheckKind.NotRun, $"binding `{unresolved.Name}` has no resolvable type")
            : new(CrossCheckKind.NotRun, $"{what} holds a value the interpreter cannot build");

    /// <summary>
    /// Samples a claim Z3 proved, as the sampler samples a claim Z3 refused.
    /// A held sample run confirms the proof, a counterexample disputes it,
    /// and a run that cannot answer is reported as not run. A landing that
    /// throws is not run either: Z3 does not read a landing's checks in a
    /// claim, because the landing gate proves them (<c>TRULIC3020</c>).
    /// </summary>
    internal static (CrossCheck Check, ConjectureSampler.Result Sample) SampleProof(
        ForallBlock block, FunctionDecl fn, ModuleDecl module, ModuleAnalysis analysis, ulong seed)
    {
        var sample = ConjectureSampler.Sample(block, fn, module, analysis, seed);
        var check = sample.Outcome switch
        {
            ConjectureSampler.Outcome.Verified => new CrossCheck(
                CrossCheckKind.Confirmed, sample.Detail, Cases: sample.CasesRun),
            ConjectureSampler.Outcome.Failed when sample.LandingThrew => new CrossCheck(CrossCheckKind.NotRun,
                $"a landing threw when run, and the landing gate, not the claim, answers for it: {sample.Detail}"),
            ConjectureSampler.Outcome.Failed => new CrossCheck(
                CrossCheckKind.Disputed, $"Z3 proved the claim, and the run falsifies it: {sample.Detail}"),
            _ => new CrossCheck(CrossCheckKind.NotRun, sample.Detail),
        };
        return (check, sample);
    }
}
