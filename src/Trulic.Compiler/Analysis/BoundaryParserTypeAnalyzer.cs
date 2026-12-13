using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;

namespace Trulic.Compiler.Analysis;

public static class BoundaryParserTypeAnalyzer
{
    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules) =>
        Analyze(modules, ModuleAnalysis.Build);

    internal static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ModuleDecl> modules,
        System.Func<ModuleDecl, IReadOnlyList<ModuleDecl>, ModuleAnalysis> buildAnalysis)
    {
        var diagnostics = new List<ModuleDiagnostic>();
        foreach (var module in modules)
        {
            RequireModule(module);
            var analysis = new System.Lazy<ModuleAnalysis>(() => buildAnalysis(module, modules), false);
            foreach (var decl in module.Declarations)
                switch (decl)
                {
                    case ShapeDecl s: CheckFields(module.Name, s.Fields, analysis, diagnostics); break;
                    case EntityDecl e: CheckFields(module.Name, e.Fields, analysis, diagnostics); break;
                    case UnionDecl u:
                        foreach (var variant in u.Variants)
                            CheckFields(module.Name, variant.Fields, analysis, diagnostics);
                        foreach (var typeCase in u.TypeCases)
                            if (FindUnsupported(typeCase, analysis) is { } offendingCase)
                                diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                                    DiagnosticCodes.BoundaryParserUnsupportedType,
                                    $"Case '{Render(typeCase)}' of union '{u.Name}' has a type whose boundary parser cannot be generated: " +
                                    offendingCase.Explanation,
                                    DiagnosticSeverity.Error,
                                    typeCase.Location)));
                        break;
                    case TypeAliasDecl a:
                        var bad = FindUnsupported(a.BaseType, analysis);
                        if (bad is not null)
                            diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                                DiagnosticCodes.BoundaryParserUnsupportedType,
                                $"Alias '{a.Name}' has base type '{Render(a.BaseType)}', whose boundary parser cannot be generated: " +
                                bad.Explanation,
                                DiagnosticSeverity.Error,
                                a.Location)));
                        break;
                }
        }
        return diagnostics;
    }

    private static void RequireModule(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
    }

    private static void CheckFields(
        string moduleName, IReadOnlyList<FieldDecl> fields,
        System.Lazy<ModuleAnalysis> analysis, List<ModuleDiagnostic> diagnostics)
    {
        foreach (var field in fields)
        {
            var offending = string.IsNullOrEmpty(field.Type.Name) ? null
                : FindUnsupported(field.Type, analysis.Value);
            if (offending is not null)
                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                    DiagnosticCodes.BoundaryParserUnsupportedType,
                    $"Field '{field.Name}' has type '{Render(field.Type)}', whose boundary parser cannot be generated: " +
                    offending.Explanation,
                    DiagnosticSeverity.Error,
                    field.Location)));
        }
    }

    internal static bool HasBoundaryParser(TypeRef type, ModuleAnalysis analysis) =>
        FindUnsupported(type, analysis) is null;

    internal static bool HasBoundaryParser(Hir.BoundTypeRef type, ModuleAnalysis analysis) =>
        HasBoundaryParser(type.Written, analysis);

    private sealed record Unsupported(TypeRef Argument, string Reason)
    {
        public string Explanation => $"the generic type argument '{Render(Argument)}' {Reason}.";
    }

    private static Unsupported? FindUnsupported(TypeRef type, System.Lazy<ModuleAnalysis> analysis) =>
        string.IsNullOrEmpty(type.Name) ? null : FindUnsupported(type, analysis.Value);

    private static Unsupported? FindUnsupported(
        TypeRef type,
        ModuleAnalysis analysis)
    {
        if (string.IsNullOrEmpty(type.Name)) return null;
        var bound = analysis.BindType(type);
        if (bound is null) return null;
        if (bound.Identity is BoundTypeIdentity.TypeParameter) return null;
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
        {
            switch (type.Name)
            {
                case "List" when type.TypeArgs.Count == 1:
                case "Option" when type.TypeArgs.Count == 1:
                    return FindUnsupported(type.TypeArgs[0], analysis);
                case "Map" when type.TypeArgs.Count == 2:
                    return FindUnsupported(type.TypeArgs[0], analysis)
                        ?? FindUnsupported(type.TypeArgs[1], analysis);
            }
            return null;
        }

        if (ParserSurface.ParserDeclarationOf(bound, analysis) is { } declaration)
        {
            if (declaration.Arity == 0 || type.TypeArgs.Count == 0) return null;
            // A wrong argument count is TRULIC2019's; no parser claim is made.
            if (type.TypeArgs.Count != declaration.Arity) return null;
            for (var i = 0; i < type.TypeArgs.Count; i++)
                if (UnsupportedArg(type.TypeArgs[i], bound.TypeArguments[i], analysis) is { } unsupported)
                    return unsupported;
        }
        return null;
    }

    private static Unsupported? UnsupportedArg(
        TypeRef arg,
        BoundType bound,
        ModuleAnalysis analysis)
    {
        if (bound.Identity is BoundTypeIdentity.TypeParameter)
            return null;
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
            return ParserSurface.HasScalarParser(arg.Name) ? null
                : arg.Name is "List" or "Map" or "Option" ? new(arg, "is a container, " + NotComposable)
                : new(arg, "is a built-in type, which has no boundary parser");
        if (ParserSurface.ParserDeclarationOf(bound, analysis) is { } parserDeclaration)
        {
            if (parserDeclaration.Arity == 0 || arg.TypeArgs.Count == 0) return null;
            if (arg.TypeArgs.Count != parserDeclaration.Arity) return null;
            for (var i = 0; i < arg.TypeArgs.Count; i++)
                if (UnsupportedArg(arg.TypeArgs[i], bound.TypeArguments[i], analysis) is { } unsupported)
                    return unsupported;
            return null;
        }
        return analysis.DeclarationOf(bound)?.Declaration switch
        {
            TraitDecl => new Unsupported(arg, "is a trait, which has no boundary parser"),
            ErrorDecl => new Unsupported(arg, "is an error, which has no boundary parser"),
            _ => new Unsupported(arg, NoParser),
        };
    }

    private const string NotComposable = "which is not composable as an element parser";

    private const string NoParser = "has no boundary parser";

    private static string Render(TypeRef type) =>
        type.TypeArgs.Count == 0 ? type.Name : $"{type.Name}<{string.Join(", ", type.TypeArgs.Select(Render))}>";
}
