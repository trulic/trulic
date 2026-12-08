using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public sealed partial class TypeChecker
{

    private readonly SymbolTable _symbols;
    private readonly IReadOnlyList<ModuleDecl>? _allModules;
    private readonly ModuleAnalysis? _analysis;
    private ModuleAnalysis? _activeAnalysis;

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

    public TypeChecker(SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules)
        : this(symbols, allModules, symbolTables: null)
    {
    }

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

    public IReadOnlyList<Diagnostic> Check(ModuleDecl module) => Check(module, onlyDeclarationIndex: -1);

    internal IReadOnlyList<Diagnostic> Check(ModuleDecl module, int onlyDeclarationIndex)
    {
        _checkedModule = module;
        _rejectionHeadLocations = null;
        _ownerReported = null;
        _bracedOwnedHeads = null;
        _activeAnalysis = _analysis ?? ModuleAnalysis.Build(module, _allModules ?? [module]);
        var targetModule = onlyDeclarationIndex >= 0
            ? module with { Declarations = [module.Declarations[onlyDeclarationIndex]] }
            : module;
        foreach (var decl in targetModule.Declarations)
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
            targetModule, _activeAnalysis).ByNode;
        CheckRejectionCallGraph(targetModule, module);
        CheckRejectionMessages(targetModule);
        CheckBracedOwnedRejections(targetModule);
        CheckEffectfulCallsInConditionalPositions(targetModule);

        CheckForeignVariantValues(targetModule);

        CheckExpressionTypeRefs(targetModule, module);

        return _diagnostics;
    }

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

    private void CheckExpressionTypeRefs(ModuleDecl module, ModuleDecl? fullModule = null)
    {
        foreach (var typeParam in (fullModule ?? module).Declarations.SelectMany(DeclaredTypeParams))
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

    private void CheckConstruction(ModuleDecl module, ConstructExpr construct, bool inPattern)
    {
        // A `{ … }` no slot types names no type; the typing pass reports it.
        if (construct is { Bare: true, Type.Name.Length: 0 })
            return;
        var resolved = _symbols.ResolveType(construct.Type.Name, includeErrorTypes: true)?.Declaration;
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

        foreach (var binding in (transitions?.ForallBlocks ?? []).SelectMany(block => block.Bindings))
            if (binding.Type is not null)
                CheckTypeRef(binding.Type);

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

        foreach (var example in examples)
            foreach (var argument in example.Type?.TypeArgs ?? [])
                CheckTypeRef(argument);
    }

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
            if (conflicted.Contains((trait.Name, required.Name)))
                continue;

            if (aliasMap.TryGetValue(required.Name, out var sourcePath))
            {
                var mappingLocation = implementBlock!.Mappings
                    .First(m => m.TraitField == required.Name).Location;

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

    private void CheckFunction(FunctionDecl func)
    {
        // Param types and duplicate/capability parameter collisions
        var emitsFacade = func.Kind != FunctionKind.Extern
            && func.Visibility.EmitsPublic()
            && _checkedModule is not null
            && func.Params.Any(p => _checkedModule.Declarations.OfType<TypeAliasDecl>()
                .Any(alias => string.Equals(alias.Name, p.Type.Name, StringComparison.Ordinal)));
        var seenParams = new HashSet<string>(StringComparer.Ordinal);
        var seenFacadeParams = emitsFacade ? new HashSet<string>(StringComparer.Ordinal) : null;
        foreach (var param in func.Params)
        {
            CheckTypeRef(param.Type);
            var emitted = CommonEmitter.EscapeCSharpIdentifier(param.Name);
            var facade = emitsFacade ? CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(param.Name)) : null;
            if (!seenParams.Add(emitted) || seenFacadeParams is not null && !seenFacadeParams.Add(facade!))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Function '{func.Name}' already takes a parameter named '{param.Name}'. Rename this parameter.",
                    DiagnosticSeverity.Error,
                    param.Location));
            }
            else if (func.Kind == FunctionKind.Contextual
                     && func.Capabilities.FirstOrDefault(cap =>
                         Capabilities.Declared.Contains(cap)
                         && (CommonEmitter.CapabilityReference(cap) == emitted
                             || facade is not null && CommonEmitter.CapabilityReference(cap) == facade)) is { } capability)
            {
                var capParam = CommonEmitter.CapabilityReference(capability);
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Function '{func.Name}' already takes the capability '{capability}' as '{capParam}'. Rename this parameter.",
                    DiagnosticSeverity.Error,
                    param.Location));
            }
        }

        // Return type
        CheckTypeRef(func.ReturnType);

        foreach (var channel in func.RejectsChannels)
            CheckRejectsChannel(func, channel);

        foreach (var binding in func.ForallBlocks.SelectMany(p => p.Bindings))
            if (binding.Type is not null)
                CheckTypeRef(binding.Type);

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

        CheckCapabilityList(
            transitions.WrittenCapabilities ?? transitions.Capabilities,
            $"in transitions on '{host}'",
            cap => $"Transitions on '{host}' name capability '{cap}' more than once in their `using` clause.",
            transitions.Location);
    }

    private void CheckWithExpressionsInBlock(Block block)
    {
        foreach (var stmt in block.Statements)
            CheckWithExpressionsInNode(stmt);

        if (block.TrailingExpr is not null)
            CheckWithExpressionsInNode(block.TrailingExpr);
    }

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

    private static string Described(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: "Entry" } && type.TypeArguments.Count == 2
            ? $"an entry of a `Map<{type.TypeArguments[0].Type.Format()}, {type.TypeArguments[1].Type.Format()}>`"
            : $"a `{type.Type.Format()}`";

    private static string? CaseToCopy(UnionDecl union) =>
        union.Variants.FirstOrDefault(v => v.Fields.Count > 0)?.Name
        ?? (union.TypeCases.Count > 0 ? union.TypeCases[0].Name : null);

    private void CheckWithExpr(WithExpr withExpr)
    {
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

    private ModuleDecl? _checkedModule;
    private VariantDomainIndex? _channelIndex;

    private VariantDomainIndex ChannelIndex() =>
        _channelIndex ??= DomainsOf(_checkedModule?.Name)
            ?? _activeAnalysis?.RejectionDomains
            ?? VariantDomains.BuildIndex(_checkedModule!, _allModules, _moduleLookup);

    private ChannelSet ChannelsOf(FunctionDecl func, string? declaringModule) =>
        RejectionChannels.Of(func, DomainsOf(declaringModule) ?? ChannelIndex());

    private void CheckRejectsChannel(FunctionDecl func, TypeRef channel)
    {
        var entry = RejectionChannels.Resolve(channel, ChannelIndex());
        switch (entry.Problem)
        {
            case ChannelProblem.None:
                if (entry.Member is null && !channel.Name.Contains('.'))
                    CheckTypeRef(channel, includeErrorTypes: true);
                break;

            case ChannelProblem.NotAnError:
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

    private void CheckInlineRejectionNames(TypeAliasDecl alias) =>
        CheckInlineRejectionNames("Alias", alias.Name, alias.Checks, inRecord: true,
            [.. Trulic.Compiler.CodeGen.TypeEmitter.ReservedNames,
             .. Trulic.Compiler.CodeGen.TypeEmitter.GeneratedTypeNames(
                 alias.Name, RejectionForms.OwnerKey(_checkedModule?.Name, alias.Name), alias.Checks, DeclaredOwner),
             .. Trulic.Compiler.CodeGen.TypeEmitter.InlineRejectionRecordMembers],
            "is a name the alias already has as a type");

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
            CheckWrittenOwners($"transition '{entry.Name}'",
                raised.Concat(entry.Clauses?.Checks.Select(check => check.RejectsExpr) ?? []), ownerNamedElsewhere: true,
                fields: fields, valueRejects: true);
        }
    }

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

    private List<VariantDomain> HiddenOwners(string name) => HiddenOwners(_checkedModule!, _activeAnalysis!, name);

    internal static List<VariantDomain> HiddenOwners(ModuleDecl module, ModuleAnalysis analysis, string name)
    {
        var closure = VariantDomains.BuildIndex(ImportClosure(module, [.. analysis.VisibleModules], null), module);
        return closure.Domains.Concat(closure.AliasRejections)
            .Where(domain => !closure.IsForeignPrivate(domain) && domain.DeclaringModule is { } declaring
                && !string.Equals(declaring, VariantDomains.BuiltInModule, StringComparison.Ordinal)
                && domain.Variant(name) is { } variant && UnionCases.TypeOf(variant) is null)
            .ToList();
    }

    private HashSet<string> BareFunctionNames() => _activeAnalysis!.BareFunctionNames;

    private (RejectionForm Form, string Owner)? DeclaredOwner(CheckClause check) =>
        _activeAnalysis is { } analysis
            ? RejectionForms.DeclaredOwner(check, analysis)
            : RejectionForms.Resolve(check.RejectsExpr) is { } form ? (form, form.OwnerType ?? string.Empty) : null;

    private void CheckRejectionCallGraph(ModuleDecl module, ModuleDecl? allFunctionsSource = null)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var functionsByName = RejectionSites.IndexModuleFunctions(allFunctionsSource ?? module);

        foreach (var func in functions)
        {
            var unhandled = RejectionSites.UnhandledInFunction(func, _conversions);
            foreach (var site in unhandled.Calls)
            {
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

    private FunctionDecl? ResolveCallee(string? qualifier, string name, Dictionary<string, FunctionDecl> functionsByName) =>
        RejectionSites.ResolveCallee(qualifier, name, _symbols, functionsByName);

    private FunctionDecl? ResolveCallee(
        string? qualifier, string name, Dictionary<string, FunctionDecl> functionsByName,
        out string? declaringModule) =>
        RejectionSites.ResolveCallee(qualifier, name, _symbols, functionsByName, out declaringModule);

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
        if (string.Equals(caller, calleeSpelling, StringComparison.Ordinal))
        {
            caller = string.Join(" | ", callerChannels.Groups.Select(g => $"{g.DeclaringModule}.{g.Name}"));
            calleeSpelling = string.Join(" | ", calleeChannels.Groups.Select(g => $"{g.DeclaringModule}.{g.Name}"));
        }
        return (caller, calleeSpelling, missing);
    }

    private (string Caller, string Callee)? IncompatibleChannel(
        TypeRef callerRejects, TypeRef calleeRejects, string? calleeModule)
    {
        if (!string.Equals(callerRejects.Name, calleeRejects.Name, StringComparison.Ordinal))
            return (callerRejects.Name, calleeRejects.Name);

        var caller = DomainsOf(_symbols.ModuleName)?.DomainOf(callerRejects.Name);
        var callee = DomainsOf(calleeModule)?.DomainOf(calleeRejects.Name);
        if (caller is null || callee is null || caller.SameAs(callee))
            return null;

        return ($"{caller.DeclaringModule}.{caller.Name}", $"{callee.DeclaringModule}.{callee.Name}");
    }

    private VariantDomainIndex? DomainsOf(string? moduleName)
    {
        if (moduleName is null)
            return null;
        if (_activeAnalysis?.DomainsOfModule(moduleName) is { } shared)
            return shared;
        if (_allModules is null)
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

    private void CheckHandlesGroups(TransitionsBlock? transitions)
    {
        foreach (var group in transitions?.Handles ?? [])
        {
            CheckTypeRef(group.Union);
            var events = _symbols.ResolveType(group.Union.Name)?.Declaration;
            if (events is not null and not UnionDecl)
            {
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
