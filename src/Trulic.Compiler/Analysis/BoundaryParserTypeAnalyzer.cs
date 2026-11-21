using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Flags field types, alias base types and a union's type cases whose
/// accumulating boundary parser cannot be generated: a
/// type that is a generic instantiation of a user shape/entity/union whose
/// type argument is not composable as an element parser — a container
/// (<c>List</c>/<c>Map</c>/<c>Option</c>), a type parameter, a trait, an
/// error, or a declaration over one of them (e.g.
/// <c>Page&lt;List&lt;Order&gt;&gt;</c>). The message names the innermost such
/// argument and its kind. The generated parser
/// composes one element parser per type argument (see
/// <c>ParserEmitter.TryBuildElementParsers</c>) and can only do so for scalars
/// and other named parseable types; without this analyzer the emitter falls back
/// to a raw C# <c>#error</c> that surfaces as an opaque host-compile failure.
/// Reported here as <c>TRULIC2052</c>, it fails the Trulic build with a precise
/// location instead.
/// </summary>
public static class BoundaryParserTypeAnalyzer
{
    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules) =>
        Analyze(modules, ModuleAnalysis.Build);

    internal static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ModuleDecl> modules,
        System.Func<ModuleDecl, IReadOnlyList<ModuleDecl>, ModuleAnalysis> buildAnalysis)
    {
        var noTypeParams = new HashSet<string>(System.StringComparer.Ordinal);
        var diagnostics = new List<ModuleDiagnostic>();
        foreach (var module in modules)
        {
            RequireModule(module);
            var analysis = new System.Lazy<ModuleAnalysis>(() => buildAnalysis(module, modules), false);
            foreach (var decl in module.Declarations)
                switch (decl)
                {
                    case ShapeDecl s: CheckFields(module.Name, s.Fields, Set(s.TypeParams), analysis, diagnostics); break;
                    case EntityDecl e: CheckFields(module.Name, e.Fields, Set(e.TypeParams), analysis, diagnostics); break;
                    case UnionDecl u:
                        var tps = Set(u.TypeParams);
                        foreach (var variant in u.Variants)
                            CheckFields(module.Name, variant.Fields, tps, analysis, diagnostics);
                        foreach (var typeCase in u.TypeCases)
                            if (FindUnsupported(typeCase, tps, analysis) is { } offendingCase)
                                diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                                    DiagnosticCodes.BoundaryParserUnsupportedType,
                                    $"Case '{Render(typeCase)}' of union '{u.Name}' has a type whose boundary parser cannot be generated: " +
                                    offendingCase.Explanation,
                                    DiagnosticSeverity.Error,
                                    typeCase.Location)));
                        break;
                    case TypeAliasDecl a:
                        var bad = FindUnsupported(a.BaseType, noTypeParams, analysis);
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

    private static HashSet<string> Set(IReadOnlyList<string> typeParams) =>
        new(typeParams, System.StringComparer.Ordinal);

    private static void CheckFields(
        string moduleName, IReadOnlyList<FieldDecl> fields, HashSet<string> typeParams,
        System.Lazy<ModuleAnalysis> analysis, List<ModuleDiagnostic> diagnostics)
    {
        foreach (var field in fields)
        {
            var offending = FindUnsupported(field.Type, typeParams, analysis);
            if (offending is not null)
                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                    DiagnosticCodes.BoundaryParserUnsupportedType,
                    $"Field '{field.Name}' has type '{Render(field.Type)}', whose boundary parser cannot be generated: " +
                    offending.Explanation,
                    DiagnosticSeverity.Error,
                    field.Location)));
        }
    }

    /// <summary>The innermost generic type argument that has no element
    /// parser, and the reason for its kind.</summary>
    private sealed record Unsupported(TypeRef Argument, string Reason)
    {
        public string Explanation => $"the generic type argument '{Render(Argument)}' {Reason}.";
    }

    /// <summary>
    /// Returns the innermost offending generic type argument if <paramref name="type"/>'s
    /// boundary parser cannot be generated, else null. Recurses through
    /// container element types (which are parsed structurally) and mirrors
    /// <c>ParserEmitter.TryBuildElementParsers</c> at a generic instantiation.
    /// </summary>
    private static Unsupported? FindUnsupported(
        TypeRef type,
        HashSet<string> typeParams,
        System.Lazy<ModuleAnalysis> analysis)
    {
        // A malformed declaration can carry a type whose name is null or empty —
        // the parser recovers rather than dropping it, and this analyzer runs
        // over every module, including ones already holding parse errors. It
        // names no type, so it cannot name an UNSUPPORTED one. The guard is
        // load-bearing on the NULL side: `arity` below is a Dictionary, which
        // THROWS on a null key rather than missing.
        if (string.IsNullOrEmpty(type.Name)) return null;
        if (typeParams.Contains(type.Name)) return null;
        var bound = analysis.Value.BindType(type);
        if (bound is null) return null;
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
        {
            switch (type.Name)
            {
                case "List" when type.TypeArgs.Count == 1:
                case "Option" when type.TypeArgs.Count == 1:
                    return FindUnsupported(type.TypeArgs[0], typeParams, analysis);
                case "Map" when type.TypeArgs.Count == 2:
                    return FindUnsupported(type.TypeArgs[0], typeParams, analysis)
                        ?? FindUnsupported(type.TypeArgs[1], typeParams, analysis);
            }
            return null;
        }

        var declaration = analysis.Value.DeclarationOf(bound);
        if (declaration?.Declaration is TypeAliasDecl or ShapeDecl or EntityDecl or UnionDecl or EnumDecl)
        {
            if (declaration.Arity == 0 || type.TypeArgs.Count == 0) return null;
            foreach (var arg in type.TypeArgs)
                if (UnsupportedArg(arg, typeParams, analysis.Value) is { } unsupported)
                    return unsupported;
        }
        return null;
    }

    /// <summary>
    /// A type argument is composable as an element parser iff it is a scalar
    /// the generated parser reads, or a declared (recursively composable)
    /// named type — never a container, a type parameter, a trait or an error.
    /// Returns null when it composes, else the innermost argument that does
    /// not, with its reason.
    /// </summary>
    private static Unsupported? UnsupportedArg(
        TypeRef arg,
        HashSet<string> typeParams,
        ModuleAnalysis analysis)
    {
        // Same as above, and separately: a type ARGUMENT carries its own name,
        // so the caller's guard says nothing about it.
        if (string.IsNullOrEmpty(arg.Name)) return new(arg, NoParser);
        if (typeParams.Contains(arg.Name)) return new(arg, "is a type parameter, " + NotComposable);
        // An argument that binds to nothing is the binder's error; it makes
        // no claim about a parser.
        var bound = analysis.BindType(arg);
        if (bound is null) return null;
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
            return CodeGen.ParserEmitter.HasScalarParser(arg.Name) ? null
                : arg.Name is "List" or "Map" or "Option" ? new(arg, "is a container, " + NotComposable)
                : new(arg, "is a built-in type, which has no boundary parser");
        var declaration = analysis.DeclarationOf(bound);
        switch (declaration?.Declaration)
        {
            case TypeAliasDecl or ShapeDecl or EntityDecl or UnionDecl or EnumDecl:
                if (declaration.Arity == 0 || arg.TypeArgs.Count == 0) return null;
                foreach (var inner in arg.TypeArgs)
                    if (UnsupportedArg(inner, typeParams, analysis) is { } unsupported)
                        return unsupported;
                return null;
            case TraitDecl:
                return new(arg, "is a trait, which has no boundary parser");
            case ErrorDecl:
                return new(arg, "is an error, which has no boundary parser");
            default:
                return new(arg, NoParser);
        }
    }

    private const string NotComposable = "which is not composable as an element parser";

    private const string NoParser = "has no boundary parser";

    private static string Render(TypeRef type) =>
        type.TypeArgs.Count == 0 ? type.Name : $"{type.Name}<{string.Join(", ", type.TypeArgs.Select(Render))}>";
}
