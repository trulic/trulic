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
    /// <summary>
    /// The built-in type names. Internal rather than private because the SMT
    /// tier's equality policy classifies the remaining names by semantic
    /// identity rather than by an independently maintained vocabulary.
    /// </summary>
    internal static readonly HashSet<string> BuiltInTypeNames = new()
    {
        "Integer", "Decimal", "Rational", "String", "Boolean",
        "Date", "Time", "Instant", "LocalDateTime", "Uuid", "Duration",
        "Bytes", "ExternFault",
        // The locale a case mapping is taken under (#729, ADR-0026). A built-in
        // union: closed by Unicode, so no module declares it.
        "Locale",
        // The zone rules a civil projection is taken under (#795, ADR-0029).
        // A SCALAR, not a union: nothing closes the zone set, so no module
        // writes a `match` over a zone.
        "Zone",
        // The linguistic order supplied by a contextual host (#932).
        "Collation",
        // The day a `Date` falls on (#795, ADR-0029). A built-in union: the
        // calendar closes it at seven.
        "DayOfWeek",
        // Years, months and days (#798, ADR-0029). A SCALAR, and the half of
        // the duration pair that carries no fixed tick count — so it applies
        // to `Date` and `LocalDateTime` and never to `Instant`.
        "CalendarDuration"
    };

    /// <summary>Error types recognised only in rejects clauses, not as general
    /// types. <c>ExternFault</c> is the synthetic error of a bare extern; division
    /// by zero is a defect (ADR-0009), so <c>DivisionError</c> is not a built-in.</summary>
    private static readonly HashSet<string> BuiltInErrorNames = new()
    {
        "ExternFault",
        // The channel a civil conversion rejects on (#797, ADR-0029). Closed
        // at two kinds: a label either exists once in a zone, or not at all,
        // or twice.
        "DaylightSavingFault",
        // The channel a calendar shift rejects on (#798, ADR-0029). Closed at
        // one kind: a shifted month either has the day the date names or it
        // does not.
        "CalendarShiftFault"
    };

    /// <summary>
    /// Generic container types recognised without explicit declaration, WITH
    /// their arity — one table, because the arity is the only thing that made
    /// them a separate set in the first place.
    /// <para>
    /// A mirror of this table elsewhere is a correspondence, and a
    /// correspondence needs either enforcement or a test that can observe it
    /// breaking; a test can only probe names still present in the set, so a
    /// case left behind for a removed container is unreachable. Deriving the
    /// names FROM the arity table removes the correspondence instead of
    /// asserting it: there is nothing left to drift.
    /// </para>
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, int> BuiltInGenericArities =
        new Dictionary<string, int>(System.StringComparer.Ordinal)
        {
            ["List"] = 1,
            ["Option"] = 1,
            ["Map"] = 2,
            ["Result"] = 2,
        };

    /// <summary>
    /// The declared arity of <paramref name="name"/>, or 0 when it is not a
    /// built-in generic container.
    /// <para>
    /// This lives HERE, beside the table, because a copy elsewhere cannot be
    /// defended: even a lookup in a private method could reacquire a stale
    /// case for a renamed container — verified: adding <c>name == "Seq" ? 1 :
    /// …</c> to such a method passes every test, because a name no set holds
    /// is a name no derived sweep can think to probe. There is no method left
    /// to hold one.
    /// </para>
    /// </summary>
    internal static int BuiltInGenericArityOf(string name) =>
        BuiltInGenericArities.TryGetValue(name, out var arity) ? arity : 0;

    private static readonly HashSet<string> BuiltInGenericNames =
        new(BuiltInGenericArities.Keys, System.StringComparer.Ordinal);

    private readonly Dictionary<string, SymbolEntry> _types = new();

    /// <summary>
    /// The types an import list leaves out, under each qualifier of that
    /// import only (<c>L.Fig</c> under <c>import Hf.Lib as L { Make }</c>): a
    /// module qualifier reaches every type its module declares, and the list
    /// names what is visible bare. Kept apart from <see cref="_types"/> so a
    /// hidden type is never bare and never in <see cref="AllTypes"/>; only
    /// <see cref="ResolveType"/> reads it, for a qualified spelling.
    /// </summary>
    private readonly Dictionary<string, SymbolEntry> _qualifiedOnlyTypes = new(StringComparer.Ordinal);

    /// <summary>Qualified spellings that two imports under one qualifier both
    /// leave out: they name no type.</summary>
    private readonly HashSet<string> _ambiguousQualifiedOnlyTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SymbolEntry> _functions = new();

    /// <summary>The spellings, bare and qualified, under which an import
    /// would have bound a private declaration of the module it imports, had
    /// it been public (#1247). Nothing resolves through it; a reference that
    /// resolves to nothing reads it to say why.</summary>
    private readonly Dictionary<string, SymbolEntry> _privateSpellings = new(StringComparer.Ordinal);
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly HashSet<string> _contestedTypeNames = new(System.StringComparer.Ordinal);
    private readonly HashSet<string> _contestedFunctionNames = new(System.StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleDecl> _registeredModules =
        new(System.StringComparer.Ordinal);

    public string ModuleName { get; }
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    private HashSet<(string Module, string Name)>? _injectedErrors;
    private bool _injectedErrorsShared;

    /// <summary>
    /// The error declarations an extern injects <c>Unexpected</c> into
    /// (<see cref="ExternContracts.InjectedErrors"/>): the build-wide set that
    /// <see cref="ShareInjectedErrors"/> gave this table, so every table of
    /// one build and the emitter agree whatever the order of the modules.
    /// Without it, the externs of the modules this table has registered.
    /// </summary>
    internal HashSet<(string Module, string Name)> InjectedErrors =>
        _injectedErrors ??= ExternContracts.InjectedErrors(_registeredModules.Values);

    /// <summary>Give this table the injection facts of the whole build,
    /// computed once from every module (<see cref="ExternContracts.InjectedErrors"/>).</summary>
    internal void ShareInjectedErrors(HashSet<(string Module, string Name)> injected)
    {
        _injectedErrors = injected ?? throw new ArgumentNullException(nameof(injected));
        _injectedErrorsShared = true;
    }

    private void ForgetInjectedErrors()
    {
        if (!_injectedErrorsShared) _injectedErrors = null;
    }

    /// <summary>
    /// Every TYPE name whose binding here is UNDETERMINED — a name a second
    /// declaration tried to bind and could not, plus the <c>{alias}.{name}</c>
    /// spelling that a bare collision leaves resolving by import order. The
    /// table keeps the FIRST binding and reports TRULIC2003 / TRULIC2082; which
    /// one it kept is an artefact of declaration and import order, so a consumer
    /// that must not attribute an undetermined name reads this and declines.
    /// <para>
    /// The contract is "cannot be relied on to denote one declaration", not the
    /// narrower "was refused a binding": when a bare name collides, the losing
    /// import never even attempts its qualified spelling, yet that spelling is
    /// exactly as undecidable. Both namespaces record it.
    /// </para>
    /// <para>
    /// Recorded at exactly the points that raise the collision diagnostic, so
    /// the two cannot drift. This exists because re-deriving "is this name
    /// contested" from module declarations plus selection lists diverges from
    /// <see cref="ImportFrom"/>: the reconstruction has to model the alias,
    /// the member, and the type/function partition, and each is a place to
    /// go wrong.
    /// </para>
    /// </summary>
    public IReadOnlyCollection<string> ContestedTypeNames =>
        _ambiguousQualifiedOnlyTypes.Count == 0
            ? _contestedTypeNames
            // A spelling two imports leave out is contested only while no
            // import lists it: a listed type wins it (ResolveType reads _types first).
            : new HashSet<string>(
                _contestedTypeNames.Concat(_ambiguousQualifiedOnlyTypes.Where(name => !_types.ContainsKey(name))),
                StringComparer.Ordinal);

    /// <summary>Every FUNCTION name a second declaration tried to bind here and
    /// could not. See <see cref="ContestedTypeNames"/>; the two namespaces are
    /// separate, which is itself a thing reconstruction kept getting wrong.</summary>
    public IReadOnlyCollection<string> ContestedFunctionNames => _contestedFunctionNames;

    public SymbolTable(string moduleName)
    {
        ModuleName = moduleName;
    }

    /// <summary>Register all top-level declarations from a parsed module.</summary>
    public void Register(ModuleDecl module)
    {
        _registeredModules[module.Name] = module;
        ForgetInjectedErrors();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl s:
                    RegisterType(s.Name, s, module.Name);
                    break;
                case EntityDecl en:
                    RegisterType(en.Name, en, module.Name);
                    break;
                case UnionDecl u:
                    RegisterType(u.Name, u, module.Name);
                    break;
                case EnumDecl en:
                    RegisterType(en.Name, en, module.Name);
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
            }
        }
    }

    /// <summary>
    /// Resolve an <see cref="ImportDecl"/> against a source module's table:
    /// partitions the import list into types and functions, registers each,
    /// and reports any unresolved names — all using the import statement's
    /// own <see cref="SourceLocation"/> so diagnostics point at the import.
    /// </summary>
    public void ImportFrom(SymbolTable sourceModule, ImportDecl import)
    {
        foreach (var pair in sourceModule._registeredModules)
            _registeredModules[pair.Key] = pair.Value;
        ForgetInjectedErrors();
        // Every spelling that names this import, from the one owner — an `as`
        // alias ADDS a spelling rather than replacing the module path's last
        // segment. Registering the alias alone would leave `Lib.Risky(n)` under
        // `import Rq.Lib as Vendor` bound to nothing, so the call would carry
        // no rejection obligation and the emitted C# would name nothing.
        var qualifiers = ImportBindings.QualifiersOf(import);

        foreach (var entry in sourceModule._types.Values.Concat(sourceModule._functions.Values))
        {
            if (!string.Equals(entry.ModuleName, sourceModule.ModuleName, StringComparison.Ordinal)
                || IsImportable(entry))
                continue;
            if (import.TypeList.Count == 0 || import.TypeList.Contains(entry.Name))
            {
                HidePrivate(entry.Name, entry);
                // A bare case name would have come with its union.
                foreach (var caseName in CaseNamesOf(entry.Declaration))
                    HidePrivate(caseName, entry);
            }
            foreach (var qualifier in qualifiers)
                HidePrivate($"{qualifier}.{entry.Name}", entry);
        }

        if (import.TypeList.Count == 0)
        {
            AddImportedTypes(qualifiers, [], sourceModule, import.Location);
            AddImportedFunctions(qualifiers, [], sourceModule, import.Location);
            return;
        }

        var typeNames = new List<string>();
        var funcNames = new List<string>();
        foreach (var name in import.TypeList)
        {
            // Resolve only against the source module's OWN declarations, never
            // its imported/re-exported symbols (#469). An explicit-list import
            // that reached a name the source merely re-exported made resolution
            // depend on phase-2's module-processing order (the source's imports
            // land in its table mid-pass); own-only resolution is a pure
            // function of the source's declarations and so order-independent.
            if (sourceModule.ResolveOwnType(name) != null)
                typeNames.Add(name);
            else if (sourceModule.ResolveOwnFunction(name) != null)
                funcNames.Add(name);
            else
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnresolvedImport,
                    $"'{name}' not found in module '{sourceModule.ModuleName}'",
                    DiagnosticSeverity.Error,
                    import.Location));
        }

        if (typeNames.Count > 0)
            AddImportedTypes(qualifiers, typeNames, sourceModule, import.Location);
        if (funcNames.Count > 0)
            AddImportedFunctions(qualifiers, funcNames, sourceModule, import.Location);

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
                // Two imports under one qualifier that both leave the type out
                // make the spelling ambiguous, as ImportBindings has it; a type
                // an import lists wins in ResolveType, which reads _types first.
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

    /// <summary>
    /// The private declaration of an imported module that
    /// <paramref name="spelling"/> names, bare or qualified, or null (#1247).
    /// A reference that resolves to nothing asks it, so its diagnostic says
    /// the name is private rather than undefined
    /// (<see cref="PrivateReference"/>).
    /// </summary>
    private void HidePrivate(string spelling, SymbolEntry entry)
    {
        if (!_privateSpellings.ContainsKey(spelling))
            _privateSpellings[spelling] = entry;
    }

    private static IEnumerable<string> CaseNamesOf(AstNode? declaration) => declaration switch
    {
        UnionDecl union => union.Variants.Select(v => v.Name),
        ErrorDecl error => error.Variants.Select(v => v.Name),
        _ => [],
    };

    internal SymbolEntry? PrivateDeclarationSpelled(string? spelling) =>
        spelling is not null && _privateSpellings.TryGetValue(spelling, out var entry) ? entry : null;

    /// <summary>TRULIC2176 for a reference in another module that names a
    /// private declaration, at the reference.</summary>
    internal static Diagnostic PrivateReference(SymbolEntry entry, SourceLocation location) =>
        PrivateReference(entry.Name, entry.ModuleName, location);

    /// <inheritdoc cref="PrivateReference(SymbolEntry, SourceLocation)"/>
    internal static Diagnostic PrivateReference(string name, string module, SourceLocation location) =>
        new(DiagnosticCodes.PrivateDeclarationImported,
            $"'{name}' is private to module '{module}': another module cannot use it",
            DiagnosticSeverity.Error,
            location)
        {
            Help = $"only '{module}' reaches `{name}`; drop `private` from its declaration to use it here",
        };

    /// <summary>Whether another module may import the entry's declaration:
    /// any but a <c>private</c> one (#1247).</summary>
    internal static bool IsImportable(SymbolEntry entry) =>
        VisibilityRules.IsImportable(entry.Declaration);

    /// <summary>TRULIC2176 for an import list that names a private
    /// declaration, at the import.</summary>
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

    /// <summary>Add types imported from another module's symbol table, bound
    /// bare and under each qualifier that names the import
    /// (<see cref="ImportBindings.QualifiersOf"/>).</summary>
    public void AddImportedTypes(IReadOnlyList<string> qualifiers, IReadOnlyList<string> typeNames, SymbolTable sourceModule, SourceLocation? importLocation = null)
    {
        if (qualifiers is null) throw new ArgumentNullException(nameof(qualifiers));
        var location = importLocation ?? new SourceLocation(0, 0);

        // Empty type list means import all types declared by the source module
        // itself, less its private ones (#1247).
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

            // A second import of the same module that brings the same
            // declaration adds only its own qualified spellings: one
            // declaration does not conflict with itself.
            var again = _types.TryGetValue(name, out var existingType) && ReferenceEquals(existingType, resolved);
            if (existingType is not null && !again)
            {
                _contestedTypeNames.Add(name);
                // The qualified spellings are undecidable for the same reason as
                // on the function side: the `continue` below registers none of
                // this import's `{qualifier}.{name}` forms, so `Shared.Status`
                // silently denotes whichever module was imported first.
                // Reachable — a CONSTRUCT type is the one type position whose
                // name may carry a qualifier, so TRULIC2099 can fire there on an
                // undetermined declaration. The eight
                // declared-type positions are parse errors, so this is the whole
                // of it.
                foreach (var qualifier in qualifiers)
                    _contestedTypeNames.Add($"{qualifier}.{name}");
                _diagnostics.Add(CollisionDiagnostic(
                    "type", name, existingType.ModuleName, sourceModule.ModuleName, location));
                continue;
            }

            _types[name] = resolved;

            // Every qualified spelling of the import (e.g. Shared.Money), so a
            // written qualifier resolves whichever of the three the author used.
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

    /// <summary>Add functions imported from another module's symbol table, bound
    /// bare and under each qualifier that names the import
    /// (<see cref="ImportBindings.QualifiersOf"/>).</summary>
    public void AddImportedFunctions(IReadOnlyList<string> qualifiers, IReadOnlyList<string> functionNames, SymbolTable sourceModule, SourceLocation? importLocation = null)
    {
        if (qualifiers is null) throw new ArgumentNullException(nameof(qualifiers));
        var location = importLocation ?? new SourceLocation(0, 0);

        // Empty function list means import all functions declared by the
        // source module itself, less its private ones (#1247).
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

            // The same declaration through a second import of its module
            // adds only that import's qualified spellings.
            var again = _functions.TryGetValue(name, out var existingFunc) && ReferenceEquals(existingFunc, resolved);
            if (existingFunc is not null && !again)
            {
                _contestedFunctionNames.Add(name);
                // A contested BARE name also makes every qualified spelling
                // undecidable: this import's `{qualifier}.{name}` is never
                // registered (the `continue` below), so the qualified form
                // silently resolves to whichever module was imported first.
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

    /// <summary>Resolve a type name. Returns null when not found.
    /// Set <paramref name="includeErrorTypes"/> to true when resolving in a rejects context.</summary>
    public SymbolEntry? ResolveType(string name, bool includeErrorTypes = false)
    {
        // A malformed declaration can carry a type whose name is null or empty:
        // the parser recovers rather than dropping the declaration, and every
        // analyzer runs over modules that already hold parse errors. It names
        // nothing, so it resolves to nothing — and saying so HERE is what keeps
        // the rule out of the callers. `_types` is a Dictionary, which THROWS on
        // a null key rather than missing, so a caller that does not guard is
        // an ArgumentNullException out of the middle of analysis.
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

    /// <summary>
    /// THE ONE PREDICATE for "does this name denote a built-in type", over
    /// every set that holds one. <paramref name="includeErrorTypes"/> admits the
    /// rejects-context-only error names, matching
    /// <see cref="ResolveType(string, bool)"/>.
    /// <para>
    /// The sets are split because they answer DIFFERENT questions and a
    /// consumer sometimes needs one of them specifically: the generics carry
    /// ARITY (<c>TypeChecker.BuiltInGenericArity</c>) where the scalars have
    /// none, and the error names are only nameable in a <c>rejects</c> clause.
    /// Membership is not one of those questions. Asking it against a single set
    /// is how a predicate comes to be right about <c>Integer</c> and wrong about
    /// <c>List</c> — measured: an alias over
    /// <c>List&lt;Integer&gt;</c> leaves an alias-walk terminal unset, the subject
    /// goes untyped, and TRULIC2097 is skipped on a guarded non-total match, so
    /// a false guard reaches the generated non-exhaustive-match throw.
    /// </para>
    /// <para>
    /// So new call sites ask HERE. A site that genuinely needs one set — arity,
    /// or the completion list's curated subset — is a named asymmetry with a
    /// reason at the site, not a default. <c>BuiltInNameSetTests</c> derives its
    /// coverage from the sets themselves rather than listing names, so a set
    /// gaining a member cannot leave this predicate behind.
    /// </para>
    /// </summary>
    internal static bool IsBuiltInTypeName(string name, bool includeErrorTypes = false) =>
        BuiltInTypeNames.Contains(name)
        || BuiltInGenericNames.Contains(name)
        || (includeErrorTypes && BuiltInErrorNames.Contains(name));

    /// <summary>Whether <paramref name="name"/> is a built-in error type, the
    /// one built-in a <c>rejects</c> clause can name.</summary>
    internal static bool IsBuiltInErrorTypeName(string name) => BuiltInErrorNames.Contains(name);

    /// <summary>Every built-in type name, for consumers that need the NAMES
    /// rather than the predicate — the "did you mean?" candidate list, and the
    /// tests that derive their axis from the sets.
    /// <para>
    /// DISTINCT, because the sets overlap: <c>ExternFault</c> is both a
    /// primitive-table name and the sole rejects-context error name, so a plain
    /// concat offers it twice and the undefined-type diagnostic lists it twice
    /// as a suggestion.
    /// </para>
    /// </summary>
    internal static IEnumerable<string> AllBuiltInTypeNames(bool includeErrorTypes = false) =>
        (includeErrorTypes
            ? BuiltInTypeNames.Concat(BuiltInGenericNames).Concat(BuiltInErrorNames)
            : BuiltInTypeNames.Concat(BuiltInGenericNames))
        .Distinct(System.StringComparer.Ordinal);

    /// <summary>Resolve a function name. Returns null when not found.</summary>
    public SymbolEntry? ResolveFunction(string name)
    {
        return _functions.TryGetValue(name, out var entry) ? entry : null;
    }

    /// <summary>
    /// Resolve a type declared by <em>this</em> module itself (not imported or
    /// re-exported, and not a built-in). Import resolution uses this so an
    /// import pulls only names the source module owns — never names it merely
    /// re-exports — keeping resolution independent of module-processing order
    /// (#469).
    /// </summary>
    public SymbolEntry? ResolveOwnType(string name) =>
        _types.TryGetValue(name, out var entry)
            && string.Equals(entry.ModuleName, ModuleName, System.StringComparison.Ordinal)
            ? entry
            : null;

    /// <summary>
    /// Resolve a function declared by <em>this</em> module itself (not imported
    /// or re-exported). See <see cref="ResolveOwnType"/> (#469).
    /// </summary>
    public SymbolEntry? ResolveOwnFunction(string name) =>
        _functions.TryGetValue(name, out var entry)
            && string.Equals(entry.ModuleName, ModuleName, System.StringComparison.Ordinal)
            ? entry
            : null;

    /// <summary>All registered type entries.</summary>
    public IEnumerable<SymbolEntry> AllTypes => _types.Values;

    /// <summary>All registered function entries.</summary>
    public IEnumerable<SymbolEntry> AllFunctions => _functions.Values;

    /// <summary>
    /// Every type name that would resolve — registered (including imported and
    /// alias-qualified) plus built-ins — as "did you mean?" candidates for the
    /// undefined-type diagnostic (#391).
    /// </summary>
    public IReadOnlyList<string> TypeNameCandidates(bool includeErrorTypes = false)
    {
        // A NAMED ASYMMETRY: this needs the NAMES, not the predicate, so it
        // enumerates — but through the same accessor, so a set gaining a member
        // reaches the suggestions and the predicate together.
        var candidates = new List<string>(_types.Keys);
        candidates.AddRange(AllBuiltInTypeNames(includeErrorTypes));
        return candidates;
    }

    // -----------------------------------------------------------------------

    /// <summary>
    /// The diagnostic for an imported name that collides with a name already in
    /// this table. A <em>cross-import</em> collision (#401) — both the incumbent
    /// and the incoming binding come from different <em>other</em> modules — is a
    /// dedicated hard error naming both exporting modules, resolved by selective
    /// import. An import that instead shadows this module's own declaration stays
    /// the generic duplicate-declaration.
    /// </summary>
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

    private void RegisterType(string name, AstNode decl, string moduleName)
    {
        if (IsBuiltInTypeName(name, includeErrorTypes: true))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"Type declaration '{name}' conflicts with the built-in type '{name}'; "
                    + "built-in type names are reserved",
                DiagnosticSeverity.Error,
                decl.Location));
        }

        if (_types.ContainsKey(name))
        {
            _contestedTypeNames.Add(name);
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
            _contestedFunctionNames.Add(name);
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
