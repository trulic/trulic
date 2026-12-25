using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal sealed record VariantDomain(
    string Name,
    bool IsError,
    IReadOnlyList<VariantCase> EffectiveVariants)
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

    public VariantCase? Variant(string variantName)
    {
        for (var i = 0; i < EffectiveVariants.Count; i++)
            if (string.Equals(EffectiveVariants[i].Name, variantName, StringComparison.Ordinal))
                return EffectiveVariants[i];
        if (TypeParameters.Count > 0 && variantName.IndexOf('<') >= 0)
            for (var i = 0; i < EffectiveVariants.Count; i++)
                if (EffectiveVariants[i].TypeCase is { } declared
                    && UnionCases.Spells(declared, variantName, TypeParameters))
                    return EffectiveVariants[i];
        return null;
    }

    public string CaseName(string variantName) => Variant(variantName)?.Name ?? variantName;

    public bool Declares(string variantName) => Variant(variantName) is not null;

    public WrittenType? TypeCaseOf(string caseName) => Variant(caseName)?.TypeCase;

    public bool HasTypeCases => EffectiveVariants.Any(variant => variant.TypeCase is not null);

    public IReadOnlyList<VariantField>? PayloadOf(string variantName) => Variant(variantName)?.Fields;

    /// <summary>The names of the fields of the kind <paramref name="variantName"/>, in order; null when it has no such kind.</summary>
    public IReadOnlyList<string>? PayloadFieldNames(string variantName) => PayloadOf(variantName)?.Select(field => field.Name).ToList();
}

internal sealed class VariantDomainIndex
{
    private readonly List<VariantDomain> _domains;
    private readonly Dictionary<string, VariantDomain> _byName;
    private readonly List<VariantDomain> _aliasRejections;
    private readonly Dictionary<string, VariantDomain> _aliasRejectionsByName;
    private readonly ParsedModule? _module;
    private readonly IReadOnlyDictionary<string, ParsedModule>? _moduleLookup;
    private ImportBindings? _bindings;

    internal VariantDomainIndex(
        List<VariantDomain> domains,
        List<VariantDomain>? aliasRejections = null,
        ParsedModule? module = null,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup = null,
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

    internal ParsedModule? Module => _module;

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
        }
        return false;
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

    private readonly Dictionary<(string Prefix, string Member), string> _leftOut;

    private readonly Dictionary<string, string> _moduleByPrefix;

    private readonly Dictionary<string, List<(string Alias, string Module)>> _replaced;

    private ImportBindings(
        Dictionary<(string Prefix, string Member), string> byQualifiedName,
        Dictionary<(string Prefix, string Member), string>? leftOut = null,
        Dictionary<string, string>? moduleByPrefix = null,
        Dictionary<string, List<(string Alias, string Module)>>? replaced = null)
    {
        _declaringModuleByQualifiedName = byQualifiedName;
        _leftOut = leftOut ?? [];
        _moduleByPrefix = moduleByPrefix ?? [];
        _replaced = replaced ?? [];
    }

    /// <summary>The imports whose <c>as</c> alias replaces <paramref name="head"/>, the last segment of their module
    /// path; empty when no import does, or when <paramref name="head"/> still names a module or a type.</summary>
    internal IReadOnlyList<(string Alias, string Module)> ReplacedBy(string head) =>
        _replaced.TryGetValue(head, out var imports) ? imports : [];

    /// <summary>The qualifiers a name in <paramref name="module"/> can be written with: the module's own name and the
    /// names its imports bind.</summary>
    internal static HashSet<string> ModuleQualifiers(ParsedModule module)
    {
        var qualifiers = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        if (VariantDomains.TryModuleSyntax(module) is { } syntax)
        {
            var imports = syntax.Imports;
            for (var i = 0; i < imports.Count; i++)
                qualifiers.UnionWith(QualifiersOf(imports[i]));
        }
        return qualifiers;
    }

    /// <summary>The spellings that name <paramref name="import"/>: its <c>as</c> alias, or else its module path's last
    /// segment, and the full module path.</summary>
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

