using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal sealed record VariantDomain(
    string Name,
    bool IsError,
    IReadOnlyList<UnionVariant> EffectiveVariants)
{
    public IReadOnlyList<string> TypeParameters { get; init; } = [];

    public bool IsEnum { get; init; }

    public string? DeclaringModule { get; init; }

    public bool IsAliasRejection { get; init; }

    public bool SameAs(VariantDomain other)
    {
        if (!string.Equals(Name, other.Name, StringComparison.Ordinal))
            return false;
        if (IsAliasRejection != other.IsAliasRejection)
            return false;
        if (DeclaringModule is null || other.DeclaringModule is null)
            return true;
        return string.Equals(DeclaringModule, other.DeclaringModule, StringComparison.Ordinal);
    }

    public UnionVariant? Variant(string variantName)
    {
        for (var i = 0; i < EffectiveVariants.Count; i++)
            if (string.Equals(EffectiveVariants[i].Name, variantName, StringComparison.Ordinal))
                return EffectiveVariants[i];
        if (TypeParameters.Count > 0 && variantName.IndexOf('<') >= 0)
            for (var i = 0; i < EffectiveVariants.Count; i++)
                if (UnionCases.TypeOf(EffectiveVariants[i]) is { } declared
                    && UnionCases.Spells(declared, variantName, TypeParameters))
                    return EffectiveVariants[i];
        return null;
    }

    public string CaseName(string variantName) => Variant(variantName)?.Name ?? variantName;

    public bool Declares(string variantName) => Variant(variantName) is not null;

    public TypeRef? TypeCaseOf(string caseName) => Variant(caseName) is { } variant ? UnionCases.TypeOf(variant) : null;

    public bool HasTypeCases => EffectiveVariants.Any(variant => UnionCases.TypeOf(variant) is not null);

    public IReadOnlyList<FieldDecl>? PayloadOf(string variantName) => Variant(variantName)?.Fields;

    /// <summary>The names of the fields of the kind <paramref name="variantName"/>, in order; null when it has no such kind.</summary>
    public IReadOnlyList<string>? PayloadFieldNames(string variantName) => PayloadOf(variantName)?.Select(field => field.Name).ToList();
}

internal sealed class VariantDomainIndex
{
    private readonly List<VariantDomain> _domains;
    private readonly Dictionary<string, VariantDomain> _byName;
    private readonly List<VariantDomain> _aliasRejections;
    private readonly Dictionary<string, VariantDomain> _aliasRejectionsByName;
    private readonly ModuleDecl? _module;
    private readonly IReadOnlyDictionary<string, ModuleDecl>? _moduleLookup;
    private ImportBindings? _bindings;

    internal VariantDomainIndex(
        List<VariantDomain> domains,
        List<VariantDomain>? aliasRejections = null,
        ModuleDecl? module = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        ISet<VariantDomain>? hidden = null,
        IEnumerable<string>? nameableTypes = null)
    {
        _module = module;
        _moduleLookup = moduleLookup;
        _domains = domains;
        _aliasRejections = aliasRejections ?? [];
        _hidden = hidden;
        var nameable = new HashSet<string>(nameableTypes ?? [], StringComparer.Ordinal);
        bool Yields(VariantDomain domain) => hidden is not null && hidden.Contains(domain) && nameable.Contains(domain.Name);
        _byName = new Dictionary<string, VariantDomain>(domains.Count, StringComparer.Ordinal);
        foreach (var domain in domains)
            if (!Yields(domain) && !_byName.ContainsKey(domain.Name))
                _byName[domain.Name] = domain;
        Visible = hidden is null || hidden.Count == 0 ? domains : domains.Where(domain => !Yields(domain)).ToList();
        _aliasRejectionsByName = new Dictionary<string, VariantDomain>(StringComparer.Ordinal);
        foreach (var domain in _aliasRejections)
            if (!Yields(domain) && !_aliasRejectionsByName.ContainsKey(domain.Name))
                _aliasRejectionsByName[domain.Name] = domain;
    }

    internal bool IsForeignPrivate(VariantDomain domain) => _hidden?.Contains(domain) == true;

    public IReadOnlyList<VariantDomain> AliasRejections => _aliasRejections;

    public VariantDomain? AliasRejectionsOf(string aliasName) =>
        _aliasRejectionsByName.TryGetValue(aliasName, out var domain) ? domain : null;

    public IReadOnlyList<VariantDomain> Domains => _domains;

    public IReadOnlyList<VariantDomain> Visible { get; }

    private readonly ISet<VariantDomain>? _hidden;

    public (IReadOnlyList<VariantDomain> Domains, IReadOnlyList<VariantDomain> AliasRejections) CaseCandidates(string caseName)
    {
        var domains = _domains.Where(domain => domain.Declares(caseName)).ToList();
        var aliasRejections = _aliasRejections.Where(domain => domain.Declares(caseName)).ToList();
        if (_hidden is { Count: > 0 } hidden
            && domains.Concat(aliasRejections).Any(domain => !hidden.Contains(domain)))
        {
            domains.RemoveAll(hidden.Contains);
            aliasRejections.RemoveAll(hidden.Contains);
        }
        return (domains, aliasRejections);
    }

    internal ModuleDecl? Module => _module;

    internal bool KnowsType(string name)
    {
        if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true) || _module is null || _moduleLookup is null)
            return true;
        if (VariantDomains.DeclaresType(_module, name))
            return true;
        if (VariantDomains.TryModuleSyntax(_module) is { } syntax)
        {
            var imports = syntax.Imports;
            for (var i = 0; i < imports.Count; i++)
                if (imports[i].ModulePath is { } path
                    && _moduleLookup.TryGetValue(path, out var imported)
                    && VariantDomains.DeclaresType(imported, name))
                    return true;
            return false;
        }
        return _module.Imports.Any(i => _moduleLookup.TryGetValue(i.ModulePath, out var imported)
            && VariantDomains.DeclaresType(imported, name));
    }

    public VariantDomain? DomainOf(string ownerName) =>
        _byName.TryGetValue(ownerName, out var domain) ? domain : null;

    public ImportBindings? Bindings =>
        _module is null
            ? null
            : System.Threading.Volatile.Read(ref _bindings)
                ?? InitializeBindings();

    private ImportBindings InitializeBindings()
    {
        var built = ImportBindings.For(_module!, _moduleLookup);
        return System.Threading.Interlocked.CompareExchange(ref _bindings, built, null) ?? built;
    }
}

internal sealed class ImportBindings
{
    private const string Ambiguous = "\0ambiguous";

