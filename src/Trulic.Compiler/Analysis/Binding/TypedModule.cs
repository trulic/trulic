using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The implicit conversion the conversion lattice applies where a value fills
/// a slot (docs/language-reference.md, "Type inference"). The emitter spells
/// each one.
/// </summary>
internal abstract record Conversion
{
    private Conversion() { }

    /// <summary>The value has the slot's type.</summary>
    internal sealed record None : Conversion
    {
        public static readonly None Instance = new();
    }

    /// <summary>A whole number fills a wider numeric slot.</summary>
    internal sealed record Widen(string From, string To) : Conversion;

    /// <summary>An alias fills a slot of a type along its chain:
    /// <paramref name="Hops"/> <c>.Value</c> reads.</summary>
    internal sealed record ToBase(int Hops) : Conversion;

    /// <summary>A value of a type along an alias's chain fills a slot of the
    /// alias, <paramref name="Hops"/> links up: the alias checks it.</summary>
    internal sealed record ToAlias(int Hops) : Conversion;

    /// <summary>A shape or an entity fills a slot of a trait it declares.</summary>
    internal sealed record ToTrait(BoundType Trait) : Conversion;

    /// <summary>A known whole-number constant fills a narrower slot it fits.</summary>
    internal sealed record Narrow(string Width) : Conversion;
}

/// <summary>What a name resolves to (D15). Every reader takes this answer and
/// looks no spelling up again.</summary>
internal abstract record Symbol
{
    private Symbol() { }

    internal sealed record Parameter(string Name) : Symbol;

    internal sealed record Let(string Name, LetStatement Statement) : Symbol;

    internal sealed record LambdaParam(string Name, LambdaExpr Lambda) : Symbol;

    /// <summary>A name a match arm or a table row pattern binds, at
    /// <paramref name="Binder"/>.</summary>
    internal sealed record ArmBinder(string Name, AstNode Binder) : Symbol;

    /// <summary>A name a <c>verify … forall</c> block binds.</summary>
    internal sealed record ForallBinder(string Name, ForallBinding Binding) : Symbol;

    /// <summary>A member of the value a predicate or a check reads its fields
    /// from: an <c>is { … }</c> subject or a shape's own field.</summary>
    internal sealed record Field(string Name) : Symbol;

    internal sealed record Capability(string Name) : Symbol;

    /// <summary>A declaration, by the module that declares it.</summary>
    internal sealed record Declaration(string Module, string Name) : Symbol;

    /// <summary>A variant of a union, an enum or an error.</summary>
    internal sealed record Variant(BoundType Owner, string Name) : Symbol;

    /// <summary>A named example of a shape or an entity.</summary>
    internal sealed record Example(BoundType Owner, string Name) : Symbol;

    /// <summary>A member read off a value: a field, an example's field, or
    /// an intrinsic member. <paramref name="Owner"/> is the type it is read
    /// from.</summary>
    internal sealed record Member(BoundType? Owner, string Name) : Symbol;

    /// <summary>A transition entry, named by a transition verify row's head.</summary>
    internal sealed record Transition(BoundType? Owner, string Name) : Symbol;

    /// <summary>A built-in type or a built-in value name: <c>Some</c>,
    /// <c>List.Repeat</c>, a scalar constructor.</summary>
    internal sealed record BuiltIn(string Name) : Symbol;
}

/// <summary>
/// The typed table for one module: what every node's type is, which
/// conversion the lattice applies where it fills a slot, and what every name
/// resolves to. <see cref="Typer"/> builds it once for each module, and every
/// reader takes this answer (#1241).
/// </summary>
internal sealed class TypedModule
{
    private readonly Dictionary<AstNode, BoundType?> _types = new(ByReference.Instance);
    private readonly Dictionary<AstNode, Conversion> _conversions = new(ByReference.Instance);
    private readonly Dictionary<AstNode, Symbol> _symbols = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, BoundType?> _typesAt = new();
    private readonly Dictionary<SiteKey, Conversion> _conversionsAt = new();
    private readonly Dictionary<SiteKey, Symbol> _symbolsAt = new();
    private readonly Dictionary<(LambdaExpr Lambda, int Index), BoundType?> _lambdaParameters = new(LambdaKey.Instance);
    private readonly Dictionary<SiteKey, BoundType?> _lambdaParametersAt = new();
    private readonly Dictionary<(SourceLocation At, int Parts), BoundType> _pathPrefixes = new();
    private readonly Dictionary<AstNode, BoundType> _receivers = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, BoundType> _receiversAt = new();
    private readonly List<(Diagnostic Diagnostic, AstNode Root)> _holes = [];

