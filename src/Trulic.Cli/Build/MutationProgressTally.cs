using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using ProgressTally = Trulic.Verification.MutationPolicy.ProgressTally;

namespace Trulic.Cli.Build;

/// <summary>One phase of a mutation run as the build has seen it so far.</summary>
internal sealed record MutationPhaseProgress(
    MutationPhase Phase, int Items, int Cached, int Done, TimeSpan Elapsed, bool Finished);

/// <summary>A consistent view of a mutation run's progress at one moment.</summary>
/// <param name="Planned">The variants the run measures; null before the plan arrives.</param>
/// <param name="Declarations">The declarations those variants edit.</param>
/// <param name="Targets">Those declarations by module-qualified name, in run order.</param>
/// <param name="Phases">The phases the run entered, in order. Every phase
/// but the last is finished.</param>
/// <param name="Elapsed">Time since the plan arrived.</param>
internal sealed record MutationProgressSnapshot(
    int? Planned,
    int Declarations,
    IReadOnlyList<string> Targets,
    IReadOnlyList<MutationPhaseProgress> Phases,
    int Assessed,
    int Killed,
    int Survived,
    int Equivalent,
    TimeSpan Elapsed)
{
    public MutationPhaseProgress? Current => Phases.Count == 0 ? null : Phases[^1];
}

/// <summary>
/// The build's <see cref="IMutationProgress"/>: it only counts. The runner
/// calls it from its worker threads, and one render loop reads
/// <see cref="Snapshot"/> and <see cref="TakeSurvivors"/>, so no worker
/// writes to the console.
/// </summary>
internal sealed class MutationProgressTally(TimeProvider time) : IMutationProgress
{
    private readonly object _gate = new();
    private readonly List<(MutationPhase Phase, int Items, int Cached, int Done, long Started, long? Ended)> _phases = [];
    private readonly Queue<MutationVariantResult> _survivors = new();
    private readonly Dictionary<string, (TimeSpan Spent, int Variants)> _spent = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _targets = [];
    private int? _planned;
    private int _declarations;
    private long _started;
    private int _assessed;
    private int _killed;
    private int _survived;
    private int _equivalent;

    public void Planned(IReadOnlyList<MutationVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(variants);
        var now = time.GetTimestamp();
        lock (_gate)
        {
            _started = now;
            _planned = variants.Count;
            _declarations = variants.Select(v => (v.TargetFqn, v.SubjectKind)).Distinct().Count();
            _targets = variants.Select(v => v.TargetFqn).Distinct(StringComparer.Ordinal).ToList();
        }
    }

    public void PhaseStarted(MutationPhase phase, int items, int cached)
    {
        var now = time.GetTimestamp();
        lock (_gate)
        {
            if (_phases.Count > 0) _phases[^1] = _phases[^1] with { Ended = now };
            _phases.Add((phase, items, cached, 0, now, null));
        }
    }

    public void Advanced(MutationPhase phase)
    {
        lock (_gate)
        {
            if (_phases.Count > 0 && _phases[^1].Phase == phase)
                _phases[^1] = _phases[^1] with { Done = _phases[^1].Done + 1 };
        }
    }

    public void Assessed(MutationVariantResult result, TimeSpan spent)
    {
        ArgumentNullException.ThrowIfNull(result);
        var tally = MutationOutcomePolicy.ProgressTallyOf(result.Outcome);
        lock (_gate)
        {
            _assessed++;
            switch (tally)
            {
                case ProgressTally.Variants.Killed: _killed++; break;
                case ProgressTally.Variants.Survived: _survived++; _survivors.Enqueue(result); break;
                case ProgressTally.Variants.Equivalent: _equivalent++; break;
                case ProgressTally.Variants.Other: break;
                default: throw new InvalidOperationException("Unmapped progress tally.");
            }
            var target = result.Variant.TargetFqn;
            var (sum, count) = _spent.GetValueOrDefault(target);
            _spent[target] = (sum + spent, count + 1);
        }
    }

    /// <summary>Ends the last phase, when the run returns or is cancelled.</summary>
    public void Finish()
    {
        var now = time.GetTimestamp();
        lock (_gate)
        {
            if (_phases.Count > 0 && _phases[^1].Ended is null) _phases[^1] = _phases[^1] with { Ended = now };
        }
    }

    public MutationProgressSnapshot Snapshot()
    {
        var now = time.GetTimestamp();
        lock (_gate)
        {
            return new MutationProgressSnapshot(
                _planned, _declarations, _targets,
                _phases.Select(p => new MutationPhaseProgress(
                    p.Phase, p.Items, p.Cached, p.Done, time.GetElapsedTime(p.Started, p.Ended ?? now), p.Ended is not null)).ToList(),
                _assessed, _killed, _survived, _equivalent,
                _planned is null ? TimeSpan.Zero : time.GetElapsedTime(_started, now));
        }
    }

    /// <summary>The survivors assessed since the last call, in the order they arrived.</summary>
    public IReadOnlyList<MutationVariantResult> TakeSurvivors()
    {
        lock (_gate)
        {
            var taken = _survivors.ToList();
            _survivors.Clear();
            return taken;
        }
    }

    /// <summary>The declarations the workers spent the most time on, longest first.</summary>
    public IReadOnlyList<(string Target, TimeSpan Spent, int Variants)> Slowest(int count)
    {
        lock (_gate)
        {
            return _spent.OrderByDescending(e => e.Value.Spent).ThenBy(e => e.Key, StringComparer.Ordinal).Take(count)
                .Select(e => (e.Key, e.Value.Spent, e.Value.Variants)).ToList();
        }
    }
}