    private readonly Dictionary<(string Prefix, string Member), string> _declaringModuleByQualifiedName;

    private readonly HashSet<(string Prefix, string Member)> _hidden;

    private readonly Dictionary<string, string> _moduleByPrefix;

    private ImportBindings(
        Dictionary<(string Prefix, string Member), string> byQualifiedName,
        HashSet<(string Prefix, string Member)>? hidden = null,
        Dictionary<string, string>? moduleByPrefix = null)
    {
        _declaringModuleByQualifiedName = byQualifiedName;
        _hidden = hidden ?? [];
        _moduleByPrefix = moduleByPrefix ?? [];
    }

    /// <summary>The qualifiers a name in <paramref name="module"/> can be written with: the module's own name and the
    /// names its imports bind.</summary>
    internal static HashSet<string> ModuleQualifiers(ModuleDecl module)
    {
        var qualifiers = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        if (VariantDomains.TryModuleSyntax(module) is { } syntax)
        {
            var imports = syntax.Imports;
            for (var i = 0; i < imports.Count; i++)
                qualifiers.UnionWith(QualifiersOf(imports[i]));
            return qualifiers;
        }
        foreach (var import in module.Imports)
            qualifiers.UnionWith(QualifiersOf(import));
        return qualifiers;
    }

    internal static IReadOnlyList<string> QualifiersOf(ImportDecl import)
    {
        if (import is null) throw new ArgumentNullException(nameof(import));
        return QualifiersOf(import.Alias, import.ModulePath);
    }

    internal static IReadOnlyList<string> QualifiersOf(ImportSyntax import)
    {
        if (import is null) throw new ArgumentNullException(nameof(import));
        return QualifiersOf(import.Alias, import.ModulePath);
    }

    private static List<string> QualifiersOf(string? alias, string? modulePath)
    {
        var qualifiers = new List<string>(3);
        void Add(string? spelling)
        {
            if (!string.IsNullOrEmpty(spelling)
                && !qualifiers.Contains(spelling!, StringComparer.Ordinal))
            {
                qualifiers.Add(spelling!);
            }
        }

        Add(alias);
        if (!string.IsNullOrEmpty(modulePath))
        {
            Add(LastSegment(modulePath!));
            Add(modulePath);
        }
        return qualifiers;
    }

    internal static bool Brings(ImportDecl import, FunctionDecl function) =>
        Admits(import, function) && function.Visibility.IsImportable();

    internal static bool Hides(ImportDecl import, FunctionDecl function) =>
        Admits(import, function) && !function.Visibility.IsImportable();

    private static bool Admits(ImportDecl import, FunctionDecl function) =>
        import.TypeList.Count == 0 || import.TypeList.Contains(function.Name);

    internal static ImportBindings Empty { get; } = new([]);

    internal static ImportBindings For(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var bound = new Dictionary<(string, string), string>();
        var hidden = new Dictionary<(string, string), string>();
        var modules = new Dictionary<string, string>(StringComparer.Ordinal);

        void Name(string prefix, string target)
        {
            if (string.IsNullOrEmpty(prefix))
                return;
            modules[prefix] = modules.TryGetValue(prefix, out var existing)
                && !string.Equals(existing, target, StringComparison.Ordinal) ? Ambiguous : target;
        }

        void BindMembers(
            Dictionary<(string, string), string> into, string prefix, ModuleDecl target, HashSet<string>? listed,
            bool listedOnly)
        {
            if (string.IsNullOrEmpty(prefix))
                return;
            foreach (var member in DeclaredTypeNames(target))
            {
                if (listed is not null && listed.Contains(member) != listedOnly)
                    continue;
                var key = (prefix, member);
                if (into.TryGetValue(key, out var existing))
                {
                    // Only a collision on the SAME member is undetermined.
                    if (!string.Equals(existing, target.Name, StringComparison.Ordinal))
                        into[key] = Ambiguous;
                    continue;
                }
                into[key] = target.Name;
            }
        }

        BindMembers(bound, module.Name, module, listed: null, listedOnly: true);
        Name(module.Name, module.Name);
        if (moduleLookup is not null)
        {
            if (VariantDomains.TryModuleSyntax(module) is { } syntax)
            {
                var imports = syntax.Imports;
                for (var i = 0; i < imports.Count; i++)
                {
                    var import = imports[i];
                    if (import.ModulePath is not { } path
                        || !moduleLookup.TryGetValue(path, out var imported)
                        || ReferenceEquals(imported, module))
                        continue;
                    var listed = import.TypeList.Count > 0
                        ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                        : null;
                    foreach (var qualifier in QualifiersOf(import))
                    {
                        Name(qualifier, imported.Name);
                        BindMembers(bound, qualifier, imported, listed, listedOnly: true);
                        if (listed is not null)
                            BindMembers(hidden, qualifier, imported, listed, listedOnly: false);
                    }
                }
            }
            else
            {
                foreach (var import in module.Imports)
                {
                    if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                        || ReferenceEquals(imported, module))
                        continue;
                    var listed = import.TypeList.Count > 0
                        ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                        : null;
                    foreach (var qualifier in QualifiersOf(import))
                    {
                        Name(qualifier, imported.Name);
                        BindMembers(bound, qualifier, imported, listed, listedOnly: true);
                        if (listed is not null)
                            BindMembers(hidden, qualifier, imported, listed, listedOnly: false);
                    }
                }
            }
        }
        var hiddenOnly = new HashSet<(string, string)>();
        foreach (var entry in hidden)
        {
            if (!bound.ContainsKey(entry.Key))
            {
                bound[entry.Key] = entry.Value;
                hiddenOnly.Add(entry.Key);
            }
        }

        return new ImportBindings(bound, hiddenOnly, modules);
    }

    private static IEnumerable<string> DeclaredTypeNames(ModuleDecl module)
    {
        if (VariantDomains.TryModuleSyntax(module) is { } syntax)
        {
            foreach (var decl in syntax.Declarations)
            {
                if (VariantDomains.DeclaredTypeName(decl) is { } name)
                    yield return name;
            }
            yield break;
        }
        foreach (var decl in module.Declarations)
        {
            if (VariantDomains.DeclaredTypeName(decl) is { } name)
                yield return name;
        }
    }

    private static string LastSegment(string path)
    {
        var index = path.LastIndexOf('.');
        return index < 0 ? path : path.Substring(index + 1);
    }

    internal string? Bind(string prefix, string member) =>
        _declaringModuleByQualifiedName.TryGetValue((prefix, member), out var target)
        && !string.Equals(target, Ambiguous, StringComparison.Ordinal)
            ? target
            : null;

    internal bool Hides(string prefix, string member) =>
        Bind(prefix, member) is not null && _hidden.Contains((prefix, member));

    internal string? ModuleOf(string prefix) =>
        _moduleByPrefix.TryGetValue(prefix, out var module)
        && !string.Equals(module, Ambiguous, StringComparison.Ordinal)
            ? module
            : null;

    internal bool HasQualifierPrefix(string name)
    {
        for (var dot = name.IndexOf('.'); dot >= 0; dot = name.IndexOf('.', dot + 1))
            if (_moduleByPrefix.ContainsKey(name.Substring(0, dot)))
                return true;
        return false;
    }
}