        Add(string.IsNullOrEmpty(alias) && !string.IsNullOrEmpty(modulePath) ? LastSegment(modulePath!) : alias);
        Add(modulePath);
        return qualifiers;
    }

    internal static bool Brings(ImportSyntax import, DeclarationSyntax function) =>
        Admits(import, function) && function.Visibility.IsImportable();

    internal static bool Hides(ImportSyntax import, DeclarationSyntax function) =>
        Admits(import, function) && !function.Visibility.IsImportable();

    private static bool Admits(ImportSyntax import, DeclarationSyntax function) =>
        import.TypeList.Count == 0
        || (function.Name is { } name && import.TypeList.Contains(name, StringComparer.Ordinal));

    internal static ImportBindings Empty { get; } = new([]);

    internal static ImportBindings For(
        ParsedModule module, IReadOnlyDictionary<string, ParsedModule>? moduleLookup)
    {
        var bound = new Dictionary<(string, string), string>();
        var hidden = new Dictionary<(string, string), string>();
        var modules = new Dictionary<string, string>(StringComparer.Ordinal);
        var replaced = new Dictionary<string, List<(string Alias, string Module)>>(StringComparer.Ordinal);
        var bare = new HashSet<string>(BareNames(module, import: null), StringComparer.Ordinal);

        void Name(string prefix, string target)
        {
            if (string.IsNullOrEmpty(prefix))
                return;
            modules[prefix] = modules.TryGetValue(prefix, out var existing)
                && !string.Equals(existing, target, StringComparison.Ordinal) ? Ambiguous : target;
        }

        void BindMembers(
            Dictionary<(string, string), string> into, string prefix, ParsedModule target, HashSet<string>? listed,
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
        if (moduleLookup is not null && VariantDomains.TryModuleSyntax(module) is { } syntax)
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
                bare.UnionWith(BareNames(imported, import));
                if (import.Alias is { } alias && LastSegment(path) is var segment && segment != alias)
                {
                    var renaming = replaced.TryGetValue(segment, out var known) ? known : replaced[segment] = [];
                    if (!renaming.Contains((alias, path)))
                        renaming.Add((alias, path));
                }
                foreach (var qualifier in QualifiersOf(import))
                {
                    Name(qualifier, imported.Name);
                    BindMembers(bound, qualifier, imported, listed, listedOnly: true);
                    if (listed is not null)
                        BindMembers(hidden, qualifier, imported, listed, listedOnly: false);
                }
            }
        }
        foreach (var key in bound.Keys)
            hidden.Remove(key);
        // A head that names a module or a type in scope keeps that reading.
        foreach (var prefix in modules.Keys.Concat(bare))
            replaced.Remove(prefix);
        foreach (var renaming in replaced.Values)
            renaming.Sort((left, right) => StringComparer.Ordinal.Compare(left.Alias, right.Alias));

        return new ImportBindings(bound, hidden, modules, replaced);
    }

    /// <summary>The type names that <paramref name="import"/> of <paramref name="module"/> brings in bare, or with no
    /// import, the type names <paramref name="module"/> declares. A function never heads a dotted name.</summary>
    private static IEnumerable<string> BareNames(ParsedModule module, ImportSyntax? import)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
        {
            if (VariantDomains.DeclaredTypeName(decl) is { } name
                && (import is null
                    || decl.Visibility.IsImportable()
                    && (import.TypeList.Count == 0 || import.TypeList.Contains(name, StringComparer.Ordinal))))
                yield return name;
        }
    }

    private static IEnumerable<string> DeclaredTypeNames(ParsedModule module)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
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

    /// <summary>The module that declares <paramref name="member"/> where the import list of the import spelled
    /// <paramref name="prefix"/> leaves it out, so the qualifier does not reach it; else null.</summary>
    internal string? LeftOutBy(string prefix, string member) =>
        _leftOut.TryGetValue((prefix, member), out var target)
        && !string.Equals(target, Ambiguous, StringComparison.Ordinal)
            ? target
            : null;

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

internal readonly record struct TerminalType(string Name, bool IsBuiltIn, DeclarationSyntax? Declaration = null);

internal static class VariantDomains
{
    internal const string BuiltInModule = "builtin";

