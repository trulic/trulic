using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates type references, trait conformance, function signatures,
/// capabilities, example fields, with-expression field names, and
/// union-typed value assignability (the foreign-variant-in-value-position
/// refusal, #612 — see <c>TypeChecker.ForeignVariantValues.cs</c>).
/// </summary>
public sealed partial class TypeChecker
{

    private readonly SymbolTable _symbols;
    private readonly IReadOnlyList<ModuleDecl>? _allModules;
    private readonly ModuleAnalysis? _analysis;
    private ModuleAnalysis? _activeAnalysis;

    /// <summary>
    /// The civil conversions this module carries (#797). A <c>.at(zone)</c> is
    /// a rejecting operation with no callee to resolve, so the call-graph walk
    /// below asks <see cref="TemporalRejectionSites"/> for it instead of a
    /// function index — the same site set <see cref="ContractValidator"/> and
    /// the emitter read.
    /// </summary>
    private IReadOnlyDictionary<CallExpr, TemporalMembers.Member> _conversions =
        new Dictionary<CallExpr, TemporalMembers.Member>();
    private readonly IReadOnlyDictionary<string, SymbolTable>? _symbolTables;
    private readonly List<Diagnostic> _diagnostics = new();
    internal Dictionary<Diagnostic, AstNode> DeferredRejectionDiagnostics { get; } = new();
    private readonly HashSet<string> _typeParamsInScope = new();
    private readonly Dictionary<string, VariantDomainIndex> _domainsByModule = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, ModuleDecl>? _moduleLookup;

    public TypeChecker(SymbolTable symbols)
        : this(symbols, allModules: null)
    {
    }

    /// <summary>
    /// <paramref name="allModules"/> is the analysis set (the module plus its
    /// import closure), used by the foreign-variant value check (#612) to type
    /// members declared in imported modules. Null falls back to the module
    /// being checked alone.
    /// </summary>
    public TypeChecker(SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules)
        : this(symbols, allModules, symbolTables: null)
    {
    }

    /// <summary>
    /// <paramref name="symbolTables"/> is every analysed module's table, keyed
    /// by module name. The foreign-variant value check reads each one's
    /// <see cref="SymbolTable.ContestedTypeNames"/> /
    /// <see cref="SymbolTable.ContestedFunctionNames"/> so it can DECLINE a
    /// name whose binding was undetermined, instead of re-deriving import
    /// resolution alongside the table and diverging from it.
    /// Null leaves only the checked module's own table available, which is what
    /// the single-module test constructors get.
    /// </summary>
    public TypeChecker(
        SymbolTable symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, SymbolTable>? symbolTables)
    {
        _symbols = symbols;
        _allModules = allModules;
        _symbolTables = symbolTables;
    }

    internal TypeChecker(
        SymbolTable symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, SymbolTable>? symbolTables,
        ModuleAnalysis analysis)
    {
        _symbols = symbols;
        _allModules = allModules;
        _symbolTables = symbolTables;
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
    }

