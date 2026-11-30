using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Flags field types, alias base types and a union's type cases whose
/// accumulating boundary parser cannot be generated: a
/// type that is a generic instantiation of a declaration whose
/// type argument is not composable as an element parser — a container
/// (<c>List</c>/<c>Map</c>/<c>Option</c>), a type parameter, a trait, an
/// error, or a declaration over one of them (e.g.
/// <c>Page&lt;List&lt;Order&gt;&gt;</c>). A field may pass its own declaration's
/// type parameter on (<c>Kids: List&lt;Tree&lt;T&gt;&gt;</c>): the declaration's
/// parser takes that parameter's element parser, so the field's parser
/// composes it. A type case and an alias base are not fields, and keep the
/// refusal. The message names the innermost such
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
                : FindUnsupported(field.Type, analysis.Value, parameters: true);
            if (offending is not null)
                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                    DiagnosticCodes.BoundaryParserUnsupportedType,
                    $"Field '{field.Name}' has type '{Render(field.Type)}', whose boundary parser cannot be generated: " +
                    offending.Explanation,
                    DiagnosticSeverity.Error,
                    field.Location)));
        }
    }

    /// <summary>Whether a boundary parser can be generated for a value of
    /// <paramref name="type"/>, the question this analyzer asks of a field.
    /// A converter that reads through the parser asks it too.</summary>
    internal static bool HasBoundaryParser(TypeRef type, ModuleAnalysis analysis) =>
        FindUnsupported(type, analysis, parameters: true) is null;

    /// <summary>The innermost generic type argument that has no element
    /// parser, and the reason for its kind.</summary>
    private sealed record Unsupported(TypeRef Argument, string Reason)
    {
        public string Explanation => $"the generic type argument '{Render(Argument)}' {Reason}.";
    }

    private static Unsupported? FindUnsupported(TypeRef type, System.Lazy<ModuleAnalysis> analysis) =>
        string.IsNullOrEmpty(type.Name) ? null : FindUnsupported(type, analysis.Value);

    /// <summary>
    /// Returns the innermost offending generic type argument if <paramref name="type"/>'s
    /// boundary parser cannot be generated, else null. Recurses through
    /// container element types (which are parsed structurally) and mirrors
    /// <c>ParserEmitter.TryBuildElementParsers</c> at a generic instantiation.
    /// With <paramref name="parameters"/>, a type parameter composes as an
    /// argument: the parser of the declaration that declares it takes its
    /// element parser.
    /// </summary>
    private static Unsupported? FindUnsupported(
        TypeRef type,
        ModuleAnalysis analysis,
        bool parameters = false)
    {
        // Recovered syntax can carry an empty type name, which cannot identify
        // an unsupported type.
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
                    return FindUnsupported(type.TypeArgs[0], analysis, parameters);
                case "Map" when type.TypeArgs.Count == 2:
                    return FindUnsupported(type.TypeArgs[0], analysis, parameters)
                        ?? FindUnsupported(type.TypeArgs[1], analysis, parameters);
            }
            return null;
        }

        if (CodeGen.ParserEmitter.ParserDeclarationOf(bound, analysis) is { } declaration)
        {
            if (declaration.Arity == 0 || type.TypeArgs.Count == 0) return null;
            // A wrong argument count is TRULIC2019's; no parser claim is made.
            if (type.TypeArgs.Count != declaration.Arity) return null;
            for (var i = 0; i < type.TypeArgs.Count; i++)
                if (UnsupportedArg(type.TypeArgs[i], bound.TypeArguments[i], analysis, parameters) is { } unsupported)
                    return unsupported;
        }
        return null;
    }

    /// <summary>
    /// A type argument is composable as an element parser iff it is a scalar
    /// the generated parser reads, or a declared (recursively composable)
    /// named type — never a container, a trait or an error, and a type
    /// parameter only with <paramref name="parameters"/>.
    /// Returns null when it composes, else the innermost argument that does
    /// not, with its reason.
    /// </summary>
    private static Unsupported? UnsupportedArg(
        TypeRef arg,
        BoundType bound,
        ModuleAnalysis analysis,
        bool parameters)
    {
        if (bound.Identity is BoundTypeIdentity.TypeParameter)
            return parameters ? null : new(arg, "is a type parameter, " + NotComposable);
        if (bound.Identity is BoundTypeIdentity.BuiltIn)
            return CodeGen.ParserEmitter.HasScalarParser(arg.Name) ? null
                : arg.Name is "List" or "Map" or "Option" ? new(arg, "is a container, " + NotComposable)
                : new(arg, "is a built-in type, which has no boundary parser");
        if (CodeGen.ParserEmitter.ParserDeclarationOf(bound, analysis) is { } parserDeclaration)
        {
            if (parserDeclaration.Arity == 0 || arg.TypeArgs.Count == 0) return null;
            if (arg.TypeArgs.Count != parserDeclaration.Arity) return null;
            for (var i = 0; i < arg.TypeArgs.Count; i++)
                if (UnsupportedArg(arg.TypeArgs[i], bound.TypeArguments[i], analysis, parameters) is { } unsupported)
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
