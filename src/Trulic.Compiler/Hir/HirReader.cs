using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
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
    private Found? _found;

    [ThreadStatic]
    private static Found? _foundInTypedModules;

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

    /// <summary>What the outermost walk or read under way has found, or null where <paramref name="node"/> costs nothing
    /// to read again.</summary>
    private Found? FoundSoFar(SyntaxView node, ModuleAnalysis analysis) =>
        node is NameExpressionSyntax or QualifiedNameExpressionSyntax or LiteralExpressionSyntax ? null : FoundIn(analysis);

    /// <summary>Null where another reader is still typing the module, so that what is known of it changes.</summary>
    private Found? FoundIn(ModuleAnalysis analysis) =>
        Types(analysis) ? _found ??= new Found()
        : analysis.IsTyping ? null
        : _foundInTypedModules ??= new Found();

    /// <summary>The types and names that one outermost walk or read has found. The rules for a member or a call each ask
    /// for the type of its receiver, so without this each link of a chain multiplies the work under it. A walk visits a
    /// receiver or a subject before it reads its type, so each read stops at the level below it (ADR-0104). It ends with
    /// that walk or read, because the next one can know more types.</summary>
    private sealed class Found
    {
        private int _depth;
        public readonly Dictionary<Place, BoundType?> Types = [];
        public readonly Dictionary<Place, string?> Names = [];

        public void Enter() => _depth++;

        public void Leave()
        {
            if (--_depth > 0) return;
            Types.Clear();
            Names.Clear();
        }
    }

    /// <summary>A node and the scope it is read in, each by identity.</summary>
    private readonly struct Place(
        SyntaxNode node, ModuleAnalysis analysis, object scope, object? types, object? boundTypes, object? binders)
        : IEquatable<Place>
    {
        private readonly SyntaxNode _node = node;
        private readonly ModuleAnalysis _analysis = analysis;
        private readonly object _scope = scope;
        private readonly object? _types = types;
        private readonly object? _boundTypes = boundTypes;
        private readonly object? _binders = binders;

        public bool Equals(Place other) =>
            ReferenceEquals(_node, other._node) && ReferenceEquals(_analysis, other._analysis)
            && ReferenceEquals(_scope, other._scope) && ReferenceEquals(_types, other._types)
            && ReferenceEquals(_boundTypes, other._boundTypes) && ReferenceEquals(_binders, other._binders);

        public override bool Equals(object? obj) => obj is Place other && Equals(other);

        public override int GetHashCode() =>
            RuntimeHelpers.GetHashCode(_node) * 31 + RuntimeHelpers.GetHashCode(_scope);
    }
}
