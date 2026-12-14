using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public record SymbolEntry(string Name, AstNode Declaration, string ModuleName)
{
    /// <summary>The lossless syntax view of the declaration, when registered from a syntax tree or parsed module.</summary>
    public DeclarationSyntax? Syntax { get; init; }

    /// <summary>Whether the name is a built-in type, which no module declares.</summary>
    public bool IsBuiltIn => Declaration is BuiltInMarker;

    /// <summary>Where the declaration starts.</summary>
    public SourceLocation Location => Syntax?.Location ?? Declaration.Location;

    /// <summary>Whether the declaration is an enum.</summary>
    public bool IsEnum => Syntax is not null ? Syntax is EnumDeclarationSyntax : Declaration is EnumDecl;

    /// <summary>The members of an enum, or the variants of a union or an error; empty for any other declaration.</summary>
    public IEnumerable<string> CaseNames => Syntax is not null
        ? Syntax switch
        {
            EnumDeclarationSyntax en => en.Members.Select(member => member.Name).OfType<string>(),
            UnionDeclarationSyntax union => union.Variants.Select(variant => variant.Name).OfType<string>(),
            ErrorDeclarationSyntax error => error.Variants.Select(variant => variant.Name).OfType<string>(),
            _ => [],
        }
        : Declaration switch
        {
            EnumDecl en => en.Members.Select(member => member.Name),
            UnionDecl union => union.Variants.Select(variant => variant.Name),
            ErrorDecl error => error.Variants.Select(variant => variant.Name),
            _ => [],
        };

    /// <summary>Whether <c>Type.member</c> names a case of this declaration: any member of an enum or an error,
    /// a variant of a union, or a rejection that a check of an alias, a shape or an entity names without an owner.</summary>
    public bool ReadsAsCase(string member) => Syntax is not null
        ? Syntax switch
        {
            EnumDeclarationSyntax or ErrorDeclarationSyntax => true,
            UnionDeclarationSyntax union => union.Variants.Any(v => v.Name == member),
            TypeAliasDeclarationSyntax alias => NamesRejection(alias.Checks, member),
            ShapeDeclarationSyntax shape => NamesRejection(shape.Checks, member),
            EntityDeclarationSyntax entity => NamesRejection(entity.Checks, member),
            _ => false,
        }
        : Declaration switch
        {
            EnumDecl or ErrorDecl => true,
            UnionDecl union => union.Variants.Any(v => v.Name == member),
            TypeAliasDecl alias => NamesRejection(alias.Checks, member),
            ShapeDecl shape => NamesRejection(shape.Checks, member),
            EntityDecl entity => NamesRejection(entity.Checks, member),
            _ => false,
        };

    /// <summary>Whether <paramref name="source"/> holds the declaration.</summary>
    public bool IsDeclaredIn(SourceModule source) =>
        (Syntax is not null
            && source.HasTree
            && ModuleSyntax.Of(source.Tree) is { } mod
            && mod.Declarations.Any(declaration => declaration.Equals(Syntax)))
        || source.Module.Declarations.Any(declaration => ReferenceEquals(declaration, Declaration));

    /// <summary>The name that mutation results and logic hashes key the declaration by; null for a declaration that has
    /// none, such as a tag or a built-in type.</summary>
    public string? MeasuredName => Syntax is not null
        ? Syntax switch
        {
            FunctionDeclarationSyntax or ShapeDeclarationSyntax or EntityDeclarationSyntax
                or UnionDeclarationSyntax or EnumDeclarationSyntax or ErrorDeclarationSyntax
                or TraitDeclarationSyntax or TypeAliasDeclarationSyntax => Syntax.Name,
            _ => null,
        }
        : LogicHasher.DeclName(Declaration);

    /// <summary>Whether the declaration is a union.</summary>
    public bool IsUnion => Syntax is not null ? Syntax is UnionDeclarationSyntax : Declaration is UnionDecl;

    /// <summary>Whether the declaration is a type alias.</summary>
    public bool IsTypeAlias => Syntax is not null ? Syntax is TypeAliasDeclarationSyntax : Declaration is TypeAliasDecl;

    /// <summary>The cases of a union, its type cases first and then its variants; null for any other declaration.</summary>
    public IReadOnlyList<string>? UnionCaseNames => Syntax is UnionDeclarationSyntax unionSyntax
        ? UnionCases.NamesOf(unionSyntax)
        : Declaration is UnionDecl union ? TransitionFacts.StatesOf(union) : null;

    /// <summary>Each rejection that a check of an alias, a shape or an entity names without an owner, in written order,
    /// with the message of its check; null for any other declaration.</summary>
    public IReadOnlyList<(string Variant, string? Message)>? OwnRejections => Syntax is not null
        ? Syntax switch
        {
            TypeAliasDeclarationSyntax alias => OwnRejectionsOf(alias.Checks),
            ShapeDeclarationSyntax shape => OwnRejectionsOf(shape.Checks),
            EntityDeclarationSyntax entity => OwnRejectionsOf(entity.Checks),
            _ => null,
        }
        : Declaration switch
        {
            TypeAliasDecl alias => OwnRejectionsOf(alias.Checks),
            ShapeDecl shape => OwnRejectionsOf(shape.Checks),
            EntityDecl entity => OwnRejectionsOf(entity.Checks),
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

    private static List<(string Variant, string? Message)> OwnRejectionsOf(IReadOnlyList<CheckClause> checks)
    {
        var rejections = new List<(string Variant, string? Message)>();
        foreach (var check in checks)
            if (RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form)
                rejections.Add((form.Variant, AliasRejectionKinds.MessageOf(check)));
        return rejections;
    }

    private static bool NamesRejection(IReadOnlyList<CheckClauseSyntax> checks, string name) =>
        checks.Any(check => RejectionForms.ResolveWritten(check.RejectsExpr) is { Owner: null } form
            && string.Equals(form.Variant, name, StringComparison.Ordinal));

    private static bool NamesRejection(IReadOnlyList<CheckClause> checks, string name) =>
        checks.Any(check => RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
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
        new Dictionary<string, int>(System.StringComparer.Ordinal)
        {
            ["List"] = 1,
            ["Option"] = 1,
            ["Map"] = 2,
            ["Result"] = 2,
        };

    internal static int BuiltInGenericArityOf(string name) =>
        BuiltInGenericArities.TryGetValue(name, out var arity) ? arity : 0;

    private static readonly HashSet<string> BuiltInGenericNames =
        new(BuiltInGenericArities.Keys, System.StringComparer.Ordinal);

    private readonly Dictionary<string, SymbolEntry> _types = new();

    private readonly Dictionary<string, SymbolEntry> _qualifiedOnlyTypes = new(StringComparer.Ordinal);

    private readonly HashSet<string> _ambiguousQualifiedOnlyTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SymbolEntry> _functions = new();

    private readonly Dictionary<string, SymbolEntry> _privateSpellings = new(StringComparer.Ordinal);
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly HashSet<string> _contestedTypeNames = new(System.StringComparer.Ordinal);
    private readonly HashSet<string> _contestedFunctionNames = new(System.StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleDecl> _registeredModules =
        new(System.StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleSyntax> _registeredSyntaxModules =
        new(System.StringComparer.Ordinal);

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

    public IReadOnlyCollection<string> ContestedTypeNames =>
        _ambiguousQualifiedOnlyTypes.Count == 0
            ? _contestedTypeNames
            : new HashSet<string>(
                _contestedTypeNames.Concat(_ambiguousQualifiedOnlyTypes.Where(name => !_types.ContainsKey(name))),
                StringComparer.Ordinal);

    public IReadOnlyCollection<string> ContestedFunctionNames => _contestedFunctionNames;

    public SymbolTable(string moduleName)
    {
        ModuleName = moduleName;
    }

    private SymbolTable(
        string moduleName,
        Dictionary<string, SymbolEntry> types,
        Dictionary<string, SymbolEntry> qualifiedOnlyTypes,
        HashSet<string> ambiguousQualifiedOnlyTypes,
        Dictionary<string, SymbolEntry> functions,
        Dictionary<string, SymbolEntry> privateSpellings,
        HashSet<string> contestedTypeNames,
        HashSet<string> contestedFunctionNames,
        Dictionary<string, ModuleDecl> registeredModules,
        Dictionary<string, ModuleSyntax> registeredSyntaxModules,
        HashSet<(string Module, string Name)>? injectedErrors,
        bool injectedErrorsShared)
    {
        ModuleName = moduleName;
        _types = types;
        _qualifiedOnlyTypes = qualifiedOnlyTypes;
        _ambiguousQualifiedOnlyTypes = ambiguousQualifiedOnlyTypes;
        _functions = functions;
        _privateSpellings = privateSpellings;
        _contestedTypeNames = contestedTypeNames;
        _contestedFunctionNames = contestedFunctionNames;
        _registeredModules = registeredModules;
        _registeredSyntaxModules = registeredSyntaxModules;
        _injectedErrors = injectedErrors;
        _injectedErrorsShared = injectedErrorsShared;
    }

    internal SymbolTable CloneWithReplacedModuleFunctions(ModuleDecl skelModule)
    {
        var functions = new Dictionary<string, SymbolEntry>(_functions.Count, StringComparer.Ordinal);
        foreach (var kv in _functions)
            functions[kv.Key] = kv.Value;
        var syntaxModule = TryMatchingSyntax(skelModule);
        var syntaxDecls = syntaxModule?.Declarations;
        for (var i = 0; i < skelModule.Declarations.Count; i++)
        {
            if (skelModule.Declarations[i] is FunctionDecl fn
                && functions.TryGetValue(fn.Name, out var existing)
                && string.Equals(existing.ModuleName, skelModule.Name, StringComparison.Ordinal))
            {
                var syntax = syntaxDecls is not null
                    && i < syntaxDecls.Count
                    && SameDeclaration(fn, syntaxDecls[i])
                    ? syntaxDecls[i]
                    : null;
                functions[fn.Name] = new SymbolEntry(fn.Name, fn, skelModule.Name) { Syntax = syntax };
            }
        }
        var registered = new Dictionary<string, ModuleDecl>(_registeredModules.Count, StringComparer.Ordinal);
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
            _qualifiedOnlyTypes,
            _ambiguousQualifiedOnlyTypes,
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
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var table = new SymbolTable(module.Name);
        table.Register(module);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                    || !lookup.TryGetValue(import.ModulePath, out var imported))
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
                    RegisterType(name, Trulic.Compiler.Hir.Synthesis.NoSyntax, moduleName, decl);
                    break;
                case FunctionDeclarationSyntax:
                    RegisterFunction(name, Trulic.Compiler.Hir.Synthesis.NoSyntax, moduleName, decl);
                    break;
            }
        }
    }

    public void Register(ModuleDecl module)
    {
        _registeredModules[module.Name] = module;
        var syntaxModule = TryMatchingSyntax(module);
        if (syntaxModule is not null)
            _registeredSyntaxModules[module.Name] = syntaxModule;
        var syntaxDecls = syntaxModule?.Declarations;
        ForgetInjectedErrors();
        for (var i = 0; i < module.Declarations.Count; i++)
        {
            var decl = module.Declarations[i];
            var syntax = syntaxDecls is not null
                && i < syntaxDecls.Count
                && SameDeclaration(decl, syntaxDecls[i])
                ? syntaxDecls[i]
                : null;
            switch (decl)
            {
                case ShapeDecl s:
                    RegisterType(s.Name, s, module.Name, syntax);
                    break;
                case EntityDecl en:
                    RegisterType(en.Name, en, module.Name, syntax);
                    break;
                case UnionDecl u:
                    RegisterType(u.Name, u, module.Name, syntax);
                    break;
                case EnumDecl en:
                    RegisterType(en.Name, en, module.Name, syntax);
                    break;
                case ErrorDecl e:
                    RegisterType(e.Name, e, module.Name, syntax);
                    break;
                case TraitDecl t:
                    RegisterType(t.Name, t, module.Name, syntax);
                    break;
                case TypeAliasDecl a:
                    RegisterType(a.Name, a, module.Name, syntax);
                    break;
                case TagDecl tag:
                    RegisterType(tag.Name, tag, module.Name, syntax);
                    break;
                case FunctionDecl f:
                    RegisterFunction(f.Name, f, module.Name, syntax);
                    break;
            }
        }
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
            QualifiersOf(import, import.ModulePath ?? ""),
            import.TypeList,
            import.Location);

    public void ImportFrom(SymbolTable sourceModule, ImportDecl import) =>
        ImportFromCore(
            sourceModule,
            ImportBindings.QualifiersOf(import),
            import.TypeList,
            import.Location);

    private void ImportFromCore(
        SymbolTable sourceModule,
        IReadOnlyList<string> qualifiers,
        IReadOnlyList<string> typeList,
        SourceLocation location)
    {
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

        // The types the list leaves out stay reachable through a qualifier.
        var listed = new HashSet<string>(typeNames, StringComparer.Ordinal);
        foreach (var entry in sourceModule._types.Values)
        {
            if (!string.Equals(entry.ModuleName, sourceModule.ModuleName, StringComparison.Ordinal)
                || listed.Contains(entry.Name)
                || sourceModule.ResolveOwnType(entry.Name) is not { } own
                || !IsImportable(own))
                continue;
            foreach (var qualifier in qualifiers)
            {
                var qualifiedName = $"{qualifier}.{entry.Name}";
                if (_ambiguousQualifiedOnlyTypes.Contains(qualifiedName))
                    continue;
                if (!_qualifiedOnlyTypes.TryGetValue(qualifiedName, out var existing))
                    _qualifiedOnlyTypes[qualifiedName] = own;
                else if (!string.Equals(existing.ModuleName, own.ModuleName, StringComparison.Ordinal))
                {
                    _qualifiedOnlyTypes.Remove(qualifiedName);
                    _ambiguousQualifiedOnlyTypes.Add(qualifiedName);
                }
            }
        }
    }

    private void HidePrivate(string spelling, SymbolEntry entry)
    {
        if (!_privateSpellings.ContainsKey(spelling))
            _privateSpellings[spelling] = entry;
    }

    private static IEnumerable<string> CaseNamesOf(SymbolEntry entry) =>
        entry.Syntax is not null
            ? entry.Syntax switch
            {
                UnionDeclarationSyntax union => union.Variants.Select(v => v.Name).OfType<string>(),
                ErrorDeclarationSyntax error => error.Variants.Select(v => v.Name).OfType<string>(),
                _ => [],
            }
            : entry.Declaration switch
            {
                UnionDecl union => union.Variants.Select(v => v.Name),
                ErrorDecl error => error.Variants.Select(v => v.Name),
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
        entry.Syntax is { } syntax
            ? syntax.Visibility.IsImportable()
            : VisibilityRules.IsImportable(entry.Declaration);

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
            if (existingType is not null && !again)
            {
                _contestedTypeNames.Add(name);
                foreach (var qualifier in qualifiers)
                    _contestedTypeNames.Add($"{qualifier}.{name}");
                _diagnostics.Add(CollisionDiagnostic(
                    "type", name, existingType.ModuleName, sourceModule.ModuleName, location));
                continue;
            }

            _types[name] = resolved;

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
            if (existingFunc is not null && !again)
            {
                _contestedFunctionNames.Add(name);
                foreach (var qualifier in qualifiers)
                    _contestedFunctionNames.Add($"{qualifier}.{name}");
                _diagnostics.Add(CollisionDiagnostic(
                    "function", name, existingFunc.ModuleName, sourceModule.ModuleName, location));
                continue;
            }

            _functions[name] = resolved;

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
                        $"Imported function with qualified name '{qualifiedName}' conflicts with an existing declaration",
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

        if (_qualifiedOnlyTypes.TryGetValue(name, out var qualifiedOnly))
            return qualifiedOnly;

        if (IsBuiltInTypeName(name, includeErrorTypes))
            return new SymbolEntry(name, new BuiltInMarker(name), "builtin");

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
        .Distinct(System.StringComparer.Ordinal);

    public SymbolEntry? ResolveFunction(string name)
    {
        return _functions.TryGetValue(name, out var entry) ? entry : null;
    }

    public SymbolEntry? ResolveOwnType(string name) =>
        _types.TryGetValue(name, out var entry)
            && string.Equals(entry.ModuleName, ModuleName, System.StringComparison.Ordinal)
            ? entry
            : null;

    public SymbolEntry? ResolveOwnFunction(string name) =>
        _functions.TryGetValue(name, out var entry)
            && string.Equals(entry.ModuleName, ModuleName, System.StringComparison.Ordinal)
            ? entry
            : null;

    public IEnumerable<SymbolEntry> AllTypes => _types.Values;

    public IEnumerable<SymbolEntry> AllFunctions => _functions.Values;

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
        var existingIsForeign = !string.Equals(existingModule, ModuleName, System.StringComparison.Ordinal);
        var incomingIsForeign = !string.Equals(incomingModule, ModuleName, System.StringComparison.Ordinal);
        if (existingIsForeign && incomingIsForeign
            && !string.Equals(existingModule, incomingModule, System.StringComparison.Ordinal))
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

    private void RegisterType(string name, AstNode decl, string moduleName, DeclarationSyntax? syntax)
    {
        var location = syntax?.Location ?? decl.Location;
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

        _types[name] = new SymbolEntry(name, decl, moduleName) { Syntax = syntax };
    }

    private void RegisterFunction(string name, AstNode decl, string moduleName, DeclarationSyntax? syntax)
    {
        var location = syntax?.Location ?? decl.Location;
        if (_functions.ContainsKey(name))
        {
            _contestedFunctionNames.Add(name);
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"Duplicate function declaration '{name}'",
                DiagnosticSeverity.Error,
                location));
            return;
        }

        _functions[name] = new SymbolEntry(name, decl, moduleName) { Syntax = syntax };
    }

    private static ModuleSyntax? TryMatchingSyntax(ModuleDecl module) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null
            || (ReferenceEquals(module.Declarations, tree.Module.Declarations)
                && ReferenceEquals(module.Imports, tree.Module.Imports)))
            ? ModuleSyntax.Of(tree)
            : null;

    private static bool SameDeclaration(AstNode ast, DeclarationSyntax syntax) => (ast, syntax) switch
    {
        (ShapeDecl a, ShapeDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (EntityDecl a, EntityDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (UnionDecl a, UnionDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (EnumDecl a, EnumDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (ErrorDecl a, ErrorDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (TraitDecl a, TraitDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (TypeAliasDecl a, TypeAliasDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (TagDecl a, TagDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        (FunctionDecl a, FunctionDeclarationSyntax s) => string.Equals(a.Name, s.Name, StringComparison.Ordinal),
        _ => false,
    };

    private static List<string> QualifiersOf(ImportSyntax import, string modulePath)
    {
        var qualifiers = new List<string>(3);
        void Add(string? spelling)
        {
            if (!string.IsNullOrEmpty(spelling) && !qualifiers.Contains(spelling!, StringComparer.Ordinal))
                qualifiers.Add(spelling!);
        }
        Add(import.Alias);
        var dot = modulePath.LastIndexOf('.');
        Add(dot < 0 ? modulePath : modulePath.Substring(dot + 1));
        Add(modulePath);
        return qualifiers;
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
                        : !QualifiersOf(import, path).Contains(qualifier, StringComparer.Ordinal))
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

public record BuiltInMarker(string TypeName) : AstNode(new SourceLocation(0, 0));
