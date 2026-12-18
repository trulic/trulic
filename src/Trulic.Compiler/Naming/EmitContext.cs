using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Naming;

public sealed record EmitContext(ISet<string> TraitNames)
{
    public static readonly EmitContext Empty = new(new HashSet<string>());

    public static EmitContext Build(IReadOnlyList<ParsedModule> modules) =>
        new(ModuleVisibility.TraitNamesIn(modules));
}
