using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Lsp.Refactoring;

/// <summary>
/// Workspace-wide reverse index of every symbol definition and every reference
/// to it, with usage kinds. The shared engine behind References, Rename, Move,
/// and Extract.
/// </summary>
public sealed class SymbolGraph
{
    private readonly Dictionary<SymbolKey, SymbolDefinition> _definitions;
    private readonly HashSet<SymbolKey> _ambiguousKeys;
    private readonly Dictionary<SymbolKey, List<SymbolReference>> _references;
    private readonly Dictionary<string, List<(SymbolSpan Span, SymbolKey Key)>> _spansByUri;

    private SymbolGraph(
        List<SymbolDefinition> definitions,
        List<SymbolReference> references)
    {
        // Keys are name-based, so two declarations can collide on one key:
        // duplicate declarations (TRULIC2003 mid-edit code) or same-named
        // bindings in sibling scopes (match arms, facts). The map
        // keeps the last definition; the colliding keys are remembered so rename
        // can refuse instead of silently skipping all but one declaration.
        _definitions = new Dictionary<SymbolKey, SymbolDefinition>();
        _ambiguousKeys = new HashSet<SymbolKey>();
        foreach (var def in definitions)
        {
            if (_definitions.ContainsKey(def.Key))
                _ambiguousKeys.Add(def.Key);
            _definitions[def.Key] = def;
        }

        _references = new Dictionary<SymbolKey, List<SymbolReference>>();
        foreach (var reference in references)
        {
            if (!_references.TryGetValue(reference.Key, out var list))
                _references[reference.Key] = list = new List<SymbolReference>();
            list.Add(reference);
        }

        // Position index: every definition and reference span, per URI, for
        // cursor-position lookup
        _spansByUri = new Dictionary<string, List<(SymbolSpan, SymbolKey)>>();
        foreach (var def in definitions)
            AddSpan(def.NameSpan, def.Key);
        foreach (var reference in references)
            AddSpan(reference.Span, reference.Key);

        foreach (var spans in _spansByUri.Values)
            spans.Sort((a, b) => a.Span.Line != b.Span.Line
                ? a.Span.Line.CompareTo(b.Span.Line)
                : a.Span.Column.CompareTo(b.Span.Column));
    }

    private void AddSpan(SymbolSpan span, SymbolKey key)
    {
        if (!_spansByUri.TryGetValue(span.Uri, out var list))
            _spansByUri[span.Uri] = list = new List<(SymbolSpan, SymbolKey)>();
        list.Add((span, key));
    }

    /// <summary>Builds the graph from every document tracked by the workspace.</summary>
    public static SymbolGraph Build(TrulicWorkspace workspace)
    {
        var definitions = new List<SymbolDefinition>();
        var references = new List<SymbolReference>();
        var documents = workspace.GetAllDocumentUris()
            .Select(uri => (Uri: uri, Module: workspace.GetDocumentModule(uri)))
            .Where(document => document.Module is not null)
            .ToList();
        var modules = documents.Select(document => document.Module!).ToList();
        var moduleLookup = UfcsRewriter.BuildModuleLookup(modules);
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);

        foreach (var document in documents)
        {
            var module = document.Module!;
            var table = workspace.GetSymbolTable(document.Uri);
            var tokens = workspace.GetTokens(document.Uri);
            if (table is null)
                continue;

            var analysis = ModuleAnalysis.Build(module, modules);
            var bareVariantValues = BareVariants.Resolve(module, modules, moduleLookup, calleeEmits);
            // Which matches are the handling form is the rewriter's decision;
            // the walk reads the tree as written, so it reads the forms by
            // the location of their match.
            var handlingForms = RejectionSites.HandlingFormsByLocation(UfcsRewriter.RewriteModule(
                module, table, allModules: modules, moduleLookup: moduleLookup,
                calleeEmits: calleeEmits, bareVariantValues: bareVariantValues));
            var walker = new DocumentSymbolWalker(
                document.Uri, module, table, tokens, analysis,
                ForeignVariantPatternAnalyzer.SubjectUnions(module, table, modules, analysis),
                moduleLookup,
                bareVariantValues,
                handlingForms,
                workspace.ReadTyped(document.Uri, (_, analysed) => analysed.Typed));
            walker.Walk(definitions, references);
        }

        return new SymbolGraph(definitions, references);
    }

    /// <summary>The defining occurrence of a symbol, or null for definition-less symbols (built-ins, fulfills IDs).</summary>
    public SymbolDefinition? GetDefinition(SymbolKey key) =>
        _definitions.TryGetValue(key, out var def) ? def : null;

    /// <summary>
    /// Whether more than one declaration produced this key. Such symbols cannot be
    /// renamed safely: only one definition span survives in the graph, so the edit
    /// would silently leave the other declarations untouched.
    /// </summary>
    public bool HasAmbiguousDefinitions(SymbolKey key) => _ambiguousKeys.Contains(key);

    /// <summary>All referencing occurrences of a symbol (excluding the definition itself).</summary>
    public IReadOnlyList<SymbolReference> GetReferences(SymbolKey key) =>
        _references.TryGetValue(key, out var refs) ? refs : [];

    /// <summary>The symbol whose definition or reference span contains the given position.</summary>
    public SymbolKey? FindSymbolAt(string uri, int line, int column) =>
        FindOccurrenceAt(uri, line, column)?.Key;

    /// <summary>
    /// The symbol occurrence (key + exact span) containing the given position,
    /// or null when the position is not on a symbol.
    /// </summary>
    public SymbolOccurrence? FindOccurrenceAt(string uri, int line, int column)
    {
        if (!_spansByUri.TryGetValue(uri, out var spans))
            return null;

        foreach (var (span, key) in spans)
        {
            if (span.Line > line)
                break;
            if (span.Line == line && column >= span.Column && column < span.Column + span.Length)
                return new SymbolOccurrence(key, span);
        }

        return null;
    }

    /// <summary>Every definition in the workspace.</summary>
    public IEnumerable<SymbolDefinition> AllDefinitions => _definitions.Values;

    /// <summary>Every reference in the workspace.</summary>
    public IEnumerable<SymbolReference> AllReferences => _references.Values.SelectMany(r => r);
}

/// <summary>
/// Walks one document's AST and emits symbol definitions and references.
/// Identifier spans come from the token stream because AST nodes only carry
/// start positions (often of the introducing keyword, not the name itself).
/// </summary>
internal sealed class DocumentSymbolWalker
{
    private readonly string _uri;
    private readonly ModuleDecl _module;
    private readonly SymbolTable _table;
    private readonly IReadOnlyList<Token> _tokens;
    private readonly ModuleAnalysis _analysis;
    private readonly IReadOnlyDictionary<AstNode, VariantDomain> _subjectUnions;
    private readonly IReadOnlyDictionary<string, ModuleDecl> _moduleLookup;
    private readonly IReadOnlyDictionary<SourceLocation, BareVariantValue> _bareVariantValues;

    private List<SymbolDefinition> _definitions = null!;
    private List<SymbolReference> _references = null!;

    // Context flags for usage-kind classification
    private bool _inVerify;
    private bool _inWith;

    /// <summary>The shape or entity whose transitions block is being walked
    /// (#744): a bare name the typed table resolves to a field there reads
    /// that record's field. Null outside a block's entries and facts.</summary>
    private string? _transitionHost;
    private bool _inPattern;

    // Local scope of the function / check being walked: name -> type (or null
    // when unknown). The type is the binder's: it keeps the module that declares
    // it, so a local typed from a module this one does not import reads its
    // fields there.
    private readonly Dictionary<string, BoundType?> _locals = new();
    private string _containerFunction = "";

    /// <summary>The channels of the function whose checks and verify rows
    /// are being walked; null outside them.</summary>
    private ChannelSet? _functionChannels;

    // While walking an `is { … }` predicate item, bare member references resolve
    // against the verify subject's type (e.g. `Total` is a field of the result
    // type). Null outside predicate items. Mirrors the codegen's RootSubjectMembers.
    private string? _predicateSubjectType;
    private SubjectMemberBindings? _predicateSubjectBindings;

    // The handling forms of the module, by the location of their match.
    private readonly IReadOnlyDictionary<SourceLocation, RejectionHandling>? _handlingForms;

    /// <summary>The typed table of the document's module as the workspace's
    /// last full analysis left it: a decorating block's clauses (#744, Q5)
    /// are typed there, on the arrows they stand on, and read back by place.
    /// The per-graph analysis types the module as written.</summary>
    private readonly TypedModule? _analysedTable;

    private Symbol? TransitionSymbolOf(IdentifierExpr id) =>
        _analysedTable?.SymbolOf(id) ?? _analysis.Typed.SymbolOf(id);

    private Symbol? TransitionPathHeadOf(QualifiedIdentifierExpr path) =>
        _analysedTable?.PathHeadSymbolOf(path) ?? _analysis.Typed.PathHeadSymbolOf(path);

    public DocumentSymbolWalker(
        string uri,
        ModuleDecl module,
        SymbolTable table,
        IReadOnlyList<Token> tokens,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<AstNode, VariantDomain> subjectUnions,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        IReadOnlyDictionary<SourceLocation, BareVariantValue> bareVariantValues,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms = null,
        TypedModule? analysedTable = null)
    {
        _handlingForms = handlingForms;
        _analysedTable = analysedTable;
        _uri = uri;
        _module = module;
        _table = table;
        _tokens = tokens;
        _analysis = analysis;
        _subjectUnions = subjectUnions;
        _moduleLookup = moduleLookup;
        _bareVariantValues = bareVariantValues;
    }

    public void Walk(List<SymbolDefinition> definitions, List<SymbolReference> references)
    {
        _definitions = definitions;
        _references = references;

        WalkModuleDeclaration();
        WalkImports();

        foreach (var decl in _module.Declarations)
            WalkTopLevel(decl);
    }

    // -------------------------------------------------------------------------
    // Top-level declarations
    // -------------------------------------------------------------------------

    private void WalkModuleDeclaration()
    {
        var span = FindNameSpan(_module.Location, _module.Name);
        if (span is not null)
            _definitions.Add(new SymbolDefinition(ModuleKey(_module.Name), span, _module));
    }

    private void WalkImports()
    {
        foreach (var import in _module.Imports)
        {
            // The module path references the imported module
            var moduleSpan = FindNameSpan(import.Location, import.ModulePath);
            if (moduleSpan is not null)
                _references.Add(new SymbolReference(ModuleKey(import.ModulePath), moduleSpan, UsageKind.Import));

            // Selective-import names reference the imported types/functions
            var searchFrom = import.Location;
            foreach (var name in import.TypeList)
            {
                var span = FindNameSpan(searchFrom, name);
                if (span is null)
                    continue;
                searchFrom = new SourceLocation(span.Line, span.Column + span.Length);

                var key = ResolveTypeKey(name) ?? ResolveFunctionKey(name);
                if (key is not null)
                    _references.Add(new SymbolReference(key, span, UsageKind.Import));
            }
        }
    }

    private void WalkTopLevel(AstNode decl)
    {
        switch (decl)
        {
            case TypeAliasDecl alias: WalkTypeAlias(alias); break;
            case ShapeDecl shape:
                WalkShapeLike(shape, shape.Name, shape.TraitImpls, shape.Fields, shape.Checks,
                    shape.Transitions, shape.Examples, shape.Tags, shape.ImplementBlocks);
                break;
            case EntityDecl entity:
                WalkShapeLike(entity, entity.Name, entity.TraitImpls, entity.Fields, entity.Checks,
                    entity.Transitions, entity.Examples, entity.Tags, entity.ImplementBlocks);
                break;
            case UnionDecl union:
                WalkUnion(union, union.Name, union.Variants);
                // A type case (#1241, D8) names the type it holds in the head.
                foreach (var typeCase in union.TypeCases)
                    WalkTypeRef(typeCase);
                if (union.Transitions is not null)
                    WalkTransitions(union.Transitions, union.Name, []);
                break;
            case EnumDecl en: WalkEnum(en); break;
            case ErrorDecl error: WalkUnion(error, error.Name, error.Variants); break;
            case TraitDecl trait: WalkTrait(trait); break;
            case FunctionDecl function: WalkFunction(function); break;
            case TagDecl tag: WalkTagDecl(tag); break;
        }
    }

