using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public sealed record BranchOutcome(int OutcomeId, SourceLocation Location, SourceLocation? End);

public sealed record EmittedBranchSite(int BranchId, BranchSiteKind Kind, SourceLocation Location, IReadOnlyList<BranchOutcome> Outcomes);

public enum BranchSiteKind
{
    If,

    Match,

    Guard,

    Table,

    Condition,

    Check,

    Arrow,

    Otherwise,
}

public static class BranchTableCollector
{
    [ThreadStatic] private static Dictionary<string, IReadOnlyList<EmittedBranchSite>>? _tables;
    [ThreadStatic] private static List<EmittedBranchSite>? _current;

    public static void Begin()
    {
        _tables = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        _current = null;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> Finish()
    {
        var tables = _tables ?? new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        _tables = null;
        _current = null;
        return tables;
    }

    internal static void BeginFunction()
    {
        if (_tables is not null)
            _current = new List<EmittedBranchSite>();
    }

    internal static void EndFunction(string targetFqn)
    {
        if (_tables is not null && _current is not null)
            _tables[targetFqn] = _current;
        _current = null;
    }

    internal static void Record(EmittedBranchSite site) => _current?.Add(site);
}
