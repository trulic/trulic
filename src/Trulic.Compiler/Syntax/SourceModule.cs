using System.Threading;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax;

/// <summary>A module that parsed without errors, as one value: its name, its imports, its path and its text. A stage
/// that passes, stores or names a module takes this value and does not walk the declarations.</summary>
/// <remarks>Identity is by reference. One parse makes one value, so two values are the same version of a module only
/// when they are the same object, as two parses of one text give two <see cref="ModuleDecl"/> objects.</remarks>
public sealed class SourceModule
{
    private SyntaxTree? _tree;

    private SourceModule(string text, ModuleDecl module, IReadOnlyList<Diagnostic> diagnostics, string? path, SyntaxTree? tree)
    {
        Text = text;
        Module = module;
        Diagnostics = diagnostics;
        Path = path;
        Imports = module.Imports.Select(i => i.ModulePath).ToArray();
        _tree = tree;
    }

    /// <summary>The path of the source file, or null for a text with no local file.</summary>
    public string? Path { get; }

    public string Text { get; }

    /// <summary>The lossless tree of <see cref="Text"/>, built on the first read and then kept. A tree built here is
    /// a second parse of the text and keeps no Ast, so take a node from an Ast location with
    /// <see cref="SyntaxTree.FindNode"/> or <see cref="SyntaxTree.FindToken(SourceLocation)"/>.</summary>
    public SyntaxTree Tree
    {
        get
        {
            if (Volatile.Read(ref _tree) is { } tree)
                return tree;
            var built = TrulicParser.ParseSyntaxTree(Text);
            return Interlocked.CompareExchange(ref _tree, built, null) ?? built;
        }
    }

    /// <summary>Whether <see cref="Tree"/> is built.</summary>
    internal bool HasTree => Volatile.Read(ref _tree) is not null;

    /// <summary>The diagnostics of the parse. The parse had no error, so these are warnings.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>The name in the module header.</summary>
    public string Name => Module.Name;

    /// <summary>The names of the imported modules, in the order the imports are written.</summary>
    public IReadOnlyList<string> Imports { get; }

    /// <summary>The host implementation files that an extern module names, relative to its source file.</summary>
    public IReadOnlyList<string> ImplPaths => Module.ImplPaths;

    /// <summary>Where the module header starts.</summary>
    public SourceLocation Location => Module.Location;

    /// <summary>The Ast of the same parse, for a reader that walks the declarations. It goes when <c>Ast/</c> goes
    /// (#1651).</summary>
    public ModuleDecl Module { get; }

    /// <summary>The module of <paramref name="text"/> when it parses without errors, and the diagnostics of the
    /// parse, which are <see cref="TrulicParser.TryParse"/>'s.</summary>
    public static (SourceModule? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParse(string text, string? path = null)
    {
        var (module, diagnostics, _) = TryParseWithLex(text, path);
        return (module, diagnostics);
    }

    /// <summary><see cref="TryParse"/> with the tokens the parse read.</summary>
    internal static (SourceModule? Module, IReadOnlyList<Diagnostic> Diagnostics, LexResult Lex) TryParseWithLex(
        string text, string? path = null)
    {
        var (module, diagnostics, lex) = TrulicParser.TryParseWithLex(text);
        return (module is null ? null : new SourceModule(text, module, diagnostics, path, tree: null), diagnostics, lex);
    }

    /// <summary><see cref="TryParse"/> for a caller that reads every tree, such as the formatter: one parse builds
    /// the module and the tree, and the tree is returned also when the parse fails.</summary>
    internal static (SourceModule? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) TryParseWithTree(
        string text, string? path = null)
    {
        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(text);
        return (module is null ? null : new SourceModule(text, module, diagnostics, path, tree), diagnostics, tree);
    }

    /// <summary>The module of <paramref name="text"/>; throws <see cref="ParseException"/> at the first error, as
    /// <see cref="TrulicParser.Parse"/>.</summary>
    public static SourceModule Parse(string text, string? path = null)
    {
        var (module, diagnostics) = TryParse(text, path);
        if (module is not null)
            return module;
        var error = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        throw error is null
            ? new ParseException("Parse error.")
            : new ParseException(error.Message, error.Location.Line, error.Location.Column);
    }

    public override string ToString() => Path is null ? Name : $"{Name} ({Path})";
}