    private static readonly ConditionalWeakTable<ErrorDeclarationSyntax, VariantCase[]> SyntaxErrorVariants = new();
    private static readonly ConditionalWeakTable<EnumDeclarationSyntax, VariantCase[]> SyntaxEnumVariants = new();

    internal static ModuleSyntax? TryModuleSyntax(ParsedModule module) =>
        module.SyntaxTree is { } tree ? ModuleSyntax.Of(tree) : null;

    internal static TDomain? ResolveThroughAliases<TDomain>(
        string typeName,
        string? consumingModule,
        Func<string, (TDomain? Domain, WrittenType? AliasBase, string? DeclaringModule)> stepAtHome,
        Func<string, string, (TDomain? Domain, WrittenType? AliasBase, string? DeclaringModule)>?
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
            name = aliasBase.Head;
            aliasHops++;
            if (string.IsNullOrEmpty(name))
                return null;
        }
    }

    internal static VariantDomain? DomainOf(SymbolEntry? entry, SymbolTable symbols)
    {
        if (entry is null)
            return null;

        if (entry.IsBuiltIn)
        {
            foreach (var builtIn in BuiltInUnionDomains)
                if (string.Equals(entry.Name, builtIn.Name, StringComparison.Ordinal))
                    return builtIn;

            if (string.Equals(entry.Name, "ExternFault", StringComparison.Ordinal))
                return new VariantDomain(
                    entry.Name,
                    IsError: true,
                    ExternContracts.GetEffectiveErrorVariants(
                        BuiltInModule,
                        entry.Name,
                        [],
                        symbols.InjectedErrors))
                {
                    DeclaringModule = BuiltInModule,
                };

            return null;
        }

        return entry.Syntax is { } syntax ? DomainOf(entry.ModuleName, syntax, symbols.InjectedErrors) : null;
    }

    internal sealed class InjectionScope
    {
        private InjectionScope(HashSet<(string Module, string Name)> injected)
        {
            Injected = injected;
        }

        public HashSet<(string Module, string Name)> Injected { get; }

        public static InjectionScope Build(IReadOnlyList<ParsedModule> visibleModules) =>
            new(ExternContracts.InjectedErrors(visibleModules));
    }

    internal static VariantDomain? DomainOf(string declaringModule, DeclarationSyntax declaration, InjectionScope scope) =>
        DomainOf(declaringModule, declaration, scope.Injected);

    private static VariantDomain? DomainOf(
        string declaringModule, DeclarationSyntax declaration, HashSet<(string Module, string Name)> injected) =>
        declaration switch
        {
            UnionDeclarationSyntax { Name: { } name } u => new VariantDomain(name, IsError: false, UnionCases.Of(u))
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
                .Select(v => new VariantCase(v.Name, [], null, new SourceLocation(0, 0)))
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
        IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        string consumingModule)
        => DomainThroughAliases(typeName, symbols, moduleLookup, consumingModule, out _);

    internal static VariantDomain? DomainThroughAliases(
        string typeName,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup,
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
                        return (null, WrittenType.Of(syntaxBase), entry.ModuleName);
                    return (null, null, null);
                }
                if (entry is not null)
                    terminal = entry.IsBuiltIn
                        ? new TerminalType(name, IsBuiltIn: true)
                        : new TerminalType(name, IsBuiltIn: false, entry.Syntax);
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
                        TryModuleSyntax(declaring) is { } declaringSyntax ? FindDeclaredType(declaringSyntax, name) : null);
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

    private static (WrittenType Base, ParsedModule Declaring)? VisibleAlias(
        ParsedModule owner, string name, IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        if (TypeDeclaringModule(owner, name, moduleLookup) is not { } declaring
            || TryModuleSyntax(declaring) is not { } syntax)
            return null;
        var decls = syntax.Declarations;
        for (var i = 0; i < decls.Count; i++)
            if (decls[i] is TypeAliasDeclarationSyntax { BaseType: { } baseType } aliasSyntax
                && string.Equals(aliasSyntax.Name, name, StringComparison.Ordinal))
                return (WrittenType.Of(baseType), declaring);
        return null;
    }

    internal static bool BindsTypeName(
        ParsedModule owner, string name, IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        var resolution = ResolveTypeOwnership(owner, name, moduleLookup);
        return resolution.Declaring is not null || resolution.IsContested;
    }

    internal readonly record struct TypeOwnership(ParsedModule? Declaring, bool IsAccessible, bool IsContested)
    {
        internal bool HasVisibleContest { get; init; }
    }

    internal static ParsedModule? TypeDeclaringModule(
        ParsedModule owner, string name, IReadOnlyDictionary<string, ParsedModule> moduleLookup) =>
        ResolveTypeOwnership(owner, name, moduleLookup).Declaring;

    /// <summary>The union <paramref name="name"/> names where <paramref name="owner"/> reads it; null when the name names
    /// no union there.</summary>
    internal static BoundTypeDeclaration? UnionNamed(
        ParsedModule owner, string name, IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        if (TypeDeclaringModule(owner, name, moduleLookup) is not { } declaring
            || TryModuleSyntax(declaring) is not { } syntax
            || FindDeclaredType(syntax, name) is not UnionDeclarationSyntax unionSyntax)
            return null;
        return new BoundTypeDeclaration(declaring, unionSyntax, unionSyntax.TypeParams.Count);
    }

    internal static ParsedModule? VisibleTypeDeclaringModule(
        ParsedModule owner, string name, IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        var resolution = ResolveTypeOwnership(owner, name, moduleLookup);
        return resolution.IsAccessible && !resolution.IsContested ? resolution.Declaring : null;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyDictionary<string, ParsedModule>, LookupTypeIndex> TypeIndices = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParsedModule, Dictionary<string, (DeclarationSyntax First, bool HasImportable, bool HasInaccessible)>> OwnDeclaredTypes = new();

    private sealed class LookupTypeIndex
    {
        private readonly IReadOnlyDictionary<string, ParsedModule> _lookup;
        internal readonly HashSet<string> AllDeclaredTypeNames;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(ParsedModule Owner, string Name), TypeOwnership> _ownershipCache = new(OwnerNameComparer.Instance);

        internal LookupTypeIndex(IReadOnlyDictionary<string, ParsedModule> lookup)
        {
            _lookup = lookup;
            AllDeclaredTypeNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var module in lookup.Values)
            {
                foreach (var name in DeclaredTypesOf(module).Keys)
                    AllDeclaredTypeNames.Add(name);
            }
        }

        internal TypeOwnership Resolve(ParsedModule owner, string name) =>
            _ownershipCache.GetOrAdd((owner, name), key => ResolveUncached(key.Owner, key.Name, _lookup, qualifiedFrom: null));

        private sealed class OwnerNameComparer : IEqualityComparer<(ParsedModule Owner, string Name)>
        {
            internal static readonly OwnerNameComparer Instance = new();

            public bool Equals((ParsedModule Owner, string Name) x, (ParsedModule Owner, string Name) y) =>
                ReferenceEquals(x.Owner, y.Owner) && string.Equals(x.Name, y.Name, StringComparison.Ordinal);

            public int GetHashCode((ParsedModule Owner, string Name) obj) =>
                unchecked((System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Owner) * 397)
                    ^ StringComparer.Ordinal.GetHashCode(obj.Name));
        }
    }

    private static Dictionary<string, (DeclarationSyntax First, bool HasImportable, bool HasInaccessible)> DeclaredTypesOf(ParsedModule module) =>
        OwnDeclaredTypes.GetValue(module, static m =>
        {
            var map = new Dictionary<string, (DeclarationSyntax First, bool HasImportable, bool HasInaccessible)>(StringComparer.Ordinal);
            if (TryModuleSyntax(m) is not { } syntax)
                return map;
            var decls = syntax.Declarations;
            for (var i = 0; i < decls.Count; i++)
            {
                var declaration = decls[i];
                if (DeclaredTypeName(declaration) is not { } name)
                    continue;
                var importable = IsImportable(declaration);
                if (map.TryGetValue(name, out var existing))
                {
                    map[name] = (existing.First, existing.HasImportable || importable, existing.HasInaccessible || !importable);
                }
                else
                {
                    map[name] = (declaration, importable, !importable);
                }
            }
            return map;
        });

    internal static TypeOwnership ResolveTypeOwnership(
        ParsedModule owner, string name, IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        ParsedModule? qualifiedFrom = null)
    {
        if (qualifiedFrom is null)
        {
            var index = TypeIndices.GetValue(moduleLookup, static lookup => new LookupTypeIndex(lookup));
            if (!index.AllDeclaredTypeNames.Contains(name))
            {
                return DeclaredTypesOf(owner).ContainsKey(name)
                    ? new(owner, true, false)
                    : new(null, false, false);
            }
            return index.Resolve(owner, name);
        }

        return ResolveUncached(owner, name, moduleLookup, qualifiedFrom);
    }

    private static TypeOwnership ResolveUncached(
        ParsedModule owner, string name, IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        ParsedModule? qualifiedFrom)
    {
        if (TryModuleSyntax(owner) is not { } ownerSyntax)
            return new(null, false, false);

        if (DeclaredTypesOf(owner).TryGetValue(name, out var local))
            return new(owner, qualifiedFrom is null || ReferenceEquals(owner, qualifiedFrom)
                || IsImportable(local.First), false);

        ParsedModule? recovery = null;
        ParsedModule? firstVisible = null;
        HashSet<ParsedModule>? visible = null;
        HashSet<ParsedModule>? inaccessible = null;

        var imports = ownerSyntax.Imports;
        for (var i = 0; i < imports.Count; i++)
        {
            var import = imports[i];
            if (import.ModulePath is not { } path
                || !moduleLookup.TryGetValue(path, out var imported)
                || ReferenceEquals(imported, owner)
                || (import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal))
                || !DeclaredTypesOf(imported).TryGetValue(name, out var found))
                continue;
            recovery ??= imported;
            if (found.HasImportable)
            {
                firstVisible ??= imported;
                visible ??= new HashSet<ParsedModule>();
                visible.Add(imported);
            }
            if (found.HasInaccessible)
            {
                inaccessible ??= new HashSet<ParsedModule>();
                inaccessible.Add(imported);
            }
        }

        if (visible is { Count: 1 }) return new(firstVisible, true, false);
        // Recover to a declaration the author can import, so later checks do not blame a private namesake.
        if (visible is { Count: > 1 }) return new(firstVisible, false, true) { HasVisibleContest = true };
        if (inaccessible is { Count: 1 })
        {
            foreach (var only in inaccessible) return new(only, false, false);
        }
        return new(recovery, false, inaccessible is { Count: > 1 });
    }

    internal static bool SameTypeOwner(ParsedModule left, ParsedModule right, string name,
        IReadOnlyDictionary<string, ParsedModule> modules)
    {
        var a = ResolveTypeOwnership(left, name, modules);
        var b = ResolveTypeOwnership(right, name, modules);
        if (a.Declaring is not null) return ReferenceEquals(a.Declaring, b.Declaring);
        return b.Declaring is null && !a.IsContested && !b.IsContested
            && SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true);
    }

    internal static IReadOnlyList<(WrittenType Base, ParsedModule Scope)> AliasBaseChain(
        string aliasName,
        ParsedModule declaringModule,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        var chain = new List<(WrittenType, ParsedModule)>();

        (object? Domain, WrittenType? AliasBase, string? DeclaringModule) Step(ParsedModule scope, string name)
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
        ParsedModule owner, IReadOnlyDictionary<string, ParsedModule> moduleLookup) =>
        BuiltInNamesDeclared(owner, moduleLookup, ownedInCSharpOnly: false);

    internal static IReadOnlyCollection<string> BuiltInNamesOwnedInCSharp(
        ParsedModule owner, IReadOnlyDictionary<string, ParsedModule> moduleLookup) =>
        BuiltInNamesDeclared(owner, moduleLookup, ownedInCSharpOnly: true);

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
        ParsedModule owner, IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        bool ownedInCSharpOnly)
    {
        var rebound = new HashSet<string>(StringComparer.Ordinal);

        void Scan(ParsedModule source, IReadOnlyList<string>? selected)
        {
            if (TryModuleSyntax(source) is not { } sourceSyntax)
                return;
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

        return rebound;
    }

    internal static IReadOnlyCollection<string> DeclarationClaimedBuiltInNames(
        ParsedModule owner, IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);

        void Scan(ParsedModule source, IReadOnlyList<string>? selected)
        {
            if (TryModuleSyntax(source) is not { } sourceSyntax)
                return;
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

        return claimed;
    }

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

    internal static bool DeclaresType(ParsedModule module, string name) =>
        TryModuleSyntax(module) is { } syntax && FindDeclaredType(syntax, name) is not null;

    internal static VariantDomainIndex BuildIndex(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules = null,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup = null,
        bool honorSelectiveImports = true)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? ModuleVisibility.BuildModuleLookup(allModules) : null);
        var visibleModules = allModules
            ?? (lookup is not null ? lookup.Values.ToList() : (IReadOnlyList<ParsedModule>)[module]);
        var scope = InjectionScope.Build(visibleModules);

        var domains = new List<VariantDomain>();
        var aliasRejections = new List<VariantDomain>();
        var hidden = new HashSet<VariantDomain>(RejectionSites.ReferenceComparer<VariantDomain>.Instance);
        var nameable = NameableTypes(module, null, owned: true);
        AddDomains(domains, aliasRejections, module, nameFilter: null, scope);
        if (lookup is not null && TryModuleSyntax(module) is { } syntax)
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
        AddBuiltIns(domains, scope);
        return new VariantDomainIndex(domains, aliasRejections, module, lookup, hidden, nameable);
    }

    internal static VariantDomainIndex BuildIndex(IReadOnlyList<ParsedModule> scopeModules, ParsedModule? owner)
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

    private static List<string> NameableTypes(ParsedModule module, HashSet<string>? nameFilter, bool owned)
    {
        var result = new List<string>();
        if (TryModuleSyntax(module) is not { } syntax)
            return result;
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
        ParsedModule module, HashSet<string>? nameFilter, InjectionScope scope, HashSet<VariantDomain>? hidden = null)
    {
        if (TryModuleSyntax(module) is { } syntax)
            AddDomains(domains, aliasRejections, module.Name, syntax, nameFilter, scope, hidden);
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

    private static VariantDomain? AliasRejectionDomainOf(
        string declaringModule, string owner, IReadOnlyList<CheckClauseSyntax> checks)
    {
        var variants = new List<VariantCase>();
        for (var i = 0; i < checks.Count; i++)
        {
            var rejects = checks[i].RejectsExpr;
            if (rejects is null || RejectionForms.ResolveWritten(rejects) is not { Owner: null } form)
                continue;
            if (HasVariant(variants, form.Variant))
                continue;
            variants.Add(new VariantCase(form.Variant, [], null, rejects.Location));
        }
        return variants.Count == 0
            ? null
            : new VariantDomain(owner, IsError: true, variants)
            {
                DeclaringModule = declaringModule,
                IsAliasRejection = true,
            };
    }

    private static bool HasVariant(List<VariantCase> variants, string name)
    {
        for (var i = 0; i < variants.Count; i++)
            if (string.Equals(variants[i].Name, name, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static VariantCase[] ErrorVariantsOf(ErrorDeclarationSyntax error) =>
        SyntaxErrorVariants.GetValue(error, BuildErrorVariants);

    private static VariantCase[] BuildErrorVariants(ErrorDeclarationSyntax error)
    {
        var syntaxVariants = error.Variants;
        if (syntaxVariants.Count == 0)
            return [];
        var variants = new VariantCase[syntaxVariants.Count];
        for (var i = 0; i < syntaxVariants.Count; i++)
            variants[i] = VariantCase.Of(syntaxVariants[i]);
        return variants;
    }

    private static VariantCase[] EnumVariantsOf(EnumDeclarationSyntax @enum) =>
        SyntaxEnumVariants.GetValue(@enum, BuildEnumVariants);

    private static VariantCase[] BuildEnumVariants(EnumDeclarationSyntax @enum)
    {
        var members = @enum.Members;
        if (members.Count == 0)
            return [];
        var variants = new VariantCase[members.Count];
        for (var i = 0; i < members.Count; i++)
            variants[i] = VariantCase.OfEnumMember(members[i]);
        return variants;
    }
}
