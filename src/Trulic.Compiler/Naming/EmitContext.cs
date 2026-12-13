using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Naming;

/// <summary>The names of a module set that generated C# spells specially: each trait, which emits as its interface,
/// and each tag, which emits as its attribute.</summary>
public sealed record EmitContext(ISet<string> TraitNames)
{
    /// <summary>The tags of the module set by name; the first module that declares a name wins.</summary>
    internal IReadOnlyDictionary<string, DeclaredTag> TagDecls { get; init; } = new Dictionary<string, DeclaredTag>();

    public static readonly EmitContext Empty = new(new HashSet<string>());

    public static EmitContext Build(IReadOnlyList<ModuleDecl> modules) =>
        new(ModuleVisibility.TraitNamesIn(modules)) { TagDecls = DeclaredTag.ByName(modules) };
}
