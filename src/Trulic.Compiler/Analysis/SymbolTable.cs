using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public sealed record SymbolEntry(string Name, DeclarationSyntax? Syntax, string ModuleName, bool IsBuiltIn = false)
{
    /// <summary>The canonical syntax node of the declaration, or null for a built-in type.</summary>
    public SyntaxNode? Declaration => Syntax?.Node;

    /// <summary>Where the declaration starts.</summary>
    public SourceLocation Location => Syntax?.Location ?? new SourceLocation(0, 0);

    /// <summary>Whether the declaration is an enum.</summary>
    public bool IsEnum => Syntax is EnumDeclarationSyntax;

    /// <summary>The members of an enum, or the variants of a union or an error; empty for any other declaration.</summary>
    public IEnumerable<string> CaseNames => Syntax switch
    {
        EnumDeclarationSyntax en => en.Members.Select(member => member.Name).OfType<string>(),
        UnionDeclarationSyntax union => union.Variants.Select(variant => variant.Name).OfType<string>(),
        ErrorDeclarationSyntax error => error.Variants.Select(variant => variant.Name).OfType<string>(),
        _ => [],
    };

    /// <summary>Whether <c>Type.member</c> names a case of this declaration: any member of an enum or an error,
    /// a variant of a union, or a rejection that a check of an alias, a shape or an entity names without an owner.</summary>
    public bool ReadsAsCase(string member) => Syntax switch
    {
        EnumDeclarationSyntax or ErrorDeclarationSyntax => true,
        UnionDeclarationSyntax union => union.Variants.Any(v => v.Name == member),
        TypeAliasDeclarationSyntax alias => NamesRejection(alias.Checks, member),
        ShapeDeclarationSyntax shape => NamesRejection(shape.Checks, member),
        EntityDeclarationSyntax entity => NamesRejection(entity.Checks, member),
        _ => false,
    };

    /// <summary>Whether <paramref name="source"/> holds the declaration.</summary>
    public bool IsDeclaredIn(SourceModule source) =>
        Syntax is not null
        && source.HasTree
        && ModuleSyntax.Of(source.Tree) is { } mod
        && mod.Declarations.Any(declaration => declaration.Equals(Syntax));

    /// <summary>The name that mutation results and logic hashes key the declaration by; null for a declaration that has
    /// none, such as a tag or a built-in type.</summary>
    public string? MeasuredName => Syntax switch
    {
        FunctionDeclarationSyntax or ShapeDeclarationSyntax or EntityDeclarationSyntax
            or UnionDeclarationSyntax or EnumDeclarationSyntax or ErrorDeclarationSyntax
            or TraitDeclarationSyntax or TypeAliasDeclarationSyntax or ConstDeclarationSyntax => Syntax.Name,
        _ => null,
    };

    /// <summary>Whether the declaration is a union.</summary>
    public bool IsUnion => Syntax is UnionDeclarationSyntax;

    /// <summary>Whether the declaration is a type alias.</summary>
    public bool IsTypeAlias => Syntax is TypeAliasDeclarationSyntax;

    /// <summary>The cases of a union, its type cases first and then its variants; null for any other declaration.</summary>
    public IReadOnlyList<string>? UnionCaseNames => Syntax is UnionDeclarationSyntax unionSyntax
        ? UnionCases.NamesOf(unionSyntax)
        : null;

    /// <summary>Each rejection that a check of an alias, a shape or an entity names without an owner, in written order,
    /// with the message of its check; null for any other declaration.</summary>
    public IReadOnlyList<(string Variant, string? Message)>? OwnRejections => Syntax switch
    {
        TypeAliasDeclarationSyntax alias => OwnRejectionsOf(alias.Checks),
        ShapeDeclarationSyntax shape => OwnRejectionsOf(shape.Checks),
        EntityDeclarationSyntax entity => OwnRejectionsOf(entity.Checks),
        _ => null,
    };

    private static List<(string Variant, string? Message)> OwnRejectionsOf(IReadOnlyList<CheckClauseSyntax> checks)
    {
        var rejections = new List<(string Variant, string? Message)>();
        foreach (var check in checks)
            if (RejectionForms.ResolveWritten(check.RejectsExpr) is { Owner: null } form)
                rejections.Add((form.Variant, AliasRejectionKinds.MessageOf(check)));
        return rejections;
    }

    private static bool NamesRejection(IReadOnlyList<CheckClauseSyntax> checks, string name) =>
        checks.Any(check => RejectionForms.ResolveWritten(check.RejectsExpr) is { Owner: null } form
            && string.Equals(form.Variant, name, StringComparison.Ordinal));
}

