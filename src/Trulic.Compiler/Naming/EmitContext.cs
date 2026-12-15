using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Naming;

/// <summary>The names of a module set that generated C# spells specially: each trait, which emits as its interface,
/// and each tag, which emits as its attribute.</summary>
public sealed record EmitContext(ISet<string> TraitNames)
{
    /// <summary>The tags of the module set by name; the first module that declares a name wins.</summary>
    internal IReadOnlyDictionary<string, DeclaredTag> TagDecls { get; init; } = new Dictionary<string, DeclaredTag>();

    public static readonly EmitContext Empty = new(new HashSet<string>());

    public static EmitContext Build(IReadOnlyList<ModuleDecl> modules) =>
        new(ModuleVisibility.TraitNamesIn(modules)) { TagDecls = TagDeclsIn(modules) };

    private static IReadOnlyDictionary<string, DeclaredTag> TagDeclsIn(IReadOnlyList<ModuleDecl> modules)
    {
        List<ModuleDecl>? withTags = null;
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (TryModuleSyntax(module) is { } syntax && !HasTagDeclaration(syntax))
                continue;
            withTags ??= [];
            withTags.Add(module);
        }
        return withTags is null ? Empty.TagDecls : DeclaredTag.ByName(withTags);
    }

    private static bool HasTagDeclaration(ModuleSyntax syntax)
    {
        var declarations = syntax.Declarations;
        for (var i = 0; i < declarations.Count; i++)
            if (declarations[i] is TagDeclarationSyntax)
                return true;
        return false;
    }

    private static ModuleSyntax? TryModuleSyntax(ModuleDecl module) =>
        module.SyntaxTree is { } tree ? ModuleSyntax.Of(tree) : null;
}
