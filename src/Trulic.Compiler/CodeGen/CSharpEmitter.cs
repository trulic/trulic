using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Main orchestrator for C# code generation from a Trulic module AST.
/// Dispatches to sub-emitters for each declaration type and produces
/// named source files wrapped in the module namespace.
/// </summary>
public static class CSharpEmitter
{
    /// <summary>
    /// Generates C# source files from a parsed Trulic module.
    /// Returns (HintName, SourceText) pairs suitable for source generation or file output.
    /// </summary>
    /// <summary>
    /// Build a reusable module-name lookup that orchestrators can pass to
    /// <see cref="Emit"/> via <c>moduleLookup</c>. Computing this once and
    /// reusing it across per-module Emit calls avoids the O(N²) cost of
    /// rebuilding the lookup on every invocation.
    /// </summary>
    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
        => UfcsRewriter.BuildModuleLookup(modules);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null)
    {
        module = UfcsRewriter.RewriteModule(module, allModules: allModules, moduleLookup: moduleLookup);
        var ns = module.Name.Replace(".", ".");

        // Collect all declarations by type
        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
        // Collect traits from all visible modules so imported traits resolve for alias emission
        var traitSource = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var traits = traitSource.SelectMany(m => m.Declarations.OfType<TraitDecl>()).ToList();
        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        var entities = module.Declarations.OfType<EntityDecl>().ToList();
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var projections = module.Declarations.OfType<ProjectionDecl>().ToList();
        var tags = module.Declarations.OfType<TagDecl>().ToList();

        // Emit type aliases
        foreach (var decl in types)
        {
            var body = TypeEmitter.Emit(decl);
            yield return ($"{decl.Name}.g.cs", CommonEmitter.WrapInNamespace(ns, body));
        }

        // Emit traits as interfaces
        foreach (var decl in traits)
        {
            var body = TraitEmitter.Emit(decl);
            yield return ($"I{decl.Name}.g.cs", CommonEmitter.WrapInNamespace(ns, body));
        }

        // Emit unions
        foreach (var decl in unions)
        {
            var body = UnionEmitter.EmitUnion(decl);
            yield return ($"{decl.Name}.g.cs", CommonEmitter.WrapInNamespace(ns, body));
        }

        // Emit errors (same structure as unions)
        foreach (var decl in errors)
        {
            var body = UnionEmitter.EmitError(decl);
            yield return ($"{decl.Name}.g.cs", CommonEmitter.WrapInNamespace(ns, body));
        }

        // Emit shapes
        // Build a tag lookup from all visible modules (first declaration wins for duplicate names)
        var tagLookup = (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
            .SelectMany(m => m.Declarations.OfType<TagDecl>())
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var decl in shapes)
        {
            var sb = new StringBuilder();
            sb.Append(ShapeEmitter.Emit(decl, traits, tagLookup));

            // Append transition methods if present
            if (decl.Transitions is not null)
            {
                sb.AppendLine();
                sb.AppendLine($"public static class {decl.Name}Transitions");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(decl));
                sb.AppendLine("}");
            }

            yield return ($"{decl.Name}.g.cs", CommonEmitter.WrapInNamespace(ns, sb.ToString()));
        }

        // Emit entities with identity-based equality
        foreach (var decl in entities)
        {
            // Resolve identity fields (use convention if no explicit clause)
            var identityFields = ResolveEntityIdentity(decl);

            var sb = new StringBuilder();
            sb.Append(EntityEmitter.Emit(decl, identityFields, traits));

            // Append transition methods if present
            if (decl.Transitions is not null)
            {
                sb.AppendLine();
                sb.AppendLine($"public static class {decl.Name}Transitions");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(decl));
                sb.AppendLine("}");
            }

            yield return ($"{decl.Name}.g.cs", CommonEmitter.WrapInNamespace(ns, sb.ToString()));
        }

        // Emit functions as a static class per module
        if (functions.Count > 0)
        {
            // Build a map of function name → rejection type for auto-propagation codegen
            var allFunctions = allModules is not null
                ? allModules.SelectMany(m => m.Declarations.OfType<FunctionDecl>())
                : functions;
            var rejectingFunctions = new Dictionary<string, string>();
            foreach (var f in allFunctions)
                if (f.Rejects is not null && !rejectingFunctions.ContainsKey(f.Name))
                    rejectingFunctions[f.Name] = CommonEmitter.ResolveType(f.Rejects);

            // Infer emit types from function bodies and transitive calls
            var inferredEmits = IntentInferrer.InferEmits(module, allModules);

            var sb = new StringBuilder();
            var className = module.Name.Split('.').Last() + "Functions";
            sb.AppendLine($"public static class {className}");
            sb.AppendLine("{");
            foreach (var decl in functions)
            {
                sb.Append(FunctionEmitter.Emit(decl, rejectingFunctions, inferredEmits));
                sb.AppendLine();
            }
            sb.AppendLine("}");
            yield return ($"{className}.g.cs", CommonEmitter.WrapInNamespace(ns, sb.ToString()));

            // Emit input binding facade if any functions have typed-alias parameters
            var facadeBody = FacadeEmitter.Emit(functions, types, className);
            if (facadeBody is not null)
                yield return ($"{className}Facade.g.cs", CommonEmitter.WrapInNamespace(ns, facadeBody));
        }

        // Emit projections
        foreach (var decl in projections)
        {
            var body = ProjectionEmitter.Emit(decl);
            yield return ($"{decl.Name}.g.cs", CommonEmitter.WrapInNamespace(ns, body));
        }

        // Emit tags as attribute classes
        foreach (var decl in tags)
        {
            var body = TagEmitter.Emit(decl);
            yield return ($"{decl.Name}Attribute.g.cs", CommonEmitter.WrapInNamespace(ns, body));
        }
    }

    /// <summary>
    /// Resolve identity fields for an entity for code generation purposes.
    /// Falls back to convention if no explicit clause; returns the field name(s) or an empty list
    /// if resolution fails (semantic analysis will have already reported the error).
    /// </summary>
    private static IReadOnlyList<string> ResolveEntityIdentity(EntityDecl decl)
    {
        if (decl.ExplicitIdentityFields is not null)
            return decl.ExplicitIdentityFields;

        var entityBase = decl.Name.Contains('<')
            ? decl.Name[..decl.Name.IndexOf('<')]
            : decl.Name;

        var candidates = decl.Fields
            .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                     || string.Equals(f.Name, entityBase + "Id", StringComparison.Ordinal))
            .Select(f => f.Name)
            .ToList();

        return candidates.Count == 1 ? candidates : Array.Empty<string>();
    }
}
