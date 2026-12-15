using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal static class ImportSuggestions
{
    internal enum NameKind
    {
        Type,

        Function,
    }

    private static (IReadOnlyList<string> Importable, IReadOnlyList<string> Cyclic) Declarers(
        ModuleDecl module, IEnumerable<ModuleDecl> system, string name, NameKind kind)
    {
        var modules = system.ToList();
        var syntax = VariantDomains.TryModuleSyntax(module);
        var wholesale = new HashSet<string>(
            (syntax?.Imports ?? [])
                .Where(import => import.TypeList.Count == 0 && import.ModulePath is not null)
                .Select(import => import.ModulePath!),
            StringComparer.Ordinal);
        var declaring = modules
            .Where(other => !string.Equals(other.Name, module.Name, StringComparison.Ordinal)
                && !wholesale.Contains(other.Name)
                && VariantDomains.TryModuleSyntax(other) is { } otherSyntax
                && otherSyntax.Declarations.Any(declaration => Declares(declaration, name, kind)))
            .GroupBy(other => other.Name, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (Name: group.Key, Cyclic: group.Any(other => Reaches(other, module.Name, modules))))
            .ToList();
        return (
            declaring.Where(other => !other.Cyclic).Select(other => other.Name).ToList(),
            declaring.Where(other => other.Cyclic).Select(other => other.Name).ToList());
    }

    private static bool Reaches(ModuleDecl from, string target, IReadOnlyList<ModuleDecl> system)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { from.Name };
        var pending = new Stack<ModuleDecl>([from]);
        while (pending.Count > 0)
        {
            if (VariantDomains.TryModuleSyntax(pending.Pop()) is not { } syntax)
                continue;
            foreach (var import in syntax.Imports)
            {
                if (import.ModulePath is not { } path)
                    continue;
                if (string.Equals(path, target, StringComparison.Ordinal))
                    return true;
                if (seen.Add(path))
                    foreach (var next in system.Where(m => string.Equals(m.Name, path, StringComparison.Ordinal)))
                        pending.Push(next);
            }
        }
        return false;
    }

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

    internal static bool IsUnimported(
        string name, ModuleDecl module, SymbolTable symbols, IEnumerable<ModuleDecl> system,
        NameKind kind = NameKind.Type) =>
        (kind == NameKind.Type
            ? symbols.ResolveType(name, includeErrorTypes: true) is null
            : symbols.ResolveFunction(name) is null)
        && AnyDeclares(module, system, name, kind);

    internal static bool IsUnimported(string name, ModuleAnalysis analysis) =>
        analysis.BindTypeName(name) is null
        && AnyDeclares(analysis.Module, analysis.BuiltOver, name, NameKind.Type);

    private static bool AnyDeclares(ModuleDecl module, IEnumerable<ModuleDecl> system, string name, NameKind kind)
    {
        var (importable, cyclic) = Declarers(module, system, name, kind);
        return importable.Count > 0 || cyclic.Count > 0;
    }

    internal static string? UnimportedPatternHead(
        QualifiedNameExpressionSyntax pattern, bool subjectKnown, bool namesAValue, ModuleAnalysis analysis) =>
        UnimportedPatternHead(pattern.Parts, pattern.Location, subjectKnown, namesAValue, analysis);

    internal static string? UnimportedPatternHead(
        CasePatternSyntax pattern, bool subjectKnown, bool namesAValue, ModuleAnalysis analysis) =>
        UnimportedPatternHead(pattern.Parts, pattern.Location, subjectKnown, namesAValue, analysis);

    internal static string? UnimportedPatternHead(
        IReadOnlyList<string> parts, SourceLocation location, bool subjectKnown, bool namesAValue, ModuleAnalysis analysis)
    {
        if (parts.Count == 0)
            return null;
        var head = parts[0];
        var module = analysis.Module;
        if (subjectKnown || namesAValue || analysis.BindTypeName(head) is not null)
            return null;
        var imports = VariantDomains.TryModuleSyntax(module)?.Imports ?? [];
        var paths = imports.Select(import => import.ModulePath).OfType<string>().Append(module.Name).ToList();
        if (imports.Any(import => ImportBindings.QualifiersOf(import).Contains(head))
            || paths.Any(path => path == head || path.StartsWith(head + ".", StringComparison.Ordinal)))
            return null;
        if (analysis.BuiltOver.Where(other => paths.Contains(other.Name))
            .Select(VariantDomains.TryModuleSyntax)
            .OfType<ModuleSyntax>()
            .SelectMany(other => other.Declarations)
            .Any(declaration => declaration switch
            {
                FunctionDeclarationSyntax function => function.Name == head,
                UnionDeclarationSyntax union => union.Variants.Any(variant => variant.Name == head),
                EnumDeclarationSyntax en => en.Members.Any(member => member.Name == head),
                ErrorDeclarationSyntax error => error.Variants.Any(variant => variant.Name == head),
                _ => false,
            }))
            return null;
        return Undefined(DiagnosticCodes.UndefinedSymbol, $"Qualified name '{string.Join(".", parts)}'", head,
            NameKind.Type, module, analysis.BuiltOver, location)?.Message;
    }

    private static string AddHelp(ModuleDecl module, string declaring, string name)
    {
        var imports = VariantDomains.TryModuleSyntax(module)?.Imports ?? [];
        var listed = imports.FirstOrDefault(import =>
            string.Equals(import.ModulePath, declaring, StringComparison.Ordinal) && import.TypeList.Count > 0);
        return listed is null
            ? $"add `import {declaring} {{ {name} }}`"
            : $"add `{name}` to `import {declaring}{(listed.Alias is { } alias ? $" as {alias}" : "")} {{ {string.Join(", ", listed.TypeList)} }}`";
    }

    private static bool Declares(DeclarationSyntax declaration, string name, NameKind kind) =>
        declaration.Visibility.IsImportable()
        && kind switch
        {
            NameKind.Function => declaration is FunctionDeclarationSyntax function && function.Name == name,
            _ => declaration switch
            {
                RecordDeclarationSyntax r => r.Name == name,
                UnionDeclarationSyntax u => u.Name == name,
                EnumDeclarationSyntax en => en.Name == name,
                ErrorDeclarationSyntax er => er.Name == name,
                TraitDeclarationSyntax t => t.Name == name,
                TypeAliasDeclarationSyntax a => a.Name == name,
                _ => false,
            },
        };
}
