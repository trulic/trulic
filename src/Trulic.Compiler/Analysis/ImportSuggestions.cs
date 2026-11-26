using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The modules that would supply a name this module uses but neither declares
/// nor imports (#1365): every other module of the system that declares it
/// where another module may import it. A name one module declares gets that
/// module and the import that brings it in, which <c>trulic compile fix</c>
/// and the editor's quick fix write (<see cref="MissingImport"/>); a name
/// several declare lists them. The edit-distance suggestion is offered only
/// where no module declares the name.
/// </summary>
internal static class ImportSuggestions
{
    /// <summary>The namespace a written name is looked up in.</summary>
    internal enum NameKind
    {
        /// <summary>A type position, a construction, or the head of a dotted name.</summary>
        Type,

        /// <summary>A call target.</summary>
        Function,
    }

    /// <summary>
    /// The modules, other than <paramref name="module"/>, that declare
    /// <paramref name="name"/> in <paramref name="kind"/>'s namespace and let
    /// another module import it, each in ordinal order. A module this one
    /// imports without a list is left out: it already brings every importable
    /// name, so a name it declares that still resolves to nothing is refused
    /// for another reason. A module that imports this one, directly or through
    /// others, is <c>Cyclic</c>: importing it back is a cycle (TRULIC2081), so
    /// it is named but never offered.
    /// </summary>
    private static (IReadOnlyList<string> Importable, IReadOnlyList<string> Cyclic) Declarers(
        ModuleDecl module, IEnumerable<ModuleDecl> system, string name, NameKind kind)
    {
        var modules = system.ToList();
        var wholesale = new HashSet<string>(
            module.Imports.Where(import => import.TypeList.Count == 0).Select(import => import.ModulePath),
            StringComparer.Ordinal);
        var declaring = modules
            .Where(other => !string.Equals(other.Name, module.Name, StringComparison.Ordinal)
                && !wholesale.Contains(other.Name)
                && other.Declarations.Any(declaration => Declares(declaration, name, kind)))
            .GroupBy(other => other.Name, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (Name: group.Key, Cyclic: group.Any(other => Reaches(other, module.Name, modules))))
            .ToList();
        return (
            declaring.Where(other => !other.Cyclic).Select(other => other.Name).ToList(),
            declaring.Where(other => other.Cyclic).Select(other => other.Name).ToList());
    }

