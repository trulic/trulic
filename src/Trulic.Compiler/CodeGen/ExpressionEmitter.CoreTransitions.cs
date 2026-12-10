using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes what a transition's arm tests from its core IR: the source test of the state and the bindings it
/// makes, a fact's head test and bindings, and the guard, as one C# condition.</summary>
internal sealed partial class ExpressionEmitSession
{
    private Dictionary<CoreLocal, string>? _localOverrides;

    /// <summary>Reads each local of <paramref name="overrides"/> as the C# it maps to until the result is disposed.</summary>
    internal IDisposable ReadingLocals(IEnumerable<KeyValuePair<CoreLocal, string>> overrides)
    {
        var outer = _localOverrides;
        var merged = outer is null ? new Dictionary<CoreLocal, string>() : new Dictionary<CoreLocal, string>(outer);
        foreach (var pair in overrides)
            merged[pair.Key] = pair.Value;
        _localOverrides = merged;
        return new Restore(() => _localOverrides = outer);
    }

    /// <summary>One test an arm makes and the locals it binds.</summary>
    internal readonly record struct ArmTest(CoreTest Test, ImmutableArray<CoreBinding> Bindings);

    /// <summary>The C# condition of an arm: each of <paramref name="tests"/> in order, each with the locals it binds,
    /// then <paramref name="guard"/>. <paramref name="scrutinees"/> name the values the tests read; each of
    /// <paramref name="narrowed"/> is a value a pattern outside the condition already narrowed. Null when the arm tests
    /// nothing.</summary>
    internal string? ArmCondition(
        IReadOnlyDictionary<CoreLocal, (string Code, BoundType? Type)> scrutinees,
        IEnumerable<(CoreExpr Tested, BoundType? Type, string Code)> narrowed,
        IReadOnlyList<ArmTest> tests,
        string? guard)
    {
        var scope = new DecisionScope(scrutinees.Select(pair => new KeyValuePair<CoreLocal, Held>(pair.Key, new Held(pair.Value.Code, pair.Value.Type))));
        var reads = new HashSet<(CoreExpr, string)>();
        foreach (var node in tests.SelectMany(test => CoreWalk.DescendantsAndSelf(test.Test).Concat(test.Bindings.SelectMany(CoreWalk.DescendantsAndSelf))))
        {
            switch (node)
            {
                case CorePayload payload:
                    reads.Add((payload.Value, CaseKey(payload.Case)));
                    break;
                case CoreNarrowed narrowing:
                    reads.Add((narrowing.Value, NarrowingKey(narrowing.Type)));
                    break;
            }
        }
        var writer = new BranchTests(this, scope, reads);
        foreach (var (tested, type, code) in narrowed)
            writer.Seed(tested, type, code);
        var parts = new List<string>();
        foreach (var test in tests)
        {
            writer.Add(test.Test, parts);
            foreach (var binding in test.Bindings)
            {
                if (binding.Local.SourceName == "_")
                    continue;
                parts.Add($"{writer.Read(binding.Value).Code} is var {NameOfLocal(binding.Local)}");
            }
        }
        if (guard is not null)
            parts.Add(guard);
        return parts.Count == 0 ? null : string.Join(" && ", parts);
    }

    /// <summary>The value of a rejection a transition's check or <c>otherwise</c> names: a value of an alias leaves its
    /// alias layers, while a kind of an alias's checks is written whole.</summary>
    internal string RejectionValue(CoreExpr rejection)
    {
        var written = Value(rejection);
        return IsAliasRejection(rejection) || rejection is CoreCaseConstruct ? written : UnwrapAlias(written, AliasHopsOf(rejection.Type));
    }
}