    internal TypedModule(ModuleDecl module) => Module = module;

    internal ModuleDecl Module { get; }

    /// <summary>The errors the typing pass reports, each at a node it could
    /// not type or resolve, one for each cause.</summary>
    internal IEnumerable<Diagnostic> Diagnostics => _holes.Select(hole => hole.Diagnostic);

    /// <summary>The typing errors whose root holds none of
    /// <paramref name="errors"/>: a hole beside an error another rule reports
    /// in the same root is that error's cascade, and the cause is reported
    /// once.</summary>
    internal IEnumerable<Diagnostic> DiagnosticsBeside(IReadOnlyList<Diagnostic> errors) =>
        _holes.Where(hole => !errors.Any(error => Within(error.Location, hole.Root)))
            .Select(hole => hole.Diagnostic);

    private static bool Within(SourceLocation at, AstNode root)
    {
        var end = root.End ?? root.Location;
        return Compare(at, root.Location) >= 0 && Compare(at, end) <= 0;
    }

    private static int Compare(SourceLocation a, SourceLocation b) =>
        a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

    /// <summary>
    /// Whether the table holds an entry for <paramref name="node"/>, and the
    /// type it records: null for <c>Error</c>.
    /// </summary>
    internal bool TryGetType(AstNode node, out BoundType? type)
    {
        if (_types.TryGetValue(node, out type)) return true;
        return _typesAt.TryGetValue(SiteKey.Of(node), out type);
    }

    /// <summary>The type recorded for this very node, not one at its place.</summary>
    internal BoundType? RecordedTypeOf(AstNode node) =>
        _types.TryGetValue(node, out var type) ? type : null;

    /// <summary>The type of <paramref name="node"/>, or null where the table
    /// records <c>Error</c> or holds no entry. A reader that cannot use a
    /// type stays quiet on null, because the node carries a diagnostic.</summary>
    internal BoundType? TypeOf(AstNode node) =>
        TryGetType(node, out var type) ? type : null;

    /// <summary>The conversion at <paramref name="node"/>; <see cref="Conversion.None"/>
    /// where it fills no slot or fills one as it is.</summary>
    internal Conversion ConversionAt(AstNode node) =>
        _conversions.TryGetValue(node, out var conversion)
            ? conversion
            : _conversionsAt.TryGetValue(SiteKey.Of(node), out conversion)
                ? conversion
                : Conversion.None.Instance;

    internal bool HasConversionEntry(AstNode node) =>
        _conversions.ContainsKey(node) || _conversionsAt.ContainsKey(SiteKey.Of(node));

    /// <summary>What <paramref name="name"/> resolves to, or null where it
    /// names nothing.</summary>
    internal Symbol? SymbolOf(AstNode name) =>
        _symbols.TryGetValue(name, out var symbol)
            ? symbol
            : _symbolsAt.TryGetValue(SiteKey.Of(name), out symbol) ? symbol : null;

    /// <summary>The type of the parameter of <paramref name="lambda"/>.</summary>
    internal bool TryGetLambdaParameter(LambdaExpr lambda, out BoundType? type) =>
        _lambdaParameters.TryGetValue((lambda, 0), out type)
        || _lambdaParametersAt.TryGetValue(SiteKey.Of(lambda), out type);

    internal void RecordType(AstNode node, BoundType? type)
    {
        _types[node] = type;
        _typesAt[SiteKey.Of(node)] = type;
    }

    /// <summary>Records the type of a node the walk builds to ask a
    /// question, by reference only, so it is never found by place.</summary>
    internal void RecordTransient(AstNode node, BoundType type) => _types[node] = type;

    private readonly HashSet<AstNode> _usedAtTwoTypes = new(ByReference.Instance);