internal readonly record struct TerminalType(string Name, bool IsBuiltIn, AstNode? Declaration = null);

internal static class VariantDomains
{
    internal const string BuiltInModule = "builtin";

    private static readonly ConditionalWeakTable<UnionDeclarationSyntax, IReadOnlyList<UnionVariant>> SyntaxUnionCases = new();
    private static readonly ConditionalWeakTable<ErrorDeclarationSyntax, UnionVariant[]> SyntaxErrorVariants = new();
    private static readonly ConditionalWeakTable<EnumDeclarationSyntax, UnionVariant[]> SyntaxEnumVariants = new();

    internal static ModuleSyntax? TryModuleSyntax(ModuleDecl module) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null
            || (ReferenceEquals(module.Declarations, tree.Module.Declarations)
                && ReferenceEquals(module.Imports, tree.Module.Imports)))
            ? ModuleSyntax.Of(tree)
            : null;

    internal static TDomain? ResolveThroughAliases<TDomain>(
        string typeName,
        string? consumingModule,
        Func<string, (TDomain? Domain, TypeRef? AliasBase, string? DeclaringModule)> stepAtHome,
        Func<string, string, (TDomain? Domain, TypeRef? AliasBase, string? DeclaringModule)>?
            stepInDeclaringModule,
        out int aliasHops)
        where TDomain : class
    {
        if (stepAtHome is null) throw new ArgumentNullException(nameof(stepAtHome));

        aliasHops = 0;
        var name = typeName;
        string? scopeModule = null;
        var visited = new HashSet<(string Name, string? Scope)>();
        while (true)
        {
            if (!visited.Add((name, scopeModule)))
                return null;                                  // cycle
            if (scopeModule is not null && stepInDeclaringModule is null)
                return null;
            var (domain, aliasBase, declaringModule) = scopeModule is null
                ? stepAtHome(name)
                : stepInDeclaringModule!(name, scopeModule);
            if (domain is not null)
                return domain;
            if (aliasBase is null)
                return null;                                  // chain ended at a non-domain
            scopeModule = string.Equals(declaringModule, consumingModule, StringComparison.Ordinal)
                ? null
                : declaringModule;
            name = aliasBase.Name;
            aliasHops++;
            if (string.IsNullOrEmpty(name))
                return null;
        }
    }

    internal static VariantDomain? DomainOf(SymbolEntry? entry, SymbolTable symbols)
    {
        if (entry?.Declaration is BuiltInMarker)
        {
            foreach (var builtIn in BuiltInUnionDomains)
                if (string.Equals(entry.Name, builtIn.Name, StringComparison.Ordinal))
                    return builtIn;
        }

        if (entry?.Syntax is { } syntax)
            return DomainOf(entry.ModuleName, syntax, symbols.InjectedErrors);

        return entry?.Declaration switch
        {
            UnionDecl unionDecl => new VariantDomain(unionDecl.Name, IsError: false, UnionCases.Of(unionDecl))
            {
                DeclaringModule = entry.ModuleName,
                TypeParameters = unionDecl.TypeParams,
            },
            EnumDecl enumDecl => new VariantDomain(enumDecl.Name, IsError: false, enumDecl.Variants)
            {
                DeclaringModule = entry.ModuleName,
                IsEnum = true,
            },
            ErrorDecl errorDecl => new VariantDomain(
                errorDecl.Name,
                IsError: true,
                ExternContracts.GetEffectiveErrorVariants(
                    entry.ModuleName,
                    errorDecl.Name,
                    errorDecl.Variants,
                    symbols.InjectedErrors))
            {
                DeclaringModule = entry.ModuleName,
            },
            BuiltInMarker when string.Equals(entry.Name, "ExternFault", StringComparison.Ordinal) =>
                new VariantDomain(
                    entry.Name,
                    IsError: true,
                    ExternContracts.GetEffectiveErrorVariants(
                        BuiltInModule,
                        entry.Name,
                        [],
                        symbols.InjectedErrors))
                {
                    DeclaringModule = BuiltInModule,
                },
            _ => null,
        };
    }

    internal sealed class InjectionScope
    {
        private InjectionScope(HashSet<(string Module, string Name)> injected)
        {
            Injected = injected;
        }

        public HashSet<(string Module, string Name)> Injected { get; }

        public static InjectionScope Build(IReadOnlyList<ModuleDecl> visibleModules) =>
            new(ExternContracts.InjectedErrors(visibleModules));
    }

    internal static VariantDomain? DomainOf(string declaringModule, DeclarationSyntax declaration, InjectionScope scope) =>
        DomainOf(declaringModule, declaration, scope.Injected);

    private static VariantDomain? DomainOf(
        string declaringModule, DeclarationSyntax declaration, HashSet<(string Module, string Name)> injected) =>
        declaration switch
        {
            UnionDeclarationSyntax { Name: { } name } u => new VariantDomain(name, IsError: false, CasesOf(u))
            {
                DeclaringModule = declaringModule,
                TypeParameters = u.TypeParams,
            },
            EnumDeclarationSyntax { Name: { } name } en => new VariantDomain(name, IsError: false, EnumVariantsOf(en))
            {
                DeclaringModule = declaringModule,
                IsEnum = true,
            },
            ErrorDeclarationSyntax { Name: { } name } e => new VariantDomain(
                name,
                IsError: true,
                ExternContracts.GetEffectiveErrorVariants(
                    declaringModule,
                    name,
                    ErrorVariantsOf(e),
                    injected))
            {
                DeclaringModule = declaringModule,
            },
            _ => null,
        };

    internal static VariantDomain? DomainOf(string declaringModule, AstNode declaration, InjectionScope scope)
    {
        return declaration switch
        {
            UnionDecl u => new VariantDomain(u.Name, IsError: false, UnionCases.Of(u))
            {
                DeclaringModule = declaringModule,
                TypeParameters = u.TypeParams,
            },
            EnumDecl en => new VariantDomain(en.Name, IsError: false, en.Variants)
            {
                DeclaringModule = declaringModule,
                IsEnum = true,
            },
            ErrorDecl e => new VariantDomain(
                e.Name,
                IsError: true,
                ExternContracts.GetEffectiveErrorVariants(
                    declaringModule,
                    e.Name,
                    e.Variants,
                    scope.Injected))
            {
                DeclaringModule = declaringModule,
            },
            _ => null,
        };
    }

    internal static VariantDomain LocaleDomain() =>
        BuiltInUnion(typeof(Runtime.Locale));

    internal static VariantDomain DayOfWeekDomain() =>
        BuiltInUnion(typeof(Runtime.DayOfWeek));

    internal static VariantDomain DaylightSavingFaultDomain() =>
        BuiltInUnion(typeof(Runtime.DaylightSavingFault), isError: true);

    internal static VariantDomain CalendarShiftFaultDomain() =>
        BuiltInUnion(typeof(Runtime.CalendarShiftFault), isError: true);

    internal static IReadOnlyList<VariantDomain> BuiltInErrorDomains { get; } =
        [DaylightSavingFaultDomain(), CalendarShiftFaultDomain()];

    internal static IReadOnlyList<string> BuiltInErrorVariantNames(string? name) =>
        BuiltInErrorDomains
            .Where(d => string.Equals(d.Name, name, StringComparison.Ordinal))
            .SelectMany(d => d.EffectiveVariants.Select(v => v.Name))
            .ToList();

    public static bool IsBuiltInErrorName(string? name) =>
        name is not null
        && BuiltInErrorDomains.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    internal static IReadOnlyList<VariantDomain> BuiltInUnionDomains { get; } =
        [LocaleDomain(), DayOfWeekDomain()];

    internal static IReadOnlyList<string> BuiltInUnionDomainNames { get; } =
        BuiltInUnionDomains.Select(d => d.Name).ToList();

    public static bool IsBuiltInUnionName(string? name) =>
        name is not null
        && BuiltInUnionDomains.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    private static VariantDomain BuiltInUnion(Type unionType, bool isError = false)
    {
        var variants = unionType.GetNestedType("Variants")
            ?? throw new InvalidOperationException(
                $"the built-in union {unionType.Name} carries no `Variants` holder");

        return new VariantDomain(
            unionType.Name,
            isError,
            variants.GetNestedTypes()
                .Where(v => unionType.IsAssignableFrom(v))
                .OrderBy(v => v.MetadataToken)
                .Select(v => new UnionVariant(v.Name, [], null, new SourceLocation(0, 0)))
                .ToList())
        {
            DeclaringModule = BuiltInModule,
        };
    }

    internal static VariantDomain ExternFaultDomain(InjectionScope scope) =>
        new(
            "ExternFault",
            IsError: true,
            ExternContracts.GetEffectiveErrorVariants(BuiltInModule, "ExternFault", [], scope.Injected))
        {
            DeclaringModule = BuiltInModule,
        };

    internal static VariantDomain? DomainThroughAliases(
        string typeName,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        string consumingModule)
        => DomainThroughAliases(typeName, symbols, moduleLookup, consumingModule, out _);

    internal static VariantDomain? DomainThroughAliases(
        string typeName,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        string consumingModule,
        out TerminalType? terminalName)
    {
        var indexCache = new Dictionary<string, VariantDomainIndex>(StringComparer.Ordinal);
        TerminalType? terminal = null;

        var domain = ResolveThroughAliases<VariantDomain>(
            typeName,
            consumingModule,
            stepAtHome: name =>
            {
                var entry = symbols.ResolveType(name, includeErrorTypes: true);
                var found = DomainOf(entry, symbols);
                if (found is not null)
                    return (found, null, null);
                if (entry?.Syntax is TypeAliasDeclarationSyntax aliasSyntax)
                {
                    if (aliasSyntax.BaseType is { } syntaxBase)
                        return (null, ToTypeRef(syntaxBase), entry.ModuleName);
                    return (null, null, null);
                }
                if (entry?.Syntax is null && entry?.Declaration is TypeAliasDecl alias)
                    return (null, alias.BaseType, entry.ModuleName);
                if (entry is not null)
                    terminal = entry.Declaration is BuiltInMarker
                        ? new TerminalType(name, IsBuiltIn: true)
                        : new TerminalType(name, IsBuiltIn: false, entry.Declaration);
                return (null, null, null);
            },
            stepInDeclaringModule: (name, scopeModuleName) =>
            {
                if (!moduleLookup.TryGetValue(scopeModuleName, out var owner))
                    return (null, null, null);
                if (!indexCache.TryGetValue(owner.Name, out var index))
                {
                    index = BuildIndex(owner, null, moduleLookup);
                    indexCache[owner.Name] = index;
                }
                if (index.DomainOf(name) is { } found)
                    return (found, null, null);
                var nextAlias = VisibleAlias(owner, name, moduleLookup);
                if (nextAlias is not null)
                    return (null, nextAlias.Value.Base, nextAlias.Value.Declaring.Name);
                if (TypeDeclaringModule(owner, name, moduleLookup) is { } declaring)
                {
                    terminal = new TerminalType(
                        name, IsBuiltIn: false,
                        FindAstDeclaredType(declaring, name));
                }
                else if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
                    && !BindsTypeName(owner, name, moduleLookup))
                {
                    terminal = new TerminalType(name, IsBuiltIn: true);
                }
                return (null, null, null);
            },
            out _);

        terminalName = domain is null ? terminal : null;
        return domain;
    }

    private static (TypeRef Base, ModuleDecl Declaring)? VisibleAlias(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (TypeDeclaringModule(owner, name, moduleLookup) is not { } declaring)
            return null;
        if (TryModuleSyntax(declaring) is { } syntax)
        {
            var decls = syntax.Declarations;
            for (var i = 0; i < decls.Count; i++)
                if (decls[i] is TypeAliasDeclarationSyntax { BaseType: { } baseType } aliasSyntax
                    && string.Equals(aliasSyntax.Name, name, StringComparison.Ordinal))
                    return (ToTypeRef(baseType), declaring);
            return null;
        }
        var alias = declaring.Declarations.OfType<TypeAliasDecl>()
            .FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));
        return alias is not null ? (alias.BaseType, declaring) : null;
    }

    internal static bool BindsTypeName(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var resolution = ResolveTypeOwnership(owner, name, moduleLookup);
        return resolution.Declaring is not null || resolution.IsContested;
    }

    internal readonly record struct TypeOwnership(ModuleDecl? Declaring, bool IsAccessible, bool IsContested)
    {
        internal bool HasVisibleContest { get; init; }
    }

    internal static ModuleDecl? TypeDeclaringModule(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        ResolveTypeOwnership(owner, name, moduleLookup).Declaring;

    /// <summary>The union <paramref name="name"/> names where <paramref name="owner"/> reads it; null when the name names
    /// no union there.</summary>
    internal static BoundTypeDeclaration? UnionNamed(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (TypeDeclaringModule(owner, name, moduleLookup) is not { } declaring)
            return null;
        if (TryModuleSyntax(declaring) is { } syntax)
        {
            if (FindDeclaredType(syntax, name) is not UnionDeclarationSyntax unionSyntax)
                return null;
            var unionAst = declaring.SyntaxTree?.AstMap?.AstOf(unionSyntax.Node) as UnionDecl
                ?? declaring.Declarations.OfType<UnionDecl>()
                    .FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.Ordinal));
            return unionAst is not null
                ? new BoundTypeDeclaration(declaring, unionAst, unionSyntax.TypeParams.Count)
                : null;
        }
        return declaring.Declarations.FirstOrDefault(d => DeclaredTypeName(d) == name) is UnionDecl union
            ? new BoundTypeDeclaration(declaring, union, union.TypeParams.Count)
            : null;
    }

    internal static ModuleDecl? VisibleTypeDeclaringModule(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var resolution = ResolveTypeOwnership(owner, name, moduleLookup);
        return resolution.IsAccessible && !resolution.IsContested ? resolution.Declaring : null;
    }

    internal static TypeOwnership ResolveTypeOwnership(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        ModuleDecl? qualifiedFrom = null)
    {
        var ownerSyntax = TryModuleSyntax(owner);
        if (ownerSyntax is not null)
        {
            if (FindDeclaredType(ownerSyntax, name) is { } localSyntax)
                return new(owner, qualifiedFrom is null || ReferenceEquals(owner, qualifiedFrom)
                    || IsImportable(localSyntax), false);
        }
        else if (owner.Declarations.FirstOrDefault(d => DeclaredTypeName(d) == name) is { } local)
        {
            return new(owner, qualifiedFrom is null || ReferenceEquals(owner, qualifiedFrom)
                || VisibilityRules.IsImportable(local), false);
        }

        ModuleDecl? recovery = null;
        var visible = new HashSet<ModuleDecl>();
        var inaccessible = new HashSet<ModuleDecl>();

        void InspectImported(ModuleDecl imported)
        {
            if (TryModuleSyntax(imported) is { } importedSyntax)
            {
                var decls = importedSyntax.Declarations;
                for (var i = 0; i < decls.Count; i++)
                {
                    var declaration = decls[i];
                    if (!string.Equals(DeclaredTypeName(declaration), name, StringComparison.Ordinal))
                        continue;
                    recovery ??= imported;
                    (IsImportable(declaration) ? visible : inaccessible).Add(imported);
                }
            }
            else
            {
                foreach (var declaration in imported.Declarations)
                {
                    if (!string.Equals(DeclaredTypeName(declaration), name, StringComparison.Ordinal))
                        continue;
                    recovery ??= imported;
                    (VisibilityRules.IsImportable(declaration) ? visible : inaccessible).Add(imported);
                }
            }
        }

        if (ownerSyntax is not null)
        {
            var imports = ownerSyntax.Imports;
            for (var i = 0; i < imports.Count; i++)
            {
                var import = imports[i];
                if (import.ModulePath is not { } path
                    || !moduleLookup.TryGetValue(path, out var imported)
                    || ReferenceEquals(imported, owner)
                    || (import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)))
                    continue;
                InspectImported(imported);
            }
        }
        else
        {
            foreach (var import in owner.Imports)
            {
                if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                    || ReferenceEquals(imported, owner)
                    || (import.TypeList.Count > 0 && !import.TypeList.Contains(name))) continue;
                InspectImported(imported);
            }
        }

        if (visible.Count == 1) return new(visible.Single(), true, false);
        if (visible.Count > 1) return new(recovery, false, true) { HasVisibleContest = true };
        return inaccessible.Count == 1 ? new(inaccessible.Single(), false, false)
            : new(recovery, false, inaccessible.Count > 1);
    }

    internal static bool SameTypeOwner(ModuleDecl left, ModuleDecl right, string name,
        IReadOnlyDictionary<string, ModuleDecl> modules)
    {
        var a = TypeDeclaringModule(left, name, modules);
        var b = TypeDeclaringModule(right, name, modules);
        if (a is not null) return ReferenceEquals(a, b);
        return b is null && SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
            && !BindsTypeName(left, name, modules) && !BindsTypeName(right, name, modules);
    }

    internal static IReadOnlyList<(TypeRef Base, ModuleDecl Scope)> AliasBaseChain(
        string aliasName,
        ModuleDecl declaringModule,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var chain = new List<(TypeRef, ModuleDecl)>();

        (object? Domain, TypeRef? AliasBase, string? DeclaringModule) Step(ModuleDecl scope, string name)
        {
            if (VisibleAlias(scope, name, moduleLookup) is not { } alias)
                return (null, null, null);
            chain.Add((alias.Base, alias.Declaring));
            return (null, alias.Base, alias.Declaring.Name);
        }

        ResolveThroughAliases<object>(
            aliasName,
            declaringModule.Name,
            stepAtHome: name => Step(declaringModule, name),
            stepInDeclaringModule: (name, scopeName) =>
                moduleLookup.TryGetValue(scopeName, out var scope)
                    ? Step(scope, name)
                    : (null, null, null),
            out _);

        return chain;
    }

    internal static IReadOnlyCollection<string> ReboundBuiltInNames(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        BuiltInNamesDeclared(owner, moduleLookup, ownedInCSharpOnly: false);

    internal static IReadOnlyCollection<string> BuiltInNamesOwnedInCSharp(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        BuiltInNamesDeclared(owner, moduleLookup, ownedInCSharpOnly: true);

    internal static bool TakesTheCSharpName(AstNode declaration) =>
        DeclaredTypeName(declaration) is { } name
        && Naming.EmittedTypeNames.ForDeclaration(declaration) == name;

    internal static bool TakesTheCSharpName(DeclarationSyntax declaration) => declaration switch
    {
        ShapeDeclarationSyntax or EntityDeclarationSyntax or UnionDeclarationSyntax
            or EnumDeclarationSyntax or ErrorDeclarationSyntax or TypeAliasDeclarationSyntax =>
            declaration.Name is not null,
        TraitDeclarationSyntax t => t.Name is { } name && Naming.EmittedTypeNames.ForTrait(name) == name,
        TagDeclarationSyntax g => g.Name is { } name && Naming.EmittedTypeNames.ForTag(name) == name,
        _ => false,
    };

    private static HashSet<string> BuiltInNamesDeclared(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        bool ownedInCSharpOnly)
    {
        var rebound = new HashSet<string>(StringComparer.Ordinal);

        void Scan(ModuleDecl source, IReadOnlyList<string>? selected)
        {
            if (TryModuleSyntax(source) is { } sourceSyntax)
            {
                var decls = sourceSyntax.Declarations;
                for (var i = 0; i < decls.Count; i++)
                {
                    var decl = decls[i];
                    if (DeclaredTypeName(decl) is not { } name) continue;
                    if (ownedInCSharpOnly && !TakesTheCSharpName(decl)) continue;
                    if (selected is not null && !selected.Contains(name, StringComparer.Ordinal)) continue;
                    if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true))
                        rebound.Add(name);
                }
                return;
            }
            foreach (var decl in source.Declarations)
            {
                if (DeclaredTypeName(decl) is not { } name) continue;
                if (ownedInCSharpOnly && !TakesTheCSharpName(decl)) continue;
                if (selected is not null && !selected.Contains(name)) continue;
                if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true))
                    rebound.Add(name);
            }
        }

        Scan(owner, null);
        if (TryModuleSyntax(owner) is { } ownerSyntax)
        {
            var imports = ownerSyntax.Imports;
            for (var i = 0; i < imports.Count; i++)
            {
                var import = imports[i];
                if (import.ModulePath is not { } path
                    || !moduleLookup.TryGetValue(path, out var imported)
                    || ReferenceEquals(imported, owner))
                {
                    continue;
                }
                Scan(imported, import.TypeList.Count > 0 ? import.TypeList : null);
            }
        }
        else
        {
            foreach (var import in owner.Imports)
            {
                if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                    || ReferenceEquals(imported, owner))
                {
                    continue;
                }
                Scan(imported, import.TypeList.Count > 0 ? import.TypeList : null);
            }
        }

        return rebound;
    }

    internal static IReadOnlyCollection<string> DeclarationClaimedBuiltInNames(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);

        void Scan(ModuleDecl source, IReadOnlyList<string>? selected)
        {
            if (TryModuleSyntax(source) is { } sourceSyntax)
            {
                var decls = sourceSyntax.Declarations;
                for (var i = 0; i < decls.Count; i++)
                {
                    var decl = decls[i];
                    var name = DeclaredTypeName(decl) ?? (decl as FunctionDeclarationSyntax)?.Name;
                    if (name is null) continue;
                    if (selected is not null && !selected.Contains(name, StringComparer.Ordinal)) continue;
                    if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true))
                        claimed.Add(name);
                }
                return;
            }
            foreach (var decl in source.Declarations)
            {
                var name = DeclaredTypeName(decl) ?? (decl as FunctionDecl)?.Name;
                if (name is null) continue;
                if (selected is not null && !selected.Contains(name)) continue;
                if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true))
                    claimed.Add(name);
            }
        }

        Scan(owner, null);
        if (TryModuleSyntax(owner) is { } ownerSyntax)
        {
            var imports = ownerSyntax.Imports;
            for (var i = 0; i < imports.Count; i++)
            {
                var import = imports[i];
                if (import.ModulePath is not { } path
                    || !moduleLookup.TryGetValue(path, out var imported)
                    || ReferenceEquals(imported, owner))
                {
                    continue;
                }
                Scan(imported, import.TypeList.Count > 0 ? import.TypeList : null);
            }
        }
        else
        {
            foreach (var import in owner.Imports)
            {
                if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                    || ReferenceEquals(imported, owner))
                {
                    continue;
                }
                Scan(imported, import.TypeList.Count > 0 ? import.TypeList : null);
            }
        }

        return claimed;
    }

    internal static string? DeclaredTypeName(AstNode declaration) => declaration switch
    {
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        UnionDecl u => u.Name,
        EnumDecl en => en.Name,
        ErrorDecl er => er.Name,
        TraitDecl t => t.Name,
        TypeAliasDecl a => a.Name,
        TagDecl g => g.Name,
        _ => null,
    };

    internal static string? DeclaredTypeName(DeclarationSyntax declaration) => declaration switch
    {
        ShapeDeclarationSyntax s => s.Name,
        EntityDeclarationSyntax e => e.Name,
        UnionDeclarationSyntax u => u.Name,
        EnumDeclarationSyntax en => en.Name,
        ErrorDeclarationSyntax er => er.Name,
        TraitDeclarationSyntax t => t.Name,
        TypeAliasDeclarationSyntax a => a.Name,
        TagDeclarationSyntax g => g.Name,
        _ => null,
    };

    internal static bool DeclaresType(ModuleDecl module, string name) =>
        TryModuleSyntax(module) is { } syntax
            ? FindDeclaredType(syntax, name) is not null
            : module.Declarations.Any(d => DeclaredTypeName(d) == name);

    internal static VariantDomainIndex BuildIndex(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        bool honorSelectiveImports = true)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? ModuleVisibility.BuildModuleLookup(allModules) : null);
        var visibleModules = allModules
            ?? (lookup is not null ? lookup.Values.ToList() : (IReadOnlyList<ModuleDecl>)[module]);
        var scope = InjectionScope.Build(visibleModules);

        var domains = new List<VariantDomain>();
        var aliasRejections = new List<VariantDomain>();
        var hidden = new HashSet<VariantDomain>(RejectionSites.ReferenceComparer<VariantDomain>.Instance);
        var nameable = NameableTypes(module, null, owned: true);
        AddDomains(domains, aliasRejections, module, nameFilter: null, scope);
        if (lookup is not null)
        {
            if (TryModuleSyntax(module) is { } syntax)
            {
                var imports = syntax.Imports;
                for (var i = 0; i < imports.Count; i++)
                {
                    var import = imports[i];
                    if (import.ModulePath is not { } path
                        || !lookup.TryGetValue(path, out var imported)
                        || ReferenceEquals(imported, module))
                        continue;
                    var nameFilter = honorSelectiveImports && import.TypeList.Count > 0
                        ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                        : null;
                    AddDomains(domains, aliasRejections, imported, nameFilter, scope, hidden);
                    nameable.AddRange(NameableTypes(imported, nameFilter, owned: false));
                }
            }
            else
            {
                foreach (var import in module.Imports)
                {
                    if (!lookup.TryGetValue(import.ModulePath, out var imported)
                        || ReferenceEquals(imported, module))
                        continue;
                    var nameFilter = honorSelectiveImports && import.TypeList.Count > 0
                        ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                        : null;
                    AddDomains(domains, aliasRejections, imported, nameFilter, scope, hidden);
                    nameable.AddRange(NameableTypes(imported, nameFilter, owned: false));
                }
            }
        }
        AddBuiltIns(domains, scope);
        return new VariantDomainIndex(domains, aliasRejections, module, lookup, hidden, nameable);
    }

    internal static VariantDomainIndex BuildIndex(IReadOnlyList<ModuleDecl> scopeModules, ModuleDecl? owner)
    {
        var scope = InjectionScope.Build(scopeModules);
        var domains = new List<VariantDomain>();
        var aliasRejections = new List<VariantDomain>();
        var hidden = new HashSet<VariantDomain>(RejectionSites.ReferenceComparer<VariantDomain>.Instance);
        var nameable = new List<string>();
        foreach (var m in scopeModules)
        {
            var owned = owner is null || ReferenceEquals(m, owner);
            AddDomains(domains, aliasRejections, m, nameFilter: null, scope, owned ? null : hidden);
            nameable.AddRange(NameableTypes(m, null, owned));
        }
        AddBuiltIns(domains, scope);
        return new VariantDomainIndex(domains, aliasRejections, hidden: hidden, nameableTypes: nameable);
    }

    private static List<string> NameableTypes(ModuleDecl module, HashSet<string>? nameFilter, bool owned)
    {
        if (TryModuleSyntax(module) is { } syntax)
        {
            var result = new List<string>();
            var decls = syntax.Declarations;
            for (var i = 0; i < decls.Count; i++)
            {
                var declaration = decls[i];
                if (!owned && !IsImportable(declaration))
                    continue;
                if (DeclaredTypeName(declaration) is { } name
                    && (nameFilter is null || nameFilter.Contains(name)))
                    result.Add(name);
            }
            return result;
        }
        return module.Declarations
            .Where(declaration => owned || VisibilityRules.IsImportable(declaration))
            .Select(DeclaredTypeName)
            .OfType<string>()
            .Where(name => nameFilter is null || nameFilter.Contains(name))
            .ToList();
    }

    private static void AddBuiltIns(List<VariantDomain> domains, InjectionScope scope)
    {
        domains.Add(ExternFaultDomain(scope));
        var declared = new HashSet<string>(domains.Select(d => d.Name), StringComparer.Ordinal);
        foreach (var builtIn in BuiltInErrorDomains)
            if (!declared.Contains(builtIn.Name))
                domains.Add(builtIn);
        domains.AddRange(BuiltInUnionDomains);
    }

    private static void AddDomains(
        List<VariantDomain> domains, List<VariantDomain> aliasRejections,
        ModuleDecl module, HashSet<string>? nameFilter, InjectionScope scope, HashSet<VariantDomain>? hidden = null)
    {
        if (TryModuleSyntax(module) is { } syntax)
        {
            AddDomains(domains, aliasRejections, module.Name, syntax, nameFilter, scope, hidden);
            return;
        }

        void Add(List<VariantDomain> into, VariantDomain domain, AstNode decl)
        {
            into.Add(domain);
            if (hidden is not null && !VisibilityRules.IsImportable(decl))
                hidden.Add(domain);
        }

        foreach (var decl in module.Declarations)
        {
            if (decl is TypeAliasDecl alias)
            {
                if (AliasRejectionKinds.DomainOf(module.Name, alias) is { } rejections
                    && (nameFilter is null || nameFilter.Contains(alias.Name)))
                    Add(aliasRejections, rejections, alias);
                continue;
            }
            if (AliasRejectionKinds.CheckedRecordOf(decl) is { } record
                && AliasRejectionKinds.DomainOf(module.Name, record.Name, record.Checks) is { } own
                && (nameFilter is null || nameFilter.Contains(record.Name)))
                Add(aliasRejections, own, decl);
            var domain = DomainOf(module.Name, decl, scope);
            if (domain is not null && (nameFilter is null || nameFilter.Contains(domain.Name)))
                Add(domains, domain, decl);
        }
    }

    private static void AddDomains(
        List<VariantDomain> domains, List<VariantDomain> aliasRejections,
        string moduleName, ModuleSyntax syntax, HashSet<string>? nameFilter,
        InjectionScope scope, HashSet<VariantDomain>? hidden = null)
    {
        void Add(List<VariantDomain> into, VariantDomain domain, DeclarationSyntax decl)
        {
            into.Add(domain);
            if (hidden is not null && !IsImportable(decl))
                hidden.Add(domain);
        }

        var decls = syntax.Declarations;
        for (var i = 0; i < decls.Count; i++)
        {
            var decl = decls[i];
            if (decl is TypeAliasDeclarationSyntax alias)
            {
                if (alias.Name is { } aliasName
                    && (nameFilter is null || nameFilter.Contains(aliasName))
                    && AliasRejectionDomainOf(moduleName, aliasName, alias.Checks) is { } rejections)
                    Add(aliasRejections, rejections, alias);
                continue;
            }
            if (decl is RecordDeclarationSyntax { Name: { } recordName, Checks.Count: > 0 } record
                && (nameFilter is null || nameFilter.Contains(recordName))
                && AliasRejectionDomainOf(moduleName, recordName, record.Checks) is { } own)
                Add(aliasRejections, own, decl);
            var domain = DomainOf(moduleName, decl, scope.Injected);
            if (domain is not null && (nameFilter is null || nameFilter.Contains(domain.Name)))
                Add(domains, domain, decl);
        }
    }

    private static bool IsImportable(DeclarationSyntax declaration) =>
        declaration is TagDeclarationSyntax || declaration.Visibility.IsImportable();

    private static DeclarationSyntax? FindDeclaredType(ModuleSyntax syntax, string name)
    {
        var decls = syntax.Declarations;
        for (var i = 0; i < decls.Count; i++)
            if (string.Equals(DeclaredTypeName(decls[i]), name, StringComparison.Ordinal))
                return decls[i];
        return null;
    }

    private static AstNode? FindAstDeclaredType(ModuleDecl module, string name)
    {
        if (TryModuleSyntax(module) is { } syntax)
        {
            if (FindDeclaredType(syntax, name) is not { } declSyntax)
                return null;
            if (module.SyntaxTree?.AstMap is { } map)
                return map.AstOf(declSyntax.Node);
        }
        return module.Declarations.FirstOrDefault(d => DeclaredTypeName(d) == name);
    }

    private static VariantDomain? AliasRejectionDomainOf(
        string declaringModule, string owner, IReadOnlyList<CheckClauseSyntax> checks)
    {
        var variants = new List<UnionVariant>();
        for (var i = 0; i < checks.Count; i++)
        {
            var rejects = checks[i].RejectsExpr;
            if (rejects is null || RejectionForms.ResolveWritten(rejects) is not { Owner: null } form)
                continue;
            if (HasVariant(variants, form.Variant))
                continue;
            variants.Add(new UnionVariant(form.Variant, Array.Empty<FieldDecl>(), null, rejects.Location));
        }
        return variants.Count == 0
            ? null
            : new VariantDomain(owner, IsError: true, variants)
            {
                DeclaringModule = declaringModule,
                IsAliasRejection = true,
            };
    }

    private static bool HasVariant(List<UnionVariant> variants, string name)
    {
        for (var i = 0; i < variants.Count; i++)
            if (string.Equals(variants[i].Name, name, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static IReadOnlyList<UnionVariant> CasesOf(UnionDeclarationSyntax union) =>
        SyntaxUnionCases.GetValue(union, BuildUnionCases);

    private static IReadOnlyList<UnionVariant> BuildUnionCases(UnionDeclarationSyntax union)
    {
        if (union.Node.Tree.AstMap?.AstOf(union.Node) is UnionDecl mappedUnion)
            return UnionCases.Of(mappedUnion);
        var syntaxVariants = union.Variants;
        var variants = syntaxVariants.Count == 0
            ? Array.Empty<UnionVariant>()
            : new UnionVariant[syntaxVariants.Count];
        for (var i = 0; i < syntaxVariants.Count; i++)
            variants[i] = ToUnionVariant(syntaxVariants[i]);

        var syntaxTypeCases = union.TypeCases;
        if (syntaxTypeCases.Count == 0)
            return variants;

        var typeCases = new TypeRef[syntaxTypeCases.Count];
        for (var i = 0; i < syntaxTypeCases.Count; i++)
            typeCases[i] = ToTypeRef(syntaxTypeCases[i]);

        // Register stand-ins in UnionCases so UnionCases.TypeOf stays populated for every downstream consumer.
        var carrier = new UnionDecl(union.Name ?? "", union.TypeParams, variants, null, union.Location)
        {
            TypeCases = typeCases,
            End = union.End,
        };
        return UnionCases.Of(carrier);
    }

    private static UnionVariant[] ErrorVariantsOf(ErrorDeclarationSyntax error) =>
        SyntaxErrorVariants.GetValue(error, BuildErrorVariants);

    private static UnionVariant[] BuildErrorVariants(ErrorDeclarationSyntax error)
    {
        var syntaxVariants = error.Variants;
        if (syntaxVariants.Count == 0)
            return Array.Empty<UnionVariant>();
        var variants = new UnionVariant[syntaxVariants.Count];
        for (var i = 0; i < syntaxVariants.Count; i++)
            variants[i] = ToUnionVariant(syntaxVariants[i]);
        return variants;
    }

    private static UnionVariant[] EnumVariantsOf(EnumDeclarationSyntax @enum) =>
        SyntaxEnumVariants.GetValue(@enum, BuildEnumVariants);

    private static UnionVariant[] BuildEnumVariants(EnumDeclarationSyntax @enum)
    {
        var members = @enum.Members;
        if (members.Count == 0)
            return Array.Empty<UnionVariant>();
        var variants = new UnionVariant[members.Count];
        for (var i = 0; i < members.Count; i++)
            variants[i] = ToEnumVariant(members[i]);
        return variants;
    }

    private static UnionVariant ToUnionVariant(UnionVariantSyntax variant)
    {
        if (variant.Node.Tree.AstMap?.AstOf(variant.Node) is UnionVariant mapped)
            return mapped;
        var syntaxFields = variant.Fields;
        FieldDecl[] fields;
        if (syntaxFields.Count == 0)
        {
            fields = Array.Empty<FieldDecl>();
        }
        else
        {
            fields = new FieldDecl[syntaxFields.Count];
            for (var i = 0; i < syntaxFields.Count; i++)
                fields[i] = ToFieldDecl(syntaxFields[i]);
        }
        var doc = variant.Doc is { } d ? new DocComment(d.Text, d.Location) { End = d.End } : null;
        return new UnionVariant(variant.Name ?? "", fields, doc, variant.Location) { End = variant.End };
    }

    private static UnionVariant ToEnumVariant(EnumMemberSyntax member)
    {
        var doc = member.Doc is { } d ? new DocComment(d.Text, d.Location) { End = d.End } : null;
        return new UnionVariant(member.Name ?? "", Array.Empty<FieldDecl>(), doc, member.Location) { End = member.End };
    }

    private static FieldDecl ToFieldDecl(FieldDeclarationSyntax field)
    {
        if (field.Node.Tree.AstMap?.AstOf(field.Node) is FieldDecl mapped)
            return mapped;
        var syntaxTags = field.Tags;
        TagApplication[] tags;
        if (syntaxTags.Count == 0)
        {
            tags = Array.Empty<TagApplication>();
        }
        else
        {
            tags = new TagApplication[syntaxTags.Count];
            for (var i = 0; i < syntaxTags.Count; i++)
            {
                var tag = syntaxTags[i];
                tags[i] = new TagApplication(tag.Name ?? "", Array.Empty<FieldAssignment>(), tag.Location) { End = tag.End };
            }
        }
        var type = field.Type is { } t ? ToTypeRef(t) : TypeRef.Simple("", field.Location);
        var doc = field.Doc is { } d ? new DocComment(d.Text, d.Location) { End = d.End } : null;
        return new FieldDecl(field.Name ?? "", type, tags, doc, null, field.Location) { End = field.End };
    }

    private static TypeRef ToTypeRef(TypeReferenceSyntax type)
    {
        if (type.Node.Tree.AstMap?.AstOf(type.Node) is TypeRef mapped)
            return mapped;
        var args = type.TypeArgs;
        TypeRef[] typeArgs;
        if (args.Count == 0)
        {
            typeArgs = Array.Empty<TypeRef>();
        }
        else
        {
            typeArgs = new TypeRef[args.Count];
            for (var i = 0; i < args.Count; i++)
                typeArgs[i] = ToTypeRef(args[i]);
        }
        return new TypeRef(type.Name ?? "", typeArgs, type.Location) { End = type.End };
    }
}
