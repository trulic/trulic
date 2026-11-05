using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// One outcome of an instrumented decision point: the outcome id the emitted
/// <c>RecordBranch</c>/<c>WithBranch</c> call reports at runtime, and the
/// source span of the code that runs only when it is taken (the then or
/// else block, an arm's body, a row's result: an arm's pattern and guard,
/// and a row's patterns, run whenever the match or table tries them). A
/// guard leaf's two sides carry the leaf's span, which runs whichever side
/// it takes. <paramref name="End"/> is null when the parser did not record
/// an end position for the node.
/// </summary>
public sealed record BranchOutcome(int OutcomeId, SourceLocation Location, SourceLocation? End);

/// <summary>
/// One instrumented decision point in an emitted owner, keyed by the
/// same <c>BranchId</c> the emitted <c>RecordBranch(branchId, outcomeId)</c>
/// calls report at runtime — unique across the whole project emission (see
/// <c>ExpressionEmitter.BeginBranchIdSession</c>), so a callee's records in
/// a caller's verify row can never alias the caller's own decisions. Because
/// the emitter itself records these as it allocates the ids, the table is
/// authoritative by construction — there is no mirror walker to drift.
/// </summary>
public sealed record EmittedBranchSite(int BranchId, BranchSiteKind Kind, SourceLocation Location, IReadOnlyList<BranchOutcome> Outcomes);

/// <summary>The construct an <see cref="EmittedBranchSite"/> instruments.</summary>
public enum BranchSiteKind
{
    /// <summary>An <c>if</c> statement or if-expression: outcome 1 is then, 0 is else.</summary>
    If,

    /// <summary>A <c>match</c>: one outcome per emitted arm (<see cref="Analysis.MatchArmSubsumption.LiveArms"/>), numbered by source index.</summary>
    Match,

    /// <summary>A match-arm <c>when</c> guard (#403): a false/true pair per <c>&amp;&amp;</c>/<c>||</c> leaf.</summary>
    Guard,

    /// <summary>A decision <c>table</c>: one outcome per row, in source order.</summary>
    Table,

    /// <summary>An if condition: a false/true pair per short-circuit leaf.</summary>
    Condition,

    /// <summary>A check: a false/true pair per evaluated leaf.</summary>
    Check,

    /// <summary>A selected command or fact arrow.</summary>
    Arrow,

    /// <summary>A command's otherwise rejection.</summary>
    Otherwise,
}

/// <summary>
/// Collects, during emission, the branch-instrumentation table for every
/// owner: target FQN (<c>Module.Function</c>, the same key
/// <see cref="Trulic.Compiler.CodeGen.ManifestEmitter"/> stamps on
/// <c>VerifyEntry.TargetFunction</c>) → its <see cref="EmittedBranchSite"/>s.
/// Inactive unless a caller brackets emission with <see cref="Begin"/> /
/// <see cref="Finish"/>; thread-static for the same reason as the emitter's
/// branch-id counter — it avoids threading a parameter through every emit
/// signature the source generator builds against.
/// </summary>
public static class BranchTableCollector
{
    [ThreadStatic] private static Dictionary<string, IReadOnlyList<EmittedBranchSite>>? _tables;
    [ThreadStatic] private static List<EmittedBranchSite>? _current;

    /// <summary>Starts collecting for a project emission.</summary>
    public static void Begin()
    {
        _tables = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        _current = null;
    }

    /// <summary>Stops collecting and returns everything gathered since <see cref="Begin"/>.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> Finish()
    {
        var tables = _tables ?? new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        _tables = null;
        _current = null;
        return tables;
    }

    /// <summary>Opens the per-owner site list. No-op when not collecting.</summary>
    internal static void BeginFunction()
    {
        if (_tables is not null)
            _current = new List<EmittedBranchSite>();
    }

    /// <summary>Closes the per-owner list under its target FQN. No-op when not collecting.</summary>
    internal static void EndFunction(string targetFqn)
    {
        if (_tables is not null && _current is not null)
            _tables[targetFqn] = _current;
        _current = null;
    }

    /// <summary>Records one decision point of the owner being emitted. No-op when not collecting.</summary>
    internal static void Record(EmittedBranchSite site) => _current?.Add(site);
}
