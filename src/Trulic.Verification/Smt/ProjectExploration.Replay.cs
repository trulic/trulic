using System.Security.Cryptography;
using System.Text.Json;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal sealed record ReplayObservation(string Failure, string? Assertion, string? Result, string? Variant,
    string? Comparison, string? EvaluatedFailure, string? EmittedFailure, string Differences, string? Decisions, string? Cause)
{
    internal static ReplayObservation? Of(Trial? trial)
    {
        if (trial is null || trial.Lost || trial.Excluded) return null;
        var failure = trial.Differs ? "variant difference" : ProjectExploration.Failure(trial);
        if (failure is null) return null;
        return new(failure, trial.Assertion?.Kind.ToString(), Outcome(trial.Result), Outcome(trial.Variant),
            trial.Engines?.State.ToString(), trial.Engines?.EvaluatedFailure, trial.Engines?.EmittedFailure,
            string.Join(", ", trial.Engines?.Differences ?? []),
            trial.Result?.Kind == SubjectOutcomeKind.Faulted || trial.Engines?.State == ComparisonState.Disagreement
                ? ReplayRecord.Digest(trial.Taken) : null,
            trial.Origin ?? (trial.Assertion?.Escape is { } error ? FaultOf(error) : trial.Assertion?.Rejection));
    }

    internal static string? FaultOf(Exception error)
    {
        var site = CoreInterpreter.FaultSite(error);
        return error switch
        {
            LandingThrewException { InnerException: { } failure } => FaultOf(failure),
            AliasValidationException alias => $"{site}:{alias.RejectionKind}:{alias.CheckLabel}",
            RecordValidationException record => $"{site}:{record.RejectionKind}:{record.CheckLabel}",
            LandingRejectionException { InnerException: { } inner } => $"{site}:{FaultOf(inner)}",
            _ => site,
        };
    }

    private static string? Outcome(SubjectOutcome? outcome) => outcome switch
    {
        { Kind: SubjectOutcomeKind.Faulted } fault => $"Faulted {fault.Value} at {fault.Cause}",
        { Kind: SubjectOutcomeKind.Rejected, Value: VariantValue error } => "Rejected " + error.Union + "." + error.Variant,
        _ => outcome?.Kind.ToString(),
    };
}

internal sealed record ReplayRecord(string Revision, string Configuration, string Toolchain, string Runtime, int Generator,
    string Target, int Line, int Column, int? Assertion, string? Mutation, string Engines, ulong? Seed, int Case,
    string Source, Dictionary<string, ReplayValue> Input, ReplayObservation Observation)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? HistoryClaims { get; init; }

    internal static string Digest<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    // Workspace builds override the docs source for publication. It cannot change a call.
    internal static string Settings(TrulicProjectConfig? config) =>
        Digest(config is null ? null : config with { Docs = DocsConfig.Default });

    internal static string RuntimeVersion => Digest(new { Environment.Version, Culture = MutationOutcomeCache.GlobalizationIdentity() });

    internal static string MutationKey(MutationVariant variant) =>
        Digest(new { variant.TargetFqn, variant.Op, variant.Location, variant.End, variant.Original, variant.Replacement });

    internal static ReplayRecord? Capture(VerifyRun run, ExplorationCheck check, string engines, MutationVariant? variant = null)
    {
        if (check.Search.Withheld || check.Witness is not { } witness || ReplayObservation.Of(witness) is not { } observation
            || witness.Differs != (variant is not null)) return null;
        return new(DocSystemBuilder.SourceDigest(run.Modules), Settings(run.Config), TrulicVersion.ProofCacheKey, RuntimeVersion,
            Search.GeneratorVersion, check.Target, check.Location.Line, check.Location.Column, check.Assertion,
            variant is null ? null : MutationKey(variant), check.Assertion is not null || variant is not null ? "evaluator" : engines,
            check.Search.Seed, check.Search.Trials.IndexOf(witness) + 1, witness.Input.Source.ToString(),
            ReplayValue.Pack(witness.Input.Values), observation) { HistoryClaims = check.Search.HistoryClaims };
    }
}

internal sealed record ReplayedCase(Reproduction Status, SearchInput? Best = null, int Attempts = 0);

internal static partial class ProjectExploration
{
    internal static ReplayedCase Replay(VerifyRun run, ReplayRecord saved, CancellationToken token)
    {
        if (saved.Revision != DocSystemBuilder.SourceDigest(run.Modules) || saved.Configuration != ReplayRecord.Settings(run.Config)
            || saved.Generator != Search.GeneratorVersion || saved.Toolchain != TrulicVersion.ProofCacheKey
            || saved.Runtime != ReplayRecord.RuntimeVersion)
            return new(Reproduction.Stale);

        if (VerificationPipeline.StopTheRun(run.Diagnostics, run.Config) || saved.Engines is not ("both" or "evaluator") || saved.Case <= 0
            || !Enum.TryParse<InputSource>(saved.Source, out var source) || source.ToString() != saved.Source
            || (int)source is < 1 or > 255 || saved.Seed > int.MaxValue
            || saved.Engines == "both" && (saved.Assertion is not null || saved.Mutation is not null))
            return new(Reproduction.Incomplete);

        if (saved.HistoryClaims is { } claims && saved.Mutation is null && saved.Assertion is null
            && Machines(run, saved.Target).FirstOrDefault(m => m.Block.Location.Line == saved.Line && m.Block.Location.Column == saved.Column) is { } machine)
        {
            using var engine = new EngineBatch(machine.Module, run.ModulePaths, run.Config, reuse: false, token: token);
            var history = new History(run, machine, engine, new(Engines: saved.Engines, Claims: claims), token);
            return Reduce(new(source, ReplayValue.Unpack(saved.Input)), saved.Observation, history.Replay, machine.Module);
        }

        var question = Questions(run, new ExplorationConfig(Rule: saved.Target)).FirstOrDefault(q =>
            q.Target == saved.Target && q.Assertion == saved.Assertion
            && q.Location.Line == saved.Line && q.Location.Column == saved.Column);
        if (question is not { } q) return new(Reproduction.Stale);

        BoundModule? variant = null;
        if (saved.Mutation is not null)
        {
            if (q.Claim is not null || !run.Sources.TryGetValue(q.Module.Name, out var written))
                return new(Reproduction.Incomplete);
            var edit = MutationVariantGenerator.Generate(q.Module.Syntax, run.Modules, written)
                .FirstOrDefault(v => v.TargetFqn == saved.Target && ReplayRecord.MutationKey(v) == saved.Mutation);
            if (edit is null) return new(Reproduction.Stale);
            variant = EngineModules.Bind(edit.Module, [.. run.Modules.Select(m => m.Name == q.Module.Name ? edit.Module : m)]);
        }

        using var batch = new EngineBatch(q.Module, run.ModulePaths, run.Config, reuse: false, token: token);
        var settings = new SearchOptions(1, saved.Seed ?? 0) { Claim = q.Claim, Assertion = q.Row, Variant = variant };
        Trial? Execute(SearchInput input)
        {
            token.ThrowIfCancellationRequested();
            var options = settings with { Replay = input };
            var search = q.Claim is null && variant is null
                ? batch.Run(q.Function, options, compare: saved.Engines == "both")
                : Explore(q.Function, q.Module, options, token);
            return search.Withheld ? null : search.Trials.SingleOrDefault();
        }

        var original = new SearchInput(source, ReplayValue.Unpack(saved.Input));
        return Reduce(original, saved.Observation, Execute, q.Module);
    }
}
