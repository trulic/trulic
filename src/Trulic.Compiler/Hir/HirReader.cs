using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>The binder's reading of a module's code: the scope walk that says what is in scope at each node, and the
/// synthesis of a node's type from that scope. A reader made by the typing pass carries that pass's state for the module
/// it types: the types it has already recorded and the types its <c>let</c>s hold so far. A reader made after typing
/// reads the module's <see cref="BoundFacts"/> instead.</summary>
internal sealed partial class HirReader
{
    private readonly ModuleAnalysis? _typing;
    private readonly Func<SyntaxView, BoundType?>? _known;
    private readonly IReadOnlyDictionary<(SourceLocation, string), ScopeType?>? _lets;
    private readonly Func<MatchExpressionSyntax, RejectionHandling?>? _handlings;

    private HirReader(
        ModuleAnalysis? typing,
        Func<SyntaxView, BoundType?>? known,
        IReadOnlyDictionary<(SourceLocation, string), ScopeType?>? lets,
        Func<MatchExpressionSyntax, RejectionHandling?>? handlings = null)
    {
        _typing = typing;
        _known = known;
        _lets = lets;
        _handlings = handlings;
    }

    private static readonly HirReader Typed = new(null, null, null);

    /// <summary>A reader of modules that are typed: it reads each module's <see cref="BoundFacts"/>.</summary>
    internal static HirReader After => Typed;

    /// <summary>The reader the typing pass of <paramref name="analysis"/> starts with: nothing recorded yet and no
    /// <c>let</c> typed.</summary>
    internal static HirReader Typing(ModuleAnalysis analysis) => new(analysis, null, null);

    /// <summary>This reader, reading the types <paramref name="known"/> records and the <c>let</c> types
    /// <paramref name="lets"/> holds.</summary>
    internal HirReader With(
        Func<SyntaxView, BoundType?>? known,
        IReadOnlyDictionary<(SourceLocation, string), ScopeType?>? lets) =>
        new(_typing, known, lets, _handlings);

    /// <summary>This reader, reading the rejection handling of each <c>match</c> from <paramref name="handlings"/>, the
    /// typing pass's own record, where the module's facts are not there to read yet.</summary>
    internal HirReader WithHandlings(Func<MatchExpressionSyntax, RejectionHandling?>? handlings) =>
        new(_typing, _known, _lets, handlings);

    /// <summary>The rejection handling of <paramref name="match"/>: the typing pass's record for the module this reader
    /// types, once it is given one, and the module's facts otherwise.</summary>
    private RejectionHandling? HandlingOf(MatchExpressionSyntax match, ModuleAnalysis analysis) =>
        Types(analysis) && _handlings is { } handlings ? handlings(match) : RejectionSites.HandlingOf(match, analysis);

    private bool Types(ModuleAnalysis analysis) => ReferenceEquals(analysis, _typing);

    private Func<SyntaxView, BoundType?>? KnownTo(ModuleAnalysis analysis) => Types(analysis) ? _known : null;

    private IReadOnlyDictionary<(SourceLocation, string), ScopeType?>? LetsTo(ModuleAnalysis analysis) =>
        Types(analysis) ? _lets : null;

    /// <summary>Whether <paramref name="analysis"/> is mid-typing, so its facts are not there to read yet: it is the
    /// module this reader types, or one whose typing pass is under way further up this thread.</summary>
    private bool TypingOf(ModuleAnalysis analysis) => Types(analysis) || analysis.IsTyping;
}
