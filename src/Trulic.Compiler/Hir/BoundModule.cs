using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Hir;

/// <summary>The typed high-level IR of one module: its imports and declarations, bound over the modules it was
/// analysed with.</summary>
internal sealed class BoundModule
{
    private readonly Dictionary<AstNode, BoundNode> _bySyntax;
    private readonly IReadOnlyDictionary<SourceLocation, BoundExpr> _rootValues;
    private readonly Lazy<IReadOnlyList<LetStatement>> _redundantAnnotations;
    private readonly Lazy<BoundScopes> _scopes;
    private readonly Lazy<ImmutableArray<Diagnostic>> _diagnostics;

    internal BoundModule(
        ModuleDecl syntax,
        ImmutableArray<BoundImport> imports,
        ImmutableArray<BoundDecl> declarations,
        Func<ImmutableArray<Diagnostic>> diagnostics,
        ImmutableArray<BoundType> referencedTypes,
        ModuleAnalysis analysis,
        Dictionary<AstNode, BoundNode> bySyntax,
        IReadOnlyDictionary<SourceLocation, BoundExpr> rootValues)
    {
        Syntax = syntax;
        Imports = imports;
        Declarations = declarations;
        _diagnostics = new(diagnostics);
        ReferencedTypes = referencedTypes;
        Analysis = analysis;
        _bySyntax = bySyntax;
        _rootValues = rootValues;
        _redundantAnnotations = new(() => [.. InferredTypes.RedundantAnnotations(syntax, analysis)]);
        _scopes = new(() => BoundScopes.Of(analysis));
    }

    public ModuleDecl Syntax { get; }

    public string Name => Syntax.Name;

    public bool IsExtern => Syntax.IsExtern;

    public string? Rationale => Syntax.Rationale?.Text;

    public IReadOnlyList<string> ImplPaths => Syntax.ImplPaths;

    public ImmutableArray<BoundImport> Imports { get; }

    public ImmutableArray<BoundDecl> Declarations { get; }

    /// <summary>The diagnostics the analysis reported for this module.</summary>
    public ImmutableArray<Diagnostic> Diagnostics => _diagnostics.Value;

    /// <summary>Every type the module's values and declarations name.</summary>
    public ImmutableArray<BoundType> ReferencedTypes { get; }

    /// <summary>The analysis the module was typed with, over the module with its decorating blocks folded in.
    /// Analysis-owned decisions that take a module and its analysis, such as rejection channels or outcome owners, read
    /// it; a fact about a node is read from the node.</summary>
    public ModuleAnalysis Analysis { get; }

    /// <summary>The spelled error type of a value rejection payload, such as a field holding an error value.</summary>
    public string? ValueErrorSpelling(AstNode payload) => TransitionRejections.ValueErrorSpelling(payload, Analysis);

    public IEnumerable<T> DeclarationsOf<T>() where T : BoundDecl => Declarations.OfType<T>();

    /// <summary>The node bound for <paramref name="syntax"/>, before any conversion to its slot.</summary>
    public BoundNode? Node(AstNode syntax) => _bySyntax.TryGetValue(syntax, out var node) ? node : null;

    public BoundExpr? Expression(AstNode syntax) => Node(syntax) as BoundExpr;

    public BoundPattern? Pattern(AstNode syntax) => Node(syntax) as BoundPattern;

    public BoundVerifyRow? Row(VerifyAssertion syntax) => Node(syntax) as BoundVerifyRow;

    public BoundType? TypeOf(AstNode syntax) => TypeOf(Node(syntax));

    /// <summary>The type of the value the first <paramref name="parts"/> parts of the dotted name
    /// <paramref name="path"/> name, such as the record <c>order</c> names in <c>order.Total</c>. The head is the name
    /// in scope, so two names written at one place, as a rewrite writes them, keep their own types.</summary>
    public BoundType? PathPrefixTypeOf(QualifiedIdentifierExpr path, int parts) =>
        (parts == 1 && ScopeAt(path) is { } scope ? NamedType(scope, path.Parts[0]) : null)
        ?? Analysis.Typed.PathPrefixTypeOf(path.Location, parts);