    public IReadOnlyList<Diagnostic> Check(ModuleDecl module)
    {
        _checkedModule = module;
        _rejectionHeadLocations = null;
        _ownerReported = null;
        _bracedOwnedHeads = null;
        _activeAnalysis = _analysis ?? ModuleAnalysis.Build(module, _allModules ?? [module]);
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl s:
                    CheckShape(s);
                    CheckInlineRejectionNames(s);
                    CheckBareMembers(s.Transitions, s.Fields);
                    CheckTransitionsCapabilities(s.Name, s.Transitions);
                    CheckWrittenOwners($"shape '{s.Name}'", s.Checks.Select(c => c.RejectsExpr), fields: s.Fields);
                    break;
                case EntityDecl en:
                    CheckEntity(en);
                    CheckInlineRejectionNames(en);
                    CheckBareMembers(en.Transitions, en.Fields);
                    CheckTransitionsCapabilities(en.Name, en.Transitions);
                    CheckWrittenOwners($"entity '{en.Name}'", en.Checks.Select(c => c.RejectsExpr), fields: en.Fields);
                    break;
                case UnionDecl u:
                    CheckUnion(u);
                    CheckBareMembers(u.Transitions);
                    CheckTransitionsCapabilities(u.Name, u.Transitions);
                    break;
                case EnumDecl en:
                    CheckEnum(en);
                    break;
                case ErrorDecl e:
                    CheckError(e);
                    break;
                case TypeAliasDecl a:
                    var aliasBase = a.BaseType;
                    CheckTypeRef(aliasBase);
                    CheckInlineRejectionNames(a);
                    CheckWrittenOwners($"alias '{a.Name}'", a.Checks.Select(c => c.RejectsExpr));
                    if (_symbols.ResolveType(aliasBase.Name)?.Declaration is TraitDecl
                        && !SymbolTable.IsBuiltInTypeName(aliasBase.Name))
                        _diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.AliasOverTrait,
                            $"Alias '{a.Name}' names trait '{aliasBase.Name}'; an alias wraps a value of its base, "
                                + "and a trait has no values of its own. Use the trait directly",
                            DiagnosticSeverity.Error,
                            aliasBase.Location));
                    break;
                case FunctionDecl f:
                    CheckFunction(f);
                    CheckBareHeadsThatCall(f);
                    CheckUnclosedHeads(f);
                    break;
                case TagDecl t:
                    CheckTag(t);
                    break;
                case TraitDecl t:
                    foreach (var field in t.Fields)
                        CheckTypeRef(field.Type);
                    break;
            }
        }

        // Rejection call-graph analysis: check rejection type compatibility across calls
        _conversions = TemporalRejectionSites.Collect(
            module, _activeAnalysis).ByNode;
        CheckRejectionCallGraph(module);
        CheckRejectionMessages(module);
        CheckBracedOwnedRejections(module);
        CheckEffectfulCallsInConditionalPositions(module);

        // Foreign-variant value positions (#612): a variant of union A used as
        // a value where union B is required. See TypeChecker.ForeignVariantValues.cs.
        CheckForeignVariantValues(module);

        CheckExpressionTypeRefs(module);

        return _diagnostics;
    }

    // -----------------------------------------------------------------------
    // Type reference resolution
    // -----------------------------------------------------------------------

    private void CheckTypeRef(TypeRef typeRef, bool includeErrorTypes = false)
    {
        var resolved = _symbols.ResolveType(typeRef.Name, includeErrorTypes);
        if (Capabilities.IsCapabilityOnlyType(typeRef.Name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TypeMismatch,
                $"Type '{typeRef.Name}' is a contextual capability and cannot be declared as domain data",
                DiagnosticSeverity.Error,
                typeRef.Location));
        }
        if (resolved is null && !_typeParamsInScope.Contains(typeRef.Name)
            && ForeignTypeSpellings.IsForeign(typeRef.Name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForeignTypeSpelling,
                ForeignTypeSpellings.Message(typeRef.Name),
                DiagnosticSeverity.Error,
                typeRef.Location));
        }
        else if (resolved is null && !_typeParamsInScope.Contains(typeRef.Name)
            && _symbols.PrivateDeclarationSpelled(typeRef.Name) is { } hidden)
        {
            _diagnostics.Add(SymbolTable.PrivateReference(hidden, typeRef.Location));
        }
        else if (resolved is null && !_typeParamsInScope.Contains(typeRef.Name)
            && _checkedModule is { } module
            && ImportSuggestions.Undefined(
                DiagnosticCodes.UndefinedType, $"Type '{typeRef.Name}'", typeRef.Name, ImportSuggestions.NameKind.Type,
                module, _allModules ?? [module], typeRef.Location) is { } unimported)
        {
            _diagnostics.Add(unimported);
        }
        else if (resolved is null && !_typeParamsInScope.Contains(typeRef.Name))
        {
            // #391: offer a Damerau-Levenshtein "did you mean?" over every
            // resolvable type name, so a typo'd type is a one-edit fix.
            var suggestion = Syntax.Parsing.Suggestions.ClosestKeyword(
                typeRef.Name, _symbols.TypeNameCandidates(includeErrorTypes));
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedType,
                suggestion is null
                    ? $"Type '{typeRef.Name}' is not defined"
                    : $"Type '{typeRef.Name}' is not defined; did you mean '{suggestion}'?",
                DiagnosticSeverity.Error,
                typeRef.Location));
        }

        // A tag that takes a built-in name is TRULIC2003 at the declaration.
        if (resolved?.Declaration is TagDecl && !SymbolTable.IsBuiltInTypeName(typeRef.Name, includeErrorTypes))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TagInTypePosition,
                $"'{typeRef.Name}' is a tag, not a type; a tag marks a field or a parameter "
                    + $"(write '@{typeRef.Name}' before it), and no value has a tag as its type",
                DiagnosticSeverity.Error,
                typeRef.Location));
            return;
        }

        // Check generic arity. #463: this must cover the whole vocabulary —
        // built-in generics (a bare `List` or one-arg `Map` emits uncompilable
        // C#), type args on non-generic declarations and built-in scalars
        // (`Point<Integer>`, `Integer<String>`), and user generics — not just
        // user-declared types with a nonzero arity.
        if (resolved is not null)
        {
            var expectedArity = resolved.Declaration switch
            {
                ShapeDecl s => s.TypeParams.Count,
                EntityDecl en => en.TypeParams.Count,
                UnionDecl u => u.TypeParams.Count,
                EnumDecl => 0,
                BuiltInMarker b => SymbolTable.BuiltInGenericArityOf(b.TypeName),
                _ => 0
            };

            if (typeRef.TypeArgs.Count != expectedArity)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GenericArityMismatch,
                    $"Type '{typeRef.Name}' expects {expectedArity} type argument(s) but got {typeRef.TypeArgs.Count}",
                    DiagnosticSeverity.Error,
                    typeRef.Location));
            }
        }

        foreach (var arg in typeRef.TypeArgs)
            CheckTypeRef(arg);
    }

    /// <summary>
    /// The type positions inside expression code: a <c>let</c> annotation, the
    /// type arguments written on a variant (<c>Box&lt;Integer&gt;.Empty</c>)
    /// and a construction's type, judged by <see cref="CheckConstruction"/>.
    /// </summary>
    private void CheckExpressionTypeRefs(ModuleDecl module)
    {
        // Expression roots carry no declaration, so a generic declaration's
        // type parameters are taken module-wide.
        foreach (var typeParam in module.Declarations.SelectMany(DeclaredTypeParams))
            _typeParamsInScope.Add(typeParam);

        var seen = new HashSet<AstNode>(NodeIdentityComparer.Instance);
        var pending = new Stack<(AstNode Node, bool InPattern)>(
            Binding.ExpressionRootEnumerator.Enumerate(module).Select(r => (r.Node, false)));
        while (pending.Count > 0)
        {
            var (node, inPattern) = pending.Pop();
            if (!seen.Add(node))
                continue;
            switch (node)
            {
                case LetStatement { TypeAnnotation: { } annotation }:
                    CheckTypeRef(annotation);
                    break;
                case QualifiedIdentifierExpr path:
                    foreach (var argument in path.HeadTypeArguments)
                        CheckTypeRef(argument);
                    break;
                case ConstructExpr construct:
                    CheckConstruction(module, construct, inPattern);
                    break;
            }
            var evaluated = new HashSet<AstNode>(AstWalk.EvaluatedChildren(node), NodeIdentityComparer.Instance);
            foreach (var child in AstWalk.Children(node))
                pending.Push((child, inPattern || !evaluated.Contains(child)));
        }

        _typeParamsInScope.Clear();
    }

    /// <summary>
    /// A construction <c>T { … }</c> builds a shape or an entity, with every
    /// field assigned, or a variant with named fields. An
    /// alias over a shape or an entity is TRULIC2148's. A pattern destructures
    /// only the fields it names, so it is not judged as a record. A built-in
    /// builds only through its own brace form, a list or a map literal.
    /// </summary>
    private void CheckConstruction(ModuleDecl module, ConstructExpr construct, bool inPattern)
    {
        // A `{ … }` no slot types names no type; the typing pass reports it.
        if (construct is { Bare: true, Type.Name.Length: 0 })
            return;
        var resolved = _symbols.ResolveType(construct.Type.Name, includeErrorTypes: true)?.Declaration;
        // The emitter reads a shape or an entity first, then a bare variant,
        // so a variant that shares a name with another declaration builds it.
        // A rejection head may name a built-in error's member (ExternFault's
        // Unexpected), which no declaration in the symbol table carries; the
        // rejection rules judge it there, and a head that names an alias's or
        // a record's rejection is TRULIC2172 (BracedOwnedHeads). Anywhere else
        // such a name is no type.
        if (resolved is not (ShapeDecl or EntityDecl)
            && (_symbols.AllTypes.Any(t => VariantNamesOf(t.Declaration).Contains(construct.Type.Name))
                || RejectionHeadLocations(module).Contains(construct.Location)
                   && ChannelIndex().Domains.Any(d => d.Declares(construct.Type.Name))
                || BracedOwnedHeads(module).Any(braced => braced.Head.Location == construct.Location)))
            return;
        if (resolved is null)
        {
            if (NamesNothing(module, construct.Type.Name)
                || ImportSuggestions.IsUnimported(construct.Type.Name, module, _symbols, _allModules ?? [module]))
                CheckTypeRef(construct.Type, includeErrorTypes: true);
            return;
        }
        if (resolved is TagDecl)
        {
            CheckTypeRef(construct.Type);
            return;
        }
        if (inPattern || IsCollectionLiteral(construct, resolved))
            return;

        var fields = resolved switch
        {
            ShapeDecl s => s.Fields,
            EntityDecl e => e.Fields,
            _ => null,
        };
        if (fields is not null)
        {
            var assigned = new HashSet<string>(construct.Assignments.Select(a => a.Path[0]), StringComparer.Ordinal);
            var missing = fields
                .Where(f => !assigned.Contains(f.Name))
                .Select(f => $"'{f.Name}'")
                .ToList();
            if (missing.Count > 0)
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConstructionMissingField,
                    $"Construction of '{construct.Type.Name}' does not assign "
                        + $"field{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing)}; a construction "
                        + "builds the full record, so every field must be assigned",
                    DiagnosticSeverity.Error,
                    construct.Location));
            return;
        }

        if (resolved is TypeAliasDecl)
        {
            // The chain ends where the binder says it does; a chain it cannot
            // follow is declined.
            var analysis = _activeAnalysis!;
            var terminal = analysis.BindType(construct.Type) is { } bound
                ? analysis.ResolveBaseType(bound)?.Base
                : null;
            if (terminal is null || analysis.DeclarationOf(terminal)?.Declaration is ShapeDecl or EntityDecl)
                return;
        }
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ConstructionOfNonRecord,
            $"'{construct.Type.Name}' is not a shape or an entity, so '{{ … }}' cannot build it; "
                + "a construction builds a shape, an entity or a variant with named fields",
            DiagnosticSeverity.Error,
            construct.Type.Location));
    }

    /// <summary>
    /// The two built-in brace forms: the typed empty list <c>List&lt;T&gt; { }</c>
    /// and the map literal <c>Map&lt;K, V&gt; { "key": value }</c>, whose type
    /// arguments the typing pass infers when it spells none (#1241, D11).
    /// Every other built-in has no fields to assign (#1229).
    /// </summary>
    private static bool IsCollectionLiteral(ConstructExpr construct, AstNode? resolved) =>
        resolved is BuiltInMarker
        && construct.Type.Name switch
        {
            "List" => construct.Type.TypeArgs.Count > 0 && construct.Assignments.Count == 0,
            "Map" => construct.Assignments.All(a => a.IsMapEntry),
            _ => false,
        };

    private static IReadOnlyList<string> DeclaredTypeParams(AstNode decl) => decl switch
    {
        ShapeDecl s => s.TypeParams,
        EntityDecl e => e.TypeParams,
        UnionDecl u => u.TypeParams,
        _ => [],
    };

    /// <summary>
    /// Whether a construction's head can name nothing a reading would find. A
    /// construction may name a variant, bare or under its union, and the
    /// union may be one an import hides, so the head is judged against every
    /// declaration, variant and import qualifier the program holds.
    /// </summary>
    private bool NamesNothing(ModuleDecl module, string name)
    {
        if (_symbols.ResolveType(name, includeErrorTypes: true) is not null)
            return false;
        var head = name.Split('.')[0];
        if (_symbols.ResolveType(head, includeErrorTypes: true) is not null
            || _typeParamsInScope.Contains(head)
            || module.Imports.SelectMany(ImportBindings.QualifiersOf)
                .Any(q => string.Equals(q.Split('.')[0], head, StringComparison.Ordinal)))
            return false;
        return !(_allModules ?? [module]).SelectMany(m => m.Declarations).Any(d => DeclaresName(d, head));
    }

    /// <summary>A built-in a <c>rejects</c> clause can name: an error type,
    /// never a scalar or a container.</summary>
    private static bool IsBuiltInErrorType(SymbolEntry resolved) =>
        resolved.Declaration is BuiltInMarker marker
        && SymbolTable.IsBuiltInErrorTypeName(marker.TypeName);

    private static bool DeclaresName(AstNode declaration, string name) =>
        VariantNamesOf(declaration).Contains(name) || declaration switch
        {
            UnionDecl u => u.Name == name,
            ErrorDecl e => e.Name == name,
            EnumDecl en => en.Name == name || en.Members.Any(m => m.Name == name),
            ShapeDecl s => s.Name == name,
            EntityDecl en => en.Name == name,
            TraitDecl t => t.Name == name,
            TypeAliasDecl a => a.Name == name,
            TagDecl t => t.Name == name,
            _ => false,
        };

    private static IEnumerable<string> VariantNamesOf(AstNode declaration) => declaration switch
    {
        UnionDecl u => u.Variants.Select(v => v.Name),
        ErrorDecl e => e.Variants.Select(v => v.Name),
        _ => [],
    };

    // -----------------------------------------------------------------------
    // Shape / Entity
    //
    // Shape and Entity declarations share all structural checks (field types,
    // trait conformance, example field existence). The only difference is the
    // kind label used in diagnostics ("shape" vs "entity"). We dispatch both
    // through CheckStructureDeclaration so there is a single implementation of
    // the rules and diagnostic messages stay consistent.
    // -----------------------------------------------------------------------

    private void CheckShape(ShapeDecl shape) =>
        CheckStructureDeclaration(
            kind: "shape",
            capitalizedKind: "Shape",
            name: shape.Name,
            location: shape.Location,
            typeParams: shape.TypeParams,
            fields: shape.Fields,
            traitImpls: shape.TraitImpls,
            examples: shape.Examples,
            implementBlocks: shape.ImplementBlocks,
            transitions: shape.Transitions);

    private void CheckEntity(EntityDecl entity) =>
        CheckStructureDeclaration(
            kind: "entity",
            capitalizedKind: "Entity",
            name: entity.Name,
            location: entity.Location,
            typeParams: entity.TypeParams,
            fields: entity.Fields,
            traitImpls: entity.TraitImpls,
            examples: entity.Examples,
            implementBlocks: entity.ImplementBlocks,
            transitions: entity.Transitions);

    private void CheckStructureDeclaration(
        string kind,
        string capitalizedKind,
        string name,
        SourceLocation location,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<ImplementBlock> implementBlocks,
        TransitionsBlock? transitions)
    {
        // Register generic type params for this scope
        foreach (var tp in typeParams)
            _typeParamsInScope.Add(tp);

        // Duplicate field names — report once per repeated name, keeping the first
        // occurrence so downstream analysis still has a stable field to reference.
        var seenFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (!seenFields.Add(field.Name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateFieldName,
                    $"{capitalizedKind} '{name}' declares duplicate field '{field.Name}'",
                    DiagnosticSeverity.Error,
                    field.Location));
            }
        }

        var seenExamples = new HashSet<string>(StringComparer.Ordinal);
        foreach (var example in examples)
        {
            if (!seenExamples.Add(example.Name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{capitalizedKind} '{name}' declares the example '{example.Name}' twice.",
                    DiagnosticSeverity.Error,
                    example.Location));
            }
        }

        // Check field types
        foreach (var field in fields)
            CheckTypeRef(field.Type);

        foreach (var entry in transitions?.Entries ?? [])
            foreach (var param in entry.Params)
                CheckTypeRef(param.Type);
        CheckHandlesGroups(transitions);

        // A claim about a transition (#744) writes a binding's type as a
        // function's claim does.
        foreach (var binding in (transitions?.ForallBlocks ?? []).SelectMany(block => block.Bindings))
            if (binding.Type is not null)
                CheckTypeRef(binding.Type);

        // Trait conformance. Resolve every implemented trait first so a
        // cross-trait field conflict (#397 case 1) — two traits requiring the
        // same underlying field at incompatible types — is reported once at the
        // declaration before each trait is checked in isolation.
        var resolvedTraits = new List<TraitDecl>();
        foreach (var traitRef in traitImpls)
        {
            CheckTypeRef(traitRef);
            var implemented = _symbols.ResolveType(traitRef.Name)?.Declaration;
            if (implemented is TraitDecl trait)
                resolvedTraits.Add(trait);
            else if (implemented is not null and not TagDecl)
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ImplementsNonTrait,
                    $"{capitalizedKind} '{name}' implements '{traitRef.Name}', which is not a trait; "
                        + "only a 'trait' can follow ':'",
                    DiagnosticSeverity.Error,
                    traitRef.Location));
        }

        var conflicted = ReportCrossTraitFieldConflicts(
            capitalizedKind, name, location, implementBlocks, resolvedTraits);

        foreach (var trait in resolvedTraits)
            CheckTraitConformance(
                kind, capitalizedKind, name, location, fields, implementBlocks, trait, conflicted);

        // Examples: field names must exist on the declaration, and every
        // declared field must be assigned — examples lower to the record's
        // full positional constructor, so a partial example is uncompilable
        // in the generated C# (#502).
        var fieldNames = new HashSet<string>(fields.Select(f => f.Name));
        foreach (var example in examples)
        {
            var assignedRoots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assignment in example.Assignments)
            {
                var rootField = assignment.Path[0];
                assignedRoots.Add(rootField);
                if (!fieldNames.Contains(rootField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidFieldAccess,
                        $"Example '{example.Name}' assigns unknown field '{rootField}' on {kind} '{name}'",
                        DiagnosticSeverity.Error,
                        assignment.Location));
                }
            }

            var missing = fields
                .Select(f => f.Name)
                .Where(f => !assignedRoots.Contains(f))
                .ToList();
            if (missing.Count > 0)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ExampleMissingField,
                    $"Example '{example.Name}' on {kind} '{name}' does not assign " +
                    $"field{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing.Select(m => $"'{m}'"))}; " +
                    "examples construct the full record, so every field must be assigned",
                    DiagnosticSeverity.Error,
                    example.Location));
            }
        }

        // Clean up type params
        foreach (var tp in typeParams)
            _typeParamsInScope.Remove(tp);

        // An example's type arguments name no type parameter: the example is
        // a static value of one instantiation. Its head is TRULIC2145's.
        foreach (var example in examples)
            foreach (var argument in example.Type?.TypeArgs ?? [])
                CheckTypeRef(argument);
    }

    /// <summary>
    /// Tag field types must be usable as C# attribute arguments — tags lower
    /// to attribute classes and their applications to attribute usages, where
    /// only compile-time-constant types are legal (#502). <c>Decimal</c>,
    /// <c>Uuid</c>, <c>LocalDateTime</c>, lists, and every other type are CS0181 at
    /// each application site, so reject them at the declaration in Trulic terms.
    /// </summary>
    private static readonly HashSet<string> AttributeLegalTagFieldTypes = new()
    {
        "String", "Integer", "Boolean"
    };

    private void CheckTag(TagDecl tag)
    {
        foreach (var field in tag.Fields)
        {
            if (!AttributeLegalTagFieldTypes.Contains(field.Type.Name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnsupportedTagFieldType,
                    $"Tag '{tag.Name}' declares field '{field.Name}' of type '{field.Type.Name}', which " +
                    "cannot be a C# attribute argument; tag fields must be String, Integer, or Boolean",
                    DiagnosticSeverity.Error,
                    field.Location));
            }
        }
    }

    /// <summary>
    /// #397 case 1: two implemented traits that both require the same underlying
    /// field at structurally incompatible types cannot both be satisfied by a
    /// single field. Reported once at the declaration, naming both traits and the
    /// two types and pointing at the <c>implement</c>-block resolution. Returns
    /// the set of <c>(trait, field)</c> requirements to suppress from per-trait
    /// conformance, so the conflict is the single diagnostic instead of ping-pong
    /// <c>TraitNotSatisfied</c> errors. A requirement redirected by an
    /// <c>implement</c> alias resolves to a distinct source, so aliasing one away
    /// is what clears the conflict.
    /// </summary>
    private HashSet<(string Trait, string Field)> ReportCrossTraitFieldConflicts(
        string capitalizedKind,
        string declName,
        SourceLocation declLocation,
        IReadOnlyList<ImplementBlock> implementBlocks,
        List<TraitDecl> traits)
    {
        var suppressed = new HashSet<(string, string)>();
        if (traits.Count < 2)
            return suppressed;

        // Group every trait requirement by the underlying source it resolves to:
        // the alias target when the trait maps it, otherwise the trait field name
        // (a direct field of that name). Two requirements sharing a source but
        // demanding incompatible types are the conflict.
        var bySource = new Dictionary<string, List<(string Trait, string Field, TypeRef Type)>>(StringComparer.Ordinal);
        foreach (var trait in traits)
        {
            var aliasMap = BuildAliasMap(trait, implementBlocks);
            foreach (var required in trait.Fields)
            {
                var source = aliasMap.TryGetValue(required.Name, out var path)
                    ? string.Join(".", path)
                    : required.Name;
                if (!bySource.TryGetValue(source, out var list))
                    bySource[source] = list = new();
                list.Add((trait.Name, required.Name, required.Type));
            }
        }

        foreach (var group in bySource.OrderBy(kvp => kvp.Key, StringComparer.Ordinal))
        {
            var source = group.Key;
            var reqs = group.Value;
            var pair = FindIncompatibleTraitPair(reqs);
            if (pair is null)
                continue;
            var (a, b) = pair.Value;

            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.CrossTraitFieldConflict,
                $"{capitalizedKind} '{declName}' implements traits '{a.Trait}' and '{b.Trait}' which both " +
                $"require '{source}' at incompatible types '{a.Type.Format()}' and '{b.Type.Format()}'; " +
                "map one via an `implement` block onto a distinct field",
                DiagnosticSeverity.Error,
                declLocation));

            foreach (var r in reqs)
                suppressed.Add((r.Trait, r.Field));
        }

        return suppressed;
    }

    /// <summary>
    /// The first pair of requirements from two different traits whose required
    /// types are structurally incompatible, or null when every shared-source
    /// requirement agrees.
    /// </summary>
    private static ((string Trait, string Field, TypeRef Type) A, (string Trait, string Field, TypeRef Type) B)?
        FindIncompatibleTraitPair(List<(string Trait, string Field, TypeRef Type)> reqs)
    {
        for (var i = 0; i < reqs.Count; i++)
            for (var j = i + 1; j < reqs.Count; j++)
            {
                if (string.Equals(reqs[i].Trait, reqs[j].Trait, StringComparison.Ordinal))
                    continue;
                if (!TypeRef.StructurallyEquals(reqs[i].Type, reqs[j].Type))
                    return (reqs[i], reqs[j]);
            }
        return null;
    }

    /// <summary>
    /// The trait-field → source-path map declared by the <c>implement</c> block
    /// for <paramref name="trait"/> (first-wins on a duplicate, itself reported by
    /// <see cref="CheckTraitConformance"/>).
    /// </summary>
    private static Dictionary<string, IReadOnlyList<string>> BuildAliasMap(
        TraitDecl trait, IReadOnlyList<ImplementBlock> implementBlocks)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var block = implementBlocks.FirstOrDefault(b => b.TraitName == trait.Name);
        if (block is not null)
            foreach (var mapping in block.Mappings)
                if (!map.ContainsKey(mapping.TraitField))
                    map[mapping.TraitField] = mapping.SourcePath;
        return map;
    }

    private void CheckTraitConformance(
        string kind,
        string capitalizedKind,
        string declName,
        SourceLocation declLocation,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<ImplementBlock> implementBlocks,
        TraitDecl trait,
        HashSet<(string Trait, string Field)> conflicted)
    {
        // Group-first so a duplicate field name (already reported by
        // CheckStructureDeclaration) doesn't crash the trait-conformance check.
        var fieldTypes = fields
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Type, StringComparer.Ordinal);

        // Check for implement block that maps trait fields to declaration fields
        var implementBlock = implementBlocks.FirstOrDefault(b => b.TraitName == trait.Name);
        var aliasMap = new Dictionary<string, IReadOnlyList<string>>();
        if (implementBlock is not null)
        {
            foreach (var mapping in implementBlock.Mappings)
            {
                if (aliasMap.ContainsKey(mapping.TraitField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for trait '{trait.Name}' on {kind} '{declName}' contains duplicate mapping for trait field '{mapping.TraitField}'",
                        DiagnosticSeverity.Error,
                        mapping.Location));
                }
                else
                {
                    aliasMap[mapping.TraitField] = mapping.SourcePath;
                }
            }
        }

        foreach (var required in trait.Fields)
        {
            // #397 case 1: a requirement flagged as a cross-trait conflict is
            // reported once at the declaration; suppress the per-trait error so
            // the author isn't ping-ponged between the two type demands.
            if (conflicted.Contains((trait.Name, required.Name)))
                continue;

            // #397 case 2 (keystone): an explicit `implement` mapping takes
            // precedence over a same-named direct field. Codegen emits the trait's
            // interface member from the alias unconditionally (EntityEmitter), so
            // the checker resolves the alias first and agrees with what is emitted
            // — resolving the checker/emitter disagreement.
            if (aliasMap.TryGetValue(required.Name, out var sourcePath))
            {
                var mappingLocation = implementBlock!.Mappings
                    .First(m => m.TraitField == required.Name).Location;

                // Flag shadowing when a same-named direct field also exists and
                // the alias redirects the trait's view elsewhere, so the divergence
                // is deliberate rather than an accident. An identity mapping
                // (`Field = Field`) onto that field shadows nothing.
                var isIdentityMapping = sourcePath.Count == 1
                    && string.Equals(sourcePath[0], required.Name, StringComparison.Ordinal);
                if (fieldTypes.ContainsKey(required.Name) && !isIdentityMapping)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitAliasShadowsField,
                        $"Implement block for trait '{trait.Name}' on {kind} '{declName}' maps trait field " +
                        $"'{required.Name}' to '{string.Join(".", sourcePath)}', shadowing the same-named " +
                        $"direct field '{required.Name}'; the trait's view uses the alias, not the direct field",
                        DiagnosticSeverity.Warning,
                        mappingLocation));
                }

                if (!fieldTypes.TryGetValue(sourcePath[0], out var rootType))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for '{trait.Name}' maps '{required.Name}' to '{string.Join(".", sourcePath)}', but field '{sourcePath[0]}' does not exist on {kind} '{declName}'",
                        DiagnosticSeverity.Error,
                        mappingLocation));
                }
                else
                {
                    // #463: existence alone is not conformance — the mapped
                    // path's resolved type must match the trait requirement.
                    // Paths that traverse a type whose fields the module can't
                    // see (a built-in, an unresolved import) stay unchecked, as
                    // before.
                    var mappedType = ResolveFieldPathType(rootType, sourcePath);
                    if (mappedType is not null &&
                        !TypeRef.StructurallyEquals(mappedType, required.Type))
                    {
                        _diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.TraitNotSatisfied,
                            $"{capitalizedKind} '{declName}' maps trait field '{required.Name}' to " +
                            $"'{string.Join(".", sourcePath)}' of type '{mappedType.Format()}' but " +
                            $"trait '{trait.Name}' requires '{required.Type.Format()}'",
                            DiagnosticSeverity.Error,
                            mappingLocation));
                    }
                }
            }
            // Direct field match. #463: compare the full parameterized type,
            // not just the outer name — `List<Money>` must not satisfy a trait
            // field requiring `List<Decimal>` (codegen emits the trait as a C#
            // interface, so the mismatch surfaces as an uncompilable .g.cs).
            else if (fieldTypes.TryGetValue(required.Name, out var actual))
            {
                if (!TypeRef.StructurallyEquals(actual, required.Type))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitNotSatisfied,
                        $"{capitalizedKind} '{declName}' field '{required.Name}' has type '{actual.Format()}' but trait '{trait.Name}' requires '{required.Type.Format()}'",
                        DiagnosticSeverity.Error,
                        declLocation));
                }
            }
            // Missing entirely
            else
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitNotSatisfied,
                    $"{capitalizedKind} '{declName}' is missing trait field '{required.Name}' required by '{trait.Name}'",
                    DiagnosticSeverity.Error,
                    declLocation));
            }
        }
    }

    /// <summary>
    /// Resolves the type at the end of a dotted field path whose first segment
    /// has type <paramref name="rootType"/>, walking shape/entity field
    /// declarations. Returns null when any intermediate type's fields are not
    /// visible (built-in, trait, unresolved), leaving that path unchecked.
    /// </summary>
    private TypeRef? ResolveFieldPathType(TypeRef rootType, IReadOnlyList<string> path)
    {
        var current = rootType;
        for (var i = 1; i < path.Count; i++)
        {
            var fields = _symbols.ResolveType(current.Name)?.Declaration switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => null
            };
            var next = fields?.FirstOrDefault(f => f.Name == path[i])?.Type;
            if (next is null)
                return null;
            current = next;
        }
        return current;
    }

    // -----------------------------------------------------------------------
    // Union / Error
    // -----------------------------------------------------------------------

    private void CheckUnion(UnionDecl union)
    {
        foreach (var tp in union.TypeParams)
            _typeParamsInScope.Add(tp);

        // A type case names a type as a field does (#1241, D8).
        foreach (var typeCase in union.TypeCases)
            CheckTypeRef(typeCase);

        foreach (var variant in union.Variants)
            foreach (var field in variant.Fields)
                CheckTypeRef(field.Type);
        CheckRepeatedCases("Union", union.Name, union.Variants);

        foreach (var entry in union.Transitions?.Entries ?? [])
            foreach (var param in entry.Params)
                CheckTypeRef(param.Type);
        CheckHandlesGroups(union.Transitions);

        foreach (var binding in (union.Transitions?.ForallBlocks ?? []).SelectMany(block => block.Bindings))
            if (binding.Type is not null)
                CheckTypeRef(binding.Type);

        foreach (var tp in union.TypeParams)
            _typeParamsInScope.Remove(tp);
    }

    /// <summary>
    /// An enum's members, discriminants and aliases each form a set (#353):
    /// a repeated member name (TRULIC2134), a discriminant two members share —
    /// written, or implied by the host numbering that continues from the
    /// previous member (TRULIC2135) — and an alias that repeats another
    /// member's alias or name (TRULIC2136). Each message names the member so
    /// the author can find it.
    /// </summary>
    private void CheckEnum(EnumDecl en)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var discriminants = new Dictionary<long, string>();
        var wireStrings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (member, value) in en.EffectiveDiscriminants())
        {
            if (!names.Add(member.Name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateEnumMember,
                    $"Enum '{en.Name}' declares member '{member.Name}' more than once.",
                    DiagnosticSeverity.Error,
                    member.Location));
            }

            if (value > EnumDecl.MaxDiscriminant)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EnumDiscriminantOutOfRange,
                    $"Enum member '{en.Name}.{member.Name}' has discriminant {value}, which exceeds {EnumDecl.MaxDiscriminant}, "
                    + "the largest value the host enum can hold."
                    + (member.Discriminant is null ? " It is implied by the previous member's value plus one." : ""),
                    DiagnosticSeverity.Error,
                    member.Location));
            }

            if (discriminants.TryGetValue(value, out var holder))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateEnumDiscriminant,
                    $"Enum member '{en.Name}.{member.Name}' has discriminant {value}, which member '{holder}' already has. "
                    + "Give one of them a distinct '= <integer>' discriminant.",
                    DiagnosticSeverity.Error,
                    member.Location));
            }
            else
            {
                discriminants[value] = member.Name;
            }
        }

        // Second pass over the wire strings, so an alias that repeats a LATER
        // member's name is reported too.
        foreach (var member in en.Members)
            if (!wireStrings.ContainsKey(member.Name))
                wireStrings[member.Name] = member.Name;
        foreach (var member in en.Members)
        {
            if (member.Alias is null)
                continue;
            if (string.IsNullOrWhiteSpace(member.Alias))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateEnumAlias,
                    $"Enum member '{en.Name}.{member.Name}' has an empty alias. "
                    + "An alias is the wire string Parse accepts and .text renders, so it must hold a non-blank value.",
                    DiagnosticSeverity.Error,
                    member.Location));
                continue;
            }
            // An alias spelled exactly like its own member adds no second
            // spelling, so it collides with nothing.
            if (string.Equals(member.Alias, member.Name, StringComparison.Ordinal))
                continue;
            if (wireStrings.TryGetValue(member.Alias, out var holder))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateEnumAlias,
                    $"Enum member '{en.Name}.{member.Name}' has alias \"{member.Alias}\", which already names member '{holder}'. "
                    + "Parse accepts every member name and alias, so each must be distinct.",
                    DiagnosticSeverity.Error,
                    member.Location));
            }
            else
            {
                wireStrings[member.Alias] = member.Name;
            }
        }
    }

    private void CheckError(ErrorDecl error)
    {
        foreach (var variant in error.Variants)
            foreach (var field in variant.Fields)
                CheckTypeRef(field.Type);
        CheckRepeatedCases("Error", error.Name, error.Variants);
    }

    /// <summary>
    /// A union or an error declares each case once (TRULIC2003): a case is a
    /// record in <c>Variants</c> and a member of the type, so a second case of
    /// one name declares both twice. Reported at each later case.
    /// </summary>
    private void CheckRepeatedCases(string kind, string owner, IReadOnlyList<UnionVariant> variants)
    {
        var first = new Dictionary<string, UnionVariant>(StringComparer.Ordinal);
        foreach (var variant in variants)
        {
            if (!first.TryGetValue(variant.Name, out var original))
            {
                first[variant.Name] = variant;
                continue;
            }
            var earlier = original.Location;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"{kind} '{owner}' declares the case '{variant.Name}' more than once; the first is at line {earlier.Line}.",
                DiagnosticSeverity.Error,
                variant.Location)
            {
                Help = "Remove this case, or rename it.",
            });
        }
    }

    // -----------------------------------------------------------------------
    // Function
    // -----------------------------------------------------------------------

    private void CheckFunction(FunctionDecl func)
    {
        // Param types
        foreach (var param in func.Params)
            CheckTypeRef(param.Type);

        // Return type
        CheckTypeRef(func.ReturnType);

        // Each channel of the rejects clause names an error decl (or a
        // built-in error like ExternFault), or one rejection: a member of an
        // error, or a name a constrained alias's check declares (#751).
        foreach (var channel in func.RejectsChannels)
            CheckRejectsChannel(func, channel);

        foreach (var binding in func.ForallBlocks.SelectMany(p => p.Bindings))
            if (binding.Type is not null)
                CheckTypeRef(binding.Type);

        // Capabilities. Only a contextual function's capabilities become
        // parameters of the emitted method.
        var clause = func.CapabilitiesClauseLocation ?? func.Location;
        if (func.Kind != FunctionKind.Contextual && func.Capabilities.Count > 0)
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidCapability,
                $"Function '{func.Name}' is {func.Kind.ToString().ToLowerInvariant()} and declares "
                    + $"`using [{string.Join(", ", func.Capabilities)}]`, but only a contextual function takes capabilities.",
                DiagnosticSeverity.Error,
                clause)
            {
                Help = $"Declare '{func.Name}' contextual, or delete the `using` clause.",
            });
        CheckCapabilityList(
            func.Capabilities,
            $"in function '{func.Name}'",
            cap => $"Function '{func.Name}' names capability '{cap}' more than once in its `using` clause.",
            clause);

        // Check with-expressions in body (skip for bodiless stdlib functions)
        if (func.Body is not null)
            CheckWithExpressionsInBlock(func.Body);
    }

    /// <summary>
    /// A <c>using</c> clause names declared capabilities, each once: each
    /// capability becomes one parameter of the emitted method, so a repeat
    /// declares the same parameter twice.
    /// </summary>
    private void CheckCapabilityList(
        IReadOnlyList<string> capabilities,
        string owner,
        Func<string, string> repeated,
        SourceLocation clauseLocation)
    {
        foreach (var cap in capabilities
            .Where(cap => !Capabilities.Declared.Contains(cap))
            .Distinct(StringComparer.Ordinal))
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidCapability,
                $"Unknown capability '{cap}' {owner}",
                DiagnosticSeverity.Error,
                clauseLocation)
            {
                Help = "Name a declared capability: "
                    + string.Join(", ", Capabilities.Declared.OrderBy(name => name, StringComparer.Ordinal)) + ".",
            });

        foreach (var cap in capabilities
            .Where(Capabilities.Declared.Contains)
            .GroupBy(cap => cap, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key))
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidCapability,
                repeated(cap),
                DiagnosticSeverity.Error,
                clauseLocation)
            {
                Help = $"Name '{cap}' once.",
            });
    }

    private void CheckTransitionsCapabilities(string host, TransitionsBlock? transitions)
    {
        if (transitions is null)
            return;

        // A decorating block's Capabilities holds the union's too; each is
        // checked in the clause that writes it.
        CheckCapabilityList(
            transitions.WrittenCapabilities ?? transitions.Capabilities,
            $"in transitions on '{host}'",
            cap => $"Transitions on '{host}' name capability '{cap}' more than once in their `using` clause.",
            transitions.Location);
    }

    // -----------------------------------------------------------------------
    // With-expression base validation. Its field names are
    // FieldNameAnalyzer's, over every position (#1353).
    // -----------------------------------------------------------------------

    private void CheckWithExpressionsInBlock(Block block)
    {
        foreach (var stmt in block.Statements)
            CheckWithExpressionsInNode(stmt);

        if (block.TrailingExpr is not null)
            CheckWithExpressionsInNode(block.TrailingExpr);
    }

    // This walk must reach every expression position — a with-expression
    // nested under member access, binary/unary operators, construct values,
    // list literals, table cells, emit/reject payloads, or a match-arm block
    // body that skips validation ships a base with no fields to codegen,
    // which emits an uncompilable .g.cs.
    private void CheckWithExpressionsInNode(AstNode node)
    {
        switch (node)
        {
            case WithExpr withExpr:
                CheckWithExpr(withExpr);
                CheckWithExpressionsInNode(withExpr.Base);
                foreach (var assignment in withExpr.Assignments)
                    CheckWithExpressionsInNode(assignment);
                break;
            case Block block:
                CheckWithExpressionsInBlock(block);
                break;
            case LetStatement let:
                CheckWithExpressionsInNode(let.Value);
                break;
            case ReturnStatement ret:
                CheckWithExpressionsInNode(ret.Value);
                break;
            case RejectStatement reject:
                CheckWithExpressionsInNode(reject.Error);
                break;
            case EmitStatement emit:
                CheckWithExpressionsInNode(emit.Event);
                break;
            case ExprStatement exprStmt:
                CheckWithExpressionsInNode(exprStmt.Expression);
                break;
            case IfStatement ifStmt:
                CheckWithExpressionsInNode(ifStmt.Condition);
                CheckWithExpressionsInBlock(ifStmt.ThenBlock);
                if (ifStmt.ElseBlock is not null)
                    CheckWithExpressionsInBlock(ifStmt.ElseBlock);
                break;
            case IfExpr ifExpr:
                CheckWithExpressionsInNode(ifExpr.Condition);
                CheckWithExpressionsInNode(ifExpr.ThenBranch);
                CheckWithExpressionsInNode(ifExpr.ElseBranch);
                break;
            case MatchExpr matchExpr:
                CheckWithExpressionsInNode(matchExpr.Subject);
                foreach (var arm in matchExpr.Arms)
                {
                    if (arm.Guard is not null)
                        CheckWithExpressionsInNode(arm.Guard);
                    CheckWithExpressionsInNode(arm.Body);
                }
                break;
            case CallExpr call:
                CheckWithExpressionsInNode(call.Target);
                foreach (var arg in call.Arguments)
                    CheckWithExpressionsInNode(arg);
                break;
            case BinaryExpr bin:
                CheckWithExpressionsInNode(bin.Left);
                CheckWithExpressionsInNode(bin.Right);
                break;
            case UnaryExpr un:
                CheckWithExpressionsInNode(un.Operand);
                break;
            case MemberAccessExpr member:
                CheckWithExpressionsInNode(member.Object);
                break;
            case IndexExpr index:
                CheckWithExpressionsInNode(index.Collection);
                CheckWithExpressionsInNode(index.Index);
                break;
            case ListExpr list:
                foreach (var element in list.Elements)
                    CheckWithExpressionsInNode(element);
                break;
            case SomeExpr some:
                CheckWithExpressionsInNode(some.Value);
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    CheckWithExpressionsInNode(assignment);
                break;
            case FieldAssignment fieldAssignment:
                CheckWithExpressionsInNode(fieldAssignment.Value);
                break;
            case IndexedFieldAssignment indexed:
                foreach (var segment in indexed.Segments)
                    if (segment.Index is not null)
                        CheckWithExpressionsInNode(segment.Index);
                CheckWithExpressionsInNode(indexed.Value);
                break;
            case TableExpr tableExpr:
                foreach (var row in tableExpr.Rows)
                {
                    foreach (var pattern in row.Patterns)
                        CheckWithExpressionsInNode(pattern);
                    CheckWithExpressionsInNode(row.Result);
                }
                break;
            case RoundedExpr rounded:
                CheckWithExpressionsInNode(rounded.Operand);
                break;
            case LambdaExpr lambda:
                CheckWithExpressionsInNode(lambda.Body);
                break;
        }
    }

    /// <summary>
    /// Whether a value of <paramref name="baseType"/> has no fields a
    /// <c>with</c> could set: a built-in (a scalar, a collection, an option,
    /// a result), an enum, an error or a whole union, whose
    /// <see cref="FieldlessKind"/> names it. A record, a case a pattern binds,
    /// a type parameter and a type analysis did not resolve are not.
    /// </summary>
    private static (bool Fieldless, UnionDecl? Union)? FieldlessKind(ModuleAnalysis analysis, BoundType baseType) =>
        baseType.Identity switch
        {
            BoundTypeIdentity.BuiltIn => (true, null),
            BoundTypeIdentity.Declared => analysis.DeclarationOf(baseType)?.Declaration switch
            {
                UnionDecl union => (true, union),
                EnumDecl or ErrorDecl => (true, null),
                _ => null,
            },
            _ => null,
        };

    /// <summary>A value's type as a <c>with</c> refusal names it: a map's
    /// entry in the entry rule's words (#1143), any other as written.</summary>
    private static string Described(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: "Entry" } && type.TypeArguments.Count == 2
            ? $"an entry of a `Map<{type.TypeArguments[0].Type.Format()}, {type.TypeArguments[1].Type.Format()}>`"
            : $"a `{type.Type.Format()}`";

    /// <summary>A case of <paramref name="union"/> a pattern binds with
    /// fields to copy, for the help line: the first inline case with a
    /// payload, else the first type case.</summary>
    private static string? CaseToCopy(UnionDecl union) =>
        union.Variants.FirstOrDefault(v => v.Fields.Count > 0)?.Name
        ?? (union.TypeCases.Count > 0 ? union.TypeCases[0].Name : null);

    private void CheckWithExpr(WithExpr withExpr)
    {
        // An alias over a record emits as a value that holds the record, with
        // no fields of its own, so a `with` over it copies nothing a field
        // names (review N4). Copy the record itself.
        if (_activeAnalysis is { } analysis
            && analysis.Typed.TypeOf(withExpr.Base) is { } baseType
            && analysis.ResolveBaseType(baseType) is { AliasHops: > 0 } aliased
            && analysis.DeclarationOf(aliased.Base)?.Declaration is (ShapeDecl or EntityDecl) and var record)
        {
            var kind = record is ShapeDecl ? "shape" : "entity";
            var recordName = aliased.Base.Type.Format();
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidFieldAccess,
                $"`with` copies a shape or an entity, and `{TrulicExpressionFormatter.Format(withExpr.Base)}` is a "
                + $"`{baseType.Type.Format()}`, an alias over the {kind} `{recordName}`: the alias has no fields to set.",
                DiagnosticSeverity.Error,
                withExpr.Location)
            {
                Help = $"bind the value as the {kind} first (`let r: {recordName} = …;`), then copy `r` with `with`.",
            });
            return;
        }

        // Nor has any other value but a record or the union case a pattern
        // binds: a scalar, a collection, an option, an enum, a whole union or
        // an alias over one passed here and failed the host compile.
        if (_activeAnalysis is { } typed
            && typed.Typed.TypeOf(withExpr.Base) is { } valueType
            && typed.ResolveBaseType(valueType) is { } resolvedValue
            && FieldlessKind(typed, resolvedValue.Base) is { } fieldless)
        {
            var aliasClause = resolvedValue.AliasHops > 0
                ? $", an alias over `{resolvedValue.Base.Type.Format()}`"
                : fieldless.Union is not null ? ", a union" : string.Empty;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidFieldAccess,
                $"`with` copies a shape or an entity, and `{TrulicExpressionFormatter.Format(withExpr.Base)}` is "
                + $"{Described(valueType)}{aliasClause}, which has no fields to set.",
                DiagnosticSeverity.Error,
                withExpr.Location)
            {
                Help = fieldless.Union is { } union && CaseToCopy(union) is { } caseName
                    ? $"`with` needs a shape or an entity: match the value and copy the case a pattern binds "
                      + $"(`{caseName} {char.ToLowerInvariant(caseName[0])} => {char.ToLowerInvariant(caseName[0])} with {{ … }}`)."
                    : "`with` needs a shape or an entity; build the new value itself.",
            });
            return;
        }
    }

    // -----------------------------------------------------------------------
    // Rejection channels (#751)
    // -----------------------------------------------------------------------

    private ModuleDecl? _checkedModule;
    private VariantDomainIndex? _channelIndex;

    /// <summary>The variant domains the checked module can name, alias
    /// rejections included: the scope its <c>rejects</c> clauses resolve
    /// in.</summary>
    private VariantDomainIndex ChannelIndex() =>
        _channelIndex ??= DomainsOf(_checkedModule?.Name)
            ?? VariantDomains.BuildIndex(_checkedModule!, _allModules, _moduleLookup);

    /// <summary>The channels <paramref name="func"/> declares, resolved in
    /// the scope of the module that declares it.</summary>
    private ChannelSet ChannelsOf(FunctionDecl func, string? declaringModule) =>
        RejectionChannels.Of(func, DomainsOf(declaringModule) ?? ChannelIndex());

    private void CheckRejectsChannel(FunctionDecl func, TypeRef channel)
    {
        var entry = RejectionChannels.Resolve(channel, ChannelIndex());
        switch (entry.Problem)
        {
            case ChannelProblem.None:
                // A qualified owner resolved as a rejection owner, whose
                // qualifier may be the module's own name.
                if (entry.Member is null && !channel.Name.Contains('.'))
                    CheckTypeRef(channel, includeErrorTypes: true);
                break;

            case ChannelProblem.NotAnError:
                // A qualified name is NotAnError only where its owner resolved
                // to a declaration that is no error.
                var qualified = channel.Name.Contains('.');
                if (!qualified)
                    CheckTypeRef(channel, includeErrorTypes: true);
                var resolved = qualified ? null : _symbols.ResolveType(channel.Name, includeErrorTypes: true);
                if (qualified
                    || resolved is not null
                    && resolved.Declaration is not ErrorDecl
                    && !IsBuiltInErrorType(resolved))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TypeMismatch,
                        $"Function '{func.Name}' rejects type '{channel.Name}' which is not an error declaration",
                        DiagnosticSeverity.Error,
                        channel.Location));
                }
                break;

            case ChannelProblem.AliasAsWhole:
            {
                var alias = entry.Candidates[0];
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownRejectionChannel,
                    $"Function '{func.Name}' rejects '{channel.Name}', which is a type with checks, not an "
                    + "error type. A rejects clause names each rejection of the type it can reject with.",
                    DiagnosticSeverity.Error,
                    channel.Location)
                {
                    Help = "Write " + string.Join(" | ", alias.EffectiveVariants.Select(v => $"{channel.Name}.{v.Name}")) + ".",
                });
                break;
            }

            case ChannelProblem.UnknownType:
            {
                var typo = entry.Owner!.Value;
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownRejectionChannel,
                    $"Function '{func.Name}' rejects '{channel.Name}', but '{typo.OwnerPrefix}' names module "
                    + $"'{entry.OwnerModule}', which declares no '{typo.OwnerType}'.",
                    DiagnosticSeverity.Error,
                    channel.Location));
                break;
            }

            case ChannelProblem.UnknownOwner:
            {
                var hidden = entry.Owner!.Value;
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UndefinedType,
                    $"Function '{func.Name}' rejects '{channel.Name}', but '{hidden.OwnerPrefix}' does not bring "
                    + $"'{hidden.OwnerType}' into scope.",
                    DiagnosticSeverity.Error,
                    channel.Location)
                {
                    Help = "A qualifier reaches only the names its import brings in.",
                });
                break;
            }

            case ChannelProblem.UnresolvedOwner:
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UndefinedType,
                    $"Function '{func.Name}' rejects '{channel.Name}', but '{entry.Owner!.Value.Owner}' is not a declared error type.",
                    DiagnosticSeverity.Error,
                    channel.Location));
                break;

            case ChannelProblem.UnknownMember:
            {
                var dot = channel.Name.LastIndexOf('.');
                var owner = channel.Name.Substring(0, dot);
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownRejectionChannel,
                    entry.Candidates.Count == 0
                        ? $"Function '{func.Name}' rejects '{channel.Name}', but '{owner}' is not an error type "
                          + "or a type with checks that name a rejection of their own."
                        : $"Function '{func.Name}' rejects '{channel.Name}', but '{owner}' declares no "
                          + $"rejection '{channel.Name.Substring(dot + 1)}'.",
                    DiagnosticSeverity.Error,
                    channel.Location)
                {
                    Help = entry.Candidates.Count == 0
                        ? null
                        : $"'{owner}' declares: "
                          + string.Join(", ", entry.Candidates[0].EffectiveVariants.Select(v => v.Name)) + ".",
                });
                break;
            }

            case ChannelProblem.Ambiguous:
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.AmbiguousRejection,
                    $"Function '{func.Name}' rejects '{channel.Name}', which "
                    + string.Join(" and ", entry.Candidates.Select(c => $"'{c.Name}'"))
                    + " each declare. Name the type the rejection belongs to.",
                    DiagnosticSeverity.Error,
                    channel.Location)
                {
                    Help = "Write " + string.Join(" or ", entry.Candidates.Select(c => $"{c.Name}.{channel.Name}")) + ".",
                });
                break;
        }
    }

    /// <summary>
    /// The braced heads of <paramref name="module"/> that name an alias's or
    /// a record's rejection (<see cref="RejectionHeads.OwnedRejectionAt"/>),
    /// <c>Code.Worse { Foo: 1 }</c> or <c>Worse {}</c>, each with the kind it
    /// names. Every place a head is written is read: a function's checks and
    /// <c>reject</c> statements, its verify rows under a clause, and an
    /// alias's or a record's checks, which TRULIC2172 refuses (or TRULIC2176
    /// for another module's private owner); and an alias's verify rows, which
    /// TRULIC2004 refuses whatever their payload. Only at these heads does
    /// CheckConstruction leave out TRULIC2001.
    /// </summary>
    private List<(ConstructExpr Head, RejectionForm Form, RejectionKind Kind, bool Refused)> BracedOwnedHeads(ModuleDecl module)
    {
        if (_bracedOwnedHeads is not null)
            return _bracedOwnedHeads;
        var found = new List<(ConstructExpr, RejectionForm, RejectionKind, bool)>();
        if (_activeAnalysis is not { } analysis)
            return found;
        var scope = analysis.RejectionScope;
        foreach (var declaration in module.Declarations)
        {
            RejectionHeadSite site;
            IEnumerable<AstNode> heads;
            IEnumerable<AstNode> rows = [];
            switch (declaration)
            {
                case FunctionDecl f:
                    var channels = RejectionChannels.Of(f, analysis.RejectionDomains);
                    site = new RejectionHeadSite(Channels: channels, BareFunctions: analysis.BareFunctionNames);
                    // With no clause a row names no channel (TRULIC2007).
                    heads = f.Checks.Select(c => c.RejectsExpr)
                        .Concat(f.Body is null ? [] : RejectionSites.FindRejectStatements(f.Body).Select(r => r.Error))
                        .Concat(channels.IsEmpty
                            ? []
                            : f.VerifyBlocks.SelectMany(b => b.Assertions).Select(a => a.Expected.RejectsValue).OfType<AstNode>());
                    break;
                case TypeAliasDecl a:
                    site = new RejectionHeadSite(OwnType: CheckedType.Of(a), OwnModule: module.Name);
                    heads = a.Checks.Select(c => c.RejectsExpr);
                    rows = a.VerifyBlocks.SelectMany(b => b.Assertions).Select(r => r.Expected.RejectsValue).OfType<AstNode>();
                    break;
                default:
                    if (CheckedType.OfRecord(declaration) is not { } record)
                        continue;
                    site = new RejectionHeadSite(OwnType: record, OwnModule: module.Name);
                    heads = record.Checks.Select(c => c.RejectsExpr);
                    break;
            }
            foreach (var (head, refused) in heads.Select(h => (h, true)).Concat(rows.Select(h => (h, false))))
                foreach (var leaf in declaration is FunctionDecl ? Binding.ResultFlow.Leaves(head) : [head])
                    if (leaf is ConstructExpr braced
                        && RejectionForms.Resolve(braced) is { } form
                        && RejectionHeads.OwnedRejectionAt(braced, site, scope) is { } kind)
                        found.Add((braced, form, kind, refused));
        }
        return _bracedOwnedHeads = found;
    }

    private List<(ConstructExpr Head, RejectionForm Form, RejectionKind Kind, bool Refused)>? _bracedOwnedHeads;

    /// <summary>
    /// TRULIC2172: a braced head that names an alias's or a record's rejection
    /// (<see cref="BracedOwnedHeads"/>) builds a payload the rejection does not
    /// carry. Another module's private owner is left to TRULIC2176, and a head
    /// where an error already stands, such as an inline name's TRULIC2003, has
    /// that one error.
    /// </summary>
    private void CheckBracedOwnedRejections(ModuleDecl module)
    {
        if (_activeAnalysis is not { } analysis)
            return;
        foreach (var (head, form, kind, refused) in BracedOwnedHeads(module))
        {
            if (!refused || analysis.RejectionScope.Domains.IsForeignPrivate(kind.Group)
                || _diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Location == head.Location))
                continue;
            var named = form.Owner is null ? form.Variant : $"{form.Owner}.{form.Variant}";
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.RejectionMessageAsPayload,
                $"Rejection '{named}' carries no fields: the rejection of an alias or a record is named, never built.",
                DiagnosticSeverity.Error,
                head.Location)
            {
                Help = $"Write `{named}`.",
            });
        }
    }

    /// <summary>
    /// TRULIC2172 (#751): an alias's own rejection is named, never built. The
    /// text a check writes after the name is the check's message, so a verify
    /// row, a function check, a body reject or a match arm that writes <c>WireId.OutOfRange("…")</c> states a
    /// payload the rejection does not carry.
    /// </summary>
    private void CheckRejectionMessages(ModuleDecl module)
    {
        var index = ChannelIndex();
        foreach (var decl in module.Declarations)
        {
            IEnumerable<VerifyBlock> blocks = decl switch
            {
                FunctionDecl f => f.VerifyBlocks,
                TypeAliasDecl a => a.VerifyBlocks,
                _ => [],
            };
            // A function's row names the member its clause carries, whatever
            // a union of the same case name declares.
            var channels = decl is FunctionDecl function && _activeAnalysis is { } analysis
                ? RejectionChannels.Of(function, analysis.RejectionDomains)
                : null;
            if (decl is FunctionDecl checkedFunction)
                foreach (var check in checkedFunction.Checks)
                    foreach (var head in Binding.ResultFlow.Leaves(check.RejectsExpr))
                        if (head is CallExpr { Arguments.Count: > 0 }
                            && _activeAnalysis is { } active && !RejectionHeads.ReadsValue(head, active)
                            && RejectionHeads.OwnedRejectionAt(head,
                                new RejectionHeadSite(Channels: channels, BareFunctions: active.BareFunctionNames),
                                active.RejectionScope) is { } owned && !active.RejectionDomains.IsForeignPrivate(owned.Group))
                            ReportMessageAsPayload(head, index, channels);
            foreach (var block in blocks)
                foreach (var assertion in block.Assertions)
                    if (assertion.Expected.RejectsValue is { } value)
                        ReportMessageAsPayload(value, index, channels);
            if (decl is FunctionDecl { Body: { } body } bodyFunction)
            {
                if (_activeAnalysis is { } active && channels is { HasProblem: false })
                {
                    var site = new RejectionHeadSite(Channels: channels, BareFunctions: active.BareFunctionNames);
                    foreach (var reject in RejectionSites.FindRejectStatements(body))
                    {
                        foreach (var head in Binding.ResultFlow.Leaves(reject.Error))
                        {
                            if (head is not CallExpr { Arguments.Count: > 0 } call
                                || RejectionForms.Resolve(head) is not { } form
                                || channels.IsEmpty && form.Owner is null
                                || RejectionHeads.ReadsValue(head, active)
                                || RejectionHeads.BareCallClash(head, bodyFunction, active) is not null
                                || RejectionHeads.OwnedRejectionAt(head, site, active.RejectionScope) is not { } owned
                                || active.RejectionDomains.IsForeignPrivate(owned.Group)
                                || _diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Location == head.Location))
                                continue;
                            ReportMessageAsPayload(call, owned.Group.Name, owned.Variant.Name, form.Spelling);
                        }
                    }
                }
                WalkArms(body);
            }
        }

        void WalkArms(AstNode node)
        {
            if (node is MatchExpr match)
            {
                ReportUnhandledAliasMatch(match);
                foreach (var arm in match.Arms)
                    ReportMessageAsPayload(arm.Pattern, index);
            }
            foreach (var child in AstWalk.Children(node))
                WalkArms(child);
        }
    }

    /// <summary>
    /// TRULIC2170 (#751): over <c>match Band(i)</c>, where the alias's checks
    /// name two owners' members of one name, a bare arm names two rejections.
    /// A qualified arm (<c>Low.Bad</c>) names one and is the handling form's.
    /// </summary>
    private void ReportUnhandledAliasMatch(MatchExpr match)
    {
        if (RejectionSites.HandlingOf(match) is not { Owners: not null } handling)
            return;
        foreach (var (arm, i) in match.Arms.Select((arm, i) => (arm, i)))
        {
            if (RejectionSites.IsValueArm(handling, arm.Pattern, _activeAnalysis)
                || MatchArmSubsumption.VariantName(arm.Pattern) is not { } variant
                || RejectionSites.OwnersSharing(handling, variant) is not { Count: > 0 } sharing
                || RejectionSites.QualifierOf(arm.Pattern) is not null)
                continue;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AmbiguousRejection,
                $"Match arm {i + 1} names '{variant}', which "
                + string.Join(" and ", sharing.Select(o => $"'{o.Errors.Name}'"))
                + $" each declare as a rejection of '{handling.Success.Name}'. Name the owner the arm handles.",
                DiagnosticSeverity.Error,
                arm.Pattern.Location)
            {
                Help = "Write " + string.Join(" or ", sharing.Select(o => $"{o.Errors.Name}.{variant}")) + ".",
            });
        }
    }

    private void ReportMessageAsPayload(AstNode written, VariantDomainIndex index, ChannelSet? channels = null)
    {
        if (written is not CallExpr { Arguments.Count: > 0 } call)
            return;
        if (channels is not null && _activeAnalysis is { } rowAnalysis
            && RejectionHeads.RefusesForeignOwnedRow(
                RejectionForms.ResolveTarget(written, channels, rowAnalysis.RejectionScope), true))
            return;
        VariantDomain? owner = null;
        string? variant = null;
        if (channels is { IsEmpty: false } && _activeAnalysis is { } analysis
            && RejectionHeads.OwnedRejectionAt(call, new RejectionHeadSite(Channels: channels), analysis.RejectionScope) is { } carried)
        {
            owner = carried.Group;
            variant = carried.Variant.Name;
        }
        else switch (call.Target)
        {
            case QualifiedIdentifierExpr { Parts.Count: >= 2 } path
                when OwnerSegment(path) is { } ownerName
                     && index.AliasRejectionsOf(ownerName) is { } alias && alias.Declares(path.Parts[^1])
                     && RejectionForms.DeclaredErrorDomainFor(ownerName, index) is null:
                owner = alias;
                variant = path.Parts[^1];
                break;
            case IdentifierExpr id
                when index.CaseCandidates(id.Name) is { Domains.Count: 0, AliasRejections: [var bare, ..] }:
                owner = bare;
                variant = id.Name;
                break;
        }
        if (owner is not null && variant is not null)
            ReportMessageAsPayload(call, owner.Name, variant);

        // A match arm reaches this check after the rewriter has re-rooted it
        // at the owner's `Variants` holder (`WireId.Variants.OutOfRange`), and
        // the emitted owner may carry its namespace.
        static string? OwnerSegment(QualifiedIdentifierExpr path)
        {
            if (!string.Equals(path.Parts[^2], "Variants", StringComparison.Ordinal))
                return path.Parts[^2];
            if (path.Parts.Count < 3)
                return null;
            var emitted = path.Parts[^3];
            return emitted[(emitted.LastIndexOf('.') + 1)..];
        }
    }

    private void ReportMessageAsPayload(CallExpr call, string owner, string variant, string? bodySpelling = null)
    {
        var member = $"{owner}.{variant}";
        var message = bodySpelling is null
            ? $"'{member}' is named, not built: the text after it in the type's check is the check's message, not a payload."
            : $"'{member}' gets its message from the check that declares it. Write the member alone, without arguments.";
        var diagnostic = new Diagnostic(
            DiagnosticCodes.RejectionMessageAsPayload,
            message,
            DiagnosticSeverity.Error,
            call.Location)
        {
            Help = $"Write `{bodySpelling ?? member}` without the parentheses.",
        };
        _diagnostics.Add(diagnostic);
        if (bodySpelling is not null)
            DeferredRejectionDiagnostics[diagnostic] = call;
    }

    /// <summary>
    /// An inline rejection name is a real error member (#751), so it may not
    /// share its name with an error type, an error member the module can see,
    /// or a member the alias's emitted type already has: a bare spelling would
    /// name two things (TRULIC2003). Its own record may not take the name of a
    /// member it declares either (<see cref="Trulic.Compiler.CodeGen.TypeEmitter.InlineRejectionRecordMembers"/>).
    /// The rejection is a static member of the alias's <c>record struct</c>,
    /// which may not hold a member named <c>Clone</c>
    /// (<see cref="Trulic.Compiler.CodeGen.CommonEmitter.RecordForbiddenMember"/>).
    /// </summary>
    private void CheckInlineRejectionNames(TypeAliasDecl alias) =>
        CheckInlineRejectionNames("Alias", alias.Name, alias.Checks, inRecord: true,
            [.. Trulic.Compiler.CodeGen.TypeEmitter.ReservedNames,
             .. Trulic.Compiler.CodeGen.TypeEmitter.GeneratedTypeNames(
                 alias.Name, RejectionForms.OwnerKey(_checkedModule?.Name, alias.Name), alias.Checks, DeclaredOwner),
             .. Trulic.Compiler.CodeGen.TypeEmitter.InlineRejectionRecordMembers],
            "is a name the alias already has as a type");

    /// <summary>
    /// A shape's or an entity's inline rejection is scoped to the record as an
    /// alias's is to the alias (<c>Account.Negative</c>), so the same rule
    /// holds, against the names the record already has: its fields, its
    /// examples, the members its emitted type holds, the nested types its
    /// checks generate, the members of the rejection's own record and the
    /// record itself. A field named like a nested type is the field's
    /// refusal (<see cref="HostMemberNameAnalyzer"/>). The names follow the
    /// class that holds the rejection: a generic record's rejections sit on
    /// its non-generic companion with its examples and nested types, apart
    /// from the generic record's fields and parser, and a block's
    /// <c>Command</c> exists only where the block generates it. The record
    /// implements <c>CompareTo</c> explicitly, so it holds no member of that
    /// name. A non-generic record holds the rejection as a static member, so
    /// <c>Clone</c> is refused there and free on a generic record's companion.
    /// </summary>
    private void CheckInlineRejectionNames(AstNode record)
    {
        if (AliasRejectionKinds.CheckedRecordOf(record) is not { } owner)
            return;
        var (examples, reserved, transitions, typeParams) = record switch
        {
            ShapeDecl shape => (shape.Examples, Trulic.Compiler.CodeGen.ShapeEmitter.ReservedNames, shape.Transitions, shape.TypeParams),
            EntityDecl entity => (entity.Examples, Trulic.Compiler.CodeGen.EntityEmitter.ReservedNames, entity.Transitions, entity.TypeParams),
            _ => throw new InvalidOperationException(),
        };
        var taken = new HashSet<string>(StringComparer.Ordinal);
        if (typeParams.Count == 0)
        {
            taken.UnionWith(reserved);
            foreach (var field in owner.Fields)
                taken.Add(field.Name);
        }
        taken.UnionWith(Trulic.Compiler.CodeGen.TypeEmitter.GeneratedTypeNames(
            owner.Name, RejectionForms.OwnerKey(_checkedModule?.Name, owner.Name), owner.Checks, DeclaredOwner));
        taken.UnionWith(Trulic.Compiler.CodeGen.TypeEmitter.InlineRejectionRecordMembers);
        foreach (var example in examples)
            taken.Add(example.Name);
        if (transitions is not null && TransitionOwnership.GeneratesCommands(transitions, typeParams))
            taken.Add(TransitionOwnership.CommandUnion);
        var kind = owner.Kind == "shape" ? "Shape" : "Entity";
        CheckInlineRejectionNames(kind, owner.Name, owner.Checks, inRecord: typeParams.Count == 0, taken,
            $"is a name the {owner.Kind} already has");
    }

    /// <param name="inRecord">Whether the rejection's static member sits in a
    /// C# record, where <c>Clone</c> is not a legal member name.</param>
    private void CheckInlineRejectionNames(
        string kind, string owner, IReadOnlyList<CheckClause> checks, bool inRecord, HashSet<string> taken, string takenClause)
    {
        if (_checkedModule is null)
            return;
        var index = ChannelIndex();
        var errors = index.Visible.Where(d => d.IsError).ToList();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var lowered = kind.ToLowerInvariant();
        foreach (var check in checks)
        {
            if (RejectionForms.Resolve(check.RejectsExpr) is not { Owner: null } form
                || !reported.Add(form.Variant))
                continue;
            if (taken.Contains(form.Variant)
                || string.Equals(form.Variant, owner, StringComparison.Ordinal))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{kind} '{owner}' names the rejection '{form.Variant}', which {takenClause}.",
                    DiagnosticSeverity.Error,
                    check.RejectsExpr.Location)
                {
                    Help = $"Rename the rejection, for example `{owner}{form.Variant}`.",
                });
                continue;
            }
            if (inRecord && string.Equals(form.Variant, CommonEmitter.RecordForbiddenMember, StringComparison.Ordinal))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{kind} '{owner}' names the rejection '{form.Variant}', a name C# does not allow for a member of a "
                    + $"record, and the rejection is a member of the record '{owner}' emits as.",
                    DiagnosticSeverity.Error,
                    check.RejectsExpr.Location)
                {
                    Help = $"Rename the rejection, for example `{owner}{form.Variant}`.",
                });
                continue;
            }
            // The rejection's static member, in the record, the struct or the
            // companion, would hide the member `object` gives (CS0108).
            if (CommonEmitter.HiddenObjectMembers.Contains(form.Variant))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{kind} '{owner}' names the rejection '{form.Variant}', whose static member would hide the member "
                    + $"'{form.Variant}' that 'object' gives the class holding it (CS0108).",
                    DiagnosticSeverity.Error,
                    check.RejectsExpr.Location)
                {
                    Help = $"Rename the rejection, for example `{owner}{form.Variant}`.",
                });
                continue;
            }
            // `rejects Neg("…")` beside a function `Neg` reads as a call to
            // the function (review N7): a name clash, not a call error.
            if (BareFunctionNames().Contains(form.Variant))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{kind} '{owner}' names the rejection '{form.Variant}', which is also a function.",
                    DiagnosticSeverity.Error,
                    check.RejectsExpr.Location)
                {
                    Help = $"Rename the rejection, for example `{owner}{form.Variant}`, or the function.",
                });
                continue;
            }
            // A declaration's own names collide only with a type the module can
            // name: another module's private error is none.
            var clash = errors.FirstOrDefault(e => string.Equals(e.Name, form.Variant, StringComparison.Ordinal)
                && !index.IsForeignPrivate(e));
            var member = clash is null
                ? index.CaseCandidates(form.Variant).Domains.FirstOrDefault(e => e.IsError)
                : null;
            if (clash is null && member is null)
                continue;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                clash is not null
                    ? $"{kind} '{owner}' names the rejection '{form.Variant}', which is also an error type."
                    : $"{kind} '{owner}' names the rejection '{form.Variant}', which is also a member of "
                      + $"error '{member!.Name}'.",
                DiagnosticSeverity.Error,
                check.RejectsExpr.Location)
            {
                Help = member is not null
                    ? $"Name the declared member, `rejects {member.Name}.{form.Variant}`, or rename the {lowered}'s rejection."
                    : $"Rename the {lowered}'s rejection.",
            });
        }
    }

    /// <summary>The commands' checks and <c>otherwise</c> of a transitions
    /// block. A fact's bare check is <see cref="TransitionFacts"/>'s, with
    /// the same code; a fact's check that reads a value is judged as a
    /// command's is.</summary>
    private void CheckBareMembers(TransitionsBlock? transitions, IReadOnlyList<FieldDecl>? fields = null)
    {
        if (transitions is null)
            return;
        if (_activeAnalysis is { } analysis)
            foreach (var fact in transitions.Handles.SelectMany(group => group.Facts))
                CheckWrittenOwners($"fact '{fact.Name}'",
                    fact.Arrows.SelectMany(arrow => arrow.Checks).Select(check => check.RejectsExpr)
                        .Where(payload => TransitionRejections.ReadsAValue(payload, analysis.Typed)),
                    valueRejects: true);
        foreach (var entry in transitions.Entries)
        {
            var raised = entry.Arrows
                .SelectMany(arrow => arrow.Checks.Select(check => check.RejectsExpr))
                .Concat(entry.OtherwiseRejects is { } otherwise ? [otherwise] : [])
                .ToList();
            CheckBareMembers($"transition '{entry.Name}'", raised);
            // A decorating block's clauses raise too: the shape's entry
            // rejects through them after the union's entry succeeds.
            CheckWrittenOwners($"transition '{entry.Name}'",
                raised.Concat(entry.Clauses?.Checks.Select(check => check.RejectsExpr) ?? []), ownerNamedElsewhere: true,
                fields: fields, valueRejects: true);
        }
    }

    /// <summary>
    /// A qualified head in a position no <c>rejects</c> clause closes — a
    /// command's check or <c>otherwise rejects</c>, a decorating block's
    /// check, an alias's or a record's check — names the error it raises by
    /// its owner alone, so the head is judged in the writing module's scope
    /// (<see cref="RejectionHeads.Judge(RejectionForm, ChannelSet, RejectionScope)"/>)
    /// before anything is emitted from it (language reference §4.2). An owner
    /// no visible type declares — one its qualifier does not bring in among
    /// them — is TRULIC2001 at the head, and a member the owner does not
    /// declare is TRULIC3004 at the head, the codes a row draws for the same
    /// two defects. The positions a clause closes (a function's, an extern's,
    /// a fact group's) are judged against their channels by
    /// <c>ContractValidator</c>. Each head is reported once, so a decorated
    /// union's entry the shape's block takes over does not repeat the union's.
    /// <paramref name="ownerNamedElsewhere"/> is set for a transitions block,
    /// whose unqualified unknown owner the transition rules already name.
    /// In a record's check (<paramref name="fields"/>) and a transition
    /// (<paramref name="valueRejects"/>), a head the binder reads as a value
    /// (<see cref="TransitionRejections.ReadsAValue"/>, D38) names no owner and
    /// is judged as a value (<see cref="ValueRejection"/>).
    /// </summary>
    private void CheckWrittenOwners(
        string subject, IEnumerable<AstNode> heads, bool ownerNamedElsewhere = false,
        IReadOnlyList<FieldDecl>? fields = null, bool valueRejects = false)
    {
        if (_checkedModule is null)
            return;
        foreach (var head in heads)
        {
            var analysis = _activeAnalysis ?? _analysis;
            if ((fields is not null || valueRejects) && analysis is not null
                && TransitionRejections.ReadsAValue(head, analysis.Typed))
            {
                if (ValueRejection(subject, head, analysis, valueRejects) is { } refused
                    && (_ownerReported ??= []).Add(head.Location))
                    _diagnostics.Add(refused);
                continue;
            }
            if (RejectionForms.Resolve(head) is not { Owner: not null } form)
                continue;
            var judged = RejectionHeads.Judge(form, ChannelSet.Empty, _activeAnalysis!.RejectionScope);
            var diagnostic = judged.Verdict switch
            {
                HeadVerdict.UnknownOwner when form.OwnerPrefix is not null || !ownerNamedElsewhere =>
                    RejectionHeads.UnknownOwner(form, subject, head.Location),
                HeadVerdict.UnknownMember => new Diagnostic(
                    DiagnosticCodes.ClosedRejectionSetViolation,
                    $"Rejection '{form.Variant}' is not a variant of '{form.Owner}' in {subject}.",
                    DiagnosticSeverity.Error,
                    head.Location)
                {
                    Help = judged.WrittenOwner is { } owner
                        ? $"'{form.Owner}' declares: " + string.Join(", ", owner.EffectiveVariants.Select(v => v.Name)) + "."
                        : null,
                },
                _ => null,
            };
            if (diagnostic is not null && (_ownerReported ??= []).Add(head.Location))
                _diagnostics.Add(diagnostic);
        }
    }

    private HashSet<SourceLocation>? _ownerReported;

    /// <summary>
    /// A rejection the binder reads as a value (D38). A value the table could
    /// not type is the member rule's (TRULIC2123, TRULIC2002), and this
    /// answers null. A record's check rejects with a rejection, not a value
    /// (TRULIC2123). A transition rejects with the value when its type is a
    /// declared error, through any alias chain
    /// (<see cref="TransitionRejections.ValueError"/>); a value of a built-in
    /// error is TRULIC2059, as a built-in owner is, and a value of any other
    /// type is TRULIC2103.
    /// </summary>
    private static Diagnostic? ValueRejection(string subject, AstNode head, ModuleAnalysis analysis, bool transition)
    {
        if (analysis.Typed.TypeOf(head) is not { } value)
            return null;
        var spelled = RejectionForms.Resolve(head)?.Spelling ?? CodeGen.TrulicExpressionFormatter.Format(head);
        var field = (head is CallExpr call ? call.Target : head) switch
        {
            QualifiedIdentifierExpr path when analysis.Typed.PathHeadSymbolOf(path) is Analysis.Binding.Symbol.Field => path.Parts[0],
            IdentifierExpr name when analysis.Typed.SymbolOf(name) is Analysis.Binding.Symbol.Field => name.Name,
            _ => null,
        };
        var reads = field is null ? "reads a value" : $"reads its field '{field}', a value";
        if (!transition)
            return new Diagnostic(
                DiagnosticCodes.UndeclaredMember,
                $"Rejection '{spelled}' in {subject} {reads}; a check rejects with a rejection.",
                DiagnosticSeverity.Error,
                head.Location)
            {
                Help = field is null ? null : $"Rename the field '{field}', or name the rejection without it.",
            };
        if (TransitionRejections.ValueError(value, analysis) is not null)
            return null;
        var help = field is null
            ? "Reject with a member of a declared error."
            : $"Reject with a member of a declared error, or rename the field '{field}'.";
        if (TransitionRejections.BuiltInError(value, analysis) is { } builtIn)
            return new Diagnostic(
                DiagnosticCodes.BuiltInTransitionRejectionType,
                $"Rejection '{spelled}' in {subject} {reads} of the built-in error '{builtIn.Name}'; "
                    + "a transition rejects with a declared error.",
                DiagnosticSeverity.Error,
                head.Location)
            {
                Help = help,
            };
        return new Diagnostic(
            DiagnosticCodes.NonErrorTransitionRejectionType,
            $"Rejection '{spelled}' in {subject} {reads} of type '{value.Type.Format()}', which is not a declared error; "
                + "a transition rejects with a declared error.",
            DiagnosticSeverity.Error,
            head.Location)
        {
            Help = help,
        };
    }

    /// <summary>
    /// A transitions block declares no error type: its error is the one its
    /// checks name, so a command's check or <c>otherwise rejects</c> that
    /// writes a bare form names none (TRULIC2095, language reference §4.2),
    /// as a fact's check does (<see cref="TransitionFacts"/>). Every bare form
    /// is refused, whatever it names. The help writes each declared error
    /// that has a member of that name.
    /// </summary>
    private void CheckBareMembers(string subject, IEnumerable<AstNode> forms)
    {
        if (_checkedModule is null)
            return;
        var analysis = _activeAnalysis ?? _analysis;
        var index = ChannelIndex();
        foreach (var head in forms)
        {
            if (RejectionForms.Resolve(head) is not { Owner: null } bare
                || analysis is not null && TransitionRejections.ReadsAValue(head, analysis.Typed))
                continue;
            var owners = index.CaseCandidates(bare.Variant).Domains
                .Where(e => e.IsError && !index.IsForeignPrivate(e))
                .Select(e => $"`{e.Name}.{bare.Variant}`")
                .Distinct(StringComparer.Ordinal)
                .ToList();
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ProjectionRejectionWithoutContract,
                $"{subject} rejects '{bare.Variant}', which names no error type; "
                    + "a member of a declared error is written with its type",
                DiagnosticSeverity.Error,
                head.Location)
            {
                Help = owners.Count switch
                {
                    0 => $"name the error the member belongs to, `rejects SomeError.{bare.Variant}`, or drop the check",
                    1 => $"write {owners[0]}",
                    _ => $"write one of {string.Join(", ", owners)}",
                },
            });
        }
    }

    /// <summary>
    /// A bare head of a function's or an extern's check or of a <c>reject</c>
    /// written as a call, whose name a channel of the clause carries and is
    /// also a function the module calls bare: the binder reads the head as a
    /// call to the function (<c>rejects Neg(a)</c> beside <c>pure Neg</c>),
    /// so it names two things (TRULIC2003), as an alias's inline name does
    /// (language reference §3.3). A bare name with no argument list is the
    /// member.
    /// </summary>
    private void CheckBareHeadsThatCall(FunctionDecl function)
    {
        if (_checkedModule is null || ExternContracts.GetEffectiveRejects(function) is null)
            return;
        foreach (var head in RejectionSites.HeadsOf(function))
        {
            if (head is not CallExpr { Target: IdentifierExpr { Name: var name } }
                || RejectionHeads.BareCallClash(head, function, _activeAnalysis!) is not { } kind)
                continue;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"function '{function.Name}' rejects '{name}', which is also a function: the bare name reads as a call to it.",
                DiagnosticSeverity.Error,
                head.Location)
            {
                Help = $"Name the member, `{kind.Spelling}`, or rename the function.",
            });
        }
    }

    /// <summary>
    /// A head of a check that no <c>rejects</c> clause closes
    /// (<see cref="RejectionHeads.JudgeUnclosed"/>, language reference §4.2).
    /// A bare head two visible unions or errors declare names no single case,
    /// since the emitter would build one of them by its name (TRULIC2133). A
    /// qualified head names the owner it writes, judged as a command's is
    /// (<see cref="CheckWrittenOwners"/>).
    /// </summary>
    private void CheckUnclosedHeads(FunctionDecl function)
    {
        if (_checkedModule is null || _activeAnalysis is not { } analysis
            || ExternContracts.GetEffectiveRejects(function) is not null)
            return;
        var heads = RejectionHeads.UnclosedHeads(function, analysis).ToList();
        CheckWrittenOwners($"function '{function.Name}'", heads.Where(h => h.Form.Owner is not null).Select(h => h.Head));
        foreach (var (head, form) in heads.Where(h => h.Form.Owner is null))
        {
            var judged = RejectionHeads.JudgeUnclosed(form, _activeAnalysis!.RejectionScope);
            if (judged.Verdict == HeadVerdict.Ambiguous && judged.Candidates.All(kind => kind.Group.IsAliasRejection))
            {
                // Owners no import can reach are named by TRULIC2176, never
                // offered as a spelling.
                var scope = _activeAnalysis!.RejectionScope;
                var hidden = judged.Candidates.Where(kind => scope.Domains.IsForeignPrivate(kind.Group)).ToList();
                foreach (var kind in hidden)
                    _diagnostics.Add(SymbolTable.PrivateReference(kind.Group.Name, kind.Group.DeclaringModule!, BareVariantNameLocation(head)));
                var reachable = judged.Candidates.Except(hidden).ToList();
                if (reachable.Count < 2)
                    continue;
                var owners = OwnerLabels([.. reachable.Select(kind => kind.Group)]);
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.AmbiguousRejection,
                    $"Rejection '{form.Variant}' in function '{function.Name}' names a rejection that "
                        + $"{JoinLabels(owners)} each declare.",
                    DiagnosticSeverity.Error,
                    BareVariantNameLocation(head))
                {
                    Help = "Write " + string.Join(" or ", owners.Select(owner => $"{owner}.{form.Variant}")) + ".",
                });
            }
            else if (judged.Verdict == HeadVerdict.Ambiguous)
                ReportBareVariantWithoutUnion(
                    head, form.Variant, [.. judged.Candidates.Select(kind => kind.Group)],
                    $"function '{function.Name}' declares no `rejects` clause, so its check takes no union from one");
            // A call to another module's private function, which no other
            // declaration answers, names that function (as `return Worse(n);` does).
            else if (judged.Verdict == HeadVerdict.Outside && head is CallExpr
                     && _symbols.PrivateDeclarationSpelled(form.Variant) is { Declaration: FunctionDecl } hiddenFunction)
                _diagnostics.Add(SymbolTable.PrivateReference(hiddenFunction, BareVariantNameLocation(head)));
            else if (judged.Verdict == HeadVerdict.Outside && HiddenOwners(form.Variant) is { Count: > 0 } hidden)
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UndefinedType,
                    $"Rejection '{form.Variant}' in function '{function.Name}' names no visible declaration: "
                        + $"{JoinLabels([.. hidden.Select(owner => $"{owner.DeclaringModule}.{owner.Name}").OrderBy(label => label, StringComparer.Ordinal)])} "
                        + $"{(hidden.Count == 1 ? "declares" : "each declare")} it, "
                        + "and no import brings it in by name.",
                    DiagnosticSeverity.Error,
                    BareVariantNameLocation(head))
                {
                    Help = "the emitter builds the rejection by its visible name: import it by name, "
                        + "or declare a `rejects` clause",
                });
            // A braced head no declaration declares is TRULIC2001 at its type
            // (CheckConstruction); a bare name or call is refused here alike.
            else if (judged.Verdict == HeadVerdict.Outside && head is not ConstructExpr)
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UndefinedType,
                    $"Rejection '{form.Variant}' in function '{function.Name}' names no union or error: "
                        + "no declaration the module can reach declares it.",
                    DiagnosticSeverity.Error,
                    BareVariantNameLocation(head))
                {
                    Help = $"declare '{form.Variant}' in an error, or declare a `rejects` clause",
                });
        }

        foreach (var head in function.Checks.SelectMany(check => Binding.ResultFlow.Leaves(check.RejectsExpr)))
        {
            var (_, judged) = analysis.ClauseFreeReject(head);
            string? refusedType = judged switch
            {
                { Verdict: HeadVerdict.Resolved, Kind.Group: { IsError: false, IsAliasRejection: false } group } => group.Name,
                null when analysis.Typed.TypeOf(head) is { } type
                    && TransitionRejections.ValueError(type, analysis) is null => type.Type.Format(),
                _ => null,
            };
            if (refusedType is null)
                continue;
            var diagnostic = new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection in function '{function.Name}' has type '{refusedType}': a clause-free check requires a declared error or a declared alias or record rejection.",
                DiagnosticSeverity.Error, head.Location);
            _diagnostics.Add(diagnostic);
            DeferredRejectionDiagnostics[diagnostic] = head;
        }
    }

    /// <summary>The unions, errors, aliases and records of the import closure that declare
    /// <paramref name="name"/>, which no import makes visible by name. Another
    /// module's private declaration is none of them: no import can bring it
    /// in.</summary>
    private List<VariantDomain> HiddenOwners(string name) => HiddenOwners(_checkedModule!, _activeAnalysis!, name);

    /// <inheritdoc cref="HiddenOwners(string)"/>
    internal static List<VariantDomain> HiddenOwners(ModuleDecl module, ModuleAnalysis analysis, string name)
    {
        var closure = VariantDomains.BuildIndex(ImportClosure(module, [.. analysis.VisibleModules], null), module);
        return closure.Domains.Concat(closure.AliasRejections)
            .Where(domain => !closure.IsForeignPrivate(domain) && domain.DeclaringModule is { } declaring
                && !string.Equals(declaring, VariantDomains.BuiltInModule, StringComparison.Ordinal)
                && domain.Variant(name) is { } variant && UnionCases.TypeOf(variant) is null)
            .ToList();
    }

    /// <summary>The functions the checked module calls by their bare name
    /// (<see cref="ModuleAnalysis.BareFunctionNames"/>).</summary>
    private HashSet<string> BareFunctionNames() => _activeAnalysis!.BareFunctionNames;

    /// <summary>The rejection a check names, where its owner resolves
    /// (<see cref="RejectionForms.DeclaredOwner"/>); without an analysis, as written.</summary>
    private (RejectionForm Form, string Owner)? DeclaredOwner(CheckClause check) =>
        _activeAnalysis is { } analysis
            ? RejectionForms.DeclaredOwner(check, analysis)
            : RejectionForms.Resolve(check.RejectsExpr) is { } form ? (form, form.OwnerType ?? string.Empty) : null;

    // -----------------------------------------------------------------------
    // Rejection call-graph analysis
    // -----------------------------------------------------------------------

    private void CheckRejectionCallGraph(ModuleDecl module)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var functionsByName = RejectionSites.IndexModuleFunctions(module);

        foreach (var func in functions)
        {
            var unhandled = RejectionSites.UnhandledInFunction(func, _conversions);
            foreach (var site in unhandled.Calls)
            {
                // Unresolved call target (e.g. a typo, or a variant
                // constructor) — leave it to undefined-symbol diagnostics
                // rather than crashing on a null callee.
                var callee = ResolveCallee(site.Qualifier, site.Name, functionsByName, out var calleeModule);
                if (callee is null)
                    continue;

                var calleeRejects = ExternContracts.GetEffectiveRejects(callee);
                if (calleeRejects is null)
                    continue;

                var written = site.Qualifier is null ? site.Name : site.Qualifier + "." + site.Name;
                var calleeChannels = ChannelsOf(callee, calleeModule);

                if (ExternContracts.GetEffectiveRejects(func) is null)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnhandledRejection,
                        $"Function '{func.Name}' calls '{written}' which rejects '{calleeChannels.Spelling}', but '{func.Name}' does not declare a rejects clause",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
                else if (IncompatibleChannels(func, callee, calleeChannels, calleeModule) is { } channels)
                {
                    // A call that is no handling form (language reference
                    // §4.2) propagates even as a match subject, so the
                    // remedy is the caller's clause alone.
                    var noHandlingForm = RejectionSites.Describe(RejectionSites.WhyNoHandlingForm(
                        callee, _activeAnalysis?.CallEmits(site.Call.Target) == true,
                        DomainsOf(calleeModule) ?? ChannelIndex()));
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IncompatibleRejection,
                        $"Function '{func.Name}' rejects '{channels.Caller}' but calls '{written}' which rejects '{channels.Callee}'; "
                        + (noHandlingForm is null
                            ? "use match to handle the rejection"
                            : $"{noHandlingForm}, so '{func.Name}' must declare each rejection of '{written}'"),
                        DiagnosticSeverity.Error,
                        func.Location)
                    {
                        Help = channels.Missing is { Count: > 0 } missing
                            ? $"'{func.Name}' does not declare " + string.Join(", ", missing.Select(k => k.Spelling))
                              + (noHandlingForm is null
                                  ? ". Handle each in a match, or add it to the rejects clause."
                                  : ". Add each to the rejects clause.")
                            : null,
                    });
                }
            }

            foreach (var (call, member) in unhandled.Conversions)
            {
                var written = TemporalRejection.Describe(member);
                if (ExternContracts.GetEffectiveRejects(func) is null)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnhandledRejection,
                        $"Function '{func.Name}' calls {written}, which rejects "
                        + $"'{member.Rejects}', but '{func.Name}' does not declare a rejects "
                        + "clause" + TemporalRejection.OrWriteTheTotalOne(member),
                        DiagnosticSeverity.Error,
                        call.Location)
                    {
                        Help = _activeAnalysis is { } analysis ? TemporalRejectionSites.Explain(call, member, analysis) : null,
                    });
                }
                else if (!ChannelsOf(func, _checkedModule?.Name).Groups.Any(g =>
                             !g.IsAliasRejection && string.Equals(g.Name, member.Rejects, StringComparison.Ordinal))
                         && !string.Equals(ExternContracts.GetEffectiveRejects(func)!.Name, member.Rejects, StringComparison.Ordinal))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IncompatibleRejection,
                        $"Function '{func.Name}' rejects '{ExternContracts.GetEffectiveRejects(func)!.Name}' but calls "
                        + $"{written}, which rejects '{member.Rejects}'; use match to handle the "
                        + "rejection" + TemporalRejection.OrWriteTheTotalOne(member),
                        DiagnosticSeverity.Error,
                        call.Location));
                }
            }
        }
    }

    /// <summary>
    /// Resolve a written call target to its declaring function. Bare names
    /// prefer a module-local function, then any imported one. A qualified
    /// target (<c>E1.Risky</c>) resolves through the alias-qualified name the
    /// symbol table registers on import (<c>"{alias}.{name}"</c>), falling back
    /// to the qualifier's last segment for a direct module-path call
    /// (<c>Lib.Validation.Risky</c>). Returns <c>null</c> when nothing resolves
    /// — a variant constructor or an out-of-scope name.
    /// </summary>
    private FunctionDecl? ResolveCallee(string? qualifier, string name, Dictionary<string, FunctionDecl> functionsByName) =>
        RejectionSites.ResolveCallee(qualifier, name, _symbols, functionsByName);

    /// <summary>
    /// The same resolution, additionally reporting the module that DECLARED the
    /// callee — the only scope that can say what its <c>rejects</c> clause
    /// names.
    /// </summary>
    private FunctionDecl? ResolveCallee(
        string? qualifier, string name, Dictionary<string, FunctionDecl> functionsByName,
        out string? declaringModule) =>
        RejectionSites.ResolveCallee(qualifier, name, _symbols, functionsByName, out declaringModule);

    // -----------------------------------------------------------------------
    // Rejection channel identity (#714)
    // -----------------------------------------------------------------------

    /// <summary>
    /// How to report a callee whose rejections the caller's <c>rejects</c>
    /// clause does not carry, or null when it carries every one (#751). The
    /// rule is SET INCLUSION over identities: each kind the callee can reject
    /// with must be a kind the caller declares. A clause that names one
    /// channel on each side, and either side that does not resolve, keeps the
    /// identity comparison below.
    /// </summary>
    private (string Caller, string Callee, IReadOnlyList<RejectionKind>? Missing)? IncompatibleChannels(
        FunctionDecl func, FunctionDecl callee, ChannelSet calleeChannels, string? calleeModule)
    {
        var callerChannels = ChannelsOf(func, _checkedModule?.Name);
        var resolved = !callerChannels.HasProblem && !calleeChannels.HasProblem
            && callerChannels.Kinds.Count > 0 && calleeChannels.Kinds.Count > 0;
        if (!resolved)
        {
            return func.MoreRejects.Count == 0 && callee.MoreRejects.Count == 0
                   && IncompatibleChannel(ExternContracts.GetEffectiveRejects(func)!, ExternContracts.GetEffectiveRejects(callee)!, calleeModule)
                       is { } single
                ? (single.Caller, single.Callee, null)
                : null;
        }

        var missing = callerChannels.Missing(calleeChannels);
        if (missing.Count == 0)
            return null;
        var caller = callerChannels.Spelling;
        var calleeSpelling = calleeChannels.Spelling;
        // Same spelling, different declarations: each side is written with
        // its owner, so the report does not name a type against itself.
        if (string.Equals(caller, calleeSpelling, StringComparison.Ordinal))
        {
            caller = string.Join(" | ", callerChannels.Groups.Select(g => $"{g.DeclaringModule}.{g.Name}"));
            calleeSpelling = string.Join(" | ", calleeChannels.Groups.Select(g => $"{g.DeclaringModule}.{g.Name}"));
        }
        return (caller, calleeSpelling, missing);
    }

    /// <summary>
    /// How to report the two channels when the callee's rejection cannot travel
    /// the caller's, or null when it can.
    /// <para>
    /// A NAME IS NOT AN IDENTITY. Two modules may each declare <c>error E</c>.
    /// Those are different types, and neither can carry the other's values.
    /// Comparing the written names equates them, so analysis
    /// accepts a program no emit of which compiles. Propagation gives one
    /// module's error to the other's channel. A decline leaves a
    /// <c>Result</c> where the value belongs.
    /// </para>
    /// <para>
    /// So each side's channel resolves in ITS OWN module's domain index. The
    /// comparison is by declaring module (<see cref="VariantDomain.SameAs"/>).
    /// That is the identity the emitter adopted for the same question one layer
    /// down (#634).
    /// </para>
    /// <para>
    /// The callee's scope is the only one that can answer for the callee.
    /// Imports are not transitive. A library rejecting with a type it imported
    /// names something the caller never sees.
    /// </para>
    /// <para>
    /// A side that resolves to no domain falls back to the name answer, which
    /// EQUATES and so declines the refusal. Declining is the conservative
    /// direction. A refusal of a SHARED channel would reject a program that
    /// compiles and runs today. A missed refusal only leaves the earlier hole.
    /// </para>
    /// <para>
    /// Two cases reach that fallback: no module set, and a name the scope does
    /// not declare. An ALIAS over an error does not. The clause must name an
    /// error declaration, so an alias there is TRULIC2004 before this runs
    /// (<c>RejectionChannelIdentityTests.AnAliasNamedChannel_IsRefused_BeforeAnyChannelComparison</c>).
    /// </para>
    /// </summary>
    private (string Caller, string Callee)? IncompatibleChannel(
        TypeRef callerRejects, TypeRef calleeRejects, string? calleeModule)
    {
        if (!string.Equals(callerRejects.Name, calleeRejects.Name, StringComparison.Ordinal))
            return (callerRejects.Name, calleeRejects.Name);

        var caller = DomainsOf(_symbols.ModuleName)?.DomainOf(callerRejects.Name);
        var callee = DomainsOf(calleeModule)?.DomainOf(calleeRejects.Name);
        if (caller is null || callee is null || caller.SameAs(callee))
            return null;

        // Same spelling, different declarations: the bare name would report a
        // type against itself, so each side is written with its owner.
        return ($"{caller.DeclaringModule}.{caller.Name}", $"{callee.DeclaringModule}.{callee.Name}");
    }

    /// <summary>
    /// The variant domains <paramref name="moduleName"/> can name, built from
    /// its own scope — its declarations first, then its direct imports with
    /// their selective lists honoured. Null when there is no module set to build
    /// from, or when the set does not carry the module.
    /// </summary>
    private VariantDomainIndex? DomainsOf(string? moduleName)
    {
        if (moduleName is null || _allModules is null)
            return null;
        if (_domainsByModule.TryGetValue(moduleName, out var cached))
            return cached;

        _moduleLookup ??= UfcsRewriter.BuildModuleLookup(_allModules);
        if (!_moduleLookup.TryGetValue(moduleName, out var owner))
            return null;

        var index = VariantDomains.BuildIndex(owner, _allModules, _moduleLookup);
        _domainsByModule[moduleName] = index;
        return index;
    }

    /// <summary>
    /// A <c>handles</c> group (#744) names the union whose variants are its
    /// facts, and, with <c>rejects</c>, an error declaration as a function's
    /// clause does.
    /// </summary>
    private void CheckHandlesGroups(TransitionsBlock? transitions)
    {
        foreach (var group in transitions?.Handles ?? [])
        {
            CheckTypeRef(group.Union);
            var events = _symbols.ResolveType(group.Union.Name)?.Declaration;
            if (events is not null and not UnionDecl)
            {
                // An alias of a union is refused as `transitions on` refuses a
                // field declared with one (TRULIC2065): the group names the
                // union itself. Every module's table answers a hop in the
                // module that wrote the alias, so an import listing only the
                // alias still names its union, and the help says how to bring
                // the union's name into scope.
                var viaAlias = TransitionAnalyzer.ResolveThroughAliases(group.Union.Name, _symbols, _symbolTables);
                var home = viaAlias is null || ReferenceEquals(_symbols.ResolveType(viaAlias.Name)?.Declaration, viaAlias)
                    ? null
                    : _symbolTables?.Values.FirstOrDefault(table =>
                        ReferenceEquals(table.ResolveOwnType(viaAlias.Name)?.Declaration, viaAlias))?.ModuleName;
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TypeMismatch,
                    viaAlias is not null
                        ? $"the fact group `{group.Union.Name}` names an alias of union '{viaAlias.Name}'; "
                            + $"a fact group names the union itself: `{viaAlias.Name} {{ … }}`"
                        : $"the fact group `{group.Union.Name}` names a type that is not a union; a fact is a variant of a union",
                    DiagnosticSeverity.Error,
                    group.Union.Location)
                {
                    Help = home is null ? null : $"import the union by its name: `import {home} {{ {viaAlias!.Name} }}`",
                });
            }
            // The check that decides the group's channel names its owner
            // there; a value's error is judged with the value (CheckBareMembers).
            if (_activeAnalysis is not { } analysis
                || TransitionRejections.FactChannelPayload(group, analysis.Typed) is not { } payload
                || TransitionRejections.ReadsAValue(payload, analysis.Typed)
                || TransitionRejections.ErrorUnionOf(payload) is not { } owner)
                continue;
            var rejects = TypeRef.Simple(owner, payload.Location);
            CheckTypeRef(rejects, includeErrorTypes: true);
            var resolved = _symbols.ResolveType(owner, includeErrorTypes: true);
            if (resolved is not null && resolved.Declaration is not ErrorDecl && !IsBuiltInErrorType(resolved))
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TypeMismatch,
                    $"the `{group.Union.Name}` facts reject type '{owner}', which is not an error declaration",
                    DiagnosticSeverity.Error,
                    rejects.Location));
        }
    }
}
