using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>Entry that binds a name to its declaration and originating module.</summary>
public record SymbolEntry(string Name, AstNode Declaration, string ModuleName);

/// <summary>
/// Stores all declared types and functions for a module, including imports.
/// Built-in types are pre-registered.
/// </summary>
public sealed class SymbolTable
{
    private static readonly HashSet<string> BuiltInTypeNames = new()
    {
        "Integer", "Decimal", "String", "Boolean", "Byte",
        "Date", "Time", "DateTime", "Uuid", "Duration",
        "Money", "Quantity", "Sku", "Email", "Bytes",
        "Weight", "Length", "Volume"
    };

    /// <summary>Error types recognised only in rejects clauses, not as general types.</summary>
    private static readonly HashSet<string> BuiltInErrorNames = new()
    {
        "DivisionError"
    };

    // Generic container types recognised without explicit declaration.
    private static readonly HashSet<string> BuiltInGenericNames = new()
    {
        "List", "Map", "Option", "Result"
    };

    private readonly Dictionary<string, SymbolEntry> _types = new();
    private readonly Dictionary<string, SymbolEntry> _functions = new();
    private readonly List<Diagnostic> _diagnostics = new();

    public string ModuleName { get; }
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public SymbolTable(string moduleName)
    {
        ModuleName = moduleName;
    }

    /// <summary>Register all top-level declarations from a parsed module.</summary>
    public void Register(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl s:
                    RegisterType(s.Name, s, module.Name);
                    break;
                case UnionDecl u:
                    RegisterType(u.Name, u, module.Name);
                    break;
                case ErrorDecl e:
                    RegisterType(e.Name, e, module.Name);
                    break;
                case TraitDecl t:
                    RegisterType(t.Name, t, module.Name);
                    break;
                case TypeAliasDecl a:
                    RegisterType(a.Name, a, module.Name);
                    break;
                case TagDecl tag:
                    RegisterType(tag.Name, tag, module.Name);
                    break;
                case FunctionDecl f:
                    RegisterFunction(f.Name, f, module.Name);
                    break;
                case ProjectionDecl p:
                    RegisterFunction(p.Name, p, module.Name);
                    break;
            }
        }
    }

    /// <summary>Add types imported from another module's symbol table.</summary>
    public void AddImportedTypes(string alias, IReadOnlyList<string> typeNames, SymbolTable sourceModule)
    {
        // Empty type list means import all types declared by the source module itself
        var names = typeNames.Count > 0
            ? typeNames
            : sourceModule.AllTypes
                .Where(e => e.ModuleName == sourceModule.ModuleName)
                .Select(e => e.Name)
                .Distinct()
                .ToList();

        foreach (var name in names)
        {
            var resolved = sourceModule.ResolveType(name);
            if (resolved is null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnresolvedImport,
                    $"Type '{name}' not found in module '{sourceModule.ModuleName}'",
                    DiagnosticSeverity.Error,
                    new SourceLocation(0, 0)));
                continue;
            }

            if (_types.ContainsKey(name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Imported type '{name}' conflicts with an existing declaration",
                    DiagnosticSeverity.Error,
                    new SourceLocation(0, 0)));
                continue;
            }

            _types[name] = resolved;

            // Register alias-qualified name for disambiguation (e.g., Shared.Money)
            var qualifiedName = $"{alias}.{name}";
            if (_types.ContainsKey(qualifiedName))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Imported type with qualified name '{qualifiedName}' conflicts with an existing declaration",
                    DiagnosticSeverity.Error,
                    new SourceLocation(0, 0)));
            }
            else
            {
                _types[qualifiedName] = resolved;
            }
        }
    }

    /// <summary>Add functions imported from another module's symbol table.</summary>
    public void AddImportedFunctions(string alias, IReadOnlyList<string> functionNames, SymbolTable sourceModule)
    {
        // Empty function list means import all functions declared by the source module itself
        var names = functionNames.Count > 0
            ? functionNames
            : sourceModule.AllFunctions
                .Where(e => e.ModuleName == sourceModule.ModuleName)
                .Select(e => e.Name)
                .Distinct()
                .ToList();

        foreach (var name in names)
        {
            var resolved = sourceModule.ResolveFunction(name);
            if (resolved is null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnresolvedImport,
                    $"Function '{name}' not found in module '{sourceModule.ModuleName}'",
                    DiagnosticSeverity.Error,
                    new SourceLocation(0, 0)));
                continue;
            }

            if (_functions.ContainsKey(name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Imported function '{name}' conflicts with an existing declaration",
                    DiagnosticSeverity.Error,
                    new SourceLocation(0, 0)));
                continue;
            }

            _functions[name] = resolved;

            // Register alias-qualified name for disambiguation (e.g., Shared.FormatDate)
            var qualifiedName = $"{alias}.{name}";
            if (_functions.ContainsKey(qualifiedName))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Imported function with qualified name '{qualifiedName}' conflicts with an existing declaration",
                    DiagnosticSeverity.Error,
                    new SourceLocation(0, 0)));
            }
            else
            {
                _functions[qualifiedName] = resolved;
            }
        }
    }

    /// <summary>Resolve a type name. Returns null when not found.
    /// Set <paramref name="includeErrorTypes"/> to true when resolving in a rejects context.</summary>
    public SymbolEntry? ResolveType(string name, bool includeErrorTypes = false)
    {
        if (_types.TryGetValue(name, out var entry))
            return entry;

        if (BuiltInTypeNames.Contains(name) || BuiltInGenericNames.Contains(name))
            return new SymbolEntry(name, new BuiltInMarker(name), "builtin");

        if (includeErrorTypes && BuiltInErrorNames.Contains(name))
            return new SymbolEntry(name, new BuiltInMarker(name), "builtin");

        return null;
    }

    /// <summary>Resolve a function name. Returns null when not found.</summary>
    public SymbolEntry? ResolveFunction(string name)
    {
        return _functions.TryGetValue(name, out var entry) ? entry : null;
    }

    /// <summary>All registered type entries.</summary>
    public IEnumerable<SymbolEntry> AllTypes => _types.Values;

    /// <summary>All registered function entries.</summary>
    public IEnumerable<SymbolEntry> AllFunctions => _functions.Values;

    // -----------------------------------------------------------------------

    private void RegisterType(string name, AstNode decl, string moduleName)
    {
        if (_types.ContainsKey(name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"Duplicate type declaration '{name}'",
                DiagnosticSeverity.Error,
                decl.Location));
            return;
        }

        _types[name] = new SymbolEntry(name, decl, moduleName);
    }

    private void RegisterFunction(string name, AstNode decl, string moduleName)
    {
        if (_functions.ContainsKey(name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"Duplicate function declaration '{name}'",
                DiagnosticSeverity.Error,
                decl.Location));
            return;
        }

        _functions[name] = new SymbolEntry(name, decl, moduleName);
    }
}

/// <summary>Marker node for built-in types (not user-declared).</summary>
public record BuiltInMarker(string TypeName) : AstNode(new SourceLocation(0, 0));
