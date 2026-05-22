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

    /// <summary>
    /// Build a reusable set of union names that are referenced from any
    /// <c>emit</c> statement across <paramref name="modules"/>. Computing
    /// this once and reusing it across per-module <see cref="Emit"/> calls
    /// avoids the O(N²) cost of rebuilding it per module.
    /// </summary>
    public static HashSet<string> BuildEventUnionNames(IReadOnlyList<ModuleDecl> modules)
        => IntentInferrer.InferEventUnionNames(modules);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        HashSet<string>? eventUnionNames = null)
    {
        var (importedFunctionClasses, importAliases) =
            BuildCrossModuleFunctionContext(module, allModules);
        module = UfcsRewriter.RewriteModule(
            module,
            allModules: allModules,
            moduleLookup: moduleLookup,
            importedFunctionClasses: importedFunctionClasses,
            importAliases: importAliases);
        var ns = module.Name;

        // Imported modules become C# namespaces; emit a `using` for each so
        // imported types (and the `<Module>Functions` classes that imported
        // functions resolve through) are visible in this module's files.
        var importNamespaces = module.Imports
            .Select(i => i.ModulePath)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, module.Name, StringComparison.Ordinal))
            .ToList();

        string Wrap(string body) =>
            CommonEmitter.WrapInNamespace(ns, body, importNamespaces);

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
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit traits as interfaces
        foreach (var decl in traits)
        {
            var body = TraitEmitter.Emit(decl);
            yield return ($"I{decl.Name}.g.cs", Wrap(body));
        }

        // Determine which unions are referenced from any `emit` statement
        // (across all visible modules) so they can be marked IDomainEvent.
        // Orchestrators emitting many modules should pre-compute this via
        // BuildEventUnionNames and pass it in to avoid O(N²) rescans.
        var eventNames = eventUnionNames
            ?? IntentInferrer.InferEventUnionNames(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);

        // Emit unions
        foreach (var decl in unions)
        {
            var body = UnionEmitter.EmitUnion(decl, isDomainEvent: eventNames.Contains(decl.Name));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit errors (same structure as unions)
        foreach (var decl in errors)
        {
            var body = UnionEmitter.EmitError(decl);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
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

            yield return ($"{decl.Name}.g.cs", Wrap(sb.ToString()));
        }

        // Emit entities with identity-based equality
        foreach (var decl in entities)
        {
            // Resolve identity fields via the shared analyzer helper (single source of truth)
            var identityFields = EntityIdentityAnalyzer.ResolveForCodeGen(decl);

            var sb = new StringBuilder();
            sb.Append(EntityEmitter.Emit(decl, identityFields, traits, tagLookup));

            // Append transition methods if present
            if (decl.Transitions is not null)
            {
                sb.AppendLine();
                sb.AppendLine($"public static class {decl.Name}Transitions");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(decl));
                sb.AppendLine("}");
            }

            yield return ($"{decl.Name}.g.cs", Wrap(sb.ToString()));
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
            yield return ($"{className}.g.cs", Wrap(sb.ToString()));

            // Emit input binding facade if any functions have typed-alias parameters
            var facadeBody = FacadeEmitter.Emit(functions, types, className);
            if (facadeBody is not null)
                yield return ($"{className}Facade.g.cs", Wrap(facadeBody));
        }

        // Emit projections
        foreach (var decl in projections)
        {
            var body = ProjectionEmitter.Emit(decl);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit tags as attribute classes
        foreach (var decl in tags)
        {
            var body = TagEmitter.Emit(decl);
            yield return ($"{decl.Name}Attribute.g.cs", Wrap(body));
        }
    }

    /// <summary>
    /// Builds the cross-module call-qualification context for <paramref name="module"/>:
    /// a map from each imported function name to the C# static class it is
    /// emitted into (<c><![CDATA[<Module>Functions]]></c>), and the set of
    /// import aliases. Functions declared locally are excluded — a local
    /// declaration shadows an import and needs no qualification. Returns
    /// <c>(null, null)</c> when there is nothing to qualify so the rewriter
    /// can skip the work entirely.
    /// </summary>
    private static (IReadOnlyDictionary<string, string>?, HashSet<string>?)
        BuildCrossModuleFunctionContext(ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules)
    {
        if (allModules is null || module.Imports.Count == 0)
            return (null, null);

        var moduleByName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in allModules)
            if (!moduleByName.ContainsKey(m.Name))
                moduleByName[m.Name] = m;

        var localFunctions = new HashSet<string>(
            module.Declarations.OfType<FunctionDecl>().Select(f => f.Name),
            StringComparer.Ordinal);

        var importedFunctionClasses = new Dictionary<string, string>(StringComparer.Ordinal);
        var importAliases = new HashSet<string>(StringComparer.Ordinal);

        foreach (var import in module.Imports)
        {
            if (import.Alias is not null)
                importAliases.Add(import.Alias);

            if (!moduleByName.TryGetValue(import.ModulePath, out var source))
                continue;

            var functionsClass = import.ModulePath.Split('.')[^1] + "Functions";

            // An import with an explicit `{ ... }` list only brings in the
            // listed names; an empty list imports everything.
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;

            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (localFunctions.Contains(fn.Name))
                    continue;
                if (selected is not null && !selected.Contains(fn.Name))
                    continue;
                importedFunctionClasses[fn.Name] = functionsClass;
            }
        }

        return (
            importedFunctionClasses.Count > 0 ? importedFunctionClasses : null,
            importAliases.Count > 0 ? importAliases : null);
    }
}
