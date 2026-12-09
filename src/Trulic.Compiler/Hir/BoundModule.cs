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

    internal BoundModule(
        ModuleDecl syntax,
        ImmutableArray<BoundImport> imports,
        ImmutableArray<BoundDecl> declarations,
        ImmutableArray<Diagnostic> diagnostics,
        ImmutableArray<BoundType> referencedTypes,
        ModuleAnalysis analysis,
        Dictionary<AstNode, BoundNode> bySyntax,
        IReadOnlyDictionary<SourceLocation, BoundExpr> rootValues,
        ModuleAnalysis? pipelineAnalysis = null)
    {
        Syntax = syntax;
        Imports = imports;
        Declarations = declarations;
        Diagnostics = diagnostics;
        ReferencedTypes = referencedTypes;
        Analysis = analysis;
        PipelineAnalysis = pipelineAnalysis;
        _bySyntax = bySyntax;
        _rootValues = rootValues;
        _redundantAnnotations = new(() => [.. InferredTypes.RedundantAnnotations(syntax, analysis)]);
        _scopes = new(() => BoundScopes.Of(syntax, analysis, pipelineAnalysis));
    }

    public ModuleDecl Syntax { get; }

    public string Name => Syntax.Name;

    public bool IsExtern => Syntax.IsExtern;

    public string? Rationale => Syntax.Rationale?.Text;

    public IReadOnlyList<string> ImplPaths => Syntax.ImplPaths;

    public ImmutableArray<BoundImport> Imports { get; }

    public ImmutableArray<BoundDecl> Declarations { get; }

    /// <summary>The diagnostics the analysis reported for this module.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    /// <summary>Every type the module's values and declarations name.</summary>
    public ImmutableArray<BoundType> ReferencedTypes { get; }

    /// <summary>The analysis the module was bound from. Analysis-owned decisions that take a module and its analysis,
    /// such as rejection channels or outcome owners, read it; a fact about a node is read from the node.</summary>
    public ModuleAnalysis Analysis { get; }

    /// <summary>The expanded pipeline analysis when this module was bound from an <see cref="AnalysisResult"/>,
    /// carrying decorating-clause types and scopes.</summary>
    internal ModuleAnalysis? PipelineAnalysis { get; }

    /// <summary>The spelled error type of a value rejection payload (such as a field holding an error value),
    /// checking the expanded pipeline analysis for decorating-block clauses too.</summary>
    public string? ValueErrorSpelling(AstNode payload) =>
        TransitionRejections.ValueErrorSpelling(payload, Analysis)
        ?? (PipelineAnalysis is { } pipeline ? TransitionRejections.ValueErrorSpelling(payload, pipeline) : null);

    public IEnumerable<T> DeclarationsOf<T>() where T : BoundDecl => Declarations.OfType<T>();

    /// <summary>The node bound for <paramref name="syntax"/>, before any conversion to its slot.</summary>
    public BoundNode? Node(AstNode syntax) => _bySyntax.TryGetValue(syntax, out var node) ? node : null;

    public BoundExpr? Expression(AstNode syntax) => Node(syntax) as BoundExpr;

    public BoundPattern? Pattern(AstNode syntax) => Node(syntax) as BoundPattern;

    public BoundVerifyRow? Row(VerifyAssertion syntax) => Node(syntax) as BoundVerifyRow;

    public BoundType? TypeOf(AstNode syntax) => TypeOf(Node(syntax));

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
    public BoundSymbol? PathHeadOf(QualifiedIdentifierExpr syntax) => Node(syntax) switch
    {
        BoundPath path => path.Head,
        BoundFieldReference field => field.PathHead,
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