    /// <summary>Whether <paramref name="from"/> imports the module named
    /// <paramref name="target"/>, directly or through the modules it imports.</summary>
    private static bool Reaches(ModuleDecl from, string target, IReadOnlyList<ModuleDecl> system)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { from.Name };
        var pending = new Stack<ModuleDecl>([from]);
        while (pending.Count > 0)
            foreach (var import in pending.Pop().Imports)
            {
                if (string.Equals(import.ModulePath, target, StringComparison.Ordinal))
                    return true;
                if (seen.Add(import.ModulePath))
                    foreach (var next in system.Where(m => string.Equals(m.Name, import.ModulePath, StringComparison.Ordinal)))
                        pending.Push(next);
            }
        return false;
    }

    /// <summary>
    /// The undefined-name diagnostic for <paramref name="name"/> when another
    /// module declares it, or null when none does. <paramref name="subject"/>
    /// opens the message (<c>Type 'Line'</c>, <c>Qualified name
    /// 'Color.Red'</c>); the message keeps the code its rule reports.
    /// </summary>
    internal static Diagnostic? Undefined(
        string code, string subject, string name, NameKind kind,
        ModuleDecl module, IEnumerable<ModuleDecl> system, SourceLocation at)
    {
        var (importable, cyclic) = Declarers(module, system, name, kind);
        var declaring = importable.Count > 0 ? importable : cyclic;
        if (declaring.Count == 0)
            return null;
        var named = declaring.Select(other => $"`{other}`").ToList();
        var list = named.Count == 1 ? named[0] : string.Join(", ", named.Take(named.Count - 1)) + " and " + named[^1];
        var one = named.Count == 1;
        var nameNote = subject.EndsWith($"'{name}'", StringComparison.Ordinal) ? "it" : $"'{name}'";
        var message = importable.Count == 0
            ? $"{subject} is not defined in this module; {list} {(one ? "declares" : "declare")} {nameNote} but {(one ? "imports" : "import")} this module, so an import would be a cycle"
            : $"{subject} is not defined in this module; {list} {(one ? "declares" : "declare")} {nameNote}: {(one ? AddHelp(module, declaring[0], name) : "import it from one of them")}";
        return new Diagnostic(code, message, DiagnosticSeverity.Error, at)
        {
            MissingImport = importable.Count == 1 ? new MissingImport(importable[0], name) : null,
        };
    }

    /// <summary>Whether <paramref name="name"/> written in <paramref name="module"/>
    /// names nothing there but a declaration of another module that it does
    /// not import (<see cref="Declarers"/>). The rule that reports
    /// the name owns the one diagnostic; a rule whose finding only follows
    /// from the missing type stays silent.</summary>
    internal static bool IsUnimported(
        string name, ModuleDecl module, SymbolTable symbols, IEnumerable<ModuleDecl> system,
        NameKind kind = NameKind.Type) =>
        (kind == NameKind.Type
            ? symbols.ResolveType(name, includeErrorTypes: true) is null
            : symbols.ResolveFunction(name) is null)
        && AnyDeclares(module, system, name, kind);

    /// <summary>As <see cref="IsUnimported(string, ModuleDecl, SymbolTable, IEnumerable{ModuleDecl}, NameKind)"/>
    /// for a type name, read through the module's analysis where no symbol
    /// table is at hand (the typer).</summary>
    internal static bool IsUnimported(string name, ModuleAnalysis analysis) =>
        analysis.BindTypeName(name) is null
        && AnyDeclares(analysis.Module, analysis.BuiltOver, name, NameKind.Type);

    /// <summary>Whether another module declares <paramref name="name"/>,
    /// importable or cyclic (<see cref="Declarers"/>), so that
    /// <see cref="Undefined"/> reports it.</summary>
    private static bool AnyDeclares(ModuleDecl module, IEnumerable<ModuleDecl> system, string name, NameKind kind)
    {
        var (importable, cyclic) = Declarers(module, system, name, kind);
        return importable.Count > 0 || cyclic.Count > 0;
    }

    /// <summary>
    /// The refusal of a case pattern (<c>Color.Red =></c>) whose head names
    /// nothing in this module but a type another module declares, or null.
    /// Only an arm whose subject's type is unknown gets it: over a known
    /// subject the arm resolves through the subject's union, and an import
    /// would not fix one it does not (§3.5.1). The head must name no import
    /// qualifier or imported module path, no function or case of this module
    /// or of a module it imports, and no value (<paramref name="namesAValue"/>).
    /// </summary>
    internal static string? UnimportedPatternHead(
        QualifiedIdentifierExpr pattern, bool subjectKnown, bool namesAValue, ModuleAnalysis analysis)
    {
        var head = pattern.Parts[0];
        var module = analysis.Module;
        if (subjectKnown || namesAValue || analysis.BindTypeName(head) is not null)
            return null;
        var paths = module.Imports.Select(import => import.ModulePath).Append(module.Name).ToList();
        if (module.Imports.Any(import => ImportBindings.QualifiersOf(import).Contains(head))
            || paths.Any(path => path == head || path.StartsWith(head + ".", StringComparison.Ordinal)))
            return null;
        if (analysis.BuiltOver.Where(other => paths.Contains(other.Name))
            .SelectMany(other => other.Declarations).Any(declaration => declaration switch
            {
                FunctionDecl function => function.Name == head,
                UnionDecl union => union.Variants.Any(variant => variant.Name == head),
                EnumDecl en => en.Members.Any(member => member.Name == head),
                ErrorDecl error => error.Variants.Any(variant => variant.Name == head),
                _ => false,
            }))
            return null;
        return Undefined(DiagnosticCodes.UndefinedSymbol, $"Qualified name '{string.Join(".", pattern.Parts)}'", head,
            NameKind.Type, module, analysis.BuiltOver, pattern.Location)?.Message;
    }

    private static string AddHelp(ModuleDecl module, string declaring, string name)
    {
        var listed = module.Imports.FirstOrDefault(import =>
            string.Equals(import.ModulePath, declaring, StringComparison.Ordinal) && import.TypeList.Count > 0);
        return listed is null
            ? $"add `import {declaring} {{ {name} }}`"
            : $"add `{name}` to `import {declaring}{(listed.Alias is { } alias ? $" as {alias}" : "")} {{ {string.Join(", ", listed.TypeList)} }}`";
    }

    private static bool Declares(AstNode declaration, string name, NameKind kind) =>
        VisibilityRules.IsImportable(declaration)
        && kind switch
        {
            NameKind.Function => declaration is FunctionDecl function && function.Name == name,
            _ => declaration switch
            {
                ShapeDecl s => s.Name == name,
                EntityDecl e => e.Name == name,
                UnionDecl u => u.Name == name,
                EnumDecl en => en.Name == name,
                ErrorDecl er => er.Name == name,
                TraitDecl t => t.Name == name,
                TypeAliasDecl a => a.Name == name,
                _ => false,
            },
        };
}