    private BoundType? NamedType(BoundScope scope, string name) =>
        scope.BoundTypes.TryGetValue(name, out var bound) ? bound
        : scope.Types.TryGetValue(name, out var written) ? Analysis.BindType(written)
        : null;

    public static BoundType? TypeOf(BoundNode? node) => node switch
    {
        BoundExpr expression => expression.Type,
        BoundPattern pattern => pattern.Type,
        BoundLet let => let.Type,
        BoundTypeRef type => type.Type,
        BoundForallBinding binding => binding.Type,
        _ => null,
    };

    public BoundSymbol? SymbolOf(AstNode syntax) => SymbolOf(Node(syntax));

    public static BoundSymbol? SymbolOf(BoundNode? node) => node switch
    {
        BoundReference reference => reference.Symbol,
        BoundPath path => path.Symbol,
        BoundMemberAccess member => member.Symbol,
        BoundCall call => call.Target,
        BoundIt it => it.Applied,
        BoundBinderPattern binder => binder.Symbol,
        BoundVariantPattern variant => variant.Symbol,
        BoundEnumPattern member => member.Symbol,
        _ => null,
    };

    /// <summary>What the head of a dotted name resolves to.</summary>
    public BoundSymbol? PathHeadOf(QualifiedIdentifierExpr syntax) => PathHeadOf(Node(syntax));

    private static BoundSymbol? PathHeadOf(BoundNode? node) => node switch
    {
        BoundPath path => path.Head,
        BoundFieldReference field => field.PathHead,
        BoundMemberAccess { Object: var receiver } when HirBinder.Unwrap(receiver) is var unwrapped =>
            PathHeadOf(unwrapped) ?? SymbolOf(unwrapped),
        _ => null,
    };

    /// <summary>The value a top-level root of the module holds at <paramref name="location"/>: a verify row input, an
    /// example value, a tag argument, or another root that <see cref="Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator"/> enumerates.</summary>
    public BoundExpr? RootValueAt(SourceLocation location) =>
        _rootValues.TryGetValue(location, out var value) ? value : null;

    /// <summary>The type of <paramref name="member"/> on a value of <paramref name="owner"/>, including the
    /// <c>Value</c> of an alias.</summary>
    public BoundType? MemberTypeOf(BoundType owner, string member) =>
        Analysis.MemberTypeOf(owner, member) ?? ExpressionTypes.AliasValue(owner, member, Analysis);

    /// <summary>Every <c>let</c> written without a type, with the type it has, in source order.</summary>
    public IEnumerable<BoundLet> UnannotatedLets() =>
        AllNodes().OfType<BoundLet>()
            .Where(let => let.Annotation is null && let.Type is not null)
            .OrderBy(let => let.Location.Line).ThenBy(let => let.Location.Column);

    /// <summary>Each <c>let</c> whose written type is the type the value has without it.</summary>
    public IReadOnlyList<LetStatement> RedundantAnnotations() => _redundantAnnotations.Value;

    /// <summary>The names in scope at <paramref name="syntax"/>, with their written and bound types, or null when the
    /// node is in no code root.</summary>
    public BoundScope? ScopeAt(AstNode syntax) => _scopes.Value.At(syntax);

    /// <summary>Every node of the module's declarations, outermost first.</summary>
    public IEnumerable<BoundNode> AllNodes() => Declarations.SelectMany(HirWalk.DescendantsAndSelf);
}

/// <summary>The names in scope at a node: <see cref="Types"/> as written, <see cref="BoundTypes"/> as bound, and the
/// <see cref="Binders"/> a parameter, <c>let</c>, lambda or pattern introduces.</summary>
internal sealed record BoundScope(
    IReadOnlyDictionary<string, TypeRef> Types,
    IReadOnlyDictionary<string, BoundType> BoundTypes,
    ISet<string> Binders);
