using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class BoundaryParserTypeAnalyzer
{
    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ParsedModule> modules) =>
        Analyze(modules, ModuleAnalysis.Build);

    internal static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ParsedModule> modules,
        Func<ParsedModule, IReadOnlyList<ParsedModule>, ModuleAnalysis> buildAnalysis)
    {
        var syntaxes = new List<ModuleSyntax>(modules.Count);
        var declBySyntax = new Dictionary<ModuleSyntax, ParsedModule>();
        foreach (var module in modules)
        {
            RequireModule(module);
            if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
            {
                syntaxes.Add(syntax);
                declBySyntax[syntax] = module;
            }
        }
        return Analyze(syntaxes, syntax => buildAnalysis(declBySyntax[syntax], modules));
    }

    internal static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ModuleSyntax> modules,
        Func<ModuleSyntax, ModuleAnalysis> buildAnalysis)
    {
        var diagnostics = new List<ModuleDiagnostic>();
        foreach (var module in modules)
        {
            if (module is null) throw new ArgumentNullException(nameof(modules));
            var moduleName = module.Name ?? "";
            var analysis = new Lazy<ModuleAnalysis>(() => buildAnalysis(module), false);
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case ShapeDeclarationSyntax s:
                        CheckFields(moduleName, s.Name ?? "", s.TypeParams, s.Fields, analysis, diagnostics);
                        break;
                    case EntityDeclarationSyntax e:
                        CheckFields(moduleName, e.Name ?? "", e.TypeParams, e.Fields, analysis, diagnostics);
                        break;
                    case UnionDeclarationSyntax u:
                        var unionName = u.Name ?? "";
                        foreach (var variant in u.Variants)
                            CheckFields(moduleName, unionName, u.TypeParams, variant.Fields, analysis, diagnostics);
                        foreach (var typeCase in u.TypeCases)
                            if (FindUnsupported(typeCase, moduleName, unionName, u.TypeParams, analysis) is { } offendingCase)
                                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                                    DiagnosticCodes.BoundaryParserUnsupportedType,
                                    $"Case '{typeCase.Format()}' of union '{unionName}' has a type whose boundary parser cannot be generated: " +
                                    offendingCase.Explanation,
                                    DiagnosticSeverity.Error,
                                    typeCase.Location)));
                        break;
                    case ErrorDeclarationSyntax e:
                        foreach (var variant in e.Variants)
                            CheckFields(moduleName, e.Name ?? "", [], variant.Fields, analysis, diagnostics);
                        break;
                    case TypeAliasDeclarationSyntax a:
                        if (a.BaseType is { } baseType
                            && FindUnsupported(baseType, moduleName, a.Name ?? "", [], analysis) is { } bad)
                            diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                                DiagnosticCodes.BoundaryParserUnsupportedType,
                                $"Alias '{a.Name ?? ""}' has base type '{baseType.Format()}', whose boundary parser cannot be generated: " +
                                bad.Explanation,
                                DiagnosticSeverity.Error,
                                a.Location)));
                        break;
                }
            }
        }
        return diagnostics;
    }

    private static void RequireModule(ParsedModule module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
    }

    private static void CheckFields(
        string moduleName,
        string ownerName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDeclarationSyntax> fields,
        Lazy<ModuleAnalysis> analysis,
        List<ModuleDiagnostic> diagnostics)
    {
        foreach (var field in fields)
        {
            if (field.Type is not { Name.Length: > 0 } fieldType)
                continue;
            var offending = FindUnsupported(fieldType, moduleName, ownerName, typeParams, analysis.Value);
            if (offending is not null)
                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                    DiagnosticCodes.BoundaryParserUnsupportedType,
                    $"Field '{field.Name ?? ""}' has type '{fieldType.Format()}', whose boundary parser cannot be generated: " +
                    offending.Explanation,
                    DiagnosticSeverity.Error,
                    field.Location)));
        }
    }

    internal static bool HasBoundaryParser(TypeReferenceSyntax type, ModuleAnalysis analysis) =>
        FindUnsupported(type, analysis.Module.Name, "", [], analysis) is null;

    internal static bool HasBoundaryParser(WrittenType type, ModuleAnalysis analysis) =>
        FindUnsupported(type, analysis) is null;

    internal static bool HasBoundaryParser(Hir.BoundTypeRef type, ModuleAnalysis analysis) =>
        HasBoundaryParser(type.WrittenType, analysis);

    private sealed record Unsupported(string ArgumentSpelling, string Reason)
    {
        public string Explanation => $"the generic type argument '{ArgumentSpelling}' {Reason}.";
    }

    private static Unsupported? FindUnsupported(
        TypeReferenceSyntax type,
        string moduleName,
        string ownerName,
        IReadOnlyList<string> typeParams,
        Lazy<ModuleAnalysis> analysis) =>
        string.IsNullOrEmpty(type.Name) ? null : FindUnsupported(type, moduleName, ownerName, typeParams, analysis.Value);

    private static Unsupported? FindUnsupported(
        TypeReferenceSyntax type,
        string moduleName,
        string ownerName,
        IReadOnlyList<string> typeParams,
        ModuleAnalysis analysis)
    {
        if (type.Name is not { Length: > 0 } name) return null;
        var bound = Bind(type, moduleName, ownerName, typeParams, analysis);
        if (bound is null) return null;
        if (bound.Identity is BoundTypeIdentity.TypeParameter) return null;
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
        {
            switch (name)
            {
                case "List" or "Set" when type.TypeArgs.Count == 1:
                case "Option" when type.TypeArgs.Count == 1:
                    return FindUnsupported(type.TypeArgs[0], moduleName, ownerName, typeParams, analysis);
                case "Map" or MapEntry.TypeName when type.TypeArgs.Count == 2:
                    return FindUnsupported(type.TypeArgs[0], moduleName, ownerName, typeParams, analysis)
                        ?? FindUnsupported(type.TypeArgs[1], moduleName, ownerName, typeParams, analysis);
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

    private static BoundType? Bind(
        TypeReferenceSyntax type,
        string moduleName,
        string ownerName,
        IReadOnlyList<string> typeParams,
        ModuleAnalysis analysis)
    {
        if (type.Name is not { Length: > 0 } name) return null;
        if (type.TypeArgs.Count == 0 && typeParams.Contains(name, StringComparer.Ordinal))
            return BoundType.Made(name, new BoundTypeIdentity.TypeParameter(moduleName, ownerName, name), [], type.Location);
        var head = analysis.BindType(WrittenType.Simple(name, type.Location));
        if (head is null) return null;
        if (type.TypeArgs.Count == 0) return head;
        var args = new List<BoundType>(type.TypeArgs.Count);
        foreach (var arg in type.TypeArgs)
        {
            var boundArg = Bind(arg, moduleName, ownerName, typeParams, analysis);
            if (boundArg is null) return null;
            args.Add(boundArg);
        }
        return BoundType.Made(name, head.Identity, args, type.Location);
    }

    private static Unsupported? UnsupportedArg(
        TypeReferenceSyntax arg,
        BoundType bound,
        ModuleAnalysis analysis)
    {
        if (bound.Identity is BoundTypeIdentity.TypeParameter)
            return null;
        var argName = arg.Name ?? "";
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
            return ParserSurface.HasScalarParser(argName) ? null
                : argName is "List" or "Set" or "Map" or MapEntry.TypeName or "Option" ? new(arg.Format(), "is a container, " + NotComposable)
                : new(arg.Format(), "is a built-in type, which has no boundary parser");
        if (ParserSurface.ParserDeclarationOf(bound, analysis) is { } parserDeclaration)
        {
            if (parserDeclaration.Arity == 0 || arg.TypeArgs.Count == 0) return null;
            if (arg.TypeArgs.Count != parserDeclaration.Arity) return null;
            for (var i = 0; i < arg.TypeArgs.Count; i++)
                if (UnsupportedArg(arg.TypeArgs[i], bound.TypeArguments[i], analysis) is { } unsupported)
                    return unsupported;
            return null;
        }
        return analysis.DeclarationOf(bound)?.Kind switch
        {
            TypeDeclarationKind.Trait => new Unsupported(arg.Format(), "is a trait, which has no boundary parser"),
            _ => new Unsupported(arg.Format(), NoParser),
        };
    }

    private static Unsupported? FindUnsupported(
        WrittenType type,
        ModuleAnalysis analysis)
    {
        if (string.IsNullOrEmpty(type.Head)) return null;
        var bound = analysis.BindType(type);
        if (bound is null) return null;
        if (bound.Identity is BoundTypeIdentity.TypeParameter) return null;
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
        {
            switch (type.Head)
            {
                case "List" or "Set" when type.Arguments.Count == 1:
                case "Option" when type.Arguments.Count == 1:
                    return FindUnsupported(type.Arguments[0], analysis);
                case "Map" or MapEntry.TypeName when type.Arguments.Count == 2:
                    return FindUnsupported(type.Arguments[0], analysis)
                        ?? FindUnsupported(type.Arguments[1], analysis);
            }
            return null;
        }

        if (ParserSurface.ParserDeclarationOf(bound, analysis) is { } declaration)
        {
            if (declaration.Arity == 0 || type.Arguments.Count == 0) return null;
            // A wrong argument count is TRULIC2019's; no parser claim is made.
            if (type.Arguments.Count != declaration.Arity) return null;
            for (var i = 0; i < type.Arguments.Count; i++)
                if (UnsupportedArg(type.Arguments[i], bound.TypeArguments[i], analysis) is { } unsupported)
                    return unsupported;
        }
        return null;
    }

    private static Unsupported? UnsupportedArg(
        WrittenType arg,
        BoundType bound,
        ModuleAnalysis analysis)
    {
        if (bound.Identity is BoundTypeIdentity.TypeParameter)
            return null;
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
            return ParserSurface.HasScalarParser(arg.Head) ? null
                : arg.Head is "List" or "Set" or "Map" or MapEntry.TypeName or "Option" ? new(arg.Format(), "is a container, " + NotComposable)
                : new(arg.Format(), "is a built-in type, which has no boundary parser");
        if (ParserSurface.ParserDeclarationOf(bound, analysis) is { } parserDeclaration)
        {
            if (parserDeclaration.Arity == 0 || arg.Arguments.Count == 0) return null;
            if (arg.Arguments.Count != parserDeclaration.Arity) return null;
            for (var i = 0; i < arg.Arguments.Count; i++)
                if (UnsupportedArg(arg.Arguments[i], bound.TypeArguments[i], analysis) is { } unsupported)
                    return unsupported;
            return null;
        }
        return analysis.DeclarationOf(bound)?.Kind switch
        {
            TypeDeclarationKind.Trait => new Unsupported(arg.Format(), "is a trait, which has no boundary parser"),
            _ => new Unsupported(arg.Format(), NoParser),
        };
    }

    private const string NotComposable = "which is not composable as an element parser";

    private const string NoParser = "has no boundary parser";
}