    private void WalkTypeAlias(TypeAliasDecl alias)
    {
        AddDefinition(SymbolKind.Type, "", alias.Name, alias, alias.Location);
        WalkTypeRef(alias.BaseType);

        // `value` is the implicit subject of type alias checks
        WithLocals(alias.Name, new Dictionary<string, BoundType?> { ["value"] = _analysis.BindType(alias.BaseType) }, () =>
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in alias.Checks)
            {
                // An inline rejection name declares a member of the alias's
                // own rejection set (#751): the first check that writes it is
                // its definition, and a later one refers to it.
                if (InlineRejectionName(check) is { } name)
                {
                    WalkExpr(check.Condition);
                    if (declared.Add(name))
                        AddDefinition(SymbolKind.Variant, alias.Name, name, check, check.RejectsExpr.Location);
                    else
                        AddRefAt(new SymbolKey(SymbolKind.Variant, _module.Name, alias.Name, name),
                            check.RejectsExpr.Location, name, Effective(UsageKind.ValuePosition));
                    continue;
                }
                WalkCheck(check);
            }
        });
        foreach (var verify in alias.VerifyBlocks)
            WalkVerify(verify, alias.BaseType.Name);
    }

    private void WalkShapeLike(
        AstNode decl, string name, IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<FieldDecl> fields, IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions, IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<TagApplication> tags, IReadOnlyList<ImplementBlock> implementBlocks)
    {
        AddDefinition(SymbolKind.Type, "", name, decl, decl.Location);

        WalkTags(tags);

        foreach (var traitImpl in traitImpls)
            WalkTypeRef(traitImpl);

        foreach (var field in fields)
        {
            AddDefinition(SymbolKind.Field, name, field.Name, field, field.Location);
            WalkTypeRef(field.Type);
            WalkTags(field.Tags);
            if (field.Default is not null)
                WalkExpr(field.Default);
        }

        // Shape-level checks see fields as locals of the shape's own type.
        // An inline rejection name declares a member of the record's own
        // rejection set (#751), as an alias's does: the first check that
        // writes it is its definition, and a later one refers to it.
        WithLocals(name, FieldsAsLocals(fields), () =>
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in checks)
            {
                if (InlineRejectionName(check) is { } rejection)
                {
                    WalkExpr(check.Condition);
                    if (declared.Add(rejection))
                        AddDefinition(SymbolKind.Variant, name, rejection, check, check.RejectsExpr.Location);
                    else
                        AddRefAt(new SymbolKey(SymbolKind.Variant, _module.Name, name, rejection),
                            check.RejectsExpr.Location, rejection, Effective(UsageKind.ValuePosition));
                    continue;
                }
                WalkCheck(check);
            }
        });

        if (transitions is not null)
            WalkTransitions(transitions, name, fields);

        foreach (var example in examples)
        {
            AddDefinition(SymbolKind.Example, name, example.Name, example, example.Location);
            if (example.Type is { } exampleType)
                WalkTypeRef(exampleType);
            WalkFieldAssignments(example.Assignments, name, example.Location, UsageKind.ValuePosition);
        }

        foreach (var implement in implementBlocks)
        {
            // implement TraitName { TraitField: Own.Field.Path }
            var traitSpan = FindNameSpan(implement.Location, implement.TraitName);
            var traitKey = ResolveTypeKey(implement.TraitName);
            if (traitSpan is not null && traitKey is not null)
                _references.Add(new SymbolReference(traitKey, traitSpan, UsageKind.TypePosition));

            foreach (var mapping in implement.Mappings)
            {
                // Trait-side field
                var traitFieldKey = FieldKeyOf(implement.TraitName, mapping.TraitField);
                var traitFieldSpan = FindNameSpan(mapping.Location, mapping.TraitField);
                if (traitFieldKey is not null && traitFieldSpan is not null)
                    _references.Add(new SymbolReference(traitFieldKey, traitFieldSpan, UsageKind.ValuePosition));

                // Own-side field path
                WalkFieldPath(mapping.SourcePath, name, mapping.Location, UsageKind.ValuePosition);
            }
        }
    }

    private void WalkUnion(AstNode decl, string name, IReadOnlyList<UnionVariant> variants)
    {
        AddDefinition(SymbolKind.Type, "", name, decl, decl.Location);

        foreach (var variant in variants)
        {
            AddDefinition(SymbolKind.Variant, name, variant.Name, variant, variant.Location);
            foreach (var field in variant.Fields)
            {
                AddDefinition(SymbolKind.Field, variant.Name, field.Name, field, field.Location);
                WalkTypeRef(field.Type);
                // Variant fields carry tag annotations (#117).
                WalkTags(field.Tags);
            }
        }
    }

    private void WalkEnum(EnumDecl en)
    {
        AddDefinition(SymbolKind.Type, "", en.Name, en, en.Location);
        foreach (var member in en.Members)
            AddDefinition(SymbolKind.Variant, en.Name, member.Name, member, member.Location);
    }

    private void WalkTrait(TraitDecl trait)
    {
        AddDefinition(SymbolKind.Type, "", trait.Name, trait, trait.Location);
        foreach (var field in trait.Fields)
        {
            AddDefinition(SymbolKind.Field, trait.Name, field.Name, field, field.Location);
            WalkTypeRef(field.Type);
        }
    }

    private void WalkTagDecl(TagDecl tag)
    {
        AddDefinition(SymbolKind.Tag, "", tag.Name, tag, tag.Location);
        foreach (var field in tag.Fields)
        {
            AddDefinition(SymbolKind.Field, tag.Name, field.Name, field, field.Location);
            WalkTypeRef(field.Type);
        }
    }

    private void WalkFunction(FunctionDecl function)
    {
        AddDefinition(SymbolKind.Function, "", function.Name, function, function.Location);

        var locals = new Dictionary<string, BoundType?>();
        foreach (var param in function.Params)
        {
            AddDefinition(SymbolKind.Local, function.Name, param.Name, param, param.Location);
            locals[param.Name] = _analysis.BindType(param.Type);
            WalkTypeRef(param.Type);
            WalkTags(param.Tags);
        }

        WalkTypeRef(function.ReturnType);
        // Return-type tag annotations (#117): rename/references must include
        // them, or renaming a tag would skip the declassification contracts.
        WalkTags(function.ReturnTags);
        foreach (var channel in function.RejectsChannels)
            WalkRejectsChannel(channel);

        WalkFulfills(function.Fulfills, function.Location);

        WithLocals(function.Name, locals, () =>
        {
            // A function with no clause throws from its checks, and its rows
            // observe the kinds those checks name, as the compiler reads them.
            var previousChannels = _functionChannels;
            var channels = RejectionChannels.Of(function, _analysis.RejectionDomains);
            var clauseFree = channels.IsEmpty;
            _functionChannels = clauseFree && function.Checks.Count > 0
                ? RejectionHeads.ThrowingCheckKinds(function, _analysis)
                : channels;
            foreach (var check in function.Checks)
            {
                WalkExpr(check.Condition);
                WalkRejectionHead(check.RejectsExpr, clauseFree
                    ? Judged(_analysis.ClauseFreeReject(check.RejectsExpr).Judged)
                    : Judged(check.RejectsExpr, channels), _locals.ContainsKey);
            }

            // The predicate subject's whole type, with its arguments, so a
            // built-in member is typed as the compiler types it.
            // An extern's subject is its success type, as the compiler reads it.
            var subjectType = Trulic.Compiler.Analysis.ExternContracts.GetSuccessType(function);
            var previousSubjectType = _predicateSubjectTypeRef;
            _predicateSubjectTypeRef = subjectType;
            foreach (var verify in function.VerifyBlocks)
                WalkVerify(verify, subjectType.Name);

            foreach (var forall in function.ForallBlocks)
            {
                foreach (var binding in forall.Bindings)
                {
                    if (!function.Params.Any(param => param.Name == binding.Name)) continue;
                    var key = new SymbolKey(
                        SymbolKind.Local, _module.Name, function.Name, binding.Name);
                    var span = new SymbolSpan(
                        _uri, binding.Location.Line, binding.Location.Column,
                        RawSpanLengthAt(binding.Location, binding.Name));
                    _references.Add(new SymbolReference(key, span, UsageKind.InVerify));
                }
                WalkForall(forall.Bindings, forall.Where, forall.Assertions, forall.Fulfills,
                    forall.Location, subjectType.Name,
                    binding => ForallBindingTypes.Resolved(binding, _analysis.Typed));
            }
            _predicateSubjectTypeRef = previousSubjectType;
            _functionChannels = previousChannels;

            if (function.Body is not null)
                WalkBlock(function.Body);
        });
    }

    // -------------------------------------------------------------------------
    // Transitions
    // -------------------------------------------------------------------------

    private void WalkTransitions(TransitionsBlock transitions, string entityName, IReadOnlyList<FieldDecl> fields)
    {
        // The union the transitions cycle through: the declaring union itself
        // for a union's own block (#744), else the target field's type.
        var unionTypeName = entityName;
        if (transitions.TargetField is { } targetField)
        {
            // transitions on <TargetField>
            var targetFieldKey = new SymbolKey(SymbolKind.Field, _module.Name, entityName, targetField);
            var targetFieldSpan = FindNameSpan(transitions.Location, targetField);
            if (targetFieldSpan is not null)
                _references.Add(new SymbolReference(targetFieldKey, targetFieldSpan, UsageKind.ValuePosition));
            unionTypeName = fields.FirstOrDefault(f => f.Name == targetField)?.Type.Name;
        }

        if (transitions.InitState is { } init && transitions.InitLocation is { } initLocation)
            WalkVariantNames([init], unionTypeName, initLocation);

        // A record seed (`init { ... }`, #744) builds the declaring record:
        // each path names one of its fields, and each value is read with no
        // locals, before any transition or fact runs.
        if (transitions.InitRecord is { } seed)
            WithLocals(entityName, [], () =>
                WalkFieldAssignments(seed, entityName, transitions.InitLocation ?? transitions.Location, UsageKind.ValuePosition));

        var entityLocals = FieldsAsLocals(fields);
        var outerHost = _transitionHost;
        _transitionHost = fields.Count > 0 ? entityName : null;

        foreach (var entry in transitions.Entries)
        {
            var locals = new Dictionary<string, BoundType?>(entityLocals);
            // A clauses-only transition (#744, Q5) reads the union's
            // parameters before its own: those of every overload it names.
            if (entry.Clauses is not null && unionTypeName is not null
                && TransitionOwnership.UnionNamed(_module, unionTypeName, _moduleLookup) is { } held
                && held.Union.Transitions is { } graph)
            {
                foreach (var declared in graph.Entries.Where(e => e.Name == entry.Name && !e.IsCreation))
                    foreach (var param in declared.Params)
                        locals.TryAdd(param.Name, _analysis.BindType(param.Type));
            }
            foreach (var param in entry.Params)
            {
                locals[param.Name] = _analysis.BindType(param.Type);
                WalkTypeRef(param.Type);
            }

            WithLocals(entityName, locals, () =>
            {
                if (entry.Clauses is { } clauses)
                {
                    foreach (var check in clauses.Checks)
                        WalkCheck(check);
                    var wasInClauseWith = _inWith;
                    _inWith = true;
                    WalkFieldAssignments(clauses.WithUpdates, entityName, clauses.Location, UsageKind.InWith);
                    _inWith = wasInClauseWith;
                    WalkFulfills(clauses.Fulfills, clauses.Location);
                }

                foreach (var arrow in entry.Arrows)
                    WalkArrowWithSources(arrow, entityName, unionTypeName);

                if (entry.OtherwiseRejects is { } otherwise)
                    WalkExpr(otherwise);
            });
        }

        // A fact group (#744): the union that heads it is a type reference,
        // each fact names one of its variants, and a fact's binding is a
        // renameable local over the record's fields. The group's error is
        // the one its facts' checks reject with, so it is walked there, once.
        foreach (var group in transitions.Handles)
        {
            WalkTypeRef(group.Union);
            foreach (var fact in group.Facts)
            {
                // A type case (#1241, D8) is named by its type, and its
                // binding is the value it holds.
                var typeCase = TypeCaseOf(group.Union.Name, fact.Name);
                var variantKey = VariantKeyOf(group.Union.Name, fact.Name)
                    ?? (typeCase is null ? null : ResolveTypeKey(typeCase.Name));
                var variantSpan = FindNameSpan(fact.Location, fact.Name);
                if (variantKey is not null && variantSpan is not null)
                    _references.Add(new SymbolReference(variantKey, variantSpan,
                        typeCase is null ? UsageKind.InPattern : UsageKind.TypePosition));

                var locals = new Dictionary<string, BoundType?>(entityLocals);
                if (fact.Binding is { } binding)
                {
                    // The binding holds the value its case narrows to, as a
                    // source's whole binding does: a type case's value, an
                    // inline case's payload (`Captured c` reads `c.Amount`;
                    // Codex 4403268730); else the group's union.
                    AddDefinition(SymbolKind.Local, entityName, binding, fact, fact.Location);
                    var union = _analysis.BindType(group.Union);
                    locals[binding] = union is null
                        ? null
                        : _analysis.CaseTypeOf(union, fact.Name, _injectionScope ??= _analysis.VariantInjectionScope()) ?? union;
                }
                else if (fact.HeadPattern is { } head && TransitionPatterns.Binds(head))
                {
                    // A head that binds by position or by field (#1241 D16)
                    // defines its names as a match arm's pattern does, over
                    // the group's union.
                    var union = _analysis.BindType(group.Union);
                    WithLocals(entityName, [], () =>
                    {
                        foreach (var (name, type) in CollectPatternLocals(head, union))
                            locals[name] = type;
                    });
                }

                // The head's fields and a generic type case's arguments are
                // references as a match arm's are (Codex 4399744373).
                if (fact.HeadPattern is { } written)
                    WalkTransitionPattern(written, group.Union.Name);

                WithLocals(entityName, locals, () =>
                {
                    foreach (var arrow in fact.Arrows)
                        WalkArrowWithSources(arrow, entityName, unionTypeName);
                });
            }
        }
        _transitionHost = outerHost;

        foreach (var claim in transitions.Never)
        {
            WalkVariantNames(claim.SourceVariants, unionTypeName, claim.Location);
            WalkVariantNames([claim.TargetVariant], unionTypeName, claim.Location);
        }

        WithLocals(entityName, entityLocals, () =>
        {
            foreach (var verify in transitions.VerifyBlocks)
                WalkVerify(verify, entityName);
        });

        // A claim about a transition (#744): its rows write the transition's
        // arguments, so only the bindings are in scope. A binding that writes
        // no type takes the transition parameter's or, for `state`, the host's.
        var host = TypeRef.Simple(entityName);
        foreach (var forall in transitions.ForallBlocks)
        {
            var entry = TransitionClaims.EntryOf(forall, transitions);
            WithLocals(entityName, [], () =>
                WalkForall(forall.Bindings, forall.Where, forall.Assertions, forall.Fulfills,
                    forall.Location, entityName,
                    binding => ForallBindingTypes.Resolved(binding, _analysis.Typed)));
        }
    }

    /// <summary>One arrow of a transition or a fact, with the names its
    /// source patterns bind (#1241 D16) in scope: each pattern of a source
    /// list defines them, over the block's state union.</summary>
    private void WalkArrowWithSources(TransitionArrow arrow, string entityName, string? unionTypeName)
    {
        if (arrow.Inherited || arrow.SourcePatterns is not { } sources || !sources.Any(TransitionPatterns.Binds))
        {
            WalkArrow(arrow, entityName, unionTypeName);
            return;
        }
        var state = unionTypeName is null ? null : _analysis.BindType(TypeRef.Simple(unionTypeName, arrow.Location));
        var locals = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
        WithLocals(entityName, [], () =>
        {
            foreach (var source in sources.Where(TransitionPatterns.Binds))
                foreach (var (name, type) in CollectPatternLocals(source, state))
                    locals.TryAdd(name, type);
        });
        WithLocals(entityName, locals, () => WalkArrow(arrow, entityName, unionTypeName));
    }

    /// <summary>One arrow of a transition or a fact: its source and target
    /// variants, its guard, checks, <c>with</c> updates and fulfils.</summary>
    private void WalkArrow(TransitionArrow arrow, string entityName, string? unionTypeName)
    {
        WalkVariantNames(arrow.SourceVariants, unionTypeName, arrow.Location);
        // A source's fields and a generic type case's arguments (Codex
        // 4399744373); an inherited arrow's patterns are its union's.
        if (!arrow.Inherited && arrow.SourcePatterns is { } sources)
            foreach (var source in sources)
                WalkTransitionPattern(source, unionTypeName);
        // A bare value name as the target (`Stay: Card held => held`,
        // `Park(h: Hold): Submitted => h`) is a value that enters a type case
        // (#744 with #1241, D8): a read of the name the source, the head or a
        // parameter binds, not a case and not a binder.
        if (arrow.TargetVariant is IdentifierExpr read && ValueNameCase.IsValueName(read.Name))
        {
            WalkExpr(read);
        }
        // A target that computes its value, a call of a function or an `if`
        // or a `match` (Codex 4401337120), names no state: it is an
        // expression, which calls the function and reads names.
        else if (arrow.TargetVariant is { } computed && ComputesItsValue(computed, unionTypeName))
        {
            WalkExpr(computed);
        }
        else if (arrow.TargetVariant is { } target)
        {
            // A target is a value: its head names a state, and its payload
            // is evaluated, each argument of a call and each field value of
            // a record literal an expression that reads names (a parameter,
            // a field, a name the head or the source binds; #744 with #1241,
            // D16; Codex 4402609713). The pattern walk takes the head and a
            // record literal's field names only, so it reads no payload as
            // a pattern (a bare name there would be a binder).
            Func<string, SymbolKey?> variantOf = name => unionTypeName is null ? null : VariantKeyOf(unionTypeName, name);
            switch (target)
            {
                case CallExpr call:
                    WalkPattern(call with { Arguments = [] }, variantOf);
                    foreach (var argument in call.Arguments)
                        WalkExpr(argument);
                    break;
                case ConstructExpr construct:
                    WalkPattern(construct with
                    {
                        Assignments = [.. construct.Assignments.Select(assignment =>
                            assignment with { Value = new IdentifierExpr("_", assignment.Value.Location) })],
                    }, variantOf);
                    foreach (var assignment in construct.Assignments)
                        WalkExpr(assignment.Value);
                    break;
                default:
                    WalkPattern(target, variantOf);
                    break;
            }
        }

        if (arrow.Guard is { } guard)
            WalkExpr(guard);

        foreach (var check in arrow.Checks)
            WalkCheck(check);

        var wasInWith = _inWith;
        _inWith = true;
        WalkFieldAssignments(arrow.WithUpdates, entityName, arrow.Location, UsageKind.InWith);
        _inWith = wasInWith;

        WalkFulfills(arrow.Fulfills, arrow.Location);
    }

    /// <summary>Whether a transition's target is an expression that computes
    /// the value it enters rather than a state: a call whose head is no state
    /// of the block's union (#744 with #1241, D8; Codex 4401337120), and any
    /// form that is no state's spelling at all, a call through a receiver,
    /// an <c>if</c>, a <c>match</c>, an arithmetic, an index or a member read
    /// (Codex 4406570139 sweep).</summary>
    private bool ComputesItsValue(AstNode target, string? unionTypeName) => target switch
    {
        CallExpr { Target: IdentifierExpr head } =>
            unionTypeName is not null && VariantKeyOf(unionTypeName, head.Name) is null,
        CallExpr { Target: QualifiedIdentifierExpr qualified } =>
            unionTypeName is not null && VariantKeyOf(unionTypeName, qualified.Parts[^1]) is null,
        IdentifierExpr or QualifiedIdentifierExpr or ConstructExpr => false,
        _ => true,
    };

    private void WalkVariantNames(IReadOnlyList<string> names, string? unionTypeName, SourceLocation from)
    {
        if (unionTypeName is null)
            return;

        var searchFrom = from;
        foreach (var name in names)
        {
            var key = VariantKeyOf(unionTypeName, name);
            var span = FindNameSpan(searchFrom, name);
            if (span is null)
                continue;
            searchFrom = new SourceLocation(span.Line, span.Column + span.Length);
            if (key is not null)
                _references.Add(new SymbolReference(key, span, UsageKind.InPattern));
            // A type-case state (#1241, D8) is named by its type.
            else if (TypeCaseOf(unionTypeName, name) is { } typeCase && ResolveTypeKey(typeCase.Name) is { } typeKey)
                _references.Add(new SymbolReference(typeKey, span, UsageKind.TypePosition));
        }
    }

    /// <summary>
    /// A fact's head or an arrow's source (#744 with #1241, D8 and D16), past
    /// the case name it writes, which <see cref="WalkVariantNames"/> and the
    /// fact walk reference: each field a record pattern writes references the
    /// payload field of the case of <paramref name="unionTypeName"/> it names,
    /// or the field of the type a type case holds, and a generic type case
    /// references its type and arguments, as the same pattern in a
    /// <c>match</c> arm does (Codex 4399744373 on 0718aca0).
    /// </summary>
    private void WalkTransitionPattern(AstNode pattern, string? unionTypeName)
    {
        var wasInPattern = _inPattern;
        _inPattern = true;
        switch (pattern)
        {
            case BindingPattern binding:
                WalkTransitionPattern(binding.Case, unionTypeName);
                break;
            case TypeCasePattern typeCase:
                WalkTypeRef(typeCase.Type);
                break;
            case CallExpr { Target: TypeCasePattern target }:
                WalkTransitionPattern(target, unionTypeName);
                break;
            case ConstructExpr { Bare: false, Type.Name.Length: > 0 } record when !record.Type.Name.Contains('.'):
                var name = record.Type.Name;
                if (unionTypeName is not null && VariantKeyOf(unionTypeName, name) is { } variantKey)
                    WalkRecordPatternFields(record, variantKey, name,
                        _analysis.BindType(TypeRef.Simple(unionTypeName, record.Location)));
                else
                    WalkRecordPatternFields(record, null, name, _analysis.BindType(record.Type));
                break;
        }
        _inPattern = wasInPattern;
    }

    // -------------------------------------------------------------------------
    // Verify blocks, with and without `forall`
    // -------------------------------------------------------------------------

    /// <summary>The written type of the function whose verify blocks are
    /// being walked, or null outside one.</summary>
    private TypeRef? _predicateSubjectTypeRef;

    private void WalkVerify(VerifyBlock verify, string? subjectTypeName)
    {
        WalkFulfills(verify.Fulfills, verify.Location);

        var wasInVerify = _inVerify;
        _inVerify = true;

        foreach (var assertion in verify.Assertions)
            WalkAssertion(assertion, subjectTypeName);

        _inVerify = wasInVerify;
    }

    private void WalkForall(
        IReadOnlyList<ForallBinding> bindings, AstNode? where,
        IReadOnlyList<VerifyAssertion> assertions, IReadOnlyList<string> fulfills,
        SourceLocation location, string? subjectTypeName,
        Func<ForallBinding, TypeRef?>? inferredType = null)
    {
        WalkFulfills(fulfills, location);

        var locals = new Dictionary<string, BoundType?>();
        foreach (var binding in bindings)
        {
            locals[binding.Name] = inferredType?.Invoke(binding) is { } type
                ? _analysis.BindType(type)
                : null;
            if (binding.Type is not null)
                WalkTypeRef(binding.Type);
        }

        var wasInVerify = _inVerify;
        _inVerify = true;

        WithLocals(_containerFunction, locals, () =>
        {
            if (where is not null)
                WalkExpr(where);
            foreach (var assertion in assertions)
                WalkAssertion(assertion, subjectTypeName);
        });

        _inVerify = wasInVerify;
    }

    private void WalkAssertion(VerifyAssertion assertion, string? subjectTypeName)
    {
        // The row-leading subject application is destructured into Inputs, so it
        // carries no ItExpr. When it was written explicitly as `it(args)`
        // (ADR-0012), synthesize a reference to the subject at the row start so
        // the leading `it` is a reference too — the tuple sugar `(args)` has no
        // `it` token and is intentionally not double-counted.
        if (assertion.SubjectExplicit && !string.IsNullOrEmpty(_containerFunction))
        {
            var key = new SymbolKey(SymbolKind.Function, _module.Name, "", _containerFunction);
            var span = new SymbolSpan(_uri, assertion.Location.Line, assertion.Location.Column, "it".Length);
            _references.Add(new SymbolReference(key, span, UsageKind.SubjectKeyword));
        }

        foreach (var input in assertion.Inputs)
            WalkExpr(input);

        var expected = assertion.Expected;
        if (expected.EqualityValue is not null)
            WalkExpr(expected.EqualityValue);
        if (expected.RejectsValue is not null && _functionChannels is { } channels)
            WalkRejectionHead(expected.RejectsValue, Judged(expected.RejectsValue, channels), static _ => false);
        else if (expected.RejectsValue is not null)
            WalkExpr(expected.RejectsValue);
        if (expected.EmitsValues is not null)
        {
            foreach (var emit in expected.EmitsValues)
                WalkExpr(emit);
        }
        if (expected.PatternItems is not null)
        {
            var fields = expected.PatternItems.Where(i => i.Field is not null).Select(i => i.Field!).ToList();
            if (fields.Count > 0 && subjectTypeName is not null)
                WalkFieldAssignments(fields, subjectTypeName, expected.Location, UsageKind.InVerify);
            var previousSubject = _predicateSubjectType;
            var previousBindings = _predicateSubjectBindings;
            _predicateSubjectType = subjectTypeName;
            foreach (var item in expected.PatternItems)
                if (item.Predicate is not null)
                {
                    _boundName = item is { BoundPath: [var name], BoundPathSpans: [var span] } ? (name, span.Start) : null;
                    _predicateSubjectBindings = SubjectMemberBindings.Collect(
                        item.Predicate, PredicateMembers(subjectTypeName, expected.Location), _analysis, _analysis.Typed);
                    WalkExpr(item.Predicate);
                }
            _predicateSubjectType = previousSubject;
            _predicateSubjectBindings = previousBindings;
            _boundName = null;
        }
        if (expected.TaggedWith is not null)
            WalkTags(expected.TaggedWith);
    }

    // -------------------------------------------------------------------------
    // Checks, fulfills, tags
    // -------------------------------------------------------------------------

    private void WalkCheck(CheckClause check)
    {
        WalkExpr(check.Condition);
        WalkExpr(check.RejectsExpr);
    }

    /// <summary>The compiler's judgment of a rejection head, reduced to what
    /// the walk needs: the form it reads, or none for a value, and the owner
    /// and member it resolves to, or none.</summary>
    private readonly record struct HeadReading(RejectionForm? Form, VariantDomain? Owner, string? Member);

    /// <summary>A head judged against a function's channels
    /// (<see cref="RejectionForms.ResolveTarget(AstNode, ChannelSet, RejectionScope)"/>).</summary>
    private HeadReading Judged(AstNode head, ChannelSet channels) =>
        RejectionForms.ResolveTarget(head, channels, _analysis.RejectionScope) switch
        {
            { Kind: RejectionTargetKind.NoForm } => default,
            { Kind: RejectionTargetKind.Resolved, Domain: { } owner, Member: { } member } target
                => new(target.Form, owner, member.Name),
            var target => new(target.Form, null, null),
        };

    /// <summary>A head of a function with no clause, judged as no clause
    /// closes it (<see cref="ModuleAnalysis.ClauseFreeReject"/>); a head it
    /// reads as a value has no form.</summary>
    private static HeadReading Judged(HeadJudgment? judged) => judged switch
    {
        null => default,
        { Verdict: HeadVerdict.Resolved, Kind: { } kind } => new(judged.Form, kind.Group, kind.Variant.Name),
        _ => new(judged.Form, null, null),
    };

    /// <summary>
    /// The rejection a function's check or one of its verify rows names
    /// (#1518). The head is walked as any expression; then the compiler's
    /// judgment decides which case its member token names. Only a resolved
    /// case that this module can see and that a source declares is a
    /// reference there: a case the ordinary walk guessed by name gives way
    /// to it, or to none when the head is unresolved or ambiguous. A function
    /// or local the walk found there stays, and so does the walk of a
    /// qualified head the compiler does not resolve, whose written owner
    /// names its own declaration. A head resolved to a case with no source
    /// key (a built-in error's, an extern's injected one, or one private to
    /// another module) keeps only a walk reference to that same case. A head
    /// written under a value in scope
    /// (<paramref name="isValue"/>: a check sees the parameters; a verify row
    /// sees none, and a <c>forall</c> block holds no <c>rejects</c> row) is a
    /// value path and keeps the ordinary walk.
    /// </summary>
    private void WalkRejectionHead(AstNode head, HeadReading reading, Func<string, bool> isValue)
    {
        var walked = _references.Count;
        WalkExpr(head);
        if (reading.Form is not { } form
            || form.Owner is { } written && isValue(written.Split('.')[0])
            || MemberSpan(head) is not { } span)
            return;
        var resolved = reading.Owner is { DeclaringModule: { } module } owner
            ? new SymbolKey(SymbolKind.Variant, module, owner.Name, reading.Member!)
            : null;
        var key = resolved is not null
            && !_analysis.RejectionScope.Domains.IsForeignPrivate(reading.Owner!)
            && DeclaredInSource(resolved.Module, resolved.Container, resolved.Name)
                ? resolved
                : null;
        if (key is null && form.Owner is not null)
            return;
        var attached = false;
        for (var i = _references.Count - 1; i >= walked; i--)
        {
            var reference = _references[i];
            if (reference.Span.Line != span.Line || reference.Span.Column != span.Column)
                continue;
            if (reference.Key.Kind == SymbolKind.Variant && reference.Key != resolved)
                _references.RemoveAt(i);
            else
                attached = true;
        }
        if (key is not null && !attached)
            _references.Add(new SymbolReference(key, span, Effective(UsageKind.ValuePosition)));
    }

    /// <summary>The span of the member a rejection form writes: the last
    /// name of its head, before any payload.</summary>
    private SymbolSpan? MemberSpan(AstNode head)
    {
        var (from, names) = head switch
        {
            CallExpr call when call.Target is IdentifierExpr or QualifiedIdentifierExpr => (call.Target.Location, NamesOf(call.Target)),
            ConstructExpr construct => (construct.Type.Location, construct.Type.Name.Split('.')),
            _ => (head.Location, NamesOf(head)),
        };
        if (head is QualifiedIdentifierExpr path)
            from = path.PartSpan(0)?.Start ?? from;
        SymbolSpan? span = null;
        foreach (var name in names)
        {
            span = FindNameSpan(from, name);
            if (span is null)
                return null;
            from = new SourceLocation(span.Line, span.Column + span.Length);
        }
        return span;

        static IReadOnlyList<string> NamesOf(AstNode node) => node switch
        {
            IdentifierExpr id => [id.Name],
            QualifiedIdentifierExpr path => path.Parts,
            _ => [],
        };
    }

    private void WalkFulfills(IReadOnlyList<string> ids, SourceLocation from)
    {
        var searchFrom = from;
        foreach (var id in ids)
        {
            var span = FindStringSpan(searchFrom, id);
            if (span is null)
                continue;
            searchFrom = new SourceLocation(span.Line, span.Column + span.Length);
            _references.Add(new SymbolReference(FulfillsKey(id), span, UsageKind.Fulfills));
        }
    }

    private void WalkTags(IReadOnlyList<TagApplication> tags)
    {
        foreach (var tag in tags)
        {
            var key = ResolveTypeKey(tag.Name);
            var span = FindNameSpan(tag.Location, tag.Name);
            if (key is not null && span is not null)
                _references.Add(new SymbolReference(key, span, UsageKind.TagUse));

            foreach (var arg in tag.Args)
            {
                // Tag argument paths reference the tag's own fields
                WalkFieldPath(arg.Path, tag.Name, arg.Location, UsageKind.ValuePosition);
                WalkExpr(arg.Value);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Types
    // -------------------------------------------------------------------------

    /// <summary>
    /// One channel of a <c>rejects</c> clause (#751): a whole error is a type
    /// reference; <c>Owner.Member</c> refers to the owner and to its member,
    /// an alias's own rejection included; a bare name refers to the one alias
    /// rejection it names.
    /// </summary>
    private void WalkRejectsChannel(TypeRef channel)
    {
        var dot = channel.Name.LastIndexOf('.');
        if (dot > 0)
        {
            var owner = channel.Name[..dot];
            var member = channel.Name[(dot + 1)..];
            if (VariantKeyOf(owner, member) is { } memberKey
                && _table.ResolveType(owner, includeErrorTypes: true) is { } ownerEntry)
            {
                var ownerSpan = FindNameSpan(channel.Location, owner);
                if (ownerSpan is not null)
                    _references.Add(new SymbolReference(TypeKeyOf(ownerEntry), ownerSpan, Effective(UsageKind.TypePosition)));
                var after = ownerSpan is not null
                    ? new SourceLocation(ownerSpan.Line, ownerSpan.Column + ownerSpan.Length)
                    : channel.Location;
                if (FindNameSpan(after, member) is { } memberSpan)
                    _references.Add(new SymbolReference(memberKey, memberSpan, Effective(UsageKind.TypePosition)));
                return;
            }
        }
        else if (ResolveTypeKey(channel.Name) is null && AliasRejectionKey(channel.Name) is { } bare)
        {
            if (FindNameSpan(channel.Location, channel.Name) is { } span)
                _references.Add(new SymbolReference(bare, span, Effective(UsageKind.TypePosition)));
            return;
        }
        WalkTypeRef(channel);
    }

    /// <summary>The name an alias check declares inline, or null when the
    /// check names a member of a declared error.</summary>
    private static string? InlineRejectionName(CheckClause check) =>
        RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form ? form.Variant : null;

    /// <summary>The inline rejection names a type with checks (an alias, a
    /// shape or an entity) declares, in check order.</summary>
    private static IEnumerable<string> InlineRejectionNames(IReadOnlyList<CheckClause> checks) =>
        checks.Select(InlineRejectionName).OfType<string>().Distinct(StringComparer.Ordinal);

    private static IEnumerable<string> InlineRejectionNames(TypeAliasDecl alias) => InlineRejectionNames(alias.Checks);

    /// <summary>The name and checks of a declaration whose checks may name
    /// rejections of its own (#751), or null for any other.</summary>
    private static (string Name, IReadOnlyList<CheckClause> Checks)? CheckedTypeOf(AstNode declaration) => declaration switch
    {
        TypeAliasDecl alias => (alias.Name, alias.Checks),
        ShapeDecl shape => (shape.Name, shape.Checks),
        EntityDecl entity => (entity.Name, entity.Checks),
        _ => null,
    };

    /// <summary>
    /// The type rejection a bare name denotes: the one visible alias, shape or
    /// entity that declares it inline, or null when none or several do (#751,
    /// TRULIC2170).
    /// </summary>
    private SymbolKey? AliasRejectionKey(string name)
    {
        SymbolKey? found = null;
        foreach (var module in _moduleLookup.Values)
            foreach (var declaration in module.Declarations)
                if (CheckedTypeOf(declaration) is { } owner
                    && InlineRejectionNames(owner.Checks).Contains(name, StringComparer.Ordinal)
                    && _table.ResolveType(owner.Name) is { ModuleName: var declaring } && declaring == module.Name)
                {
                    if (found is not null)
                        return null;
                    found = new SymbolKey(SymbolKind.Variant, module.Name, owner.Name, name);
                }
        return found;
    }

    private void WalkTypeRef(TypeRef typeRef)
    {
        // Generic args first establish search bounds: List<LineItem> has the
        // outer name before the args
        var key = ResolveTypeKey(typeRef.Name);
        if (key is not null)
        {
            var span = FindNameSpan(typeRef.Location, typeRef.Name);
            if (span is not null)
                _references.Add(new SymbolReference(key, span, Effective(UsageKind.TypePosition)));
        }

        foreach (var arg in typeRef.TypeArgs)
            WalkTypeRef(arg);
    }

    // -------------------------------------------------------------------------
    // Expressions
    // -------------------------------------------------------------------------

    private void WalkExpr(AstNode? expr)
    {
        switch (expr)
        {
            case null:
            case LiteralExpr:
            case NoneExpr:
                break;

            case IdentifierExpr id:
                WalkIdentifier(id);
                break;

            case ItExpr it:
                WalkSubjectKeyword(it);
                break;

            case QualifiedIdentifierExpr qualified:
                WalkQualified(qualified, isCallTarget: false);
                break;

            case BinaryExpr binary:
                WalkExpr(binary.Left);
                WalkExpr(binary.Right);
                break;

            case UnaryExpr unary:
                WalkExpr(unary.Operand);
                break;

            case CallExpr call:
                WalkCall(call);
                break;

            case MemberAccessExpr member:
                WalkMemberAccess(member, isCallTarget: false);
                break;

            case IndexExpr index:
                WalkExpr(index.Collection);
                WalkExpr(index.Index);
                break;

            case WithExpr with:
                WalkWith(with);
                break;

            case MatchExpr match:
                WalkMatch(match);
                break;

            case TableExpr table:
                // Table input variables reference function locals; the parser
                // assigns every input the table's own location, so exact spans
                // are token-recovered (rename must rewrite them precisely)
                foreach (var input in table.InputVars)
                {
                    if (input is IdentifierExpr inputId && _locals.ContainsKey(inputId.Name))
                    {
                        var inputSpan = FindNameSpan(table.Location, inputId.Name);
                        if (inputSpan is not null)
                        {
                            var inputKey = new SymbolKey(SymbolKind.Local, _module.Name, _containerFunction, inputId.Name);
                            _references.Add(new SymbolReference(inputKey, inputSpan, Effective(UsageKind.ValuePosition)));
                        }
                    }
                }
                foreach (var row in table.Rows)
                {
                    for (var i = 0; i < row.Patterns.Count; i++)
                    {
                        var column = i < table.InputVars.Count ? table.InputVars[i] : null;
                        WalkPattern(row.Patterns[i], name => SubjectVariantKey(column, name));
                    }
                    WalkExpr(row.Result);
                }
                break;

            case ConstructExpr construct:
                WalkConstruct(construct);
                break;

            case FieldAssignment assignment:
                WalkExpr(assignment.Value);
                break;

            case IndexedFieldAssignment indexed:
                foreach (var segment in indexed.Segments)
                {
                    if (segment.Index is not null)
                        WalkExpr(segment.Index);
                }
                WalkExpr(indexed.Value);
                break;

            case SomeExpr some:
                WalkExpr(some.Value);
                break;

            case IfExpr ifExpr:
                WalkExpr(ifExpr.Condition);
                WalkExpr(ifExpr.ThenBranch);
                WalkExpr(ifExpr.ElseBranch);
                break;

            case ListExpr list:
                foreach (var element in list.Elements)
                    WalkExpr(element);
                break;

            case LambdaExpr lambda:
                // The lambda parameter is a renameable local scoped to the body
                AddDefinition(SymbolKind.Local, "", lambda.Parameter, lambda, lambda.Location);
                WithLocals(_containerFunction, new Dictionary<string, BoundType?> { [lambda.Parameter] = null }, () =>
                    WalkExpr(lambda.Body));
                break;

            case RoundedExpr rounded:
                WalkExpr(rounded.Operand);
                break;

            // Statements can appear in expression position (match arm bodies)
            case Block block:
                WalkBlock(block);
                break;
            case LetStatement or ReturnStatement or RejectStatement or EmitStatement
                or IfStatement or ExprStatement:
                WalkStatement(expr);
                break;
        }
    }

    private void WalkIdentifier(IdentifierExpr id)
    {
        if (_predicateSubjectBindings?.IsLexicallyBound(id) == true)
        {
            AddLocalReference(id.Name, id.Location);
            return;
        }

        // A verify predicate evaluates against the row's result. Enclosing
        // declaration parameters supply row inputs, but are not lexical names
        // in the emitted predicate. Predicate-local binders remain excluded by
        // the shared binding decision.
        // A built-in member (`Text`, `Length`) has no key, and is no
        // reference to a function or parameter that shares its name.
        if (_predicateSubjectType is not null && _predicateSubjectBindings?.Contains(id) == true)
        {
            if (FieldKeyOf(_predicateSubjectType, id.Name) is { } fieldKey)
                AddRefAt(fieldKey, WrittenAt(id), id.Name, Effective(UsageKind.InVerify));
            return;
        }

        // A bare read of a field of the record a transition runs on (#744):
        // the typed table resolves it to the field where no parameter,
        // binding or binder of the arrow takes the name, so it is that
        // field, not the local the record's fields stand in as.
        if (_transitionHost is not null && TransitionSymbolOf(id) is Symbol.Field
            && FieldKeyOf(_transitionHost, id.Name) is { } hostField)
        {
            AddRefAt(hostField, id.Location, id.Name, Effective(UsageKind.ValuePosition));
            return;
        }

        // Lexical locals shadow the remaining name classes.
        if (_locals.ContainsKey(id.Name))
        {
            var key = new SymbolKey(SymbolKind.Local, _module.Name, _containerFunction, id.Name);
            AddRefAt(key, id.Location, id.Name, Effective(UsageKind.ValuePosition));
            return;
        }

        // A bare variant value names the variant the typing pass resolved it
        // to (BareVariants), the same answer codegen qualifies.
        if (BareVariantKey(id) is { } variantKey)
        {
            AddRefAt(variantKey, id.Location, id.Name, Effective(UsageKind.ValuePosition));
            return;
        }

        // Functions referenced by bare name (call targets route here too)
        var functionKey = ResolveFunctionKey(id.Name);
        if (functionKey is not null)
        {
            AddRefAt(functionKey, id.Location, id.Name, Effective(UsageKind.ValuePosition));
            return;
        }

        // Types used in value position (e.g. bare enum-like usage)
        var typeKey = ResolveTypeKey(id.Name);
        if (typeKey is not null)
        {
            AddRefAt(typeKey, id.Location, id.Name, Effective(UsageKind.ValuePosition));
            return;
        }

        // A bare alias rejection (#751): `reject OutOfRange;`, a `rejects
        // OutOfRange` row. It names the one visible alias that declares it.
        if (AliasRejectionKey(id.Name) is { } rejectionKey)
            AddRefAt(rejectionKey, id.Location, id.Name, Effective(UsageKind.ValuePosition));
    }

    /// <summary>
    /// Records the verify subject keyword <c>it</c> (ADR-0012) as a reference to
    /// the block's subject — the enclosing function (<see cref="_containerFunction"/>)
    /// — so find-references and rename include every <c>it</c>. The row-leading
    /// tuple that desugars to <c>it(args)</c> carries no <c>it</c> token, so its
    /// application is not double-counted here; the reference on an explicit
    /// <c>it</c> gives the subject the same reachability a named call would.
    /// </summary>
    private void WalkSubjectKeyword(ItExpr it)
    {
        if (string.IsNullOrEmpty(_containerFunction))
            return;
        var key = new SymbolKey(SymbolKind.Function, _module.Name, "", _containerFunction);
        var span = new SymbolSpan(_uri, it.Location.Line, it.Location.Column, "it".Length);
        _references.Add(new SymbolReference(key, span, UsageKind.SubjectKeyword));
    }

    private void WalkCall(CallExpr call)
    {
        switch (call.Target)
        {
            case IdentifierExpr id:
                var functionKey = ResolveFunctionKey(id.Name);
                var aliasCall = !_locals.ContainsKey(id.Name)
                                && _predicateSubjectBindings?.IsLexicallyBound(id) != true
                    ? _analysis.AliasCall(id)
                    : null;
                if (aliasCall?.AliasType.Identity is BoundTypeIdentity.Declared alias)
                {
                    AddRefAt(
                        new SymbolKey(SymbolKind.Type, alias.ModuleName, "", alias.Name),
                        id.Location, id.Name, Effective(UsageKind.ValuePosition));
                }
                else if (_predicateSubjectBindings is null)
                {
                    WalkIdentifier(id);
                }
                else if (_predicateSubjectBindings.IsLexicallyBound(id))
                {
                    AddLocalReference(id.Name, id.Location);
                }
                else if (functionKey is not null)
                {
                    AddRefAt(functionKey, id.Location, id.Name, Effective(UsageKind.ValuePosition));
                }
                else
                {
                    WalkIdentifier(id);
                }
                break;

            case QualifiedIdentifierExpr qualified:
                WalkQualified(qualified, isCallTarget: true);
                break;

            case MemberAccessExpr member:
                // UFCS: receiver.Function(args)
                WalkMemberAccess(member, isCallTarget: true);
                break;

            default:
                WalkExpr(call.Target);
                break;
        }

        foreach (var arg in call.Arguments)
            WalkExpr(arg);
    }

    /// <summary>
    /// Resolves a dotted name: Type.Variant, Type.Example, ModuleAlias.Function,
    /// ModuleAlias.Type, or local.Field.Field chains.
    /// </summary>
    private void WalkQualified(QualifiedIdentifierExpr qualified, bool isCallTarget)
    {
        var parts = qualified.Parts;
        if (parts.Count == 0)
            return;

        var first = parts[0];
        // A path a chain item desugars to sits at its operator; its names
        // carry their own spans.
        var from = qualified.PartSpan(0)?.Start ?? qualified.Location;
        var firstSpan = FindNameSpan(from, first);

        if (_predicateSubjectBindings?.IsLexicallyBound(qualified) == true)
        {
            AddLocalHeadReference(parts, firstSpan, from);
            return;
        }

        // Inside an `is { … }` predicate, a dotted path whose head is a subject
        // field (e.g. `Flags.Priority`) resolves against the subject type and
        // takes precedence over a same-named type — mirroring codegen's
        // RootSubjectMembers, which roots the subject-field head first. A local
        // of the same name still shadows it (lambda parameters).
        if (_predicateSubjectType is not null
            && _predicateSubjectBindings?.Contains(qualified) == true)
        {
            WalkFieldPath(parts, _predicateSubjectType, from, UsageKind.InVerify);
            return;
        }

        // Case 1: first part is a known type -> second part is a variant or example
        var typeEntry = _table.ResolveType(first, includeErrorTypes: true);
        if (typeEntry is not null && parts.Count >= 2 && typeEntry.Declaration is not BuiltInMarker)
        {
            var memberName = parts[1];
            var memberKey = VariantKeyOf(first, memberName)
                ?? ExampleKeyOf(first, memberName)
                ?? FieldKeyOf(first, memberName);

            if (memberKey is not null)
            {
                // Qualifier references the type
                var typeKey = TypeKeyOf(typeEntry);
                if (firstSpan is not null)
                    _references.Add(new SymbolReference(typeKey, firstSpan, Effective(UsageKind.ValuePosition)));

                // Member references the variant/example/field
                var searchAfter = firstSpan is not null
                    ? new SourceLocation(firstSpan.Line, firstSpan.Column + firstSpan.Length)
                    : from;
                var memberSpan = FindNameSpan(searchAfter, memberName);
                if (memberSpan is not null)
                {
                    var usage = memberKey.Kind == SymbolKind.Variant && _inPattern
                        ? UsageKind.InPattern
                        : Effective(UsageKind.ValuePosition);
                    _references.Add(new SymbolReference(memberKey, memberSpan, usage));
                }
                return;
            }
        }

        // Case 2: dotted name resolves as a whole via import alias (Alias.Function / Alias.Type)
        var joined = string.Join(".", parts);
        var aliasKey = ResolveFunctionKey(joined) ?? ResolveTypeKey(joined);
        if (aliasKey is not null)
        {
            // Span the member name (last part) so rename rewrites just the name
            var lastSpan = FindNameSpan(from, parts[^1]);
            if (lastSpan is not null)
                _references.Add(new SymbolReference(aliasKey, lastSpan, Effective(UsageKind.ValuePosition)));
            return;
        }

        // A field of the record a transition runs on, read bare at the head
        // of a path (`Marks.all(…)`, #744): the typed table resolves the head
        // to the field, so it is that field, and the rest is a path over it.
        if (_transitionHost is not null && TransitionPathHeadOf(qualified) is Symbol.Field
            && FieldKeyOf(_transitionHost, first) is { } hostField)
        {
            if (firstSpan is not null)
                _references.Add(new SymbolReference(hostField, firstSpan, Effective(UsageKind.ValuePosition)));
            if (_locals.TryGetValue(first, out var fieldType) && fieldType is not null)
            {
                var after = firstSpan is not null
                    ? new SourceLocation(firstSpan.Line, firstSpan.Column + firstSpan.Length)
                    : from;
                WalkFieldPath(parts.Skip(1).ToList(), fieldType, after, UsageKind.ValuePosition);
            }
            return;
        }

        // Case 3: first part is a local -> field access chain
        if (_locals.TryGetValue(first, out var localType))
        {
            var localKey = new SymbolKey(SymbolKind.Local, _module.Name, _containerFunction, first);
            if (firstSpan is not null)
                _references.Add(new SymbolReference(localKey, firstSpan, Effective(UsageKind.ValuePosition)));

            if (localType is not null)
            {
                var searchAfter = firstSpan is not null
                    ? new SourceLocation(firstSpan.Line, firstSpan.Column + firstSpan.Length)
                    : from;
                WalkFieldPath(parts.Skip(1).ToList(), localType, searchAfter, UsageKind.ValuePosition);
            }
            return;
        }
    }

    private void WalkMemberAccess(MemberAccessExpr member, bool isCallTarget)
    {
        WalkExpr(member.Object);

        if (isCallTarget)
        {
            // UFCS: the member is a function name
            var functionKey = ResolveFunctionKey(member.MemberName);
            if (functionKey is not null)
            {
                var span = FindNameSpan(member.Location, member.MemberName);
                if (span is not null)
                    _references.Add(new SymbolReference(functionKey, span, Effective(UsageKind.ValuePosition)));
            }
            return;
        }

        // Field access: resolve the receiver's type
        var receiverType = InferType(member.Object);
        if (receiverType is null)
            return;

        var fieldKey = FieldKeyOf(receiverType, member.MemberName);
        if (fieldKey is null)
            return;

        var memberSpan = FindNameSpan(member.Location, member.MemberName);
        if (memberSpan is not null)
            _references.Add(new SymbolReference(fieldKey, memberSpan, Effective(UsageKind.ValuePosition)));
    }

    private void WalkWith(WithExpr with)
    {
        WalkExpr(with.Base);

        var baseType = InferType(with.Base);

        var wasInWith = _inWith;
        _inWith = true;

        foreach (var assignment in with.Assignments)
        {
            switch (assignment)
            {
                case FieldAssignment field:
                    if (baseType is not null)
                        WalkFieldPath(field.Path, baseType, field.Location, UsageKind.InWith);
                    _inWith = wasInWith;
                    WalkExpr(field.Value);
                    _inWith = true;
                    break;

                case IndexedFieldAssignment indexed:
                    var currentType = baseType;
                    var searchFrom = indexed.Location;
                    foreach (var segment in indexed.Segments)
                    {
                        if (currentType is not null)
                        {
                            var key = FieldKeyOf(currentType, segment.FieldName);
                            var span = FindNameSpan(searchFrom, segment.FieldName);
                            if (span is not null)
                            {
                                searchFrom = new SourceLocation(span.Line, span.Column + span.Length);
                                if (key is not null)
                                    _references.Add(new SymbolReference(key, span, UsageKind.InWith));
                            }

                            // Indexed segments (Items[0]) step into the collection's
                            // element type, not the collection type itself
                            var fieldType = FieldTypeOf(currentType, segment.FieldName);
                            currentType = segment.Index is not null
                                ? (fieldType?.TypeArguments.Count > 0 ? fieldType.TypeArguments[0] : null)
                                : fieldType;
                        }
                        if (segment.Index is not null)
                        {
                            _inWith = wasInWith;
                            WalkExpr(segment.Index);
                            _inWith = true;
                        }
                    }
                    _inWith = wasInWith;
                    WalkExpr(indexed.Value);
                    _inWith = true;
                    break;
            }
        }

        _inWith = wasInWith;
    }

    private void WalkMatch(MatchExpr match)
    {
        WalkExpr(match.Subject);
        var subjectType = InferType(match.Subject);
        var handling = RejectionSites.HandlingOf(match, _handlingForms);
        // A kind arm names a variant of the callee's error union, read in the
        // module that declares it, never of the success type. Any other arm
        // matches the success value, which the typing pass records as its slot.
        var errors = handling is null ? null : _analysis.ErrorDomainOf(handling);

        foreach (var arm in match.Arms)
        {
            // Pattern variables (e.g. Cancelled(reason)) bind locals for the
            // arm body; over the handling form a bare binding takes the
            // success value (§4.2).
            var patternLocals = CollectPatternLocals(arm.Pattern, subjectType, handling);

            if (handling is null)
                WalkPattern(arm.Pattern, name => SubjectVariantKey(match.Subject, name));
            else if (RejectionSites.IsValueArm(handling, arm.Pattern, _analysis))
                WalkSubPattern(arm.Pattern);
            else if (!WalkHandlingKind(arm.Pattern, handling, errors))
                WalkPattern(arm.Pattern, name => ErrorVariantKey(errors, name));

            WithLocals(_containerFunction, patternLocals, () =>
            {
                if (arm.Guard is not null)
                    WalkExpr(arm.Guard);
                WalkExpr(arm.Body);
            });
        }
    }

    /// <summary>
    /// The variant a bare pattern names over <paramref name="subject"/>. The
    /// union the binder types the subject to answers first: it is the reading
    /// TRULIC2098 and TRULIC2100 use, and it follows alias chains to a hidden
    /// base. Where the binder has no union, the subject's declared union
    /// answers.
    /// Otherwise the pattern references nothing: a workspace name search could
    /// attach it to an unrelated declaration (#611).
    /// </summary>
    private SymbolKey? SubjectVariantKey(AstNode? subject, string name)
    {
        if (subject is null)
            return null;
        if (!_subjectUnions.TryGetValue(subject, out var union))
            return InferType(subject) is { } declared ? VariantKeyOf(declared, name) : null;
        return union.DeclaringModule is { } module && DeclaredInSource(module, union.Name, name)
            ? new SymbolKey(SymbolKind.Variant, module, union.Name, name)
            : null;
    }

    /// <summary>
    /// Whether the author wrote <paramref name="variant"/> in the declaration of
    /// <paramref name="union"/>. An injected variant
    /// (<c>Unexpected</c>) and a built-in union have no source span, so rename
    /// has nothing to rewrite for them.
    /// </summary>
    private bool DeclaredInSource(string module, string union, string variant) =>
        _moduleLookup.TryGetValue(module, out var declaring)
        && declaring.Declarations.Any(declaration => declaration switch
        {
            UnionDecl u when u.Name == union => u.Variants.Any(v => v.Name == variant),
            EnumDecl en when en.Name == union => en.Members.Any(m => m.Name == variant),
            ErrorDecl e when e.Name == union => e.Variants.Any(v => v.Name == variant),
            TypeAliasDecl a when a.Name == union => InlineRejectionNames(a).Contains(variant, StringComparer.Ordinal),
            ShapeDecl sh when sh.Name == union => InlineRejectionNames(sh.Checks).Contains(variant, StringComparer.Ordinal),
            EntityDecl en when en.Name == union => InlineRejectionNames(en.Checks).Contains(variant, StringComparer.Ordinal),
            _ => false,
        });

    private void WalkPattern(AstNode pattern, Func<string, SymbolKey?> variantOf)
    {
        var wasInPattern = _inPattern;
        _inPattern = true;

        switch (pattern)
        {
            case BindingPattern binding:
                // `Case name` (#1241, D16): the case references its variant;
                // the name is a local, defined by CollectPatternLocals.
                WalkPattern(binding.Case, variantOf);
                break;

            case IdentifierExpr id when id.Name != "_" && ExpressionTypes.IsValueName(id.Name):
                // A lowercase name binds (D16); it references no variant.
                break;

            case TypeCasePattern typeCase:
                // `List<Money> xs` (#1241, D8b): the type and its arguments.
                WalkTypeRef(typeCase.Type);
                break;

            case IdentifierExpr id when id.Name != "_":
                var variantKey = variantOf(id.Name);
                if (variantKey is not null)
                    AddRefAt(variantKey, id.Location, id.Name, UsageKind.InPattern);
                break;

            case CallExpr { Target: IdentifierExpr targetId } call:
                var ctorKey = variantOf(targetId.Name);
                if (ctorKey is not null)
                    AddRefAt(ctorKey, targetId.Location, targetId.Name, UsageKind.InPattern);
                WalkPayload(call.Arguments);
                break;

            case CallExpr { Target: QualifiedIdentifierExpr qualified } call2:
                WalkQualified(qualified, isCallTarget: true);
                WalkPayload(call2.Arguments);
                break;

            case SomeExpr some:
                WalkSubPattern(some.Value);
                break;

            case QualifiedIdentifierExpr qualified2:
                WalkQualified(qualified2, isCallTarget: false);
                break;

            case ConstructExpr { Type.Name.Length: > 0 } record:
                WalkRecordPattern(record, variantOf);
                break;

            // A destructure with no head (`In: { A: 1 }`) reads the fields of
            // its position's type, as the typing pass types it.
            case ConstructExpr { Bare: true } headless:
                WalkRecordPatternFields(headless, null, "", _analysis.Typed.TypeOf(headless));
                break;

            default:
                // Literals, comparison patterns, underscores
                if (pattern is BinaryExpr binary)
                {
                    WalkExpr(binary.Right);
                }
                break;
        }

        _inPattern = wasInPattern;
    }

    /// <summary>
    /// A named-record pattern (<c>Cash { Amount: a }</c>, <c>Card { Number: n }</c>,
    /// #1241): the head references the inline case it names, and each field it
    /// writes references that field, of the case's payload or of the shape or
    /// entity the typing pass reads the head as (a type case's held type, a
    /// record nested in a field). A sub-pattern is walked over the field's own
    /// type, so a case it names is that type's, never the outer subject's.
    /// </summary>
    private void WalkRecordPattern(ConstructExpr record, Func<string, SymbolKey?> variantOf)
    {
        var headName = record.Type!.Name;
        var variantName = headName.Split('.')[^1];
        var read = _analysis.Typed.TypeOf(record.Type);
        // A bare head is a case of the subject; a qualified one
        // (`Tender.Cash { … }`) of the union the typing pass reads it as.
        var variantKey = headName.Contains('.')
            ? read is null ? null : VariantKeyOf(read, variantName)
            : variantOf(variantName);
        if (variantKey is not null && FindNameSpan(record.Type.Location, variantName) is { } headSpan)
            _references.Add(new SymbolReference(variantKey, headSpan, UsageKind.InPattern));
        // A bare head that names no case of the subject names a type: a type
        // case's (#1241, D8), or a nested record's.
        else if (variantKey is null && !headName.Contains('.')
                 && ResolveTypeKey(headName) is { } typeKey
                 && FindNameSpan(record.Type.Location, headName) is { } typeSpan)
            _references.Add(new SymbolReference(typeKey, typeSpan, UsageKind.TypePosition));

        WalkRecordPatternFields(record, variantKey, variantName, read);
    }

    /// <summary>The fields a record pattern writes: of the inline case
    /// <paramref name="variantKey"/> of the union <paramref name="read"/>, or,
    /// with no case, of the shape or entity <paramref name="read"/> is. A path
    /// (<c>In.A: 1</c>) names each segment where the source wrote it, so the
    /// walk reads the fields as written and steps through each segment's
    /// type; the parser's destructure for the path is not walked. Each
    /// sub-pattern is walked over its field's own type.</summary>
    private void WalkRecordPatternFields(
        ConstructExpr record, SymbolKey? variantKey, string variantName, BoundType? read)
    {
        var searchFrom = record.Type!.Location;
        foreach (var assignment in record.WrittenAssignments ?? record.Assignments)
        {
            if (assignment.Path.Count == 0)
                continue;
            var held = read;
            for (var i = 0; i < assignment.Path.Count; i++)
            {
                var field = assignment.Path[i];
                var ofCase = i == 0 && variantKey is not null;
                var key = ofCase
                    ? new SymbolKey(SymbolKind.Field, variantKey!.Module, variantName, field)
                    : held is not null ? FieldKeyOf(held, field) : null;
                var from = assignment.PartSpans is { } spans && i < spans.Count ? spans[i].Start : searchFrom;
                if (FindNameSpan(from, field) is { } span)
                {
                    searchFrom = new SourceLocation(span.Line, span.Column + span.Length);
                    if (key is not null)
                        _references.Add(new SymbolReference(key, span, UsageKind.InPattern));
                }
                held = held is null ? null
                    : ofCase ? PayloadSlot(record, field) ?? CaseFieldType(held, variantName, field)
                    : FieldTypeOf(held, field);
            }
            var fieldType = held;
            WalkPattern(assignment.Value, name => fieldType is null ? null : VariantKeyOf(fieldType, name));
        }
    }

    /// <summary>The type the typing pass records for the pattern at a case's
    /// payload field <paramref name="field"/>, which a path's head shares
    /// with the destructure the parser builds for it: the field's type at
    /// the instance the arm matches.</summary>
    private BoundType? PayloadSlot(ConstructExpr record, string field) =>
        record.Assignments.FirstOrDefault(a => a.Path.Count == 1 && string.Equals(a.Path[0], field, StringComparison.Ordinal))
            is { } assignment
            ? _analysis.Typed.PatternSlotOf(assignment.Value)
            : null;

    /// <summary>The type of a payload field of an inline case of
    /// <paramref name="union"/>, read in the module that declares it, at the
    /// instance <paramref name="union"/> is (a generic union's <c>V: T</c> is
    /// a <c>Box</c> over a <c>Gen&lt;Box&gt;</c>).</summary>
    private BoundType? CaseFieldType(BoundType union, string variantName, string field)
    {
        var (fields, module) = VariantFieldsOf(union, variantName);
        return fields?.FirstOrDefault(f => string.Equals(f.Name, field, StringComparison.Ordinal)) is { } declared
            && _analysis.BindTypeIn(declared.Type, module) is { } bound
            ? _analysis.Instantiated(bound, union)
            : null;
    }

    /// <summary>
    /// A kind arm of the handling form, in every spelling: bare, qualified
    /// (<c>L.Fault.Bad</c>), positional and named-record. A qualified head
    /// answers to the callee's error union when its qualifier reaches the
    /// module that declares it through any import
    /// (<see cref="ModuleAnalysis.HandlingQualifierNames"/>), as analysis and
    /// the emitter read it, so a selective import that names only the callee
    /// and a same-named local union do not redirect it. The kind references
    /// the error variant, and a qualified owner segment the error union.
    /// Returns false for a pattern that is not such a kind, which the general
    /// walk then takes.
    /// </summary>
    private bool WalkHandlingKind(AstNode written, RejectionHandling handling, VariantDomain? errors)
    {
        // `Bad b { … }` names the kind as `Bad { … }` does; the name is a
        // local (CollectPatternLocals).
        var pattern = ExpressionTypes.CaseOf(written);
        if (errors is not { DeclaringModule: { } module }
            || ExpressionTypes.IsWildcard(pattern)
            || RejectionSites.IsValueArm(handling, pattern, _analysis)
            || MatchArmSubsumption.VariantName(pattern) is not { } variant
            || ErrorVariantKey(errors, variant) is not { } variantKey)
            return false;
        var head = pattern is CallExpr call ? call.Target : pattern;
        var owner = ExpressionTypes.PatternUnionOwner(pattern, _analysis);
        if (owner is not null && !_analysis.HandlingQualifierNames(pattern, errors.Name, module))
            return false;

        var wasInPattern = _inPattern;
        _inPattern = true;
        var searchFrom = head.Location;
        if (owner is not null && FindNameSpan(head.Location, owner) is { } ownerSpan)
        {
            if (_moduleLookup.ContainsKey(module))
                _references.Add(new SymbolReference(
                    new SymbolKey(SymbolKind.Type, module, "", errors.Name), ownerSpan, UsageKind.InPattern));
            searchFrom = new SourceLocation(ownerSpan.Line, ownerSpan.Column + ownerSpan.Length);
        }
        if (head is IdentifierExpr id)
            AddRefAt(variantKey, id.Location, id.Name, UsageKind.InPattern);
        else if (FindNameSpan(searchFrom, variant) is { } variantSpan)
            _references.Add(new SymbolReference(variantKey, variantSpan, UsageKind.InPattern));
        if (pattern is CallExpr positional)
            WalkPayload(positional.Arguments);
        // A named kind's fields are the payload fields of the callee's error
        // union, read in the module that declares it.
        else if (pattern is ConstructExpr named)
            WalkRecordPatternFields(named, variantKey, variant, _analysis.BindTypeIn(handling.Errors, handling.ErrorsModule));
        _inPattern = wasInPattern;
        return true;
    }

    /// <summary>The sub-patterns of a case's positional payload. A name
    /// binds (CollectPatternLocals defines it); every other argument is a
    /// pattern over its field.</summary>
    private void WalkPayload(IReadOnlyList<AstNode> arguments)
    {
        foreach (var argument in arguments)
            if (argument is not IdentifierExpr { Name: var name } || !ExpressionTypes.IsValueName(name))
                WalkSubPattern(argument);
    }

    /// <summary>A sub-pattern walked over the type of the position it
    /// matches, as the typing pass records it: a case it names is that
    /// type's, and a record it destructures reads that type's fields.</summary>
    private void WalkSubPattern(AstNode pattern)
    {
        var slot = _analysis.Typed.PatternSlotOf(pattern);
        WalkPattern(pattern, name => slot is null ? null : VariantKeyOf(slot, name));
    }

    /// <summary>The variant of a handling form's error union that a kind
    /// arm names, or null for a name the union does not declare in source.</summary>
    private SymbolKey? ErrorVariantKey(VariantDomain? errors, string name) =>
        errors is { DeclaringModule: { } module } && errors.Declares(name)
        && DeclaredInSource(module, errors.Name, name)
            ? new SymbolKey(SymbolKind.Variant, module, errors.Name, name)
            : null;

    private Dictionary<string, BoundType?> CollectPatternLocals(
        AstNode pattern, BoundType? subjectType, RejectionHandling? handling = null)
    {
        var locals = new Dictionary<string, BoundType?>(StringComparer.Ordinal);

        foreach (var binding in ExpressionTypes.ArmBindingIdentifiers(pattern, handling))
        {
            locals[binding.Name] = null;
            AddDefinition(SymbolKind.Local, "", binding.Name, binding, binding.Location);
        }
        if (handling is not null)
        {
            if (RejectionSites.ValueBinding(handling, pattern) is { } value)
            {
                locals[value.Name] = subjectType ?? _analysis.BindType(handling.Success);
                return locals;
            }
            // A kind's payload, in every spelling (`Bad(x)`, `Fault.Bad(x)`,
            // `Bad { Item: x }`), takes its field's type in the error union,
            // as the analysis types it, read in the module that declares it.
            foreach (var (name, type) in ExpressionTypes.KindPayloadBindings(pattern, handling, _analysis))
                locals[name] = type is null ? null : _analysis.BindType(type);
            return locals;
        }

        // A name that binds the matched value whole (`n =>`, `Ready r =>`,
        // #1241 D16) takes the type its case narrows to, as the typing pass
        // records it: a type case's value (`Card c` over a `Pay` is a
        // `Card`), an inline case's payload; else the subject's type.
        if (pattern is BindingPattern { Name: var whole })
            locals[whole.Name] = _analysis.Typed.TypeOf(whole) ?? subjectType;

        if (ExpressionTypes.CaseOf(pattern) is CallExpr or ConstructExpr
            && MatchArmSubsumption.VariantName(pattern) is { } variantName)
        {
            // A variant's payload, in every spelling (`Closed(reason)`,
            // `Status.Closed(reason)`, `Closed { Reason: reason }`), binds the
            // payload field's type in the subject's union. A qualifier that
            // names another union is refused by analysis (TRULIC2098).
            var (variantFields, fieldModule) = VariantFieldsOf(subjectType, variantName);
            foreach (var position in ExpressionTypes.ArmBindingPositions(pattern))
            {
                if (position.Name == "_")
                    continue;
                var field = variantFields is null ? null
                    : position.Field is not null
                        ? variantFields.FirstOrDefault(f => string.Equals(f.Name, position.Field, StringComparison.Ordinal))
                        : position.Positional >= 0 && position.Positional < variantFields.Count
                            ? variantFields[position.Positional]
                            : null;
                if (position.Positional < 0 && position.Field is null && pattern is BindingPattern { Name: var bound }
                    && bound.Name == position.Name)
                    continue;
                locals[position.Name] = field is null ? null : _analysis.BindTypeIn(field.Type, fieldModule);
            }
        }

        return locals;
    }

    private void AddLocalReference(string name, SourceLocation location)
    {
        var key = new SymbolKey(SymbolKind.Local, _module.Name, _containerFunction, name);
        AddRefAt(key, location, name, Effective(UsageKind.ValuePosition));
    }

    private void AddLocalHeadReference(
        IReadOnlyList<string> parts,
        SymbolSpan? firstSpan,
        SourceLocation location)
    {
        var first = parts[0];
        if (firstSpan is not null)
        {
            var key = new SymbolKey(SymbolKind.Local, _module.Name, _containerFunction, first);
            _references.Add(new SymbolReference(key, firstSpan, Effective(UsageKind.ValuePosition)));
        }

        if (!_locals.TryGetValue(first, out var localType) || localType is null)
            return;

        var searchAfter = firstSpan is not null
            ? new SourceLocation(firstSpan.Line, firstSpan.Column + firstSpan.Length)
            : location;
        WalkFieldPath(parts.Skip(1).ToList(), localType, searchAfter, UsageKind.ValuePosition);
    }

    private void WalkConstruct(ConstructExpr construct)
    {
        // The constructed type may be qualified (Module.Type or Union.Variant);
        // mid-edit it can also be missing entirely
        var typeName = construct.Type?.Name;
        // `{ Field: … }` builds the shape its slot states (#1241, D14): its
        // fields are that shape's.
        if (construct.Bare && typeName is { Length: 0 })
        {
            WalkFieldAssignments(
                construct.Assignments, BareConstructions.TypeOf(construct, _module, _analysis) ?? "",
                construct.Location, UsageKind.ValuePosition);
            return;
        }
        if (typeName is null)
        {
            WalkFieldAssignments(construct.Assignments, "", construct.Location, UsageKind.ValuePosition);
            return;
        }
        var constructType = construct.Type!;
        var lastDot = typeName.LastIndexOf('.');

        if (lastDot < 0 && BareVariantKey(construct) is { } bareVariant)
        {
            AddRefAt(bareVariant, construct.Location, typeName, Effective(UsageKind.ValuePosition));
            WalkFieldAssignments(construct.Assignments, typeName, construct.Location, UsageKind.ValuePosition);
            return;
        }

        if (lastDot < 0)
        {
            WalkTypeRef(constructType);
            WalkFieldAssignments(construct.Assignments, typeName, construct.Location, UsageKind.ValuePosition);
            return;
        }

        // Qualified construct: OrderEvent.OrderPlaced { ... } or Alias.Type { ... }
        var qualifier = typeName[..lastDot];
        var memberName = typeName[(lastDot + 1)..];

        var qualifierEntry = _table.ResolveType(qualifier, includeErrorTypes: true);
        if (qualifierEntry is not null && qualifierEntry.Declaration is not BuiltInMarker)
        {
            var qualifierSpan = FindNameSpan(construct.Location, qualifier);
            if (qualifierSpan is not null)
                _references.Add(new SymbolReference(TypeKeyOf(qualifierEntry), qualifierSpan, Effective(UsageKind.ValuePosition)));

            var variantKey = VariantKeyOf(qualifier, memberName);
            if (variantKey is not null)
            {
                var memberSpan = FindNameSpan(
                    qualifierSpan is not null
                        ? new SourceLocation(qualifierSpan.Line, qualifierSpan.Column + qualifierSpan.Length)
                        : construct.Location,
                    memberName);
                if (memberSpan is not null)
                    _references.Add(new SymbolReference(variantKey, memberSpan, Effective(UsageKind.ValuePosition)));

                // Construct fields belong to the variant's payload
                WalkFieldAssignments(construct.Assignments, memberName, construct.Location, UsageKind.ValuePosition);
                return;
            }
        }

        // Fall back: alias-qualified type
        var typeKey = ResolveTypeKey(typeName);
        if (typeKey is not null)
        {
            var span = FindNameSpan(construct.Location, memberName);
            if (span is not null)
                _references.Add(new SymbolReference(typeKey, span, Effective(UsageKind.TypePosition)));
        }
        WalkFieldAssignments(construct.Assignments, memberName, construct.Location, UsageKind.ValuePosition);
    }

    private void WalkFieldAssignments(
        IReadOnlyList<FieldAssignment> assignments, string containerTypeName,
        SourceLocation from, UsageKind usage)
    {
        foreach (var assignment in assignments)
        {
            WalkFieldPath(assignment.Path, containerTypeName, assignment.Location, usage);
            WalkExpr(assignment.Value);
        }
    }

    /// <summary>
    /// Walks a dotted field path (e.g. Flags.Priority) where each segment is a
    /// field of the previous segment's type.
    /// </summary>
    private void WalkFieldPath(
        IReadOnlyList<string> path, string containerTypeName, SourceLocation from, UsageKind usage) =>
        WalkFieldPath(path, TypeNamed(containerTypeName, from), from, usage,
            path.Count > 0 ? FieldKeyOf(containerTypeName, path[0]) : null);

    /// <summary>
    /// Walks a dotted field path from a bound type. A tag's argument path
    /// starts at a field of the tag, which is not a type: its key comes as
    /// <paramref name="firstKey"/>.
    /// </summary>
    private void WalkFieldPath(
        IReadOnlyList<string> path, BoundType? containerType, SourceLocation from, UsageKind usage,
        SymbolKey? firstKey = null)
    {
        var currentType = containerType;
        var searchFrom = from;

        for (var i = 0; i < path.Count; i++)
        {
            var segment = path[i];
            var key = i == 0 && firstKey is not null
                ? firstKey
                : currentType is not null ? FieldKeyOf(currentType, segment) : null;
            if (currentType is null && key is null)
                break;

            var span = FindNameSpan(searchFrom, segment);
            if (span is null)
                break;

            searchFrom = new SourceLocation(span.Line, span.Column + span.Length);

            if (key is not null)
                _references.Add(new SymbolReference(key, span, Effective(usage)));

            currentType = currentType is not null ? FieldTypeOf(currentType, segment) : null;
        }
    }

    // -------------------------------------------------------------------------
    // Statements
    // -------------------------------------------------------------------------

    private void WalkBlock(Block block)
    {
        foreach (var statement in block.Statements)
            WalkStatement(statement);

        if (block.TrailingExpr is not null)
            WalkExpr(block.TrailingExpr);
    }

    private void WalkStatement(AstNode statement)
    {
        switch (statement)
        {
            case LetStatement let:
                // The binding is a renameable local: it needs a definition span,
                // otherwise renaming from a use site would rewrite the references
                // but leave the `let` itself untouched
                AddDefinition(SymbolKind.Local, "", let.Name, let, let.Location);
                if (let.TypeAnnotation is not null)
                    WalkTypeRef(let.TypeAnnotation);
                WalkExpr(let.Value);
                // The binding is visible to subsequent statements; record its type
                _locals[let.Name] = let.TypeAnnotation is not null
                    ? _analysis.BindType(let.TypeAnnotation)
                    : InferType(let.Value);
                break;

            case ReturnStatement ret:
                WalkExpr(ret.Value);
                break;

            case RejectStatement reject:
                WalkExpr(reject.Error);
                break;

            case EmitStatement emit:
                WalkExpr(emit.Event);
                break;

            case IfStatement ifStatement:
                WalkExpr(ifStatement.Condition);
                WalkBlock(ifStatement.ThenBlock);
                if (ifStatement.ElseBlock is not null)
                    WalkBlock(ifStatement.ElseBlock);
                break;

            case ExprStatement exprStatement:
                WalkExpr(exprStatement.Expression);
                break;

            case Block block:
                WalkBlock(block);
                break;

            default:
                WalkExpr(statement);
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Type inference (limited, local)
    // -------------------------------------------------------------------------

    private BoundType? InferType(AstNode? expr) => expr switch
    {
        IdentifierExpr id => _locals.TryGetValue(id.Name, out var type) ? type : null,
        MemberAccessExpr member => InferType(member.Object) is { } owner ? FieldTypeOf(owner, member.MemberName) : null,
        // Null-conditional: a construction mid-edit may lack its type
        ConstructExpr construct => construct.Type is { } constructed
            ? ConstructionType(construct, constructed.Name.Split('.')[0])
            : null,
        WithExpr with => InferType(with.Base),
        // A call's result, bound in the module that declares the callee.
        CallExpr { Target: IdentifierExpr fn } => ReturnTypeOf(_table.ResolveFunction(fn.Name)),
        // A payload construction through a module qualifier, `L.Fig.Circle(n)`,
        // has the union its owner binds.
        CallExpr { Target: QualifiedIdentifierExpr fn } call =>
            ReturnTypeOf(_table.ResolveFunction(string.Join(".", fn.Parts))) ?? ConstructionType(call, fn.Parts[0]),
        // A UFCS call, `n.Find()`, calls the function its member names.
        CallExpr { Target: MemberAccessExpr method } => ReturnTypeOf(_table.ResolveFunction(method.MemberName)),
        QualifiedIdentifierExpr qualified when qualified.Parts.Count >= 2 =>
            // Type.Example has the type itself as its type
            _table.ResolveType(qualified.Parts[0]) is not null &&
            ExampleKeyOf(qualified.Parts[0], qualified.Parts[1]) is not null
                ? TypeNamed(qualified.Parts[0], qualified.Location)
                : null,
        _ => null,
    };

    // Null-conditional: a malformed function mid-edit may lack a return type
    private BoundType? ReturnTypeOf(SymbolEntry? function) =>
        function?.Declaration is FunctionDecl { ReturnType: { } returned }
            ? _analysis.BindType(returned)
            : null;

    /// <summary>A field's type, bound in the module that declares the
    /// field's owner; an alias reaches the shape it names, and an alias's
    /// <c>Value</c> its base (<c>Value.Price</c> over an alias of a record).</summary>
    private BoundType? FieldTypeOf(BoundType owner, string fieldName) =>
        _analysis.MemberTypeOf(owner, fieldName) ?? ExpressionTypes.AliasValue(owner, fieldName, _analysis);

    /// <summary>A construction's type as the binder types it, or null when a
    /// local takes the qualifier's name.</summary>
    private BoundType? ConstructionType(AstNode construction, string lead) =>
        _locals.ContainsKey(lead)
            ? null
            : ExpressionTypes.Read(construction, NoNames, NoTypes, null, _analysis);

    private static readonly IReadOnlyDictionary<string, string> NoNames =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, TypeRef> NoTypes =
        new Dictionary<string, TypeRef>(StringComparer.Ordinal);

    /// <summary>The type a name written in this module denotes.</summary>
    private BoundType? TypeNamed(string typeName, SourceLocation location) =>
        _analysis.ConstructType(TypeRef.Simple(typeName, location));

    private VariantDomains.InjectionScope? _injectionScope;

    /// <summary>The members a predicate over the subject reads, as the
    /// compiler reads them (<see cref="SubjectMemberBindings.FieldTypes"/>),
    /// plus any field of a tag or an error the binder does not bind.</summary>
    private Dictionary<string, TypeRef> PredicateMembers(string? typeName, SourceLocation location)
    {
        if (typeName is null)
            return new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var subject = _predicateSubjectTypeRef is { } whole && whole.Name == typeName
            ? whole
            : TypeRef.Simple(typeName, location);
        var members = new Dictionary<string, TypeRef>(
            SubjectMemberBindings.FieldTypes(subject, _analysis), StringComparer.Ordinal);
        var fields = _table.ResolveType(typeName, includeErrorTypes: true)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            TraitDecl trait => trait.Fields,
            TagDecl tag => tag.Fields,
            _ => null,
        };
        foreach (var field in fields ?? [])
            if (!members.ContainsKey(field.Name))
                members[field.Name] = field.Type;
        return members;
    }

    /// <summary>A variant's payload fields in the union a bound type
    /// reaches, and the module that declares them. A type case destructures
    /// through the fields of the shape or entity it holds (#1241, D8), which
    /// its stand-in in the union's domain does not declare.</summary>
    private (IReadOnlyList<FieldDecl>? Fields, string? Module) VariantFieldsOf(BoundType? union, string variantName)
    {
        if (union is null
            || _analysis.VariantDomainOf(union, _injectionScope ??= _analysis.VariantInjectionScope()) is not { } domain)
            return (null, null);
        if (domain.TypeCaseOf(variantName) is not null)
        {
            return _analysis.CaseTypeOf(union, variantName, _injectionScope) is { } held
                   && _analysis.ResolvedDeclarationOf(held) is { } record
                ? (record.Declaration switch
                {
                    ShapeDecl shape => shape.Fields,
                    EntityDecl entity => entity.Fields,
                    _ => null,
                }, record.Module.Name)
                : (null, null);
        }
        return (domain.PayloadOf(variantName), _analysis.DeclaringModuleOf(union)?.Name);
    }

    // -------------------------------------------------------------------------
    // Key construction and resolution
    // -------------------------------------------------------------------------

    private static SymbolKey ModuleKey(string name) => new(SymbolKind.Module, "", "", name);

    private static SymbolKey FulfillsKey(string id) => new(SymbolKind.FulfillsId, "", "", id);

    private static SymbolKey TypeKeyOf(SymbolEntry entry) =>
        new(entry.Declaration is TagDecl ? SymbolKind.Tag : SymbolKind.Type, entry.ModuleName, "", entry.Name);

    private SymbolKey? ResolveTypeKey(string name)
    {
        var entry = _table.ResolveType(name, includeErrorTypes: true);
        return entry is null ? null : TypeKeyOf(entry);
    }

    private SymbolKey? ResolveFunctionKey(string name)
    {
        var entry = _table.ResolveFunction(name);
        return entry is null ? null : new SymbolKey(SymbolKind.Function, entry.ModuleName, "", entry.Name);
    }

    /// <summary>The variant a bare variant value names, or null when its
    /// slot resolved none.</summary>
    private SymbolKey? BareVariantKey(AstNode value) =>
        TypeChecker.BareVariantSpelling(value) is { } name
        && _bareVariantValues.TryGetValue(TypeChecker.BareVariantNameLocation(value), out var bare)
        && string.Equals(bare.Variant, name, StringComparison.Ordinal)
        && bare.Union.DeclaringModule is { } module
            ? new SymbolKey(SymbolKind.Variant, module, bare.Union.Name, name)
            : null;

    /// <summary>The type case of union <paramref name="unionName"/> named
    /// <paramref name="name"/> (#1241, D8), or null. A type case is named by
    /// its type; a generic one is not taken here.</summary>
    private TypeRef? TypeCaseOf(string unionName, string name) =>
        _table.ResolveType(unionName)?.Declaration is UnionDecl union
            ? union.TypeCases.FirstOrDefault(t => t.TypeArgs.Count == 0 && UnionCases.NameOf(t) == name)
            : null;

    private SymbolKey? VariantKeyOf(string typeName, string variantName)
    {
        var entry = _table.ResolveType(typeName, includeErrorTypes: true);
        var variants = entry?.Declaration switch
        {
            UnionDecl union => union.Variants.Select(v => v.Name),
            EnumDecl en => en.Variants.Select(v => v.Name),
            ErrorDecl error => error.Variants.Select(v => v.Name),
            TypeAliasDecl alias => InlineRejectionNames(alias),
            ShapeDecl shape => InlineRejectionNames(shape.Checks),
            EntityDecl entity => InlineRejectionNames(entity.Checks),
            _ => null,
        };
        if (variants is null || !variants.Contains(variantName, StringComparer.Ordinal))
            return null;

        return new SymbolKey(SymbolKind.Variant, entry!.ModuleName, entry.Name, variantName);
    }

    private SymbolKey? ExampleKeyOf(string typeName, string exampleName)
    {
        var entry = _table.ResolveType(typeName);
        var examples = entry?.Declaration switch
        {
            ShapeDecl shape => shape.Examples,
            EntityDecl entity => entity.Examples,
            _ => null,
        };
        if (examples is null || examples.All(e => e.Name != exampleName))
            return null;

        return new SymbolKey(SymbolKind.Example, entry!.ModuleName, entry.Name, exampleName);
    }

    /// <summary>The field a bound type declares, keyed in the module that
    /// declares it; an alias reaches the shape it names.</summary>
    private SymbolKey? FieldKeyOf(BoundType type, string fieldName)
    {
        // A case a pattern narrowed the value to (`Held h`, #1241 D16): its
        // payload field, keyed as a record pattern of the case keys it.
        if (type.Identity is BoundTypeIdentity.Case @case)
            return _analysis.MemberTypeOf(type, fieldName) is null
                ? null
                : new SymbolKey(SymbolKind.Field, @case.ModuleName, @case.CaseName, fieldName);
        if (_analysis.ResolvedDeclarationOf(type) is not { } declared)
            return null;
        var (name, fields) = declared.Declaration switch
        {
            ShapeDecl shape => (shape.Name, shape.Fields),
            EntityDecl entity => (entity.Name, entity.Fields),
            TraitDecl trait => (trait.Name, trait.Fields),
            _ => (null, null),
        };
        return name is null || fields!.All(f => f.Name != fieldName)
            ? null
            : new SymbolKey(SymbolKind.Field, declared.Module.Name, name, fieldName);
    }

    /// <summary>The variant of the union a bound type reaches, keyed in the
    /// module that declares it.</summary>
    private SymbolKey? VariantKeyOf(BoundType type, string variantName)
    {
        if (_analysis.ResolvedDeclarationOf(type) is not { } declared)
            return null;
        var (name, variants) = declared.Declaration switch
        {
            UnionDecl union => (union.Name, union.Variants.Select(v => v.Name)),
            EnumDecl en => (en.Name, en.Variants.Select(v => v.Name)),
            ErrorDecl error => (error.Name, error.Variants.Select(v => v.Name)),
            TypeAliasDecl alias => (alias.Name, InlineRejectionNames(alias)),
            ShapeDecl shape => (shape.Name, InlineRejectionNames(shape.Checks)),
            EntityDecl entity => (entity.Name, InlineRejectionNames(entity.Checks)),
            _ => ((string?)null, (IEnumerable<string>?)null),
        };
        return name is null || !variants!.Contains(variantName, StringComparer.Ordinal)
            ? null
            : new SymbolKey(SymbolKind.Variant, declared.Module.Name, name, variantName);
    }

    private SymbolKey? FieldKeyOf(string typeName, string fieldName)
    {
        var entry = _table.ResolveType(typeName, includeErrorTypes: true);
        var fields = entry?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            TraitDecl trait => trait.Fields,
            TagDecl tag => tag.Fields,
            _ => null,
        };
        if (fields is null || fields.All(f => f.Name != fieldName))
            return null;

        return new SymbolKey(SymbolKind.Field, entry!.ModuleName, entry.Name, fieldName);
    }

    // -------------------------------------------------------------------------
    // Definition / reference helpers
    // -------------------------------------------------------------------------

    private void AddDefinition(SymbolKind kind, string container, string name, AstNode decl, SourceLocation from)
    {
        var key = kind switch
        {
            SymbolKind.Module => ModuleKey(name),
            SymbolKind.Local => new SymbolKey(SymbolKind.Local, _module.Name, container.Length > 0 ? container : _containerFunction, name),
            _ => new SymbolKey(kind, _module.Name, container, name),
        };

        var span = FindNameSpan(from, name);
        if (span is not null)
            _definitions.Add(new SymbolDefinition(key, span, decl));
    }

    private void AddRefAt(SymbolKey key, SourceLocation location, string name, UsageKind usage)
    {
        // The AST location points at the identifier itself for expression nodes.
        // The edit LENGTH must be the raw source span, not name.Length: an AST
        // name carries the NFC-normalized token value (#579), which is shorter
        // than the source whenever the file spells the name in a decomposed
        // form. Recover the span from the token that produced it; fall back to
        // name.Length only when no token sits at that position.
        var span = new SymbolSpan(
            _uri, location.Line, location.Column, RawSpanLengthAt(location, name));
        _references.Add(new SymbolReference(key, span, usage));
    }

    /// <summary>
    /// The number of source characters a token covers. Identifier VALUES are
    /// NFC-normalized at lex time (#579) and literal values are decoded (#507),
    /// so <c>Value.Length</c> is not a source length; the span is. A multi-line
    /// token has no single-line length — its value length is the best available
    /// approximation and no rename target is multi-line.
    /// </summary>
    private static int RawSpanLength(Token token) =>
        token.EndLine == token.Line
            ? Math.Max(1, token.EndColumn - token.Column)
            : Math.Max(1, token.Value.Length);

    /// <summary>The colon-bound name of the current <c>is { … }</c> chain
    /// item (<c>Price</c> in <c>Price: &gt; 0</c>) and where it is written.</summary>
    private (string Name, SourceLocation Start)? _boundName;

    /// <summary>Where <paramref name="id"/> is written. A chain item's path is
    /// desugared at each operator (<c>Price: &gt; 0 &amp;&amp; &lt; 5</c>), so
    /// such a name sits at the item's written name instead.</summary>
    private SourceLocation WrittenAt(IdentifierExpr id) =>
        _boundName is { } bound && string.Equals(bound.Name, id.Name, StringComparison.Ordinal)
        && !_tokens.Any(token => token.Line == id.Location.Line && token.Column == id.Location.Column
            && IsNameToken(token) && token.Value == id.Name)
            ? bound.Start
            : id.Location;

    /// <summary>
    /// The raw source length of the name token starting exactly at
    /// <paramref name="location"/>, falling back to the NFC value's length when
    /// the AST location does not line up with a token (synthesized nodes).
    /// </summary>
    private int RawSpanLengthAt(SourceLocation location, string name)
    {
        foreach (var token in _tokens)
        {
            if (token.Line > location.Line)
                break;
            if (token.Line == location.Line
                && token.Column == location.Column
                && IsNameToken(token)
                && token.Value == name)
            {
                return RawSpanLength(token);
            }
        }

        return name.Length;
    }

    private UsageKind Effective(UsageKind natural)
    {
        if (_inPattern) return UsageKind.InPattern;
        if (_inWith) return UsageKind.InWith;
        if (_inVerify) return UsageKind.InVerify;
        return natural;
    }

    private void WithLocals(string containerFunction, Dictionary<string, BoundType?> locals, Action walk)
    {
        var savedFunction = _containerFunction;
        var savedLocals = new Dictionary<string, BoundType?>(_locals);

        _containerFunction = containerFunction;
        foreach (var (name, type) in locals)
            _locals[name] = type;

        walk();

        _containerFunction = savedFunction;
        _locals.Clear();
        foreach (var (name, type) in savedLocals)
            _locals[name] = type;
    }

    private Dictionary<string, BoundType?> FieldsAsLocals(IReadOnlyList<FieldDecl> fields)
    {
        var locals = new Dictionary<string, BoundType?>();
        foreach (var field in fields)
            locals[field.Name] = _analysis.BindType(field.Type);
        return locals;
    }

    // -------------------------------------------------------------------------
    // Token-based span recovery
    // -------------------------------------------------------------------------

    /// <summary>
    /// Finds the exact span of a name occurrence at or after the given location.
    /// Handles dotted names (module paths) by matching consecutive token runs.
    /// </summary>
    private SymbolSpan? FindNameSpan(SourceLocation from, string name)
    {
        if (name.Contains('.'))
            return FindDottedNameSpan(from, name);

        for (var i = StartIndexAt(from); i < _tokens.Count; i++)
        {
            var token = _tokens[i];
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;
            if (IsNameToken(token) && token.Value == name)
                return new SymbolSpan(_uri, token.Line, token.Column, RawSpanLength(token));
        }

        return null;
    }

    private SymbolSpan? FindDottedNameSpan(SourceLocation from, string dottedName)
    {
        var parts = dottedName.Split('.');

        for (var i = StartIndexAt(from); i < _tokens.Count; i++)
        {
            if (!IsNameToken(_tokens[i]) || _tokens[i].Value != parts[0])
                continue;

            // Try to match the full dotted run: part Dot part Dot ...
            var j = i;
            var matched = true;
            for (var p = 1; p < parts.Length; p++)
            {
                if (j + 2 >= _tokens.Count ||
                    _tokens[j + 1].Kind != TokenKind.Dot ||
                    !IsNameToken(_tokens[j + 2]) ||
                    _tokens[j + 2].Value != parts[p])
                {
                    matched = false;
                    break;
                }
                j += 2;
            }

            if (matched)
            {
                var first = _tokens[i];
                var last = _tokens[j];
                var length = last.Column + RawSpanLength(last) - first.Column;
                return new SymbolSpan(_uri, first.Line, first.Column, length);
            }
        }

        return null;
    }

    /// <summary>Finds the span of a string literal's content (excluding quotes).</summary>
    private SymbolSpan? FindStringSpan(SourceLocation from, string content)
    {
        for (var i = StartIndexAt(from); i < _tokens.Count; i++)
        {
            var token = _tokens[i];
            if (token.Kind == TokenKind.StringLiteral && token.Value == content)
                return new SymbolSpan(_uri, token.Line, token.Column + 1, content.Length);
        }

        return null;
    }

    private int StartIndexAt(SourceLocation from)
    {
        // Binary search for the first token at or after (from.Line, from.Column)
        int low = 0, high = _tokens.Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            var token = _tokens[mid];
            if (token.Line < from.Line || (token.Line == from.Line && token.Column < from.Column))
                low = mid + 1;
            else
                high = mid;
        }
        return low;
    }

    /// <summary>
    /// Token kinds that can carry a symbol name. Includes the soft keywords
    /// (Option, Result, List, Map, Some, None) so names that collide with them
    /// are still findable.
    /// </summary>
    private static readonly HashSet<TokenKind> NameTokenKinds = new()
    {
        TokenKind.Identifier, TokenKind.TypeIdentifier,
        TokenKind.Option, TokenKind.Result, TokenKind.List, TokenKind.Map,
        TokenKind.Some, TokenKind.None,
    };

    private static bool IsNameToken(Token token) => NameTokenKinds.Contains(token.Kind);
}