    /// <summary>A value whose uses give it two types, reported at the value
    /// by the typing pass (#1241, D1).</summary>
    internal void RecordUsedAtTwoTypes(AstNode value) => _usedAtTwoTypes.Add(value);

    internal bool UsedAtTwoTypes(AstNode value) => _usedAtTwoTypes.Contains(value);

    private readonly Dictionary<AstNode, BoundType> _pins = new(ByReference.Instance);

    /// <summary>An unannotated <c>let</c> whose value took its type from a
    /// use in the body (#1241, D1, D4): the slot rules judge the value at it
    /// as at an annotation.</summary>
    internal void RecordPin(LetStatement let, BoundType type)
    {
        _pins[let] = type;
        _pinnedValues.Add(let.Value);
    }

    private readonly HashSet<AstNode> _pinnedValues = new(ByReference.Instance);

    /// <summary>Whether a value is that of a <c>let</c> a use typed.</summary>
    internal bool IsPinnedValue(AstNode value) => _pinnedValues.Contains(value);

    internal BoundType? PinOf(LetStatement let) => _pins.TryGetValue(let, out var type) ? type : null;

    internal void ForgetTransient(AstNode node) => _types.Remove(node);

    internal void RecordConversion(AstNode node, Conversion conversion)
    {
        _conversions[node] = conversion;
        _conversionsAt[SiteKey.Of(node)] = conversion;
    }

    internal void RecordSymbol(AstNode node, Symbol symbol)
    {
        _symbols[node] = symbol;
        _symbolsAt[SiteKey.Of(node)] = symbol;
    }

    /// <summary>The receiver an intrinsic member call reads: <c>List&lt;T&gt;</c>
    /// for <c>xs.map(…)</c>. The emitter spells the element from it.</summary>
    internal BoundType? ReceiverOf(AstNode call) =>
        _receivers.TryGetValue(call, out var receiver)
            ? receiver
            : _receiversAt.TryGetValue(SiteKey.Of(call), out receiver) ? receiver : null;

    internal void RecordReceiver(AstNode call, BoundType receiver)
    {
        _receivers[call] = receiver;
        _receiversAt[SiteKey.Of(call)] = receiver;
    }

    /// <summary>The type of the first <paramref name="parts"/> segments of the
    /// path that starts at <paramref name="at"/>: the receiver of a member
    /// the path reaches on the way (<c>Box.Full.Items</c> in
    /// <c>Box.Full.Items.head.Value</c>).</summary>
    internal BoundType? PathPrefixTypeOf(SourceLocation at, int parts) =>
        _pathPrefixes.TryGetValue((at, parts), out var type) ? type : null;

    internal void RecordPathPrefix(SourceLocation at, int parts, BoundType type) =>
        _pathPrefixes[(at, parts)] = type;

    internal void RecordLambdaParameter(LambdaExpr lambda, BoundType? type)
    {
        _lambdaParameters[(lambda, 0)] = type;
        _lambdaParametersAt[SiteKey.Of(lambda)] = type;
    }

    internal void ReportHole(Diagnostic diagnostic, AstNode root) => _holes.Add((diagnostic, root));

    /// <summary>Drops the holes of one root before it is typed again.</summary>
    internal void RetractHoles(AstNode root) => _holes.RemoveAll(hole => ReferenceEquals(hole.Root, root));

    /// <summary>A node's place in the source: a reader that holds a rewritten
    /// tree (the UFCS rewrite, the <c>self</c> normalization) reaches the
    /// entry through it.</summary>
    private readonly record struct SiteKey(Type Kind, SourceLocation Location, SourceLocation? End)
    {
        public static SiteKey Of(AstNode node) => new(node.GetType(), node.Location, node.End);
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }

    private sealed class LambdaKey : IEqualityComparer<(LambdaExpr Lambda, int Index)>
    {
        public static readonly LambdaKey Instance = new();

        public bool Equals((LambdaExpr Lambda, int Index) x, (LambdaExpr Lambda, int Index) y) =>
            ReferenceEquals(x.Lambda, y.Lambda) && x.Index == y.Index;

        public int GetHashCode((LambdaExpr Lambda, int Index) obj) =>
            RuntimeHelpers.GetHashCode(obj.Lambda) ^ obj.Index;
    }
}
