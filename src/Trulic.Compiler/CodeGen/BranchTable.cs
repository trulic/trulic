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

internal sealed class BranchTableSession
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> EmptyTables =
        new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(0);

    private readonly Dictionary<string, IReadOnlyList<EmittedBranchSite>>? _tables;
    private List<EmittedBranchSite>? _current;

    public BranchTableSession(bool collectTables = false, bool branchIdSessionActive = false)
    {
        if (collectTables)
            _tables = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        BranchIdSessionActive = branchIdSessionActive;
    }

    public int BranchIdCounter { get; set; }

    public bool BranchIdSessionActive { get; set; }

    public int NextBranchId() => BranchIdCounter++;

    public void BeginFunction()
    {
        if (_tables is not null)
            _current = new List<EmittedBranchSite>();
    }

    public void EndFunction(string targetFqn)
    {
        if (_tables is not null && _current is not null)
            _tables[targetFqn] = _current;
        _current = null;
    }

    public void Record(EmittedBranchSite site) => _current?.Add(site);

    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> Tables =>
        _tables ?? EmptyTables;
}
