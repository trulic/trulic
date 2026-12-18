using System.Collections.Immutable;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public sealed partial class TypeChecker
{

    private readonly SymbolTable _symbols;
    private readonly IReadOnlyList<ParsedModule>? _allModules;
    private readonly ModuleAnalysis? _analysis;
    private ModuleAnalysis? _activeAnalysis;
    private BoundModule? _hir;

    private IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> _conversions =
        new Dictionary<CallExpressionSyntax, TemporalMembers.Member>();
    private readonly IReadOnlyDictionary<string, SymbolTable>? _symbolTables;
    private readonly List<Diagnostic> _diagnostics = new();
    internal Dictionary<Diagnostic, SyntaxNode> DeferredRejectionDiagnostics { get; } = new();
    private readonly HashSet<string> _typeParamsInScope = new();
    private readonly Dictionary<string, VariantDomainIndex> _domainsByModule = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, ParsedModule>? _moduleLookup;

    private IReadOnlyList<ParsedModule> ActiveAllModules =>
        _allModules
        ?? (_activeAnalysis?.BuiltOver is { Count: > 0 } built ? built
            : _checkedModule is not null ? [_checkedModule] : []);

    public TypeChecker(SymbolTable symbols)
        : this(symbols, allModules: null)
    {
    }

    public TypeChecker(SymbolTable symbols, IReadOnlyList<ParsedModule>? allModules)
        : this(symbols, allModules, symbolTables: null)
    {
    }

    public TypeChecker(
        SymbolTable symbols,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, SymbolTable>? symbolTables)
    {
        _symbols = symbols;
        _allModules = allModules;
        _symbolTables = symbolTables;
    }

    internal TypeChecker(
        SymbolTable symbols,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, SymbolTable>? symbolTables,
        ModuleAnalysis analysis)
    {
        _symbols = symbols;
        _allModules = allModules;
        _symbolTables = symbolTables;
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
    }

    public IReadOnlyList<Diagnostic> Check(ParsedModule module)
    {
        var analysis = _analysis ?? ModuleAnalysis.Build(module, _allModules ?? [module]);
        var hir = HirBinder.BindOver(module, analysis);
        return Check(hir, fullModule: null);
    }

    internal IReadOnlyList<Diagnostic> Check(BoundModule hir) => Check(hir, fullModule: null);

    private List<Diagnostic> Check(BoundModule hir, ParsedModule? fullModule)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        _hir = hir;
        _activeAnalysis = hir.Analysis;
        _checkedModule = fullModule ?? hir.Analysis.Module;
        _rejectionHeadLocations = null;
        _ownerReported = null;
        _bracedOwnedHeads = null;
        _channelIndex = null;

        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundShapeDecl s:
                {
                    var transitions = ActiveTransitionsOf(s, hir);
                    CheckRecord(s, transitions);
                    CheckInlineRejectionNames(s, transitions);
                    CheckBareMembers(transitions, s.Fields);
                    CheckTransitionsCapabilities(s.Name, transitions);
                    CheckWrittenOwners($"shape '{s.Name}'", s.Checks.Select(c => c.Rejects), fields: s.Fields);
                    CheckChosenRejections($"shape '{s.Name}'", s.Checks);
                    break;
                }
                case BoundEntityDecl en:
                {
                    var transitions = ActiveTransitionsOf(en, hir);
                    CheckRecord(en, transitions);
                    CheckInlineRejectionNames(en, transitions);
                    CheckBareMembers(transitions, en.Fields);
                    CheckTransitionsCapabilities(en.Name, transitions);
                    CheckWrittenOwners($"entity '{en.Name}'", en.Checks.Select(c => c.Rejects), fields: en.Fields);
                    CheckChosenRejections($"entity '{en.Name}'", en.Checks);
                    break;
                }
                case BoundUnionDecl u:
                    CheckUnion(u);
                    CheckBareMembers(u.Transitions);
                    CheckTransitionsCapabilities(u.Name, u.Transitions);
                    break;
                case BoundEnumDecl en:
                    CheckEnum(en);
                    break;
                case BoundErrorDecl e:
                    CheckError(e);
                    break;
                case BoundTypeAliasDecl a:
                    CheckTypeRef(a.Base);
                    CheckInlineRejectionNames(a);
                    CheckWrittenOwners($"alias '{a.Name}'", a.Checks.Select(c => c.Rejects));
                    CheckChosenRejections($"alias '{a.Name}'", a.Checks);
                    if (_symbols.ResolveType(a.Base.Head)?.Syntax is TraitDeclarationSyntax
                        && !SymbolTable.IsBuiltInTypeName(a.Base.Head))
                        _diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.AliasOverTrait,
                            $"Alias '{a.Name}' names trait '{a.Base.Head}'; an alias wraps a value of its base, "
                                + "and a trait has no values of its own. Use the trait directly",
                            DiagnosticSeverity.Error,
                            a.Base.Location));
                    break;
                case BoundFunctionDecl f:
                    CheckFunction(f);
                    CheckBareHeadsThatCall(f);
                    CheckUnclosedHeads(f);
                    break;
                case BoundTagDecl t:
                    CheckTag(t);
                    break;
                case BoundTraitDecl t:
                    foreach (var field in t.Fields)
                        CheckTypeRef(field.Type);
                    break;
            }
        }

        // Rejection call-graph analysis: check rejection type compatibility across calls
        _conversions = TemporalRejectionSites.Collect(
            fullModule is not null ? hir.Syntax : hir.Analysis.Module, _activeAnalysis).ByNode;
        CheckRejectionCallGraph(hir, fullModule);
        CheckRejectionMessages(hir);
        CheckBracedOwnedRejections(hir);
        CheckEffectfulCallsInConditionalPositions(hir);

        CheckForeignVariantValues(hir);

        CheckExpressionTypeRefs(hir, fullModule);

        return _diagnostics;
    }

    private static BoundTransitions? ActiveTransitionsOf(BoundRecordDecl record, BoundModule hir)
    {
        if (record.Transitions is null)
            return null;
        if (ReferenceEquals(hir.Syntax, hir.Analysis.Module))
            return record.Transitions;
        var writtenDecls = VariantDomains.TryModuleSyntax(hir.Syntax)?.Declarations;
        var typedDecls = VariantDomains.TryModuleSyntax(hir.Analysis.Module)?.Declarations;
        if (writtenDecls is null || typedDecls is null)
            return record.Transitions;
        for (var i = 0; i < writtenDecls.Count && i < typedDecls.Count; i++)
        {
            if (ReferenceEquals(writtenDecls[i].Node, record.Syntax))
                return TransitionOwnership.BlockOf(typedDecls[i]) is null ? null : record.Transitions;
        }
        return record.Transitions;
    }

    private void CheckTypeRef(BoundTypeRef typeRef, bool includeErrorTypes = false)
    {
        if (!CheckTypeRefHead(typeRef.Head, typeRef.Arity, typeRef.Location, includeErrorTypes))
            return;

        foreach (var arg in typeRef.Arguments)
            CheckTypeRef(arg);
    }

    private void CheckTypeRef(TypeReferenceSyntax typeRef, bool includeErrorTypes = false)
    {
        if (!CheckTypeRefHead(typeRef.Name ?? "", typeRef.TypeArgs.Count, typeRef.Location, includeErrorTypes))
            return;

        foreach (var arg in typeRef.TypeArgs)
            CheckTypeRef(arg);
    }

    private void CheckTypeRef(WrittenType typeRef, bool includeErrorTypes = false)
    {
        if (!CheckTypeRefHead(typeRef.Head, typeRef.Arguments.Count, typeRef.Location, includeErrorTypes))
            return;

        foreach (var arg in typeRef.Arguments)
            CheckTypeRef(arg);
    }

    private bool CheckTypeRefHead(string name, int arity, SourceLocation location, bool includeErrorTypes)
    {
        var resolved = _symbols.ResolveType(name, includeErrorTypes);
        if (resolved is null && name.IndexOf('.') > 0 && (_activeAnalysis ?? _analysis) is { } analysis
            && name.Split('.') is var parts
            && (analysis.LeftOutQualifier(parts) is not null || analysis.AliasesReplacing(parts).Count > 0))
            return false; // The undefined-reference rule refuses the qualifier, with its fix.
        if (Capabilities.IsCapabilityOnlyType(name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TypeMismatch,
                $"Type '{name}' is a contextual capability and cannot be declared as domain data",
                DiagnosticSeverity.Error,
                location));
        }
        if (resolved is null && !_typeParamsInScope.Contains(name)
            && ForeignTypeSpellings.IsForeign(name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForeignTypeSpelling,
                ForeignTypeSpellings.Message(name),
                DiagnosticSeverity.Error,
                location));
        }
        else if (resolved is null && !_typeParamsInScope.Contains(name)
            && _symbols.PrivateDeclarationSpelled(name) is { } hidden)
        {
            _diagnostics.Add(SymbolTable.PrivateReference(hidden, location));
        }
        else if (resolved is null && !_typeParamsInScope.Contains(name)
            && _checkedModule is { } module
            && ImportSuggestions.Undefined(
                DiagnosticCodes.UndefinedType, $"Type '{name}'", name, ImportSuggestions.NameKind.Type,
                module, ActiveAllModules, location) is { } unimported)
        {
            _diagnostics.Add(unimported);
        }
        else if (resolved is null && !_typeParamsInScope.Contains(name))
        {
            var suggestion = Syntax.Parsing.Suggestions.ClosestKeyword(
                name, _symbols.TypeNameCandidates(includeErrorTypes));
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedType,
                suggestion is null
                    ? $"Type '{name}' is not defined"
                    : $"Type '{name}' is not defined; did you mean '{suggestion}'?",
                DiagnosticSeverity.Error,
                location));
        }

        // A tag that takes a built-in name is TRULIC2003 at the declaration.
        if (resolved?.Syntax is TagDeclarationSyntax && !SymbolTable.IsBuiltInTypeName(name, includeErrorTypes))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TagInTypePosition,
                $"'{name}' is a tag, not a type; a tag marks a field or a parameter "
                    + $"(write '@{name}' before it), and no value has a tag as its type",
                DiagnosticSeverity.Error,
                location));
            return false;
        }

        if (resolved is not null)
        {
            var expectedArity = resolved.IsBuiltIn
                ? SymbolTable.BuiltInGenericArityOf(resolved.Name)
                : resolved.Syntax switch
                {
                    RecordDeclarationSyntax r => r.TypeParams.Count,
                    UnionDeclarationSyntax u => u.TypeParams.Count,
                    _ => 0
                };

            if (arity != expectedArity)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GenericArityMismatch,
                    $"Type '{name}' expects {expectedArity} type argument(s) but got {arity}",
                    DiagnosticSeverity.Error,
                    location));
            }
        }

        return true;
    }

    private void CheckExpressionTypeRefs(BoundModule hir, ParsedModule? fullModule = null)
    {
        if (fullModule is not null)
        {
            foreach (var typeParam in (VariantDomains.TryModuleSyntax(fullModule)?.Declarations ?? []).SelectMany(DeclaredTypeParams))
                _typeParamsInScope.Add(typeParam);
        }
        else
        {
            foreach (var decl in hir.Declarations)
            {
                var typeParams = decl switch
                {
                    BoundRecordDecl r => r.TypeParameters,
                    BoundUnionDecl u => u.TypeParameters,
                    _ => ImmutableArray<string>.Empty,
                };
                foreach (var typeParam in typeParams)
                    _typeParamsInScope.Add(typeParam);
            }
        }

        var seen = new HashSet<BoundNode>(SameSyntax.Instance);
        var handledKinds = new HashSet<BoundNode>(SameSyntax.Instance);
        var pending = new Stack<(BoundNode Node, bool InPattern)>();
        foreach (var root in ExpressionRoots(hir))
            pending.Push((root, false));
        while (pending.Count > 0)
        {
            var (node, inPattern) = pending.Pop();
            if (node is BoundExpr wrappedExpr)
                node = HirBinder.Unwrap(wrappedExpr);
            if (!seen.Add(node))
                continue;
            switch (node)
            {
                case BoundLet { Annotation: { } annotation }:
                    CheckTypeRef(annotation);
                    break;
                case BoundWith update:
                    CheckWithExpr(update);
                    break;
                case BoundRecord record when !handledKinds.Contains(record):
                    CheckConstruction(hir, record.Written, record.Bare, record.Fields, record.Location, inPattern);
                    break;
                case BoundRecordPattern { Head: { } head } pattern when !handledKinds.Contains(pattern):
                    CheckConstruction(hir, head, bare: false, assignments: default, pattern.Location, inPattern: true);
                    break;
                case BoundMatch { Handled: { } handling } match:
                    foreach (var arm in match.Arms)
                        if (arm.Pattern.Case is BoundRecordPattern kind
                            && handling.Kinds.Contains(kind.WrittenTypeName, StringComparer.Ordinal))
                            handledKinds.Add(kind);
                    break;
            }
            if (node.View is QualifiedNameExpressionSyntax { HeadTypeArguments.Count: > 0 } path)
                foreach (var argument in path.HeadTypeArguments)
                    CheckTypeRef(argument);

            switch (node)
            {
                case BoundMatch match:
                    pending.Push((match.Subject, inPattern));
                    foreach (var arm in match.Arms)
                    {
                        pending.Push((arm.Pattern, true));
                        if (arm.Guard is not null) pending.Push((arm.Guard, inPattern));
                        pending.Push((arm.Body, inPattern));
                    }
                    break;
                case BoundTable table:
                    foreach (var input in table.Inputs) pending.Push((input, inPattern));
                    foreach (var row in table.Rows)
                    {
                        foreach (var pattern in row.Patterns) pending.Push((pattern, true));
                        pending.Push((row.Result, inPattern));
                    }
                    break;
                case BoundLet let:
                    pending.Push((let.Value, inPattern));
                    break;
                case BoundRecord record:
                    foreach (var field in record.Fields) pending.Push((field, inPattern));
                    break;
                case BoundMap map:
                    foreach (var entry in map.Entries) pending.Push((entry, inPattern));
                    break;
                case BoundTypeRef:
                case BoundTag:
                    break;
                case BoundPattern:
                    foreach (var child in HirWalk.Children(node))
                        if (child is not BoundTypeRef)
                            pending.Push((child, true));
                    break;
                default:
                    foreach (var child in HirWalk.Children(node))
                        if (child is not (BoundTypeRef or BoundTag))
                            pending.Push((child, inPattern || child is BoundPattern));
                    break;
            }
        }

        _typeParamsInScope.Clear();
    }

    private void CheckConstruction(
        BoundModule hir,
        BoundTypeRef written,
        bool bare,
        ImmutableArray<BoundFieldInit> assignments,
        SourceLocation location,
        bool inPattern)
    {
        var typeName = written.Head;
        // A `{ … }` no slot types names no type; the typing pass reports it.
        if (bare && typeName.Length == 0)
            return;
        var module = hir.Analysis.Module;
        var resolvedEntry = _symbols.ResolveType(typeName, includeErrorTypes: true);
        var resolved = resolvedEntry?.Syntax;
        if (resolved is not RecordDeclarationSyntax
            && (_symbols.AllTypes.Any(t => VariantNamesOf(t.Syntax).Contains(typeName))
                || RejectionHeadLocations(hir).Contains(location)
                   && ChannelIndex().Domains.Any(d => d.Declares(typeName))
                || BracedOwnedHeads(hir).Any(braced => braced.Head.Location == location)))
            return;
        if (resolvedEntry is null)
        {
            if (NamesNothing(module, typeName)
                || ImportSuggestions.IsUnimported(typeName, module, _symbols, ActiveAllModules))
                CheckTypeRef(written, includeErrorTypes: true);
            return;
        }
        if (resolved is TagDeclarationSyntax)
        {
            CheckTypeRef(written);
            return;
        }
        if (inPattern || IsCollectionLiteral(written, assignments, resolvedEntry))
            return;

        var fields = resolved is RecordDeclarationSyntax recordDecl ? recordDecl.Fields : null;
        if (fields is not null)
        {
            var autoInitField = resolved is RecordDeclarationSyntax
            {
                Transitions: { WholeRecord: false, InitRecord: null, InitState: not null, TargetField: { } tf }
            }
                ? tf
                : null;
            var assigned = new HashSet<string>(
                assignments.Where(a => a.Path.Length > 0).Select(a => a.Path[0]), StringComparer.Ordinal);
            var missing = fields
                .Where(f => f.Name is { } fieldName
                    && !assigned.Contains(fieldName)
                    && !string.Equals(fieldName, autoInitField, StringComparison.Ordinal))
                .Select(f => $"'{f.Name}'")
                .ToList();
            if (missing.Count > 0)
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConstructionMissingField,
                    $"Construction of '{typeName}' does not assign "
                        + $"field{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing)}; a construction "
                        + "builds the full record, so every field must be assigned",
                    DiagnosticSeverity.Error,
                    location));
            return;
        }

        if (resolved is TypeAliasDeclarationSyntax)
        {
            var analysis = _activeAnalysis!;
            var terminal = written.Bind(analysis) is { } bound
                ? analysis.ResolveBaseType(bound)?.Base
                : null;
            if (terminal is null || analysis.DeclarationOf(terminal)?.Declaration is RecordDeclarationSyntax)
                return;
        }
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ConstructionOfNonRecord,
            $"'{typeName}' is not a shape or an entity, so '{{ … }}' cannot build it; "
                + "a construction builds a shape, an entity or a variant with named fields",
            DiagnosticSeverity.Error,
            written.Location));
    }

    private static bool IsCollectionLiteral(
        BoundTypeRef written, ImmutableArray<BoundFieldInit> assignments, SymbolEntry? resolved) =>
        resolved is { IsBuiltIn: true }
        && written.Head switch
        {
            "List" => written.Arity > 0 && assignments.IsDefaultOrEmpty,
            "Map" => !assignments.IsDefault && assignments.All(a => a.IsMapEntry),
            _ => false,
        };

    private static IReadOnlyList<string> DeclaredTypeParams(DeclarationSyntax decl) => decl switch
    {
        RecordDeclarationSyntax r => r.TypeParams,
        UnionDeclarationSyntax u => u.TypeParams,
        _ => [],
    };

    private bool NamesNothing(ParsedModule module, string name)
    {
        if (_symbols.ResolveType(name, includeErrorTypes: true) is not null)
            return false;
        var head = name.Split('.')[0];
        if (_symbols.ResolveType(head, includeErrorTypes: true) is not null
            || _typeParamsInScope.Contains(head)
            || (VariantDomains.TryModuleSyntax(module)?.Imports ?? []).SelectMany(ImportBindings.QualifiersOf)
                .Any(q => string.Equals(q.Split('.')[0], head, StringComparison.Ordinal)))
            return false;
        return !ActiveAllModules
            .SelectMany(m => VariantDomains.TryModuleSyntax(m)?.Declarations ?? [])
            .Any(d => DeclaresName(d, head));
    }

    private static bool IsBuiltInErrorType(SymbolEntry resolved) =>
        resolved.IsBuiltIn && SymbolTable.IsBuiltInErrorTypeName(resolved.Name);

    private static bool DeclaresName(DeclarationSyntax declaration, string name) =>
        VariantNamesOf(declaration).Contains(name) || declaration switch
        {
            UnionDeclarationSyntax u => u.Name == name,
            ErrorDeclarationSyntax e => e.Name == name,
            EnumDeclarationSyntax en => en.Name == name || en.Members.Any(m => m.Name == name),
            ShapeDeclarationSyntax s => s.Name == name,
            EntityDeclarationSyntax en => en.Name == name,
            TraitDeclarationSyntax t => t.Name == name,
            TypeAliasDeclarationSyntax a => a.Name == name,
            TagDeclarationSyntax t => t.Name == name,
            _ => false,
        };

    private static IEnumerable<string> VariantNamesOf(DeclarationSyntax? declaration) => declaration switch
    {
        UnionDeclarationSyntax u => u.Variants.Select(v => v.Name).OfType<string>(),
        ErrorDeclarationSyntax e => e.Variants.Select(v => v.Name).OfType<string>(),
        _ => [],
    };

    private void CheckRecord(BoundRecordDecl record, BoundTransitions? transitions)
    {
        var isShape = record is BoundShapeDecl;
        var kind = isShape ? "shape" : "entity";
        var capitalizedKind = isShape ? "Shape" : "Entity";
        var name = record.Name;
        var location = record.Location;
        var typeParams = record.TypeParameters;
        var fields = record.Fields;
        var examples = record.Examples;

        RegisterTypeParameters(record);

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

        if (transitions is not null)
        {
            if (transitions.Decorating)
            {
                foreach (var lent in transitions.Lent)
                    foreach (var param in lent.BoundParameters)
                        CheckTypeRef(param.Type);
            }
            else
            {
                foreach (var entry in transitions.Entries)
                    foreach (var param in entry.Parameters)
                        CheckTypeRef(param.Type);
            }
            CheckHandlesGroups(transitions);

            foreach (var binding in transitions.Forall.SelectMany(block => block.Bindings))
                if (binding.WrittenType is { } bindingType)
                    CheckTypeRef(bindingType);
        }

        var resolvedTraits = new List<TraitDeclarationSyntax>();
        foreach (var traitRef in record.Traits)
        {
            CheckTypeRef(traitRef);
            var implementedEntry = _symbols.ResolveType(traitRef.Head);
            if (implementedEntry?.Syntax is TraitDeclarationSyntax trait)
                resolvedTraits.Add(trait);
            else if (implementedEntry is not null && implementedEntry.Syntax is not TagDeclarationSyntax)
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ImplementsNonTrait,
                    $"{capitalizedKind} '{name}' implements '{traitRef.Head}', which is not a trait; "
                        + "only a 'trait' can follow ':'",
                    DiagnosticSeverity.Error,
                    traitRef.Location));
        }

        var conflicted = ReportCrossTraitFieldConflicts(
            capitalizedKind, name, location, record.Implementations, resolvedTraits);

        foreach (var trait in resolvedTraits)
            CheckTraitConformance(
                kind, capitalizedKind, name, location, fields, record.Implementations, trait, conflicted);

        var fieldNames = new HashSet<string>(fields.Select(f => f.Name));
        foreach (var example in examples)
        {
            var assignedRoots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assignment in example.Fields)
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
            if (example.Type is { } exampleType)
                foreach (var argument in exampleType.Arguments)
                    CheckTypeRef(argument);
    }

    private static readonly HashSet<string> AttributeLegalTagFieldTypes = new()
    {
        "String", "Integer", "Boolean"
    };

    private void CheckTag(BoundTagDecl tag)
    {
        foreach (var field in tag.Fields)
        {
            if (!AttributeLegalTagFieldTypes.Contains(field.Type.Head))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnsupportedTagFieldType,
                    $"Tag '{tag.Name}' declares field '{field.Name}' of type '{field.Type.Head}', which " +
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
        ImmutableArray<BoundImplementation> implementBlocks,
        List<TraitDeclarationSyntax> traits)
    {
        var suppressed = new HashSet<(string, string)>();
        if (traits.Count < 2)
            return suppressed;

        var bySource = new Dictionary<string, List<(string Trait, string Field, TypeName Type)>>(StringComparer.Ordinal);
        foreach (var trait in traits)
        {
            var traitName = trait.Name ?? "";
            var aliasMap = BuildAliasMap(trait, implementBlocks);
            foreach (var required in trait.Fields)
            {
                if (required.Name is not { } requiredName || required.Type is not { } requiredType)
                    continue;
                var source = aliasMap.TryGetValue(requiredName, out var path)
                    ? string.Join(".", path)
                    : requiredName;
                if (!bySource.TryGetValue(source, out var list))
                    bySource[source] = list = new();
                list.Add((traitName, requiredName, TypeName.Of(requiredType)));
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

    private static ((string Trait, string Field, TypeName Type) A, (string Trait, string Field, TypeName Type) B)?
        FindIncompatibleTraitPair(List<(string Trait, string Field, TypeName Type)> reqs)
    {
        for (var i = 0; i < reqs.Count; i++)
            for (var j = i + 1; j < reqs.Count; j++)
            {
                if (string.Equals(reqs[i].Trait, reqs[j].Trait, StringComparison.Ordinal))
                    continue;
                if (!reqs[i].Type.Equals(reqs[j].Type))
                    return (reqs[i], reqs[j]);
            }
        return null;
    }

    private static Dictionary<string, ImmutableArray<string>> BuildAliasMap(
        TraitDeclarationSyntax trait, ImmutableArray<BoundImplementation> implementBlocks)
    {
        var map = new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
        var block = implementBlocks.FirstOrDefault(b => b.Trait == trait.Name);
        if (block is not null)
            foreach (var (traitField, source) in block.Mappings)
                if (!map.ContainsKey(traitField))
                    map[traitField] = source;
        return map;
    }

    private void CheckTraitConformance(
        string kind,
        string capitalizedKind,
        string declName,
        SourceLocation declLocation,
        ImmutableArray<BoundField> fields,
        ImmutableArray<BoundImplementation> implementBlocks,
        TraitDeclarationSyntax trait,
        HashSet<(string Trait, string Field)> conflicted)
    {
        var traitName = trait.Name ?? "";
        var fieldTypes = fields
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Type.TypeName, StringComparer.Ordinal);

        // Check for implement block that maps trait fields to declaration fields
        var implementBlock = implementBlocks.FirstOrDefault(b => b.Trait == traitName);
        var writtenBlock = implementBlock?.View as ImplementBlockSyntax;
        var aliasMap = new Dictionary<string, IReadOnlyList<string>>();
        if (writtenBlock is not null)
        {
            foreach (var mapping in writtenBlock.Mappings)
            {
                if (mapping.TraitField is not { } traitField)
                    continue;
                if (aliasMap.ContainsKey(traitField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for trait '{traitName}' on {kind} '{declName}' contains duplicate mapping for trait field '{traitField}'",
                        DiagnosticSeverity.Error,
                        mapping.Location));
                }
                else
                {
                    aliasMap[traitField] = mapping.SourcePath;
                }
            }
        }

        foreach (var required in trait.Fields)
        {
            if (required.Name is not { } requiredName || required.Type is not { } requiredType)
                continue;
            if (conflicted.Contains((traitName, requiredName)))
                continue;

            if (aliasMap.TryGetValue(requiredName, out var sourcePath))
            {
                var mappingLocation = writtenBlock!.Mappings
                    .First(m => m.TraitField == requiredName).Location;

                var isIdentityMapping = sourcePath.Count == 1
                    && string.Equals(sourcePath[0], requiredName, StringComparison.Ordinal);
                if (fieldTypes.ContainsKey(requiredName) && !isIdentityMapping)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitAliasShadowsField,
                        $"Implement block for trait '{traitName}' on {kind} '{declName}' maps trait field " +
                        $"'{requiredName}' to '{string.Join(".", sourcePath)}', shadowing the same-named " +
                        $"direct field '{requiredName}'; the trait's view uses the alias, not the direct field",
                        DiagnosticSeverity.Warning,
                        mappingLocation));
                }

                if (!fieldTypes.TryGetValue(sourcePath[0], out var rootType))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for '{traitName}' maps '{requiredName}' to '{string.Join(".", sourcePath)}', but field '{sourcePath[0]}' does not exist on {kind} '{declName}'",
                        DiagnosticSeverity.Error,
                        mappingLocation));
                }
                else
                {
                    var mappedType = ResolveFieldPathType(rootType, sourcePath);
                    if (mappedType is not null &&
                        !mappedType.Equals(TypeName.Of(requiredType)))
                    {
                        _diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.TraitNotSatisfied,
                            $"{capitalizedKind} '{declName}' maps trait field '{requiredName}' to " +
                            $"'{string.Join(".", sourcePath)}' of type '{mappedType.Format()}' but " +
                            $"trait '{traitName}' requires '{requiredType.Format()}'",
                            DiagnosticSeverity.Error,
                            mappingLocation));
                    }
                }
            }
            else if (fieldTypes.TryGetValue(requiredName, out var actual))
            {
                if (!actual.Equals(TypeName.Of(requiredType)))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitNotSatisfied,
                        $"{capitalizedKind} '{declName}' field '{requiredName}' has type '{actual.Format()}' but trait '{traitName}' requires '{requiredType.Format()}'",
                        DiagnosticSeverity.Error,
                        declLocation));
                }
            }
            // Missing entirely
            else
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitNotSatisfied,
                    $"{capitalizedKind} '{declName}' is missing trait field '{requiredName}' required by '{traitName}'",
                    DiagnosticSeverity.Error,
                    declLocation));
            }
        }
    }

    private TypeName? ResolveFieldPathType(TypeName rootType, IReadOnlyList<string> path)
    {
        var current = rootType;
        for (var i = 1; i < path.Count; i++)
        {
            var fields = _symbols.ResolveType(current.Head)?.Syntax is RecordDeclarationSyntax record
                ? record.Fields
                : null;
            var next = fields?.FirstOrDefault(f => f.Name == path[i])?.Type;
            if (next is null)
                return null;
            current = TypeName.Of(next);
        }
        return current;
    }

    private void RegisterTypeParameters(BoundDecl declaration)
    {
        if (declaration.Syntax.ChildNode(SyntaxKind.TypeParameterList) is not { } list)
            return;
        foreach (var parameter in list.ChildTokens(TokenKind.TypeIdentifier))
            if (!_typeParamsInScope.Add(parameter.Value))
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{declaration.Name} declares the type parameter '{parameter.Value}' twice.",
                    DiagnosticSeverity.Error, parameter.Location));
    }

    private void CheckUnion(BoundUnionDecl union)
    {
        RegisterTypeParameters(union);

        // A type case names a type as a field does (#1241, D8).
        foreach (var typeCase in union.TypeCases)
            CheckTypeRef(typeCase);

        foreach (var variant in union.Variants)
            foreach (var field in variant.Fields)
                CheckTypeRef(field.Type);
        CheckRepeatedCases("Union", union.Name, union.Variants);

        if (union.Transitions is { } transitions)
        {
            foreach (var entry in transitions.Entries)
                foreach (var param in entry.Parameters)
                    CheckTypeRef(param.Type);
            CheckHandlesGroups(transitions);

            foreach (var binding in transitions.Forall.SelectMany(block => block.Bindings))
                if (binding.WrittenType is { } bindingType)
                    CheckTypeRef(bindingType);
        }

        foreach (var tp in union.TypeParameters)
            _typeParamsInScope.Remove(tp);
    }

    private void CheckEnum(BoundEnumDecl en)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var discriminants = new Dictionary<long, string>();
        var wireStrings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in en.Members)
        {
            var value = member.Value;
            if (!names.Add(member.Name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateEnumMember,
                    $"Enum '{en.Name}' declares member '{member.Name}' more than once.",
                    DiagnosticSeverity.Error,
                    member.Location));
            }

            if (value > EnumDeclarationSyntax.MaxDiscriminant)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EnumDiscriminantOutOfRange,
                    $"Enum member '{en.Name}.{member.Name}' has discriminant {value}, which exceeds {EnumDeclarationSyntax.MaxDiscriminant}, "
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

    private void CheckError(BoundErrorDecl error)
    {
        foreach (var variant in error.Variants)
            foreach (var field in variant.Fields)
                CheckTypeRef(field.Type);
        CheckRepeatedCases("Error", error.Name, error.Variants);
    }

    private void CheckRepeatedCases(string kind, string owner, ImmutableArray<BoundVariant> variants)
    {
        var first = new Dictionary<string, BoundVariant>(StringComparer.Ordinal);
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

    private void CheckFunction(BoundFunctionDecl func)
    {
        // Param types and duplicate/capability parameter collisions
        var seenParams = new HashSet<string>(StringComparer.Ordinal);
        foreach (var param in func.Parameters)
        {
            CheckTypeRef(param.Type);
            var emitted = CSharpSpelling.EscapeCSharpIdentifier(param.Name);
            if (!seenParams.Add(emitted))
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
                         && CSharpSpelling.CapabilityReference(cap) == emitted) is { } capability)
            {
                var capParam = CSharpSpelling.CapabilityReference(capability);
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Function '{func.Name}' already takes the capability '{capability}' as '{capParam}'. Rename this parameter.",
                    DiagnosticSeverity.Error,
                    param.Location));
            }
        }

        // Return type
        CheckTypeRef(func.ReturnType);

        foreach (var channel in func.Rejects)
            CheckRejectsChannel(func, channel);

        foreach (var binding in func.Forall.SelectMany(p => p.Bindings))
            if (binding.WrittenType is { } bindingType)
                CheckTypeRef(bindingType);

        var clause = func.WrittenSyntax?.CapabilitiesClauseLocation ?? func.Location;
        if (func.Kind != FunctionKind.Contextual && func.Capabilities.Length > 0)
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

    private void CheckTransitionsCapabilities(string host, BoundTransitions? transitions)
    {
        if (transitions is null)
            return;

        CheckCapabilityList(
            transitions.Capabilities,
            $"in transitions on '{host}'",
            cap => $"Transitions on '{host}' name capability '{cap}' more than once in their `using` clause.",
            transitions.Location);
    }

    private static (bool Fieldless, UnionDeclarationSyntax? Union)? FieldlessKind(ModuleAnalysis analysis, BoundType baseType) =>
        baseType.Identity switch
        {
            BoundTypeIdentity.BuiltIn => (true, null),
            BoundTypeIdentity.Declared => analysis.DeclarationOf(baseType)?.Declaration switch
            {
                UnionDeclarationSyntax union => (true, union),
                EnumDeclarationSyntax or ErrorDeclarationSyntax => (true, null),
                _ => null,
            },
            _ => null,
        };

    private static string Described(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: "Entry" } && type.TypeArguments.Count == 2
            ? $"an entry of a `Map<{type.TypeArguments[0].Name.Format()}, {type.TypeArguments[1].Name.Format()}>`"
            : $"a `{type.Name.Format()}`";

    private static string? CaseToCopy(UnionDeclarationSyntax union) =>
        union.Variants.FirstOrDefault(v => v.Fields.Count > 0)?.Name
        ?? (union.TypeCases.Count > 0 ? union.TypeCases[0].Name : null);

    private void CheckWithExpr(BoundWith withExpr)
    {
        if (_activeAnalysis is not { } analysis)
            return;
        var baseType = HirBinder.Unwrap(withExpr.Base).Type;
        if (baseType is null)
            return;

        if (analysis.ResolveBaseType(baseType) is { AliasHops: > 0 } aliased
            && analysis.DeclarationOf(aliased.Base)?.Declaration is RecordDeclarationSyntax record)
        {
            var kind = record is ShapeDeclarationSyntax ? "shape" : "entity";
            var recordName = aliased.Base.Name.Format();
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidFieldAccess,
                $"`with` copies a shape or an entity, and `{withExpr.Base.Spelling}` is a "
                + $"`{baseType.Name.Format()}`, an alias over the {kind} `{recordName}`: the alias has no fields to set.",
                DiagnosticSeverity.Error,
                withExpr.Location)
            {
                Help = $"bind the value as the {kind} first (`let r: {recordName} = …`), then copy `r` with `with`.",
            });
            return;
        }

        if (analysis.ResolveBaseType(baseType) is { } resolvedValue
            && FieldlessKind(analysis, resolvedValue.Base) is { } fieldless)
        {
            var aliasClause = resolvedValue.AliasHops > 0
                ? $", an alias over `{resolvedValue.Base.Name.Format()}`"
                : fieldless.Union is not null ? ", a union" : string.Empty;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidFieldAccess,
                $"`with` copies a shape or an entity, and `{withExpr.Base.Spelling}` is "
                + $"{Described(baseType)}{aliasClause}, which has no fields to set.",
                DiagnosticSeverity.Error,
                withExpr.Location)
            {
                Help = fieldless.Union is { } union && CaseToCopy(union) is { } caseName
                    ? $"`with` needs a shape or an entity: match the value and copy the case a pattern binds "
                      + $"(`{caseName} {char.ToLowerInvariant(caseName[0])} => {char.ToLowerInvariant(caseName[0])} with {{ … }}`)."
                    : "`with` needs a shape or an entity; build the new value itself.",
            });
        }
    }

    private ParsedModule? _checkedModule;
    private VariantDomainIndex? _channelIndex;

    private VariantDomainIndex ChannelIndex() =>
        _channelIndex ??= DomainsOf(_checkedModule?.Name)
            ?? _activeAnalysis?.RejectionDomains
            ?? VariantDomains.BuildIndex(_checkedModule!, ActiveAllModules, _moduleLookup);

    private ChannelSet ChannelsOf(FunctionDeclarationSyntax func, string? declaringModule) =>
        RejectionChannels.Of(func, DomainsOf(declaringModule) ?? ChannelIndex());

    private ChannelSet ChannelsOf(BoundFunctionDecl func, string? declaringModule) =>
        RejectionChannels.Of(func, DomainsOf(declaringModule) ?? ChannelIndex());

    private void CheckRejectsChannel(BoundFunctionDecl func, BoundTypeRef channelRef)
    {
        var channelName = channelRef.Head;
        var channelLocation = channelRef.Location;
        var entry = RejectionChannels.Resolve(channelRef.WrittenType, ChannelIndex());
        switch (entry.Problem)
        {
            case ChannelProblem.None:
                if (entry.Member is null && channelName.IndexOf('.') < 0)
                    CheckTypeRef(channelRef, includeErrorTypes: true);
                break;

            case ChannelProblem.NotAnError:
                var qualified = channelName.IndexOf('.') >= 0;
                if (!qualified)
                    CheckTypeRef(channelRef, includeErrorTypes: true);
                var resolved = qualified ? null : _symbols.ResolveType(channelName, includeErrorTypes: true);
                if (qualified
                    || resolved is not null
                    && resolved.Syntax is not ErrorDeclarationSyntax
                    && !IsBuiltInErrorType(resolved))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TypeMismatch,
                        $"Function '{func.Name}' rejects type '{channelName}' which is not an error declaration",
                        DiagnosticSeverity.Error,
                        channelLocation));
                }
                break;

            case ChannelProblem.AliasAsWhole:
            {
                var alias = entry.Candidates[0];
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownRejectionChannel,
                    $"Function '{func.Name}' rejects '{channelName}', which is a type with checks, not an "
                    + "error type. A rejects clause names each rejection of the type it can reject with.",
                    DiagnosticSeverity.Error,
                    channelLocation)
                {
                    Help = "Write " + string.Join(" | ", alias.EffectiveVariants.Select(v => $"{channelName}.{v.Name}")) + ".",
                });
                break;
            }

            case ChannelProblem.UnknownType:
            {
                var typo = entry.Owner!.Value;
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownRejectionChannel,
                    $"Function '{func.Name}' rejects '{channelName}', but '{typo.OwnerPrefix}' names module "
                    + $"'{entry.OwnerModule}', which declares no '{typo.OwnerType}'.",
                    DiagnosticSeverity.Error,
                    channelLocation));
                break;
            }

            case ChannelProblem.UnknownOwner:
            {
                var hidden = entry.Owner!.Value;
                _diagnostics.Add(QualifierRefusals.OfOwner(_activeAnalysis, hidden, channelLocation) ?? new Diagnostic(
                    DiagnosticCodes.UndefinedType,
                    $"Function '{func.Name}' rejects '{channelName}', but '{hidden.OwnerPrefix}' does not bring "
                    + $"'{hidden.OwnerType}' into scope.",
                    DiagnosticSeverity.Error,
                    channelLocation)
                {
                    Help = "A qualifier reaches only the names its import brings in.",
                });
                break;
            }

            case ChannelProblem.UnresolvedOwner:
                _diagnostics.Add(QualifierRefusals.OfOwner(_activeAnalysis, entry.Owner!.Value, channelLocation) ?? new Diagnostic(
                    DiagnosticCodes.UndefinedType,
                    $"Function '{func.Name}' rejects '{channelName}', but '{entry.Owner!.Value.Owner}' is not a declared error type.",
                    DiagnosticSeverity.Error,
                    channelLocation));
                break;

            case ChannelProblem.UnknownMember:
            {
                var dot = channelName.LastIndexOf('.');
                var owner = channelName.Substring(0, dot);
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownRejectionChannel,
                    entry.Candidates.Count == 0
                        ? $"Function '{func.Name}' rejects '{channelName}', but '{owner}' is not an error type "
                          + "or a type with checks that name a rejection of their own."
                        : $"Function '{func.Name}' rejects '{channelName}', but '{owner}' declares no "
                          + $"rejection '{channelName.Substring(dot + 1)}'.",
                    DiagnosticSeverity.Error,
                    channelLocation)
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
                    $"Function '{func.Name}' rejects '{channelName}', which "
                    + string.Join(" and ", entry.Candidates.Select(c => $"'{c.Name}'"))
                    + " each declare. Name the type the rejection belongs to.",
                    DiagnosticSeverity.Error,
                    channelLocation)
                {
                    Help = "Write " + string.Join(" or ", entry.Candidates.Select(c => $"{c.Name}.{channelName}")) + ".",
                });
                break;
        }
    }

    private List<(BoundRecord Head, RejectionForm Form, RejectionKind Kind, bool Refused)> BracedOwnedHeads(BoundModule hir)
    {
        if (_bracedOwnedHeads is not null)
            return _bracedOwnedHeads;
        var found = new List<(BoundRecord, RejectionForm, RejectionKind, bool)>();
        if (_activeAnalysis is not { } analysis)
            return found;
        var scope = analysis.RejectionScope;
        foreach (var declaration in hir.Declarations)
        {
            RejectionHeadSite site;
            IEnumerable<BoundExpr> heads;
            IEnumerable<BoundExpr> rows = [];
            switch (declaration)
            {
                case BoundFunctionDecl f:
                    var channels = f.ChannelsIn(analysis.RejectionDomains);
                    site = new RejectionHeadSite(Channels: channels, BareFunctions: analysis.BareFunctionNames);
                    // With no clause a row names no channel (TRULIC2007).
                    heads = f.Checks.Select(c => c.Rejects)
                        .Concat(f.Body is null ? [] : FindRejectStatements(f.Body).Select(r => r.Error))
                        .Concat(channels.IsEmpty
                            ? []
                            : f.Verify.SelectMany(b => b.Rows).Select(r => r.Expectation.Rejects).OfType<BoundExpr>());
                    break;
                case BoundTypeAliasDecl a:
                    site = new RejectionHeadSite(OwnType: a.Checked, OwnModule: hir.Name);
                    heads = a.Checks.Select(c => c.Rejects);
                    rows = a.Verify.SelectMany(b => b.Rows).Select(r => r.Expectation.Rejects).OfType<BoundExpr>();
                    break;
                case BoundRecordDecl { Checked: { } record } r:
                    site = new RejectionHeadSite(OwnType: record, OwnModule: hir.Name);
                    heads = r.Checks.Select(c => c.Rejects);
                    break;
                default:
                    continue;
            }
            foreach (var (head, refused) in heads.Select(h => (h, true)).Concat(rows.Select(h => (h, false))))
                foreach (var leaf in declaration is BoundFunctionDecl ? Binding.ResultFlow.Leaves(head) : [HirBinder.Unwrap(head)])
                    if (leaf is BoundRecord braced
                        && RejectionForms.Resolve(braced) is { } form
                        && RejectionHeads.OwnedRejectionAt(braced, site, scope) is { } kind)
                        found.Add((braced, form, kind, refused));
        }
        return _bracedOwnedHeads = found;
    }

    private List<(BoundRecord Head, RejectionForm Form, RejectionKind Kind, bool Refused)>? _bracedOwnedHeads;

    private void CheckBracedOwnedRejections(BoundModule hir)
    {
        if (_activeAnalysis is not { } analysis)
            return;
        foreach (var (head, form, kind, refused) in BracedOwnedHeads(hir))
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

    private void CheckRejectionMessages(BoundModule hir)
    {
        var index = ChannelIndex();
        foreach (var decl in hir.Declarations)
        {
            IEnumerable<BoundVerify> blocks = decl switch
            {
                BoundFunctionDecl f => f.Verify,
                BoundTypeAliasDecl a => a.Verify,
                _ => [],
            };
            var channels = decl is BoundFunctionDecl function && _activeAnalysis is { } analysis
                ? function.ChannelsIn(analysis.RejectionDomains)
                : null;
            if (decl is BoundFunctionDecl checkedFunction)
                foreach (var check in checkedFunction.Checks)
                    foreach (var head in Binding.ResultFlow.Leaves(check.Rejects))
                        if (head is BoundCall { Arguments.Length: > 0 }
                            && _activeAnalysis is { } active && !RejectionHeads.ReadsValue(head, active)
                            && RejectionHeads.OwnedRejectionAt(head,
                                new RejectionHeadSite(Channels: channels, BareFunctions: active.BareFunctionNames),
                                active.RejectionScope) is { } owned && !active.RejectionDomains.IsForeignPrivate(owned.Group))
                            ReportMessageAsPayload(head, index, channels);
            foreach (var block in blocks)
                foreach (var row in block.Rows)
                    if (row.Expectation.Rejects is { } value)
                        ReportMessageAsPayload(HirBinder.Unwrap(value), index, channels);
            if (decl is BoundFunctionDecl { Body: { } body } bodyFunction)
            {
                if (_activeAnalysis is { } active && channels is { HasProblem: false })
                {
                    var site = new RejectionHeadSite(Channels: channels, BareFunctions: active.BareFunctionNames);
                    foreach (var reject in FindRejectStatements(body))
                    {
                        foreach (var head in Binding.ResultFlow.Leaves(reject.Error))
                        {
                            if (head is not BoundCall { Arguments.Length: > 0 } call
                                || RejectionForms.Resolve(call) is not { } form
                                || channels.IsEmpty && form.Owner is null
                                || RejectionHeads.ReadsValue(call, active)
                                || RejectionHeads.BareCallClash(call, bodyFunction, active) is not null
                                || RejectionHeads.OwnedRejectionAt(call, site, active.RejectionScope) is not { } owned
                                || active.RejectionDomains.IsForeignPrivate(owned.Group)
                                || _diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Location == call.Location))
                                continue;
                            ReportMessageAsPayload(call, owned.Group.Name, owned.Variant.Name, form.Spelling);
                        }
                    }
                }
                foreach (var node in HirWalk.DescendantsAndSelf(body))
                {
                    if (node is not BoundMatch match)
                        continue;
                    ReportUnhandledAliasMatch(match);
                    foreach (var arm in match.Arms)
                        ReportMessageAsPayload(arm.Pattern, index);
                }
            }
        }
    }

    private void ReportUnhandledAliasMatch(BoundMatch match)
    {
        if (match.Handled is not { Owners: not null } handling)
            return;
        for (var i = 0; i < match.Arms.Length; i++)
        {
            var arm = match.Arms[i];
            if (RejectionSites.IsValueArm(handling, arm.Pattern.Syntax, _activeAnalysis)
                || MatchArmSubsumption.VariantName(arm.Pattern.Syntax) is not { } variant
                || RejectionSites.OwnersSharing(handling, variant) is not { Count: > 0 } sharing
                || RejectionSites.QualifierOf(arm.Pattern.Syntax) is not null)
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

    private void ReportMessageAsPayload(BoundNode node, VariantDomainIndex index, ChannelSet? channels = null)
    {
        IReadOnlyList<string>? targetParts;
        string? targetName;
        switch (node)
        {
            case BoundCall { Arguments.Length: > 0 } call:
                targetParts = call.WrittenCallPath;
                targetName = HirBinder.Unwrap(call.Callee).WrittenName;
                break;
            case BoundVariantPattern { Payload.Length: > 0, Head: { } head }:
                targetParts = head.WrittenPath;
                targetName = head.WrittenName;
                break;
            default:
                return;
        }
        if (channels is not null && _activeAnalysis is { } rowAnalysis
            && RejectionHeads.RefusesForeignOwnedRow(
                RejectionForms.ResolveTarget(node.View, channels, rowAnalysis.RejectionScope), true))
            return;
        VariantDomain? owner = null;
        string? variant = null;
        if (channels is { IsEmpty: false } && _activeAnalysis is { } analysis
            && RejectionHeads.OwnedRejectionAt(node.View, new RejectionHeadSite(Channels: channels), analysis.RejectionScope) is { } carried)
        {
            owner = carried.Group;
            variant = carried.Variant.Name;
        }
        else if (targetParts is { Count: >= 2 }
                 && OwnerSegment(targetParts) is { } ownerName
                 && index.AliasRejectionsOf(ownerName) is { } alias && alias.Declares(targetParts[^1])
                 && RejectionForms.DeclaredErrorDomainFor(ownerName, index) is null)
        {
            owner = alias;
            variant = targetParts[^1];
        }
        else if (targetName is not null
                 && index.CaseCandidates(targetName) is { Domains.Count: 0, AliasRejections: [var bare, ..] })
        {
            owner = bare;
            variant = targetName;
        }
        if (owner is not null && variant is not null)
            ReportMessageAsPayload(node, owner.Name, variant);

        static string? OwnerSegment(IReadOnlyList<string> parts)
        {
            if (!string.Equals(parts[^2], "Variants", StringComparison.Ordinal))
                return parts[^2];
            if (parts.Count < 3)
                return null;
            var emitted = parts[^3];
            return emitted[(emitted.LastIndexOf('.') + 1)..];
        }
    }

    private void ReportMessageAsPayload(BoundNode call, string owner, string variant, string? bodySpelling = null)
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
            DeferredRejectionDiagnostics[diagnostic] = call.Syntax;
    }

    private void CheckInlineRejectionNames(BoundTypeAliasDecl alias) =>
        CheckInlineRejectionNames("Alias", alias.Name, alias.Checks, inRecord: true,
            [.. ReservedMemberNames.AliasReservedNames,
             .. ReservedMemberNames.GeneratedTypeNames(
                 alias.Name, RejectionForms.OwnerKey(_checkedModule?.Name, alias.Name), alias.Checked.Checks, DeclaredOwner),
             .. ReservedMemberNames.InlineRejectionRecordMembers],
            "is a name the alias already has as a type");

    private void CheckInlineRejectionNames(BoundRecordDecl record, BoundTransitions? transitions)
    {
        if (record.Checked is not { } owner)
            return;
        var reserved = record is BoundShapeDecl
            ? ReservedMemberNames.ShapeReservedNames
            : ReservedMemberNames.EntityReservedNames;
        var typeParams = record.TypeParameters;
        var taken = new HashSet<string>(StringComparer.Ordinal);
        if (typeParams.Length == 0)
        {
            taken.UnionWith(reserved);
            foreach (var field in record.Fields)
                taken.Add(field.Name);
        }
        taken.UnionWith(ReservedMemberNames.GeneratedTypeNames(
            owner.Name, RejectionForms.OwnerKey(_checkedModule?.Name, owner.Name), owner.Checks, DeclaredOwner));
        taken.UnionWith(ReservedMemberNames.InlineRejectionRecordMembers);
        foreach (var example in record.Examples)
            taken.Add(example.Name);
        if (transitions is not null && transitions.GeneratesCommands(typeParams))
            taken.Add(TransitionOwnership.CommandUnion);
        var ownerKind = record is BoundEntityDecl ? "entity" : "shape";
        var kind = record is BoundEntityDecl ? "Entity" : "Shape";
        CheckInlineRejectionNames(kind, owner.Name, record.Checks, inRecord: typeParams.Length == 0, taken,
            $"is a name the {ownerKind} already has");
    }

    private void CheckInlineRejectionNames(
        string kind, string owner, ImmutableArray<BoundCheck> checks, bool inRecord, HashSet<string> taken, string takenClause)
    {
        if (_checkedModule is null)
            return;
        var index = ChannelIndex();
        var errors = index.Visible.Where(d => d.IsError).ToList();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var lowered = kind.ToLowerInvariant();
        foreach (var check in checks)
        {
            if (check.RejectionForm is not { Owner: null } form
                || !reported.Add(form.Variant))
                continue;
            if (taken.Contains(form.Variant)
                || string.Equals(form.Variant, owner, StringComparison.Ordinal))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{kind} '{owner}' names the rejection '{form.Variant}', which {takenClause}.",
                    DiagnosticSeverity.Error,
                    check.Rejects.Location)
                {
                    Help = $"Rename the rejection, for example `{owner}{form.Variant}`.",
                });
                continue;
            }
            if (inRecord && string.Equals(form.Variant, ReservedMemberNames.RecordForbiddenMember, StringComparison.Ordinal))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{kind} '{owner}' names the rejection '{form.Variant}', a name C# does not allow for a member of a "
                    + $"record, and the rejection is a member of the record '{owner}' emits as.",
                    DiagnosticSeverity.Error,
                    check.Rejects.Location)
                {
                    Help = $"Rename the rejection, for example `{owner}{form.Variant}`.",
                });
                continue;
            }
            if (ReservedMemberNames.HiddenObjectMembers.Contains(form.Variant))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"{kind} '{owner}' names the rejection '{form.Variant}', whose static member would hide the member "
                    + $"'{form.Variant}' that 'object' gives the class holding it (CS0108).",
                    DiagnosticSeverity.Error,
                    check.Rejects.Location)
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
                    check.Rejects.Location)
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
                check.Rejects.Location)
            {
                Help = member is not null
                    ? $"Name the declared member, `rejects {member.Name}.{form.Variant}`, or rename the {lowered}'s rejection."
                    : $"Rename the {lowered}'s rejection.",
            });
        }
    }

    private void CheckBareMembers(BoundTransitions? transitions, ImmutableArray<BoundField> fields = default)
    {
        if (transitions is null)
            return;
        if (_activeAnalysis is { } analysis)
            foreach (var fact in transitions.Handles.SelectMany(group => group.Facts))
                CheckWrittenOwners($"fact '{fact.Name}'",
                    fact.Arrows.SelectMany(arrow => arrow.Checks).Select(check => check.Rejects)
                        .Where(TransitionRejections.IsValuePayload),
                    valueRejects: true);
        foreach (var entry in transitions.Entries)
        {
            var arrowRejects = entry.Arrows
                .SelectMany(arrow => arrow.Checks.Select(check => check.Rejects))
                .Concat(entry.OtherwiseRejects is { } otherwise ? [otherwise] : []);
            var clauseRejects = entry.Clauses?.Checks.Select(check => check.Rejects) ?? [];
            if (transitions.Decorating)
            {
                var raised = arrowRejects.Concat(clauseRejects).ToList();
                CheckBareMembers($"transition '{entry.Name}'", raised);
                CheckWrittenOwners($"transition '{entry.Name}'", raised, ownerNamedElsewhere: true,
                    fields: fields, valueRejects: true);
            }
            else
            {
                var raised = arrowRejects.ToList();
                CheckBareMembers($"transition '{entry.Name}'", raised);
                CheckWrittenOwners($"transition '{entry.Name}'",
                    raised.Concat(clauseRejects), ownerNamedElsewhere: true,
                    fields: fields, valueRejects: true);
            }
        }
    }

    private void CheckWrittenOwners(
        string subject, IEnumerable<BoundExpr> heads, bool ownerNamedElsewhere = false,
        ImmutableArray<BoundField> fields = default, bool valueRejects = false)
    {
        if (_checkedModule is null)
            return;
        var hasFields = !fields.IsDefault;
        foreach (var head in heads)
        {
            var unwrapped = HirBinder.Unwrap(head);
            var analysis = _activeAnalysis ?? _analysis;
            if (analysis is not null && (valueRejects
                ? TransitionRejections.IsValuePayload(unwrapped)
                : hasFields && TransitionRejections.ReadsAValue(unwrapped)))
            {
                if (ValueRejection(subject, unwrapped, analysis, valueRejects) is { } refused
                    && (_ownerReported ??= []).Add(unwrapped.Location))
                    _diagnostics.Add(refused);
                continue;
            }
            if (RejectionForms.Resolve(unwrapped) is not { Owner: not null } form)
                continue;
            var judged = RejectionHeads.Judge(form, ChannelSet.Empty, _activeAnalysis!.RejectionScope);
            var diagnostic = judged.Verdict switch
            {
                // A transition's rejection is an expression, and the expression reports the refusal of its qualifier.
                HeadVerdict.UnknownOwner when QualifierRefusals.OfOwner(analysis, form, unwrapped.Location) is { } refusal =>
                    ownerNamedElsewhere ? null : refusal,
                HeadVerdict.UnknownOwner when form.OwnerPrefix is not null || !ownerNamedElsewhere =>
                    RejectionHeads.UnknownOwner(form, subject, unwrapped.Location),
                HeadVerdict.UnknownMember => new Diagnostic(
                    DiagnosticCodes.ClosedRejectionSetViolation,
                    $"Rejection '{form.Variant}' is not a variant of '{form.Owner}' in {subject}.",
                    DiagnosticSeverity.Error,
                    unwrapped.Location)
                {
                    Help = judged.WrittenOwner is { } owner
                        ? $"'{form.Owner}' declares: " + string.Join(", ", owner.EffectiveVariants.Select(v => v.Name)) + "."
                        : null,
                },
                _ => null,
            };
            if (diagnostic is not null && (_ownerReported ??= []).Add(unwrapped.Location))
                _diagnostics.Add(diagnostic);
        }
    }

    private HashSet<SourceLocation>? _ownerReported;

    /// <summary>A check of an alias, a shape or an entity raises one rejection into the owner's closed set, so a
    /// <c>? :</c>, <c>match</c> or <c>table</c> after its <c>rejects</c> may choose only its text.</summary>
    private void CheckChosenRejections(string subject, ImmutableArray<BoundCheck> checks)
    {
        if ((_activeAnalysis ?? _analysis) is not { } analysis)
            return;
        foreach (var check in checks)
        {
            var rejects = HirBinder.Unwrap(check.Rejects);
            if (rejects is not (BoundConditional or BoundMatch or BoundTable))
                continue;
            var leaves = Binding.ResultFlow.Leaves(rejects).ToList();
            var named = leaves
                .Where(leaf => !TransitionRejections.ReadsAValue(leaf) && RejectionForms.Resolve(leaf) is not null)
                .ToList();
            if (named.Count == 0 && !leaves.Any(leaf =>
                    leaf.Type is { } type && TransitionRejections.ValueError(type, analysis) is not null))
                continue;
            var spellings = named.Select(leaf => $"`check … rejects {leaf.Spelling}`").Distinct(StringComparer.Ordinal).ToList();
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ChosenConstructionRejection,
                $"The check of {subject} chooses between rejections. A check of an alias, a shape or an entity names one rejection.",
                DiagnosticSeverity.Error,
                rejects.Location)
            {
                Help = spellings.Count == 0
                    ? "Write one check for each rejection, with the condition that selects it, and name each rejection; "
                        + "a check of an alias, a shape or an entity does not reject with a value."
                    : $"Write one check for each rejection, with the condition that selects it: {string.Join(", ", spellings)}.",
            });
        }
    }

    private static Diagnostic? ValueRejection(string subject, BoundExpr head, ModuleAnalysis analysis, bool transition)
    {
        var value = head.Type ?? analysis.Facts.TypeOf(head.Syntax);
        if (value is null)
        {
            if (!transition || analysis.Facts.DisagreementsBelow(head.Syntax) is not [var conflict, ..])
                return null;
            var mixed = TransitionRejections.ValueError(conflict.Earlier, analysis) is not null
                && TransitionRejections.ValueError(conflict.Other, analysis) is not null;
            return new Diagnostic(
                mixed ? DiagnosticCodes.MixedTransitionRejectionUnions : DiagnosticCodes.NonErrorTransitionRejectionType,
                $"The branches of the rejection in {subject} give '{conflict.Earlier.Name.Format()}' and '{conflict.Other.Name.Format()}'. "
                    + "Each branch must give a member of the same declared error.",
                DiagnosticSeverity.Error,
                conflict.Result.Location);
        }
        var spelled = RejectionForms.Resolve(head)?.Spelling ?? head.Spelling;
        var target = head is BoundCall call ? HirBinder.Unwrap(call.Callee) : head;
        var field = target switch
        {
            BoundPath { Head: BoundFieldSymbol, Parts.Length: > 0 } path => path.Parts[0],
            BoundFieldReference { WrittenPath: { Count: > 0 } parts, PathHead: BoundFieldSymbol } => parts[0],
            BoundFieldReference { WrittenName: { } fieldName } => fieldName,
            BoundMemberAccess { WrittenPath: { Count: > 0 } parts, Object: var obj }
                when HirBinder.Unwrap(obj) is BoundFieldReference { WrittenWithSelf: false }
                     or BoundPath { Head: BoundFieldSymbol } => parts[0],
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
            $"Rejection '{spelled}' in {subject} {reads} of type '{value.Name.Format()}', which is not a declared error; "
                + "a transition rejects with a declared error.",
            DiagnosticSeverity.Error,
            head.Location)
        {
            Help = help,
        };
    }

    private void CheckBareMembers(string subject, List<BoundExpr> forms)
    {
        if (_checkedModule is null)
            return;
        var analysis = _activeAnalysis ?? _analysis;
        var index = ChannelIndex();
        foreach (var head in forms.SelectMany(Binding.ResultFlow.Leaves))
        {
            if (RejectionForms.Resolve(head) is not { Owner: null } bare
                || analysis is not null && TransitionRejections.ReadsAValue(head))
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

    private void CheckBareHeadsThatCall(BoundFunctionDecl function)
    {
        if (_checkedModule is null || function.EffectiveRejects is null)
            return;
        var heads = function.Checks.Select(c => c.Rejects)
            .Concat(function.Body is null ? [] : FindRejectStatements(function.Body).Select(r => r.Error));
        foreach (var head in heads)
        {
            var unwrapped = HirBinder.Unwrap(head);
            if (unwrapped is not BoundCall { Callee: var callee } call
                || HirBinder.Unwrap(callee).WrittenName is not { } name
                || RejectionHeads.BareCallClash(call, function, _activeAnalysis!) is not { } kind)
                continue;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"function '{function.Name}' rejects '{name}', which is also a function: the bare name reads as a call to it.",
                DiagnosticSeverity.Error,
                call.Location)
            {
                Help = $"Name the member, `{kind.Spelling}`, or rename the function.",
            });
        }
    }

    private void CheckUnclosedHeads(BoundFunctionDecl function)
    {
        if (_checkedModule is null || _activeAnalysis is not { } analysis
            || function.EffectiveRejects is not null)
            return;
        var hir = _hir!;
        var heads = RejectionHeads.UnclosedHeads(function, analysis).ToList();
        CheckWrittenOwners(
            $"function '{function.Name}'",
            heads.Where(h => h.Form.Owner is not null).Select(h => hir.Slotted(h.Head) ?? hir.Bind(h.Head)));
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
            else if (judged.Verdict == HeadVerdict.Outside && SyntaxView.Of(head) is CallExpressionSyntax
                     && _symbols.PrivateDeclarationSpelled(form.Variant) is { Syntax: FunctionDeclarationSyntax } hiddenFunction)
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
            else if (judged.Verdict == HeadVerdict.Outside && SyntaxView.Of(head) is not ConstructExpressionSyntax)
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

        foreach (var head in function.Checks.SelectMany(check => Binding.ResultFlow.Leaves(check.Rejects)))
        {
            var (_, judged) = RejectionHeads.ReadClauseFreeReject(head, analysis);
            string? refusedType = judged switch
            {
                { Verdict: HeadVerdict.Resolved, Kind.Group: { IsError: false, IsAliasRejection: false } group } => group.Name,
                null when (head.Type ?? analysis.Facts.TypeOf(head.Syntax)) is { } type
                    && TransitionRejections.ValueError(type, analysis) is null => type.Name.Format(),
                _ => null,
            };
            if (refusedType is null)
                continue;
            var diagnostic = new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection in function '{function.Name}' has type '{refusedType}': a clause-free check requires a declared error or a declared alias or record rejection.",
                DiagnosticSeverity.Error, head.Location);
            _diagnostics.Add(diagnostic);
            DeferredRejectionDiagnostics[diagnostic] = head.Syntax;
        }
    }

    private List<VariantDomain> HiddenOwners(string name) => HiddenOwners(_checkedModule!, _activeAnalysis!, name);

    internal static List<VariantDomain> HiddenOwners(ParsedModule module, ModuleAnalysis analysis, string name)
    {
        var closure = VariantDomains.BuildIndex(ImportClosure(module, [.. analysis.VisibleModules], null), module);
        return closure.Domains.Concat(closure.AliasRejections)
            .Where(domain => !closure.IsForeignPrivate(domain) && domain.DeclaringModule is { } declaring
                && !string.Equals(declaring, VariantDomains.BuiltInModule, StringComparison.Ordinal)
                && domain.Variant(name) is { TypeCase: null })
            .ToList();
    }

    private HashSet<string> BareFunctionNames() => _activeAnalysis!.BareFunctionNames;

    private (RejectionForm Form, string Owner)? DeclaredOwner(CheckClauseSyntax check) =>
        _activeAnalysis is { } analysis
            ? RejectionForms.DeclaredOwner(check, analysis)
            : RejectionForms.Resolve(check.RejectsExpr) is { } form ? (form, form.OwnerType ?? string.Empty) : null;

    private void CheckRejectionCallGraph(BoundModule hir, ParsedModule? allFunctionsSource = null)
    {
        var functionsByName = RejectionSites.IndexModuleFunctions(allFunctionsSource ?? hir.Analysis.Module);

        foreach (var func in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            var (unhandledCalls, unhandledConversions) = UnhandledInFunction(func, hir);
            foreach (var (qualifier, name) in unhandledCalls)
            {
                var callee = ResolveCallee(qualifier, name, functionsByName, out var calleeModule);
                if (callee is null)
                    continue;

                var calleeRejects = ExternContracts.GetEffectiveRejects(callee);
                if (calleeRejects is null)
                    continue;

                var written = qualifier is null ? name : qualifier + "." + name;
                var calleeChannels = ChannelsOf(callee, calleeModule);

                if (func.EffectiveRejects is null)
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
                        callee,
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

            foreach (var (call, member) in unhandledConversions)
            {
                var written = TemporalRejection.Describe(member);
                if (func.EffectiveRejects is null)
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
                         && !string.Equals(func.EffectiveRejects.Head, member.Rejects, StringComparison.Ordinal))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IncompatibleRejection,
                        $"Function '{func.Name}' rejects '{func.EffectiveRejects.Head}' but calls "
                        + $"{written}, which rejects '{member.Rejects}'; use match to handle the "
                        + "rejection" + TemporalRejection.OrWriteTheTotalOne(member),
                        DiagnosticSeverity.Error,
                        call.Location));
                }
            }
        }
    }

    private (List<(string? Qualifier, string Name)> Calls, List<(CallExpressionSyntax Call, TemporalMembers.Member Member)> Conversions)
        UnhandledInFunction(BoundFunctionDecl func, BoundModule hir)
    {
        var calls = new List<(string? Qualifier, string Name)>();
        var conversions = new List<(CallExpressionSyntax Call, TemporalMembers.Member Member)>();
        var roots = func.Checks.Select(c => (BoundNode)c.Rejects)
            .Concat(func.Body is null ? [] : [(BoundNode)func.Body]);
        foreach (var root in roots)
        {
            var handled = new HashSet<BoundNode>(SameSyntax.Instance);
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (node is BoundMatch { Handled: not null } match
                    && HirBinder.Unwrap(match.Subject) is BoundCall subjectCall)
                {
                    handled.Add(subjectCall);
                }
            }
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (node is not BoundCall call || handled.Contains(call))
                    continue;
                if (CallSiteOf(call, hir) is { } site)
                    calls.Add((site.Qualifier, site.Name));
                if (call.View is CallExpressionSyntax writtenCall && _conversions.TryGetValue(writtenCall, out var member))
                    conversions.Add((writtenCall, member));
            }
        }
        return (calls, conversions);
    }

    private static (string? Qualifier, string Name, bool OnReceiver)? CallSiteOf(BoundCall call, BoundModule hir)
    {
        // A case construction calls no function, whatever function its spelling would also name.
        if (call.Target is BoundVariantSymbol)
            return null;
        var callee = HirBinder.Unwrap(call.Callee);
        if (call.IsReceiverCall && call.Target is BoundDeclarationSymbol fn
            && callee is BoundMemberAccess { Member: var member }
            && string.Equals(fn.Name, member, StringComparison.Ordinal))
        {
            var qualifier = string.Equals(fn.Module, hir.Analysis.Module.Name, StringComparison.Ordinal)
                ? null
                : fn.Module;
            return (qualifier, fn.Name, true);
        }
        if (callee.WrittenName is { } name)
            return (null, name, false);
        if (call.WrittenCallPath is { Count: >= 2 } parts)
            return (string.Join(".", parts.Take(parts.Count - 1)), parts[parts.Count - 1], false);
        return null;
    }

    private static IEnumerable<BoundReject> FindRejectStatements(BoundBlock root)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
            if (node is BoundReject reject)
                yield return reject;
    }

    private static IEnumerable<BoundNode> CodeRoots(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    if (fn.Body is { } body) yield return body;
                    foreach (var check in fn.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    break;
                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    if (ActiveTransitionsOf(record, hir) is { } recordTransitions)
                        foreach (var root in TransitionCodeRoots(recordTransitions))
                            yield return root;
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionCodeRoots(unionTransitions))
                        yield return root;
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> TransitionCodeRoots(BoundTransitions transitions)
    {
        if (transitions.InitRecord is { } initFields)
            foreach (var field in initFields)
                yield return field.Value;
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var root in ArrowCodeRoots(arrow))
                    yield return root;
            if (entry.Clauses is { } clauses)
                foreach (var root in ArrowCodeRoots(clauses))
                    yield return root;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                foreach (var arrow in fact.Arrows)
                    foreach (var root in ArrowCodeRoots(arrow))
                        yield return root;
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return otherwise;
            }
        }
    }

    private static IEnumerable<BoundNode> ArrowCodeRoots(BoundTransitionArrow arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.Rejects;
        }
        if (!arrow.Inherited && arrow.Target is { } target) yield return target;
        foreach (var update in arrow.Updates) yield return update.Value;
    }

    private static IEnumerable<BoundNode> ExpressionRoots(BoundModule hir, bool includeVerifyTaggedWith = true)
    {
        foreach (var root in hir.DeclarationTagArguments())
            yield return root;
        foreach (var root in CodeRoots(hir))
            yield return root;
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundTypeAliasDecl alias:
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: includeVerifyTaggedWith))
                                yield return root;
                    break;
                case BoundFunctionDecl fn:
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: includeVerifyTaggedWith))
                                yield return root;
                    foreach (var forall in fn.Forall)
                    {
                        if (forall.Where is { } where) yield return where;
                        foreach (var row in forall.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: true))
                                yield return root;
                    }
                    break;
                case BoundRecordDecl record:
                    if (ActiveTransitionsOf(record, hir) is { } recordTransitions)
                        foreach (var root in TransitionSpecRoots(recordTransitions, includeVerifyTaggedWith))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return field.Value;
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionSpecRoots(unionTransitions, includeVerifyTaggedWith))
                        yield return root;
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> TransitionSpecRoots(BoundTransitions transitions, bool includeVerifyTaggedWith)
    {
        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord, includeTaggedWith: includeVerifyTaggedWith))
                    yield return root;
        foreach (var forall in transitions.Forall)
        {
            if (forall.Where is { } where) yield return where;
            foreach (var row in forall.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord, includeTaggedWith: true))
                    yield return root;
        }
    }

    private static IEnumerable<BoundNode> RowRoots(BoundVerifyRow row, bool wholeRecord, bool includeTaggedWith)
    {
        var skipFromState = wholeRecord && row.HasFromState;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            if (skipFromState && i == 1) continue;
            yield return row.Inputs[i].Value;
        }
        var expected = row.Expectation;
        if (expected.Equality is { } eq) yield return eq;
        if (expected.Rejects is { } rej) yield return rej;
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return emitted;
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field) yield return field;
                if (item.Predicate is { } predicate) yield return predicate;
            }
        }
        if (includeTaggedWith && expected.TaggedWith is { } tags)
            foreach (var root in TagRoots(tags))
                yield return root;
    }

    private static IEnumerable<BoundNode> TagRoots(ImmutableArray<BoundTag> tags)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Arguments)
                yield return arg.Value;
    }

    private FunctionDeclarationSyntax? ResolveCallee(
        string? qualifier, string name, Dictionary<string, FunctionDeclarationSyntax> functionsByName,
        out string? declaringModule) =>
        RejectionSites.ResolveCallee(qualifier, name, _symbols, functionsByName, out declaringModule);

    private (string Caller, string Callee, IReadOnlyList<RejectionKind>? Missing)? IncompatibleChannels(
        BoundFunctionDecl func, FunctionDeclarationSyntax callee, ChannelSet calleeChannels, string? calleeModule)
    {
        var callerChannels = ChannelsOf(func, _checkedModule?.Name);
        var resolved = !callerChannels.HasProblem && !calleeChannels.HasProblem
            && callerChannels.Kinds.Count > 0 && calleeChannels.Kinds.Count > 0;
        if (!resolved)
        {
            return func.Rejects.Length <= 1 && callee.MoreRejects.Count == 0
                   && IncompatibleChannel(func.EffectiveRejects!.Head, ExternContracts.GetEffectiveRejects(callee)!.Head, calleeModule)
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
        string callerRejects, string calleeRejects, string? calleeModule)
    {
        if (!string.Equals(callerRejects, calleeRejects, StringComparison.Ordinal))
            return (callerRejects, calleeRejects);

        var caller = DomainsOf(_symbols.ModuleName)?.DomainOf(callerRejects);
        var callee = DomainsOf(calleeModule)?.DomainOf(calleeRejects);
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
        var allModules = ActiveAllModules;
        if (allModules.Count == 0)
            return null;
        if (_domainsByModule.TryGetValue(moduleName, out var cached))
            return cached;

        _moduleLookup ??= ModuleVisibility.BuildModuleLookup(allModules);
        if (!_moduleLookup.TryGetValue(moduleName, out var owner))
            return null;

        var index = VariantDomains.BuildIndex(owner, allModules, _moduleLookup);
        _domainsByModule[moduleName] = index;
        return index;
    }

    private void CheckHandlesGroups(BoundTransitions? transitions)
    {
        if (transitions is null)
            return;
        foreach (var group in transitions.Handles)
        {
            CheckTypeRef(group.Union);
            var eventsEntry = _symbols.ResolveType(group.Union.Head);
            if (eventsEntry is not null && eventsEntry.Syntax is not UnionDeclarationSyntax)
            {
                var viaAlias = TransitionAnalyzer.ResolveThroughAliases(group.Union.Head, _symbols, _symbolTables);
                var viaAliasName = viaAlias?.Name;
                var home = viaAliasName is null || ReferenceEquals(_symbols.ResolveType(viaAliasName)?.Syntax, viaAlias)
                    ? null
                    : _symbolTables?.Values.FirstOrDefault(table =>
                        ReferenceEquals(table.ResolveOwnType(viaAliasName)?.Syntax, viaAlias))?.ModuleName;
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TypeMismatch,
                    viaAliasName is not null
                        ? $"the fact group `{group.Union.Head}` names an alias of union '{viaAliasName}'; "
                            + $"a fact group names the union itself: `{viaAliasName} {{ … }}`"
                        : $"the fact group `{group.Union.Head}` names a type that is not a union; a fact is a variant of a union",
                    DiagnosticSeverity.Error,
                    group.Union.Location)
                {
                    Help = home is null ? null : $"import the union by its name: `import {home} {{ {viaAliasName} }}`",
                });
            }
            if (_activeAnalysis is null
                || TransitionRejections.FactChannelPayload(group) is not { } payload
                || TransitionRejections.ReadsAValue(payload)
                || TransitionRejections.ErrorUnionOf(payload) is not { } owner)
                continue;
            var rejects = WrittenType.Simple(owner, payload.Location);
            CheckTypeRef(rejects, includeErrorTypes: true);
            var resolved = _symbols.ResolveType(owner, includeErrorTypes: true);
            if (resolved is not null && resolved.Syntax is not ErrorDeclarationSyntax && !IsBuiltInErrorType(resolved))
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TypeMismatch,
                    $"the `{group.Union.Head}` facts reject type '{owner}', which is not an error declaration",
                    DiagnosticSeverity.Error,
                    rejects.Location));
        }
    }
}
