using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax;

/// <summary>A module that parsed without errors, as one value: its name, its imports, its text and the lossless tree of
/// that text, from one parse. A stage that passes, stores or names a module takes this value and does not walk the
/// declarations.</summary>
/// <remarks>Identity is by reference. One parse makes one value, so two values are the same version of a module only
/// when they are the same object, as two parses of one text give two <see cref="ModuleDecl"/> objects.</remarks>
public sealed class SourceModule
{
    private SourceModule(SyntaxTree tree, ModuleDecl module, string? path)
    {
        Tree = tree;
        Module = module;
        Path = path;
        Imports = module.Imports.Select(i => i.ModulePath).ToArray();
    }

    /// <summary>The path of the source file, or null for a text with no file.</summary>
    public string? Path { get; }

    /// <summary>The lossless tree of <see cref="Text"/>.</summary>
    public SyntaxTree Tree { get; }

    public string Text => Tree.Text;

    /// <summary>The diagnostics of the parse. The parse had no error, so these are warnings.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => Tree.Diagnostics;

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

    /// <summary>The module of <paramref name="text"/> when it parses without errors, the diagnostics of the parse, and
    /// the lossless tree, which exists for every input.</summary>
    public static (SourceModule? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) TryParse(
        string text, string? path = null)
    {
        var (module, diagnostics, tree, _) = TryParseWithLex(text, path);
        return (module, diagnostics, tree);
    }

    /// <summary><see cref="TryParse"/> with the tokens the parse read.</summary>
    internal static (SourceModule? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree, LexResult Lex) TryParseWithLex(
        string text, string? path = null)
    {
        var (module, diagnostics, tree, lex) = TrulicParser.TryParseWithTreeAndLex(text);
        return (module is null ? null : new SourceModule(tree, module, path), diagnostics, tree, lex);
    }

    /// <summary>The module of <paramref name="text"/>; throws <see cref="ParseException"/> at the first error, as
    /// <see cref="TrulicParser.Parse"/>.</summary>
    public static SourceModule Parse(string text, string? path = null)
    {
        var (module, diagnostics, _) = TryParse(text, path);
        if (module is not null)
            return module;
        var error = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        throw error is null
            ? new ParseException("Parse error.")
            : new ParseException(error.Message, error.Location.Line, error.Location.Column);
    }

    public override string ToString() => Path is null ? Name : $"{Name} ({Path})";
}
