using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp;

/// <summary>One module that an analysis run read: its URI, its parse and the typed module the run bound for it.
/// <see cref="Bound"/> is null when the run bound no module for it.</summary>
internal sealed class ScopeModule(string uri, SourceModule source, BoundModule? bound)
{
    private readonly Lazy<BoundModule>? _draft;

    internal ScopeModule(string uri, SourceModule source, Func<BoundModule> bind)
        : this(uri, source, (BoundModule?)null) => _draft = new(bind);

    public string Uri { get; } = uri;
    public SourceModule Source { get; } = source;
    public BoundModule? Bound => bound ?? _draft?.Value;

    public BoundModule? BoundFor(string name) =>
        (bound?.Analysis.Module.Name ?? Source.Name) == name ? Bound : null;

    /// <summary>The version of the document, or null when the client gave none.</summary>
    public int? Version { get; init; }
}

/// <summary>
/// One version of a document with the analysis of that version, captured under one lock of the workspace
/// (<see cref="TrulicWorkspace.Snapshot"/>). A request captures one snapshot and reads every fact from it, so its steps
/// (find, plan, convert ranges) agree on one text even when the editor changes the document while the request runs.
/// </summary>
internal sealed class DocumentSnapshot
{
    private readonly Func<SyntaxTree> _tree;
    private ModuleSyntax? _module;

    internal DocumentSnapshot(
        string uri,
        string content,
        int? version,
        SourceModule? source,
        Func<SyntaxTree> tree,
        IReadOnlyList<Token> tokens,
        SymbolTable? symbolTable,
        BoundModule? hir,
        IReadOnlyList<PreconditionRewrite> preconditionRewrites,
        IReadOnlyList<Diagnostic> diagnostics,
        bool isReadOnly,
        IReadOnlyList<ScopeModule> scope,
        IReadOnlyList<ScopeModule> documents)
    {
        Uri = uri;
        Content = content;
        Version = version;
        Source = source;
        _tree = tree;
        Tokens = tokens;
        SymbolTable = symbolTable;
        Hir = hir;
        PreconditionRewrites = preconditionRewrites;
        Diagnostics = diagnostics;
        IsReadOnly = isReadOnly;
        Scope = scope;
        Documents = documents;
    }

    public string Uri { get; }

    /// <summary>The text of this version.</summary>
    public string Content { get; }

    public DecisionIndex Decisions { get; init; } = DecisionIndex.Empty;

    public int? Version { get; }

    /// <summary>The parse of this version, or null when it does not parse.</summary>
    public SourceModule? Source { get; }

    /// <summary>The lossless tree of this version: the one tree the workspace keeps for the version, built on first
    /// use.</summary>
    public SyntaxTree Tree => _tree();

    /// <summary>The module view of this version, or null when it does not parse.</summary>
    public ModuleSyntax? Module => Source is null ? null : _module ??= ModuleSyntax.Of(Tree);

    public IReadOnlyList<Token> Tokens { get; }

    /// <summary>The names the analysis of this version resolves, or null when no analysis read the module.</summary>
    public SymbolTable? SymbolTable { get; }

    /// <summary>The typed module of this version, or null when no analysis bound it.</summary>
    public BoundModule? Hir { get; }

    public IReadOnlyList<PreconditionRewrite> PreconditionRewrites { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>True when the document is a module of a referenced project (ADR-0050).</summary>
    public bool IsReadOnly { get; }

    /// <summary>The modules the analysis of this version read, in its order: the document's own project and the
    /// projects it references, or every document when the server holds one system.</summary>
    public IReadOnlyList<ScopeModule> Scope { get; }

    /// <summary>Each document that parses, as the workspace held it when the snapshot was captured.</summary>
    public IReadOnlyList<ScopeModule> Documents { get; }

    /// <summary>The module of the analysis scope that declares <paramref name="symbol"/>, found by the identity of
    /// the declaration, or null for a built-in or a declaration the scope does not hold.</summary>
    public ScopeModule? Declaring(SymbolEntry symbol) =>
        symbol.IsBuiltIn ? null : Scope.FirstOrDefault(module => symbol.IsDeclaredIn(module.Source));
}