public sealed class SymbolTable
{
    internal static readonly HashSet<string> BuiltInTypeNames = new()
    {
        "Integer", "Decimal", "Rational", "String", "Boolean",
        "Date", "Time", "Instant", "LocalDateTime", "Uuid", "Duration",
        "Bytes", "ExternFault",
        "Locale",
        "Zone",
        // The linguistic order supplied by a contextual host (#932).
        "Collation",
        "DayOfWeek",
        "CalendarDuration"
    };

    private static readonly HashSet<string> BuiltInErrorNames = new()
    {
        "ExternFault",
        "DaylightSavingFault",
        "CalendarShiftFault"
    };

    internal static readonly IReadOnlyDictionary<string, int> BuiltInGenericArities =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["List"] = 1,
            ["Set"] = 1,
            ["Option"] = 1,
            ["Map"] = 2,
            [MapEntry.TypeName] = 2,
            ["Result"] = 2,
        };

    internal static int BuiltInGenericArityOf(string name) =>
        BuiltInGenericArities.TryGetValue(name, out var arity) ? arity : 0;

    private static readonly HashSet<string> BuiltInGenericNames =
        new(BuiltInGenericArities.Keys, StringComparer.Ordinal);

    private readonly Dictionary<string, SymbolEntry> _types = new();

    private readonly Dictionary<string, SymbolEntry> _functions = new();

    private readonly Dictionary<string, SymbolEntry> _privateSpellings = new(StringComparer.Ordinal);
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly HashSet<string> _contestedTypeNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _contestedFunctionNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ParsedModule> _registeredModules =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleSyntax> _registeredSyntaxModules =
        new(StringComparer.Ordinal);

    public string ModuleName { get; }
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    private HashSet<(string Module, string Name)>? _injectedErrors;
    private bool _injectedErrorsShared;

    internal HashSet<(string Module, string Name)> InjectedErrors =>
        _injectedErrors ??= _registeredModules.Count > 0
            ? ExternContracts.InjectedErrors(_registeredModules.Values)
            : ComputeInjectedErrors(_registeredSyntaxModules);

    internal void ShareInjectedErrors(HashSet<(string Module, string Name)> injected)
    {
        _injectedErrors = injected ?? throw new ArgumentNullException(nameof(injected));
        _injectedErrorsShared = true;
    }

    private void ForgetInjectedErrors()
    {
        if (!_injectedErrorsShared) _injectedErrors = null;
    }

    public IReadOnlyCollection<string> ContestedTypeNames => _contestedTypeNames;

    public IReadOnlyCollection<string> ContestedFunctionNames => _contestedFunctionNames;

    public SymbolTable(string moduleName)
    {
        ModuleName = moduleName;
    }

    private SymbolTable(
        string moduleName,
        Dictionary<string, SymbolEntry> types,
        Dictionary<string, SymbolEntry> functions,
        Dictionary<string, SymbolEntry> privateSpellings,
        HashSet<string> contestedTypeNames,
        HashSet<string> contestedFunctionNames,
        Dictionary<string, ParsedModule> registeredModules,
        Dictionary<string, ModuleSyntax> registeredSyntaxModules,
        HashSet<(string Module, string Name)>? injectedErrors,
        bool injectedErrorsShared)
    {
        ModuleName = moduleName;
        _types = types;
        _functions = functions;
        _privateSpellings = privateSpellings;
        _contestedTypeNames = contestedTypeNames;
        _contestedFunctionNames = contestedFunctionNames;
        _registeredModules = registeredModules;
        _registeredSyntaxModules = registeredSyntaxModules;
        _injectedErrors = injectedErrors;
        _injectedErrorsShared = injectedErrorsShared;
    }

    internal SymbolTable CloneWithReplacedSingleFunction(ParsedModule skelModule, FunctionDeclarationSyntax function)
    {
        var functions = new Dictionary<string, SymbolEntry>(_functions.Count, StringComparer.Ordinal);
        foreach (var kv in _functions)
            functions[kv.Key] = kv.Value;
        if (function.Name is { Length: > 0 } name
            && functions.TryGetValue(name, out var existing)
            && string.Equals(existing.ModuleName, skelModule.Name, StringComparison.Ordinal))
        {
            functions[name] = new SymbolEntry(name, function, skelModule.Name);
        }
        var syntaxModule = VariantDomains.TryModuleSyntax(skelModule);
        var registered = new Dictionary<string, ParsedModule>(_registeredModules.Count, StringComparer.Ordinal);
        foreach (var kv in _registeredModules)
            registered[kv.Key] = kv.Value;
        registered[skelModule.Name] = skelModule;
        var registeredSyntax = new Dictionary<string, ModuleSyntax>(_registeredSyntaxModules.Count, StringComparer.Ordinal);
        foreach (var kv in _registeredSyntaxModules)
            registeredSyntax[kv.Key] = kv.Value;
        if (syntaxModule is not null)
            registeredSyntax[skelModule.Name] = syntaxModule;
        else
            registeredSyntax.Remove(skelModule.Name);
        return new SymbolTable(
            ModuleName,
            _types,
            functions,
            _privateSpellings,
            _contestedTypeNames,
            _contestedFunctionNames,
            registered,
            registeredSyntax,
            _injectedErrors,
            _injectedErrorsShared);
    }

    internal SymbolTable CloneWithReplacedModuleFunctions(ParsedModule skelModule)
    {
        var functions = new Dictionary<string, SymbolEntry>(_functions.Count, StringComparer.Ordinal);
        foreach (var kv in _functions)
            functions[kv.Key] = kv.Value;
        var syntaxModule = VariantDomains.TryModuleSyntax(skelModule);
        if (syntaxModule is not null)
        {
            var syntaxDecls = syntaxModule.Declarations;
            for (var i = 0; i < syntaxDecls.Count; i++)
            {
                if (syntaxDecls[i] is (FunctionDeclarationSyntax or ConstDeclarationSyntax) and { Name: { Length: > 0 } name } fn
                    && functions.TryGetValue(name, out var existing)
                    && string.Equals(existing.ModuleName, skelModule.Name, StringComparison.Ordinal))
                {
                    functions[name] = new SymbolEntry(name, fn, skelModule.Name);
                }
            }
        }
        var registered = new Dictionary<string, ParsedModule>(_registeredModules.Count, StringComparer.Ordinal);
        foreach (var kv in _registeredModules)
            registered[kv.Key] = kv.Value;
        registered[skelModule.Name] = skelModule;
        var registeredSyntax = new Dictionary<string, ModuleSyntax>(_registeredSyntaxModules.Count, StringComparer.Ordinal);
        foreach (var kv in _registeredSyntaxModules)
            registeredSyntax[kv.Key] = kv.Value;
        if (syntaxModule is not null)
            registeredSyntax[skelModule.Name] = syntaxModule;
        else
            registeredSyntax.Remove(skelModule.Name);
        return new SymbolTable(
            ModuleName,
            _types,
            functions,
            _privateSpellings,
            _contestedTypeNames,
            _contestedFunctionNames,
            registered,
            registeredSyntax,
            _injectedErrors,
            _injectedErrorsShared);
    }

    /// <summary>The table of <paramref name="module"/>: its own declarations and those it imports from the modules
    /// of <paramref name="lookup"/>.</summary>
    internal static SymbolTable ForModule(
        ModuleSyntax module, IReadOnlyDictionary<string, ModuleSyntax>? lookup, string? resolvedName = null)
    {
        var moduleName = resolvedName ?? module.Name ?? "";
        var table = new SymbolTable(moduleName);
        table.Register(module, moduleName);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (import.ModulePath is not { } path
                    || string.Equals(path, moduleName, StringComparison.Ordinal)
                    || !lookup.TryGetValue(path, out var imported))
                {
                    continue;
                }
                table.RegisterImported(imported, import, path);
            }
        }
        return table;
    }

    /// <summary>The table of <paramref name="module"/>: its own declarations and those it imports from the modules
    /// of <paramref name="lookup"/>.</summary>
    internal static SymbolTable ForModule(
        ParsedModule module, IReadOnlyDictionary<string, ParsedModule>? lookup)
    {
        var table = new SymbolTable(module.Name);
        table.Register(module);
        if (lookup is not null && VariantDomains.TryModuleSyntax(module) is { } syntax)
        {
            foreach (var import in syntax.Imports)
            {
                if (import.ModulePath is not { } path
                    || string.Equals(path, module.Name, StringComparison.Ordinal)
                    || !lookup.TryGetValue(path, out var imported))
                {
                    continue;
                }
                var source = new SymbolTable(imported.Name);
                source.Register(imported);
                table.ImportFrom(source, import);
            }
        }
        return table;
    }

    public void Register(ModuleSyntax module, string? resolvedName = null)
    {
        var moduleName = resolvedName ?? module.Name ?? "";
        _registeredSyntaxModules[moduleName] = module;
        ForgetInjectedErrors();
        foreach (var decl in module.Declarations)
        {
            if (decl.Name is not { Length: > 0 } name)
                continue;
            switch (decl)
            {
                case ShapeDeclarationSyntax:
                case EntityDeclarationSyntax:
                case UnionDeclarationSyntax:
                case EnumDeclarationSyntax:
                case ErrorDeclarationSyntax:
                case TraitDeclarationSyntax:
                case TypeAliasDeclarationSyntax:
                case TagDeclarationSyntax:
                    RegisterType(name, decl, moduleName);
                    break;
                case FunctionDeclarationSyntax:
                case ConstDeclarationSyntax:
                    RegisterFunction(name, decl, moduleName);
                    break;
            }
        }
    }

    public void Register(ParsedModule module)
    {
        _registeredModules[module.Name] = module;
        ForgetInjectedErrors();
        if (VariantDomains.TryModuleSyntax(module) is { } syntaxModule)
            Register(syntaxModule, module.Name);
    }

    public void RegisterImported(ModuleSyntax module, ImportSyntax import, string? resolvedName = null)
    {
        var sourceName = resolvedName ?? module.Name ?? "";
        var source = new SymbolTable(sourceName);
        source.Register(module, sourceName);
        ImportFrom(source, import);
    }

    public void ImportFrom(SymbolTable sourceModule, ImportSyntax import) =>
        ImportFromCore(
            sourceModule,
            ImportBindings.QualifiersOf(import),
            import.TypeList,
            import.Location,
            aliased: import.Alias is not null);

    private void ImportFromCore(
        SymbolTable sourceModule,
        IReadOnlyList<string> qualifiers,
        IReadOnlyList<string> typeList,
        SourceLocation location,
        bool aliased)
    {
        _aliased = aliased;
        foreach (var pair in sourceModule._registeredModules)
            _registeredModules[pair.Key] = pair.Value;
        foreach (var pair in sourceModule._registeredSyntaxModules)
            _registeredSyntaxModules[pair.Key] = pair.Value;
        ForgetInjectedErrors();

        foreach (var entry in sourceModule._types.Values.Concat(sourceModule._functions.Values))
        {
            if (!string.Equals(entry.ModuleName, sourceModule.ModuleName, StringComparison.Ordinal)
                || IsImportable(entry))
                continue;
            if (typeList.Count == 0 || typeList.Contains(entry.Name, StringComparer.Ordinal))
            {
                HidePrivate(entry.Name, entry);
                // A bare case name would have come with its union.
                foreach (var caseName in CaseNamesOf(entry))
                    HidePrivate(caseName, entry);
            }
            foreach (var qualifier in qualifiers)
                HidePrivate($"{qualifier}.{entry.Name}", entry);
        }

        if (typeList.Count == 0)
        {
            AddImportedTypes(qualifiers, [], sourceModule, location);
            AddImportedFunctions(qualifiers, [], sourceModule, location);
            _aliased = false;
            return;
        }

        var typeNames = new List<string>();
        var funcNames = new List<string>();
        foreach (var name in typeList)
        {
            if (sourceModule.ResolveOwnType(name) != null)
                typeNames.Add(name);
            else if (sourceModule.ResolveOwnFunction(name) != null)
                funcNames.Add(name);
            else
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnresolvedImport,
                    $"'{name}' not found in module '{sourceModule.ModuleName}'",
                    DiagnosticSeverity.Error,
                    location));
        }

        if (typeNames.Count > 0)
            AddImportedTypes(qualifiers, typeNames, sourceModule, location);
        if (funcNames.Count > 0)
            AddImportedFunctions(qualifiers, funcNames, sourceModule, location);
        _aliased = false;
    }

    /// <summary>Whether the import being read has an <c>as</c> alias. A declaration of this module then keeps its
    /// bare name, and the alias reaches the imported one of that name (ADR-0070).</summary>
    private bool _aliased;

    private bool KeepsLocal(SymbolEntry existing) =>
        _aliased && string.Equals(existing.ModuleName, ModuleName, StringComparison.Ordinal);

    private void HidePrivate(string spelling, SymbolEntry entry)
    {
        if (!_privateSpellings.ContainsKey(spelling))
            _privateSpellings[spelling] = entry;
    }

    private static IEnumerable<string> CaseNamesOf(SymbolEntry entry) => entry.Syntax switch
    {
        UnionDeclarationSyntax union => union.Variants.Select(v => v.Name).OfType<string>(),
        ErrorDeclarationSyntax error => error.Variants.Select(v => v.Name).OfType<string>(),
        _ => [],
    };

    internal SymbolEntry? PrivateDeclarationSpelled(string? spelling) =>
        spelling is not null && _privateSpellings.TryGetValue(spelling, out var entry) ? entry : null;

    internal static Diagnostic PrivateReference(SymbolEntry entry, SourceLocation location) =>
        PrivateReference(entry.Name, entry.ModuleName, location);

    internal static Diagnostic PrivateReference(string name, string module, SourceLocation location) =>
        new(DiagnosticCodes.PrivateDeclarationImported,
            $"'{name}' is private to module '{module}': another module cannot use it",
            DiagnosticSeverity.Error,
            location)
        {
            Help = $"only '{module}' reaches `{name}`; drop `private` from its declaration to use it here",
        };

    internal static bool IsImportable(SymbolEntry entry) =>
        entry.Syntax is not { } syntax || syntax.Visibility.IsImportable();

    private static Diagnostic PrivateImport(SymbolEntry entry, SourceLocation location) =>
        new(DiagnosticCodes.PrivateDeclarationImported,
            $"'{entry.Name}' is private to module '{entry.ModuleName}': another module cannot import it",
            DiagnosticSeverity.Error,
            location)
        {
            Help = $"remove `{entry.Name}` from the import list, or drop `private` from its declaration in '{entry.ModuleName}'",
        };

    internal ModuleAnalysis BuildModuleAnalysis()
    {
        if (!_registeredModules.TryGetValue(ModuleName, out var module))
            throw new InvalidOperationException(
                $"Module '{ModuleName}' must be registered before expression analysis.");
        return ModuleAnalysis.Build(module, _registeredModules.Values.ToList());
    }

    public void AddImportedTypes(IReadOnlyList<string> qualifiers, IReadOnlyList<string> typeNames, SymbolTable sourceModule, SourceLocation? importLocation = null)
    {
        if (qualifiers is null) throw new ArgumentNullException(nameof(qualifiers));
        var location = importLocation ?? new SourceLocation(0, 0);

        var names = typeNames.Count > 0
            ? typeNames
            : sourceModule.AllTypes
                .Where(e => e.ModuleName == sourceModule.ModuleName && IsImportable(e))
                .Select(e => e.Name)
                .Distinct()
                .ToList();

        foreach (var name in names)
        {
            var resolved = sourceModule.ResolveOwnType(name);
            if (resolved is null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnresolvedImport,
                    $"Type '{name}' not found in module '{sourceModule.ModuleName}'",
                    DiagnosticSeverity.Error,
                    location));
                continue;
            }
            if (!IsImportable(resolved))
            {
                _diagnostics.Add(PrivateImport(resolved, location));
                continue;
            }

            var again = _types.TryGetValue(name, out var existingType) && ReferenceEquals(existingType, resolved);
            if (existingType is null || again)
                _types[name] = resolved;
            else if (KeepsLocal(existingType))
                _aliasOnly.Add(resolved);
            else
            {
                _contestedTypeNames.Add(name);
                foreach (var qualifier in qualifiers)
                    _contestedTypeNames.Add($"{qualifier}.{name}");
                _diagnostics.Add(CollisionDiagnostic(
                    "type", name, existingType.ModuleName, sourceModule.ModuleName, location));
                continue;
            }

            foreach (var qualifier in qualifiers)
            {
                var qualifiedName = $"{qualifier}.{name}";
                if (_types.TryGetValue(qualifiedName, out var existingQualified))
                {
                    if (ReferenceEquals(existingQualified, resolved))
                        continue;
                    _contestedTypeNames.Add(qualifiedName);
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"Imported type with qualified name '{qualifiedName}' conflicts with an existing declaration",
                        DiagnosticSeverity.Error,
                        location));
                }
                else
                {
                    _types[qualifiedName] = resolved;
                }
            }
        }
    }

    public void AddImportedFunctions(IReadOnlyList<string> qualifiers, IReadOnlyList<string> functionNames, SymbolTable sourceModule, SourceLocation? importLocation = null)
    {
        if (qualifiers is null) throw new ArgumentNullException(nameof(qualifiers));
        var location = importLocation ?? new SourceLocation(0, 0);

        var names = functionNames.Count > 0
            ? functionNames
            : sourceModule.AllFunctions
                .Where(e => e.ModuleName == sourceModule.ModuleName && IsImportable(e))
                .Select(e => e.Name)
                .Distinct()
                .ToList();

        foreach (var name in names)
        {
            var resolved = sourceModule.ResolveOwnFunction(name);
            if (resolved is null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnresolvedImport,
                    $"Function '{name}' not found in module '{sourceModule.ModuleName}'",
                    DiagnosticSeverity.Error,
                    location));
                continue;
            }
            if (!IsImportable(resolved))
            {
                _diagnostics.Add(PrivateImport(resolved, location));
                continue;
            }

            var again = _functions.TryGetValue(name, out var existingFunc) && ReferenceEquals(existingFunc, resolved);
            if (existingFunc is null || again)
                _functions[name] = resolved;
            else if (KeepsLocal(existingFunc))
                _aliasOnly.Add(resolved);
            else
            {
                _contestedFunctionNames.Add(name);
                foreach (var qualifier in qualifiers)
                    _contestedFunctionNames.Add($"{qualifier}.{name}");
                _diagnostics.Add(CollisionDiagnostic(
                    resolved.Syntax is ConstDeclarationSyntax ? "constant" : "function",
                    name, existingFunc.ModuleName, sourceModule.ModuleName, location));
                continue;
            }

            // Every qualified spelling of the import (e.g. Shared.FormatDate).
            foreach (var qualifier in qualifiers)
            {
                var qualifiedName = $"{qualifier}.{name}";
                if (_functions.TryGetValue(qualifiedName, out var existingQualified))
                {
                    if (ReferenceEquals(existingQualified, resolved))
                        continue;
                    _contestedFunctionNames.Add(qualifiedName);
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"Imported {(resolved.Syntax is ConstDeclarationSyntax ? "constant" : "function")} with qualified name '{qualifiedName}' conflicts with an existing declaration",
                        DiagnosticSeverity.Error,
                        location));
                }
                else
                {
                    _functions[qualifiedName] = resolved;
                }
            }
        }
    }

    public SymbolEntry? ResolveType(string name, bool includeErrorTypes = false)
    {
        if (string.IsNullOrEmpty(name))
            return null;

        if (_types.TryGetValue(name, out var entry))
            return entry;

        if (IsBuiltInTypeName(name, includeErrorTypes))
            return new SymbolEntry(name, null, "builtin", IsBuiltIn: true);

        return null;
    }

    internal static bool IsBuiltInTypeName(string name, bool includeErrorTypes = false) =>
        BuiltInTypeNames.Contains(name)
        || BuiltInGenericNames.Contains(name)
        || (includeErrorTypes && BuiltInErrorNames.Contains(name));

    internal static bool IsBuiltInErrorTypeName(string name) => BuiltInErrorNames.Contains(name);

    internal static IEnumerable<string> AllBuiltInTypeNames(bool includeErrorTypes = false) =>
        (includeErrorTypes
            ? BuiltInTypeNames.Concat(BuiltInGenericNames).Concat(BuiltInErrorNames)
            : BuiltInTypeNames.Concat(BuiltInGenericNames))
        .Distinct(StringComparer.Ordinal);

    public SymbolEntry? ResolveFunction(string name)
    {
        return _functions.TryGetValue(name, out var entry) ? entry : null;
    }

    public SymbolEntry? ResolveOwnType(string name) =>
        _types.TryGetValue(name, out var entry)
            && string.Equals(entry.ModuleName, ModuleName, StringComparison.Ordinal)
            ? entry
            : null;

    public SymbolEntry? ResolveOwnFunction(string name) =>
        _functions.TryGetValue(name, out var entry)
            && string.Equals(entry.ModuleName, ModuleName, StringComparison.Ordinal)
            ? entry
            : null;

    /// <summary>The types visible by a bare name. A type that only an alias reaches, beside a declaration of this
    /// module of its name, is not among them.</summary>
    public IEnumerable<SymbolEntry> AllTypes =>
        _aliasOnly.Count == 0 ? _types.Values : _types.Values.Where(entry => !_aliasOnly.Contains(entry));

    /// <summary>The functions visible by a bare name; see <see cref="AllTypes"/>.</summary>
    public IEnumerable<SymbolEntry> AllFunctions =>
        _aliasOnly.Count == 0 ? _functions.Values : _functions.Values.Where(entry => !_aliasOnly.Contains(entry));

    /// <summary>The imported declarations that only an alias reaches, because a declaration of this module has
    /// their name.</summary>
    private readonly HashSet<SymbolEntry> _aliasOnly = [];

    public IReadOnlyList<string> TypeNameCandidates(bool includeErrorTypes = false)
    {
        var candidates = new List<string>(_types.Keys);
        candidates.AddRange(AllBuiltInTypeNames(includeErrorTypes));
        return candidates;
    }

    // -----------------------------------------------------------------------

    private Diagnostic CollisionDiagnostic(
        string kind, string name, string existingModule, string incomingModule, SourceLocation location)
    {
        var existingIsForeign = !string.Equals(existingModule, ModuleName, StringComparison.Ordinal);
        var incomingIsForeign = !string.Equals(incomingModule, ModuleName, StringComparison.Ordinal);
        if (existingIsForeign && incomingIsForeign
            && !string.Equals(existingModule, incomingModule, StringComparison.Ordinal))
        {
            return new Diagnostic(
                DiagnosticCodes.CrossImportCollision,
                $"Name '{name}' is imported from both module '{existingModule}' and module " +
                $"'{incomingModule}'. Each visible name must have exactly one source: use a " +
                $"selective import (import {existingModule} {{ … }} / import {incomingModule} {{ … }}) " +
                "to bring in only the names you need, or rename the declaration at its source.",
                DiagnosticSeverity.Error,
                location);
        }

        return new Diagnostic(
            DiagnosticCodes.DuplicateDeclaration,
            $"Imported {kind} '{name}' conflicts with an existing declaration",
            DiagnosticSeverity.Error,
            location);
    }

    private void RegisterType(string name, DeclarationSyntax syntax, string moduleName)
    {
        var location = syntax.Location;
        if (IsBuiltInTypeName(name, includeErrorTypes: true))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"Type declaration '{name}' conflicts with the built-in type '{name}'; "
                    + "built-in type names are reserved",
                DiagnosticSeverity.Error,
                location));
        }

        if (_types.ContainsKey(name))
        {
            _contestedTypeNames.Add(name);
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"Duplicate type declaration '{name}'",
                DiagnosticSeverity.Error,
                location));
            return;
        }

        _types[name] = new SymbolEntry(name, syntax, moduleName);
    }

    private void RegisterFunction(string name, DeclarationSyntax syntax, string moduleName)
    {
        var location = syntax.Location;
        if (_functions.ContainsKey(name))
        {
            _contestedFunctionNames.Add(name);
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                syntax is ConstDeclarationSyntax || _functions[name].Syntax is ConstDeclarationSyntax
                    ? $"Duplicate declaration '{name}': a constant and a function share one namespace"
                    : $"Duplicate function declaration '{name}'",
                DiagnosticSeverity.Error,
                location));
            return;
        }

        _functions[name] = new SymbolEntry(name, syntax, moduleName);
    }

    private static HashSet<(string Module, string Name)> ComputeInjectedErrors(
        Dictionary<string, ModuleSyntax> modules)
    {
        var injected = new HashSet<(string, string)>();
        foreach (var pair in modules)
        {
            var externModuleName = pair.Key;
            var externModule = pair.Value;
            foreach (var func in externModule.Declarations.OfType<FunctionDeclarationSyntax>())
            {
                if (func.FunctionKind != FunctionKind.Extern
                    || func.ReturnType is not { Name: "Result", TypeArgs: { Count: 2 } args }
                    || args[1].Name is not { Length: > 0 } spelling)
                {
                    continue;
                }

                var split = spelling.LastIndexOf('.');
                var name = split < 0 ? spelling : spelling.Substring(split + 1);
                var qualifier = split < 0 ? null : spelling.Substring(0, split);
                static bool DeclaresError(ModuleSyntax module, string errorName) =>
                    module.Declarations.Any(d => d is ErrorDeclarationSyntax e
                        && string.Equals(e.Name, errorName, StringComparison.Ordinal));

                if (qualifier is null && DeclaresError(externModule, name))
                {
                    injected.Add((externModuleName, name));
                    continue;
                }
                foreach (var import in externModule.Imports)
                {
                    if (import.ModulePath is not { } path)
                        continue;
                    if (qualifier is null
                        ? import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)
                        : !ImportBindings.QualifiersOf(import).Contains(qualifier, StringComparer.Ordinal))
                    {
                        continue;
                    }
                    if (modules.TryGetValue(path, out var source) && DeclaresError(source, name))
                    {
                        injected.Add((path, name));
                        break;
                    }
                }
            }
        }
        return injected;
    }
}
