namespace Trulic.Lsp.Refactoring;

/// <summary>
/// Workspace-wide reverse index of every symbol definition and every reference
/// to it, with usage kinds. The shared engine behind References, Rename, Move,
/// and Extract.
/// </summary>
public sealed class SymbolGraph
{
    /// <summary>Builds the graph from every document tracked by the workspace.</summary>
    public static SymbolGraph Build(TrulicWorkspace workspace) => throw new NotImplementedException();

    /// <summary>The defining occurrence of a symbol, or null for definition-less symbols (built-ins, fulfills IDs).</summary>
    public SymbolDefinition? GetDefinition(SymbolKey key) => throw new NotImplementedException();

    /// <summary>All referencing occurrences of a symbol (excluding the definition itself).</summary>
    public IReadOnlyList<SymbolReference> GetReferences(SymbolKey key) => throw new NotImplementedException();

    /// <summary>The symbol whose definition or reference span contains the given position.</summary>
    public SymbolKey? FindSymbolAt(string uri, int line, int column) => throw new NotImplementedException();

    /// <summary>Every definition in the workspace.</summary>
    public IEnumerable<SymbolDefinition> AllDefinitions => throw new NotImplementedException();

    /// <summary>Every reference in the workspace.</summary>
    public IEnumerable<SymbolReference> AllReferences => throw new NotImplementedException();
}
