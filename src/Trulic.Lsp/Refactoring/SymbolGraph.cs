using System.Collections.Immutable;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Refactoring;

public sealed class SymbolGraph
{
    private readonly HashSet<SymbolKey> _hiddenUses;
    internal bool HasHiddenUses(SymbolKey key) => _hiddenUses.Contains(key);

    private readonly Dictionary<SymbolKey, SymbolDefinition> _definitions;
    private readonly HashSet<SymbolKey> _ambiguousKeys;
    private readonly HashSet<(SymbolKey Key, string Uri, int Line, int Column)> _declared = [];
    private readonly Dictionary<SymbolKey, List<SymbolReference>> _references;
    private readonly Dictionary<string, List<(SymbolSpan Span, SymbolKey Key)>> _spansByUri;
    private readonly Dictionary<SymbolKey, (HashSet<string> Names, bool Shared)> _parameterScopes = [];
    private readonly ILookup<SymbolKey, SymbolKey> _linkedFields;

    private SymbolGraph(
        List<SymbolDefinition> definitions,
        List<SymbolReference> references,
        List<TransitionParameterScope> parameterScopes,
        List<(SymbolKey, SymbolKey)> linkedFields,
        HashSet<SymbolKey> hiddenUses)
    {
        _hiddenUses = hiddenUses;
        _linkedFields = linkedFields.SelectMany(link => new[] { link, (link.Item2, link.Item1) })
            .ToLookup(link => link.Item1, link => link.Item2);
        foreach (var scope in parameterScopes)
        {
            if (!_parameterScopes.TryGetValue(scope.Parameter, out var known))
                known = (new HashSet<string>(StringComparer.Ordinal), false);
            known.Names.UnionWith(scope.Names);
            _parameterScopes[scope.Parameter] = (known.Names, known.Shared || scope.Shared);
        }

        _definitions = new Dictionary<SymbolKey, SymbolDefinition>();
        _ambiguousKeys = new HashSet<SymbolKey>();
        foreach (var def in definitions)
        {
            _declared.Add((def.Key, def.NameSpan.Uri, def.NameSpan.Line, def.NameSpan.Column));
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

    public static SymbolGraph Build(TrulicWorkspace workspace)
    {
        var definitions = new List<SymbolDefinition>();
        var references = new List<SymbolReference>();
        var parameterScopes = new List<TransitionParameterScope>();
        var linkedFields = new List<(SymbolKey, SymbolKey)>();
        var hiddenUses = new HashSet<SymbolKey>();
        var documents = workspace.GetAllDocumentUris()
            .Select(uri => (Uri: uri, Module: workspace.GetDocumentModule(uri)))
            .Where(document => document.Module is not null)
            .ToList();
        var modules = documents.Select(document => document.Module!).ToList();
        var unanalysed = new Lazy<IReadOnlyList<BoundModule>>(() => HirBinder.Bind(modules));
        var boundByIndex = new BoundModule[documents.Count];
        var boundModules = new Dictionary<string, BoundModule>(documents.Count, StringComparer.Ordinal);

        for (var index = 0; index < documents.Count; index++)
        {
            var document = documents[index];
            var hir = workspace.ReadHir(document.Uri, static bound => bound) is { } analysed
                      && ReferenceEquals(analysed.Syntax, document.Module)
                ? analysed
                : unanalysed.Value[index];
            boundByIndex[index] = hir;
            boundModules.TryAdd(hir.Name, hir);
        }

        var perDocInputs = new (string Uri, SymbolTable? Table, IReadOnlyList<Token> Tokens, BoundModule Hir,
            DecisionIndex Decisions, string? Project, SymbolKey SelfModule, Dictionary<string, SymbolKey>? ImportModules)[documents.Count];
        for (var index = 0; index < documents.Count; index++)
        {
            var document = documents[index];
            var table = workspace.GetSymbolTable(document.Uri);
            if (table is null)
                continue;
            var tokens = workspace.GetTokens(document.Uri);
            var hir = boundByIndex[index];
            var (decisions, project) = workspace.DecisionsFor(document.Uri);
            var selfModule = workspace.ModuleSymbol(document.Uri);
            Dictionary<string, SymbolKey>? importModules = null;
            if (!hir.Imports.IsEmpty)
            {
                importModules = new Dictionary<string, SymbolKey>(hir.Imports.Length, StringComparer.Ordinal);
                foreach (var import in hir.Imports)
                    if (!importModules.ContainsKey(import.Module))
                        importModules[import.Module] = workspace.ModuleSymbol(document.Uri, import.Module);
            }
            perDocInputs[index] = (document.Uri, table, tokens, hir, decisions, project, selfModule, importModules);
        }

        if (documents.Count >= 8)
        {
            var slotDefs = new List<SymbolDefinition>?[documents.Count];
            var slotRefs = new List<SymbolReference>?[documents.Count];
            var slotScopes = new List<TransitionParameterScope>?[documents.Count];
            var slotLinks = new List<(SymbolKey, SymbolKey)>?[documents.Count];
            var slotHidden = new HashSet<SymbolKey>?[documents.Count];

            System.Threading.Tasks.Parallel.For(0, documents.Count, index =>
            {
                var doc = perDocInputs[index];
                if (doc.Table is null)
                    return;
                var localDefs = new List<SymbolDefinition>();
                var localRefs = new List<SymbolReference>();
                var localScopes = new List<TransitionParameterScope>();
                var localLinks = new List<(SymbolKey, SymbolKey)>();
                var subjectUnions = ForeignVariantPatternAnalyzer.SubjectUnions(doc.Hir, doc.Table);
                var walker = new DocumentSymbolWalker(
                    doc.SelfModule, doc.ImportModules, doc.Uri, doc.Table, doc.Tokens, doc.Hir,
                    subject => subjectUnions.TryGetValue(subject.Syntax, out var union) ? union : null,
                    boundModules);
                walker.Walk(localDefs, localRefs, localScopes, localLinks);
                if (doc.Decisions != DecisionIndex.Empty && DecisionIndex.MayHaveDecisions(doc.Hir.Syntax))
                {
                    var localHidden = new HashSet<SymbolKey>();
                    AddDecisions(doc.Uri, doc.Hir.Syntax, doc.Decisions, doc.Project, localDefs, localRefs, localHidden);
                    if (localHidden.Count > 0)
                        slotHidden[index] = localHidden;
                }
                slotDefs[index] = localDefs;
                slotRefs[index] = localRefs;
                slotScopes[index] = localScopes;
                slotLinks[index] = localLinks;
            });

            for (var index = 0; index < documents.Count; index++)
            {
                if (slotDefs[index] is { } d) definitions.AddRange(d);
                if (slotRefs[index] is { } r) references.AddRange(r);
                if (slotScopes[index] is { } s) parameterScopes.AddRange(s);
                if (slotLinks[index] is { } l) linkedFields.AddRange(l);
                if (slotHidden[index] is { } h) hiddenUses.UnionWith(h);
            }
        }
        else
        {
            for (var index = 0; index < documents.Count; index++)
            {
                var doc = perDocInputs[index];
                if (doc.Table is null)
                    continue;
                var subjectUnions = ForeignVariantPatternAnalyzer.SubjectUnions(doc.Hir, doc.Table);
                var walker = new DocumentSymbolWalker(
                    doc.SelfModule, doc.ImportModules, doc.Uri, doc.Table, doc.Tokens, doc.Hir,
                    subject => subjectUnions.TryGetValue(subject.Syntax, out var union) ? union : null,
                    boundModules);
                walker.Walk(definitions, references, parameterScopes, linkedFields);
                if (doc.Decisions != DecisionIndex.Empty && DecisionIndex.MayHaveDecisions(doc.Hir.Syntax))
                    AddDecisions(doc.Uri, doc.Hir.Syntax, doc.Decisions, doc.Project, definitions, references, hiddenUses);
            }
        }

        return new SymbolGraph(definitions, references, parameterScopes, linkedFields, hiddenUses);
    }

    private static void AddDecisions(string uri, ParsedModule module, DecisionIndex index, string? project,
        List<SymbolDefinition> definitions, List<SymbolReference> references, HashSet<SymbolKey> hiddenUses)
    {
        foreach (var node in module.SyntaxTree.Root.DescendantNodes())
        {
            if (node.Kind != SyntaxKind.DecisionMarker || index.Resolve(node) is not { Definition: not null } decision)
                continue;
            var key = new SymbolKey(SymbolKind.Decision, decision.Module, "", decision.Marker.Name!) { Project = project };
            var citation = node.Parent?.Kind == SyntaxKind.DecisionField;
            var hidden = decision.Restricted || citation &&
                (node.FirstAncestor(SyntaxKind.DecisionDefinition)?.ChildNode(SyntaxKind.DecisionMarker) is not { } owner ||
                 index.Resolve(owner) is not { Restricted: false });
            if (hidden)
                hiddenUses.Add(key);

            if (node.ChildToken(TokenKind.Dot) is not null)
            {
                // A folder prefix belongs to the path. Only the name in the module header changes on rename.
                var declared = ModuleSyntax.Of(decision.Marker.Node.Tree)!.Name!;
                var qualifier = SymbolKey.ForModule(decision.Module, declared, project);
                var skip = qualifier.Module.Count(c => c == '.');
                var first = node.ChildTokens().Skip(1 + 2 * skip).First();
                var last = node.ChildTokens(TokenKind.Dot).Last().PreviousToken()!;
                if (hidden || first.Location.Line != last.Location.Line)
                    hiddenUses.Add(qualifier);
                else
                    references.Add(new SymbolReference(qualifier, new SymbolSpan(uri, first.Location.Line,
                        first.Location.Column, last.Span.End - first.Span.Start), UsageKind.DecisionQualifier));
            }
            if (hidden)
                continue;
            var token = node.LastToken()!;
            var span = new SymbolSpan(uri, token.Location.Line, token.Location.Column, token.Span.Length);
            if (node.Parent?.Kind == SyntaxKind.DecisionDefinition)
                definitions.Add(new SymbolDefinition(key, span));
            else
                references.Add(new SymbolReference(key, span, citation ? UsageKind.DecisionCitation : UsageKind.DecisionTarget)
                {
                    QualifiedDecision = node.ChildToken(TokenKind.Dot) is not null,
                });
        }
    }

    public SymbolDefinition? GetDefinition(SymbolKey key) =>
        _definitions.TryGetValue(key, out var def) ? def : null;

    public bool HasAmbiguousDefinitions(SymbolKey key) => _ambiguousKeys.Contains(key);

    /// <summary>Whether a declaration of <paramref name="key"/> has its name there; an ambiguous key has more than
    /// one.</summary>
    public bool IsDeclaredAt(SymbolKey key, string uri, int line, int column) => _declared.Contains((key, uri, line, column));

    /// <summary>For a transition parameter: the names its transition already uses, and whether a read of it in a
    /// decorating block's clauses is also a read of a parameter of another overload. Null for any other symbol.</summary>
    internal (IReadOnlySet<string> Names, bool Shared)? TransitionParameterScope(SymbolKey key) =>
        _parameterScopes.TryGetValue(key, out var scope) ? (scope.Names, scope.Shared) : null;

    /// <summary>The symbols that must keep one name with <paramref name="key"/>, itself first: a trait field and each
    /// field that supplies it by name.</summary>
    internal IReadOnlyList<SymbolKey> NamedTogether(SymbolKey key)
    {
        var found = new List<SymbolKey> { key };
        for (var i = 0; i < found.Count; i++)
            found.AddRange(_linkedFields[found[i]].Where(linked => !found.Contains(linked)).Distinct().ToList());
        return found;
    }

    public IReadOnlyList<SymbolReference> GetReferences(SymbolKey key) =>
        _references.TryGetValue(key, out var refs) ? refs : [];

    public SymbolKey? FindSymbolAt(string uri, int line, int column) =>
        FindOccurrenceAt(uri, line, column)?.Key;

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

    public IEnumerable<SymbolDefinition> AllDefinitions => _definitions.Values;

    public IEnumerable<SymbolReference> AllReferences => _references.Values.SelectMany(r => r);
}

/// <summary>The names a transition uses where <paramref name="Parameter"/> is in scope: its parameters, the fields and
/// capabilities it sees, and each name it binds or reads. <paramref name="Shared"/> holds when a decorating block reads
/// the parameter in a clause that decorates more than one overload.</summary>
internal sealed record TransitionParameterScope(SymbolKey Parameter, IReadOnlyCollection<string> Names, bool Shared);

internal sealed class DocumentSymbolWalker
{
    private readonly string _uri;
    private readonly SymbolTable _table;
    private readonly IReadOnlyList<Token> _tokens;
    private readonly ModuleAnalysis _analysis;
    private readonly Func<BoundExpr, VariantDomain?> _subjectUnionOf;
    private readonly IReadOnlyDictionary<string, BoundModule> _boundModules;

    private List<SymbolDefinition> _definitions = null!;
    private List<SymbolReference> _references = null!;
    private List<TransitionParameterScope> _parameterScopes = null!;
    private List<(SymbolKey, SymbolKey)> _linkedFields = null!;

    // While a transition is walked: the key of each of its parameters, by name. A parameter a decorating block takes
    // over from a union is the union's, and one clause can decorate several overloads, so a name can have several keys.
    private Dictionary<string, IReadOnlyList<SymbolKey>>? _transitionParameters;

    // Context flags for usage-kind classification
    private bool _inVerify;
    private bool _inWith;

    // The declaration whose fields the walked check or transition reads by bare name.
    private string? _fieldHost;
    private bool _inPattern;

    private readonly Dictionary<string, BoundType?> _locals = new();
    private string _containerFunction = "";

    private string? _predicateSubjectType;
    private SubjectMemberBindings? _predicateSubjectBindings;

    // The typed IR of the module; every declaration, expression, pattern and resolution comes from it.
    private readonly BoundModule _hir;

    private readonly SymbolKey _selfModule;
    private readonly Dictionary<string, SymbolKey>? _importModules;

    public DocumentSymbolWalker(
        SymbolKey selfModule,
        Dictionary<string, SymbolKey>? importModules,
        string uri,
        SymbolTable table,
        IReadOnlyList<Token> tokens,
        BoundModule hir,
        Func<BoundExpr, VariantDomain?> subjectUnionOf,
        IReadOnlyDictionary<string, BoundModule> boundModules)
    {
        _selfModule = selfModule;
        _importModules = importModules;
        _hir = hir;
        _uri = uri;
        _table = table;
        _tokens = tokens;
        _analysis = hir.Analysis;
        _subjectUnionOf = subjectUnionOf;
        _boundModules = boundModules;
    }

    private SymbolKey ModuleSymbol(string? import = null) =>
        import is null
            ? _selfModule
            : _importModules is not null && _importModules.TryGetValue(import, out var key)
                ? key
                : new SymbolKey(SymbolKind.Module, "", "", import);

    public void Walk(
        List<SymbolDefinition> definitions, List<SymbolReference> references, List<TransitionParameterScope> parameterScopes,
        List<(SymbolKey, SymbolKey)> linkedFields)
    {
        _linkedFields = linkedFields;
        _definitions = definitions;
        _references = references;
        _parameterScopes = parameterScopes;

        WalkModuleDeclaration();
        WalkImports();

        foreach (var decl in _hir.Declarations)
            WalkTopLevel(decl);
        foreach (var (tag, _) in _hir.TagApplications())
            WalkTag(tag);
    }

    private void WalkModuleDeclaration()
    {
        var span = FindNameSpan(_hir.Syntax.Location, _hir.Name);
        if (span is not null)
            _definitions.Add(new SymbolDefinition(ModuleSymbol(), span));
    }

    private void WalkImports()
    {
        foreach (var import in _hir.Imports)
        {
            // The module path references the imported module
            var importedModule = ModuleSymbol(import.Module);
            var moduleSpan = importedModule.Module.Length == 0 ? FindNameSpan(import.Location, import.Module)
                : FindDottedNameSpan(import.Location, import.Module, importedModule.Module.Count(c => c == '.'));
            if (moduleSpan is not null)
                _references.Add(new SymbolReference(importedModule, moduleSpan, UsageKind.Import));

            // Selective-import names reference the imported types/functions. A segment of the module path can spell one too.
            var searchFrom = import.Syntax.ChildNode(SyntaxKind.ImportList)?.Location ?? import.Location;
            foreach (var name in import.Types)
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

    private void WalkTopLevel(BoundDecl decl)
    {
        switch (decl)
        {
            case BoundTypeAliasDecl alias: WalkTypeAlias(alias); break;
            case BoundRecordDecl record: WalkRecord(record); break;
            case BoundUnionDecl union:
                WalkUnion(union, union.Name, union.Variants);
                // A type case (#1241, D8) names the type it holds in the head.
                foreach (var typeCase in union.TypeCases)
                    WalkTypeRef(typeCase);
                if (union.Transitions is not null)
                    WalkTransitions(union.Transitions, union.Name, []);
                break;
            case BoundEnumDecl en: WalkEnum(en); break;
            case BoundErrorDecl error: WalkUnion(error, error.Name, error.Variants); break;
            case BoundTraitDecl trait: WalkTrait(trait); break;
            case BoundFunctionDecl function: WalkFunction(function); break;
            case BoundTagDecl tag: WalkTagDecl(tag); break;
            case BoundConstDecl constant:
                AddDefinition(SymbolKind.Function, "", constant.Name, constant, constant.Location);
                WalkTypeRef(constant.Type);
                WalkExpr(constant.Value);
                break;
        }
    }

    private void WalkTypeAlias(BoundTypeAliasDecl alias)
    {
        AddDefinition(SymbolKind.Type, "", alias.Name, alias, alias.Location);
        WalkTypeRef(alias.Base);

        // `value` is the implicit subject of type alias checks
        WithLocals(alias.Name, new Dictionary<string, BoundType?> { ["value"] = alias.Base.Type }, () =>
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in alias.Checks)
            {
                if (InlineRejectionName(check) is { } name)
                {
                    WalkExpr(check.Condition);
                    if (declared.Add(name))
                        AddDefinition(SymbolKind.Variant, alias.Name, name, check, check.Rejects.Location);
                    else
                        AddRefAt(new SymbolKey(SymbolKind.Variant, _hir.Name, alias.Name, name),
                            check.Rejects.Location, name, Effective(UsageKind.ValuePosition));
                    continue;
                }
                WalkCheck(check);
            }
        });
        var previousSubjectType = _predicateSubjectTypeRef;
        _predicateSubjectTypeRef = alias.Base;
        foreach (var verify in alias.Verify)
            WalkVerify(verify, alias.Base.Head);
        _predicateSubjectTypeRef = previousSubjectType;
    }

    private void WalkRecord(BoundRecordDecl record)
    {
        var name = record.Name;
        AddDefinition(SymbolKind.Type, "", name, record, record.Location);

        if (record is BoundEntityDecl { IdentityFields: { } identity } && FindNameSpan(record.Location, name) is { } nameSpan)
        {
            var from = new SourceLocation(nameSpan.Line, nameSpan.Column + nameSpan.Length);
            foreach (var field in identity)
                from = WalkFieldPath([field], name, from, UsageKind.ValuePosition);
        }

        foreach (var traitImpl in record.Traits)
            WalkTypeRef(traitImpl);
        LinkTraitFields(record);

        foreach (var field in record.Fields)
        {
            AddDefinition(SymbolKind.Field, name, field.Name, field, field.Location);
            WalkTypeRef(field.Type);
            if (field.Default is not null)
                WalkExpr(field.Default);
        }

        var outerHost = _fieldHost;
        _fieldHost = name;
        WithLocals(name, FieldsAsLocals(record.Fields), () =>
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in record.Checks)
            {
                if (InlineRejectionName(check) is { } rejection)
                {
                    WalkExpr(check.Condition);
                    if (declared.Add(rejection))
                        AddDefinition(SymbolKind.Variant, name, rejection, check, check.Rejects.Location);
                    else
                        AddRefAt(new SymbolKey(SymbolKind.Variant, _hir.Name, name, rejection),
                            check.Rejects.Location, rejection, Effective(UsageKind.ValuePosition));
                    continue;
                }
                WalkCheck(check);
            }
        });
        _fieldHost = outerHost;

        if (record.Transitions is not null)
            WalkTransitions(record.Transitions, name, record.Fields);

        foreach (var example in record.Examples)
        {
            AddDefinition(SymbolKind.Example, name, example.Name, example, example.Location);
            if (example.Type is { } exampleType)
                WalkTypeRef(exampleType);
            WalkFieldAssignments(example.Fields, name, example.Location, UsageKind.ValuePosition);
        }

        foreach (var implement in record.Implementations)
        {
            // implement TraitName { TraitField = Own.Field.Path }
            var traitSpan = FindNameSpan(implement.Location, implement.Trait);
            var traitKey = ResolveTypeKey(implement.Trait);
            if (traitSpan is not null && traitKey is not null)
                _references.Add(new SymbolReference(traitKey, traitSpan, UsageKind.TypePosition));

            var searchFrom = traitSpan is not null
                ? new SourceLocation(traitSpan.Line, traitSpan.Column + traitSpan.Length)
                : implement.Location;
            foreach (var (traitField, sourcePath) in implement.Mappings)
            {
                // Trait-side field
                var traitFieldKey = FieldKeyOf(implement.Trait, traitField);
                var traitFieldSpan = FindNameSpan(searchFrom, traitField);
                if (traitFieldSpan is not null)
                {
                    if (traitFieldKey is not null)
                        _references.Add(new SymbolReference(traitFieldKey, traitFieldSpan, UsageKind.ValuePosition));
                    searchFrom = new SourceLocation(traitFieldSpan.Line, traitFieldSpan.Column + traitFieldSpan.Length);
                }

                // Own-side field path
                searchFrom = WalkFieldPath(sourcePath, name, searchFrom, UsageKind.ValuePosition);
            }
        }
    }

    /// <summary>Links each trait field that <paramref name="record"/> supplies by a field of the same name.</summary>
    private void LinkTraitFields(BoundRecordDecl record)
    {
        foreach (var trait in record.Traits)
            foreach (var field in record.Fields)
                if (FieldKeyOf(trait.Head, field.Name) is { } traitField
                    && !record.Implementations.Any(i => i.Trait == trait.Head && i.Mappings.Any(m => m.TraitField == field.Name)))
                    _linkedFields.Add((traitField, new SymbolKey(SymbolKind.Field, _hir.Name, record.Name, field.Name)));
    }

    private void WalkUnion(BoundDecl decl, string name, ImmutableArray<BoundVariant> variants)
    {
        AddDefinition(SymbolKind.Type, "", name, decl, decl.Location);

        foreach (var variant in variants)
        {
            AddDefinition(SymbolKind.Variant, name, variant.Name, variant, variant.Location);
            foreach (var field in variant.Fields)
            {
                AddDefinition(SymbolKind.Field, variant.Name, field.Name, field, field.Location);
                WalkTypeRef(field.Type);
            }
        }
    }

    private void WalkEnum(BoundEnumDecl en)
    {
        AddDefinition(SymbolKind.Type, "", en.Name, en, en.Location);
        foreach (var member in en.Members)
            AddDefinition(SymbolKind.Variant, en.Name, member.Name, member, member.Location);
    }

    private void WalkTrait(BoundTraitDecl trait)
    {
        AddDefinition(SymbolKind.Type, "", trait.Name, trait, trait.Location);
        foreach (var field in trait.Fields)
        {
            AddDefinition(SymbolKind.Field, trait.Name, field.Name, field, field.Location);
            WalkTypeRef(field.Type);
        }
    }

    private void WalkTagDecl(BoundTagDecl tag)
    {
        AddDefinition(SymbolKind.Tag, "", tag.Name, tag, tag.Location);
        foreach (var destination in new TagDeclarationSyntax(tag.Syntax).Destinations)
            if (ResolveTypeKey(destination.Value) is { } key && FindNameSpan(destination.Location, destination.Value) is { } span)
                _references.Add(new SymbolReference(key, span, UsageKind.TagUse));
        foreach (var field in tag.Fields)
        {
            AddDefinition(SymbolKind.Field, tag.Name, field.Name, field, field.Location);
            WalkTypeRef(field.Type);
        }
    }

    private void WalkFunction(BoundFunctionDecl function)
    {
        AddDefinition(SymbolKind.Function, "", function.Name, function, function.Location);

        var locals = new Dictionary<string, BoundType?>();
        foreach (var param in function.Parameters)
        {
            AddDefinition(SymbolKind.Local, function.Name, param.Name, param, param.Location);
            locals[param.Name] = param.Type.Type;
            WalkTypeRef(param.Type);
        }

        WalkTypeRef(function.ReturnType);
        foreach (var channel in function.Rejects)
            WalkRejectsChannel(channel);

        WalkFulfills(function.Fulfills, function.Location);

        WithLocals(function.Name, locals, () =>
        {
            var channels = function.ChannelsIn(_analysis.RejectionDomains);
            foreach (var check in function.Checks)
            {
                WalkExpr(check.Condition);
                WalkRejectionHead(check.Rejects, channels, isCheck: true);
            }

            var subjectType = function.SuccessType;
            var previousSubjectType = _predicateSubjectTypeRef;
            _predicateSubjectTypeRef = subjectType;
            foreach (var verify in function.Verify)
                WalkVerify(verify, subjectType.Head, channels);

            foreach (var forall in function.Forall)
            {
                foreach (var binding in forall.Bindings)
                {
                    if (!function.Parameters.Any(param => param.Name == binding.Name)) continue;
                    var key = new SymbolKey(
                        SymbolKind.Local, _hir.Name, function.Name, binding.Name);
                    var span = new SymbolSpan(
                        _uri, binding.Location.Line, binding.Location.Column,
                        RawSpanLengthAt(binding.Location, binding.Name));
                    _references.Add(new SymbolReference(key, span, UsageKind.InVerify));
                }
                WithClaimNames($"{function.Name}.{forall.Name}",
                    forall.Bindings.Where(binding => !function.Parameters.Any(param => param.Name == binding.Name)), () =>
                    WalkForall(forall.Bindings, forall.Where, forall.Rows, forall.Fulfills,
                        forall.Location, subjectType.Head,
                        binding => ForallTypeOf(binding)));
            }
            _predicateSubjectTypeRef = previousSubjectType;

            if (function.Body is not null)
                WalkBlock(function.Body);
        });
    }

    private void WalkTransitions(BoundTransitions transitions, string entityName, ImmutableArray<BoundField> fields)
    {
        var unionTypeName = entityName;
        if (transitions.TargetField is { } targetField)
        {
            // transitions on <TargetField>
            var targetFieldKey = new SymbolKey(SymbolKind.Field, _hir.Name, entityName, targetField);
            var targetFieldSpan = FindNameSpan(transitions.Location, targetField);
            if (targetFieldSpan is not null)
                _references.Add(new SymbolReference(targetFieldKey, targetFieldSpan, UsageKind.ValuePosition));
            unionTypeName = fields.FirstOrDefault(f => f.Name == targetField)?.Type.Head;
        }

        if (transitions.InitState is { } init && transitions.InitLocation is { } initLocation)
            WalkVariantNames([init], unionTypeName, initLocation);

        if (transitions.InitRecord is { } seed)
            WithLocals(entityName, [], () =>
                WalkFieldAssignments(seed, entityName, transitions.InitSite, UsageKind.ValuePosition));

        var entityLocals = FieldsAsLocals(fields);
        var outerHost = _fieldHost;
        _fieldHost = fields.Length > 0 ? entityName : null;

        foreach (var entry in transitions.Entries)
        {
            var locals = new Dictionary<string, BoundType?>(entityLocals);
            var parameters = new Dictionary<string, IReadOnlyList<SymbolKey>>(StringComparer.Ordinal);
            // A union arrow a decorating block took over reads the parameters of the overload it comes from.
            Func<BoundTransitionArrow, Dictionary<string, IReadOnlyList<SymbolKey>>?> inheritedParameters = _ => null;
            if (entry.Clauses is not null)
            {
                var foundLent = false;
                foreach (var lent in transitions.Lent.Where(l => l.Name == entry.Name))
                {
                    foundLent = true;
                    foreach (var param in lent.Parameters)
                        if (param.Own is null)
                            locals.TryAdd(param.Name, param.Type);
                }
                var decorated = unionTypeName is null ? null : _table.ResolveType(unionTypeName);
                if (BoundDeclOf(decorated) is BoundUnionDecl { Transitions: { } unionTransitions })
                {
                    var declaredEntries = unionTransitions.Entries.Where(e => e.Name == entry.Name && !e.IsCreation).ToList();
                    foreach (var declared in declaredEntries)
                        foreach (var param in declared.Parameters)
                        {
                            if (!foundLent)
                                locals.TryAdd(param.Name, param.Type.Type);
                            parameters.TryAdd(param.Name, [.. declaredEntries
                                .Where(e => e.Parameters.Any(p => p.Name == param.Name))
                                .Select(e => LentKey(e, param.Name))]);
                        }
                    inheritedParameters = arrow => declaredEntries
                        .FirstOrDefault(e => e.Arrows.Any(a => a.Location == arrow.Location)) is { } origin
                        ? origin.Parameters.ToDictionary(
                            p => p.Name, p => (IReadOnlyList<SymbolKey>)[LentKey(origin, p.Name)], StringComparer.Ordinal)
                        : null;
                    SymbolKey LentKey(BoundTransitionEntry declared, string name) => new(SymbolKind.Local, decorated!.ModuleName,
                        TransitionContainer(decorated.Name, unionTransitions.Entries, declared), name);
                }
            }
            var container = TransitionContainer(entityName, transitions.Entries, entry);
            foreach (var param in entry.Parameters)
            {
                locals[param.Name] = param.Type.Type;
                WalkTypeRef(param.Type);
                AddDefinition(SymbolKind.Local, container, param.Name, param, param.Location);
                parameters[param.Name] = [new SymbolKey(SymbolKind.Local, _hir.Name, container, param.Name)];
            }

            var used = new HashSet<string>(locals.Keys, StringComparer.Ordinal);
            used.UnionWith(transitions.CapabilitiesInForce.IsDefaultOrEmpty ? transitions.Capabilities : transitions.CapabilitiesInForce);
            used.UnionWith(NamesIn(entry));
            var readHere = ParametersReadIn(entry);
            foreach (var (name, keys) in parameters)
                foreach (var key in keys)
                    _parameterScopes.Add(new TransitionParameterScope(key, used, keys.Count > 1 && readHere.Contains(name)));

            var outerParameters = _transitionParameters;
            _transitionParameters = parameters;
            WithLocals(entityName, locals, () =>
            {
                if (entry.Clauses is { } clauses)
                {
                    foreach (var value in clauses.Events) WalkExpr(value);
                    foreach (var check in clauses.Checks)
                        WalkCheck(check);
                    var wasInClauseWith = _inWith;
                    _inWith = true;
                    WalkFieldAssignments(clauses.Updates, entityName, clauses.Location, UsageKind.InWith);
                    _inWith = wasInClauseWith;
                    WalkFulfills(clauses.Fulfills, clauses.Location);
                }

                foreach (var arrow in entry.Arrows)
                {
                    var walking = _transitionParameters;
                    if (arrow.Inherited)
                        _transitionParameters = inheritedParameters(arrow) ?? walking;
                    WalkArrowWithSources(arrow, entityName, unionTypeName);
                    _transitionParameters = walking;
                }

                if (entry.OtherwiseRejects is { } otherwise)
                    WalkExpr(otherwise);
            });
            _transitionParameters = outerParameters;
        }

        foreach (var group in transitions.Handles)
        {
            WalkTypeRef(group.Union);
            foreach (var fact in group.Facts)
            {
                var typeCase = TypeCaseOf(group.Union.Head, fact.Name);
                var variantKey = VariantKeyOf(group.Union.Head, fact.Name)
                    ?? (typeCase is null ? null : ResolveTypeKey(typeCase.Head));
                var variantSpan = FindNameSpan(fact.Location, fact.Name);
                if (variantKey is not null && variantSpan is not null)
                    _references.Add(new SymbolReference(variantKey, variantSpan,
                        typeCase is null ? UsageKind.InPattern : UsageKind.TypePosition));

                var locals = new Dictionary<string, BoundType?>(entityLocals);
                if (fact.Binding is { } binding)
                {
                    AddDefinition(SymbolKind.Local, entityName, binding, fact, fact.Location);
                    var union = group.Union.Type;
                    locals[binding] = union is null
                        ? null
                        : _analysis.CaseTypeOf(union, fact.Name, _injectionScope ??= _analysis.VariantInjectionScope()) ?? union;
                }
                else if (fact.HeadPattern is { } head && head.Binders.Length > 0)
                {
                    var union = group.Union.Type;
                    WithLocals(entityName, [], () =>
                    {
                        foreach (var (name, type) in CollectPatternLocals(head, union))
                            locals[name] = type;
                    });
                }

                if (fact.HeadPattern is { } written)
                    WalkTransitionPattern(written, group.Union.Head);

                WithLocals(entityName, locals, () =>
                {
                    foreach (var arrow in fact.Arrows)
                        WalkArrowWithSources(arrow, entityName, unionTypeName);
                });
            }
        }
        _fieldHost = outerHost;

        foreach (var claim in transitions.Never)
        {
            WalkVariantNames(claim.Sources, unionTypeName, claim.Location);
            WalkVariantNames([claim.Target], unionTypeName, claim.Location);
        }

        WithLocals(entityName, entityLocals, () =>
        {
            foreach (var verify in transitions.Verify)
                WalkVerify(verify, entityName);
        });

        foreach (var forall in transitions.Forall)
        {
            WithLocals(entityName, [], () => WithClaimNames($"{entityName}.{forall.Name}", forall.Bindings, () =>
                WalkForall(forall.Bindings, forall.Where, forall.Rows, forall.Fulfills,
                    forall.Location, entityName,
                    binding => ForallTypeOf(binding))));
        }
    }

    /// <summary>The container of the parameters of <paramref name="entry"/>, a transition of <paramref name="owner"/>:
    /// the owner and the transition's name, and the overload's place among <paramref name="entries"/> when the name
    /// has several.</summary>
    private static string TransitionContainer(string owner, ImmutableArray<BoundTransitionEntry> entries, BoundTransitionEntry entry)
    {
        var overloads = entries.Where(e => e.Name == entry.Name).ToList();
        return overloads.Count == 1
            ? $"{owner}.{entry.Name}"
            : $"{owner}.{entry.Name}#{overloads.FindIndex(e => ReferenceEquals(e, entry)) + 1}";
    }

    /// <summary>Each name <paramref name="entry"/> binds or reads.</summary>
    private static IEnumerable<string> NamesIn(BoundTransitionEntry entry) =>
        HirWalk.DescendantsAndSelf(entry).SelectMany(node => node switch
        {
            BoundReference reference => [reference.Name],
            BoundPath { Parts.Length: > 0 } path => [path.Parts[0]],
            BoundPattern pattern => pattern.Binders.Select(binder => binder.Name),
            BoundLambda lambda => lambda.Parameters.Select(parameter => parameter.Name),
            _ => [],
        });

    /// <summary>The parameters <paramref name="entry"/> reads outside the arrows it takes over from a union.</summary>
    private static HashSet<string> ParametersReadIn(BoundTransitionEntry entry) =>
        new(new BoundNode?[] { entry.HeadPattern, entry.Clauses, entry.OtherwiseRejects }
            .Concat(entry.Arrows.Where(arrow => !arrow.Inherited))
            .OfType<BoundNode>()
            .SelectMany(HirWalk.DescendantsAndSelf)
            .Select(node => node switch
            {
                BoundParameterReference reference => reference.Name,
                BoundPath { Head: BoundParameterSymbol head } => head.Name,
                _ => null,
            })
            .OfType<string>(), StringComparer.Ordinal);

    /// <summary>The keys of a read of the local <paramref name="name"/>: the parameter of the transition being walked
    /// when the binder resolves the read to a parameter, else the local of the container.</summary>
    private IReadOnlyList<SymbolKey> LocalKeys(string name, bool readsParameter) =>
        readsParameter && _transitionParameters is not null && _transitionParameters.TryGetValue(name, out var keys)
            ? keys
            : [LocalKey(name)];

    /// <summary>The key of the local <paramref name="name"/>: the claim's when the claim being walked binds the name,
    /// else the container's.</summary>
    private SymbolKey LocalKey(string name) =>
        new(SymbolKind.Local, _hir.Name, _claimNames.Contains(name) ? _claimContainer : _containerFunction, name);

    /// <summary>Defines <paramref name="bindings"/>, the names that only the claim <paramref name="container"/> binds,
    /// and runs <paramref name="walk"/> with them. Two claims of one function can bind one name.</summary>
    private void WithClaimNames(string container, IEnumerable<BoundForallBinding> bindings, Action walk)
    {
        _claimContainer = container;
        foreach (var binding in bindings)
        {
            AddDefinition(SymbolKind.Local, container, binding.Name, binding, binding.Location);
            _claimNames.Add(binding.Name);
        }
        walk();
        _claimNames.Clear();
    }

    private readonly HashSet<string> _claimNames = new(StringComparer.Ordinal);
    private string _claimContainer = "";

    private void WalkArrowWithSources(BoundTransitionArrow arrow, string entityName, string? unionTypeName)
    {
        if (arrow.SourcePatterns.IsEmpty || !arrow.SourcePatterns.Any(source => source.Binders.Length > 0))
        {
            WalkArrow(arrow, entityName, unionTypeName);
            return;
        }
        var state = unionTypeName is null ? null : _analysis.BindTypeNamed(unionTypeName, arrow.Location);
        var locals = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
        WithLocals(entityName, [], () =>
        {
            foreach (var source in arrow.SourcePatterns.Where(source => source.Binders.Length > 0))
                foreach (var (name, type) in CollectPatternLocals(source, state))
                    locals.TryAdd(name, type);
        });
        WithLocals(entityName, locals, () => WalkArrow(arrow, entityName, unionTypeName));
    }

    private void WalkArrow(BoundTransitionArrow arrow, string entityName, string? unionTypeName)
    {
        WalkVariantNames(arrow.Sources, unionTypeName, arrow.Location);
        foreach (var source in arrow.SourcePatterns)
            WalkTransitionPattern(source, unionTypeName);

        if (arrow.Target is { } rawTarget)
        {
            var target = HirBinder.Unwrap(rawTarget);
            if (target is BoundReference { WrittenName: { } readName } && ValueNameCase.IsValueName(readName))
            {
                WalkExpr(rawTarget);
            }
            else if (ComputesItsValue(target, unionTypeName))
            {
                WalkExpr(rawTarget);
            }
            else
            {
                WalkTargetState(target, unionTypeName);
            }
        }

        if (arrow.Guard is { } guard)
            WalkExpr(guard);

        foreach (var value in arrow.Events) WalkExpr(value);
        foreach (var check in arrow.Checks)
            WalkCheck(check);

        var wasInWith = _inWith;
        _inWith = true;
        WalkFieldAssignments(arrow.Updates, entityName, arrow.Location, UsageKind.InWith);
        _inWith = wasInWith;

        WalkFulfills(arrow.Fulfills, arrow.Location);
    }

    private void WalkTargetState(BoundExpr target, string? unionTypeName)
    {
        Func<string, SymbolKey?> variantOf = name => unionTypeName is null ? null : VariantKeyOf(unionTypeName, name);
        switch (target)
        {
            case BoundCall call:
            {
                var wasInPattern = _inPattern;
                _inPattern = true;
                switch (HirBinder.Unwrap(call.Callee))
                {
                    case BoundReference { WrittenName: { } targetName } id when targetName != "_" && !HirNames.IsValueName(targetName):
                        if (variantOf(targetName) is { } ctorKey)
                            AddRefAt(ctorKey, id.Location, targetName, UsageKind.InPattern);
                        break;
                    case BoundPath qualified:
                        WalkQualified(qualified, isCallTarget: true);
                        break;
                    case BoundMemberAccess member when member.WrittenPath is { Count: > 0 } parts:
                        WalkQualifiedParts(member, parts, isCallTarget: true);
                        break;
                }
                _inPattern = wasInPattern;
                foreach (var argument in call.Arguments)
                    WalkExpr(argument);
                break;
            }
            case BoundRecord construct:
            {
                var wasInPattern = _inPattern;
                _inPattern = true;
                WalkTargetRecordHeadAndFields(construct, variantOf);
                _inPattern = wasInPattern;
                foreach (var field in construct.Fields)
                    WalkExpr(field.Value);
                break;
            }
            case BoundReference { WrittenName: { } idName } id when idName != "_" && !HirNames.IsValueName(idName):
                if (variantOf(idName) is { } variantKey)
                    AddRefAt(variantKey, id.Location, idName, UsageKind.InPattern);
                break;
            case BoundPath qualified:
            {
                var wasInPattern = _inPattern;
                _inPattern = true;
                WalkQualified(qualified, isCallTarget: false);
                _inPattern = wasInPattern;
                break;
            }
            case BoundFieldReference { WrittenWithSelf: true, SelfObject: null } selfField:
            {
                var wasInPattern = _inPattern;
                _inPattern = true;
                WalkQualifiedParts(selfField, ["self", selfField.Name], isCallTarget: false);
                _inPattern = wasInPattern;
                break;
            }
        }
    }

    private void WalkTargetRecordHeadAndFields(BoundRecord construct, Func<string, SymbolKey?> variantOf)
    {
        var headName = construct.Written.Head;
        SymbolKey? variantKey = null;
        var variantName = "";
        BoundType? read;
        if (headName.Length > 0)
        {
            variantName = headName.Split('.')[^1];
            read = construct.Written.Type;
            variantKey = headName.Contains('.')
                ? read is null ? null : VariantKeyOf(read, variantName)
                : variantOf(variantName);
            if (variantKey is not null && FindLastNameSpan(construct.Written.Location, headName.Split('.')) is { } headSpan)
                _references.Add(new SymbolReference(variantKey, headSpan, UsageKind.InPattern));
            else if (variantKey is null && !headName.Contains('.')
                     && ResolveTypeKey(headName) is { } typeKey
                     && FindNameSpan(construct.Written.Location, headName) is { } typeSpan)
                _references.Add(new SymbolReference(typeKey, typeSpan, UsageKind.TypePosition));
        }
        else if (construct.Bare)
        {
            read = construct.Type;
        }
        else
        {
            return;
        }

        var searchFrom = construct.Written.Location;
        foreach (var field in construct.Fields)
        {
            if (field.Path.Length == 0)
                continue;
            var held = read;
            for (var i = 0; i < field.Path.Length; i++)
            {
                var segment = field.Path[i];
                var ofCase = i == 0 && variantKey is not null;
                var key = ofCase
                    ? new SymbolKey(SymbolKind.Field, variantKey!.Module, variantName, segment)
                    : held is not null ? FieldKeyOf(held, segment) : null;
                var from = i == 0 ? field.Location : searchFrom;
                if (FindNameSpan(from, segment) is { } span)
                {
                    searchFrom = new SourceLocation(span.Line, span.Column + span.Length);
                    if (key is not null)
                        _references.Add(new SymbolReference(key, span, UsageKind.InPattern));
                }
                held = held is null ? null
                    : ofCase ? CaseFieldType(held, variantName, segment)
                    : FieldTypeOf(held, segment);
            }
        }
    }

    private bool ComputesItsValue(BoundExpr target, string? unionTypeName) => target switch
    {
        BoundCall call when HirBinder.Unwrap(call.Callee) is BoundReference { WrittenName: { } headName } =>
            unionTypeName is not null && VariantKeyOf(unionTypeName, headName) is null,
        BoundCall { WrittenCallPath: { Count: > 0 } parts } =>
            unionTypeName is not null && VariantKeyOf(unionTypeName, parts[^1]) is null,
        BoundReference { WrittenName: not null } or BoundPath or BoundFieldReference { WrittenWithSelf: true, SelfObject: null } or BoundRecord => false,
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
            else if (TypeCaseOf(unionTypeName, name) is { } typeCase && ResolveTypeKey(typeCase.Head) is { } typeKey)
                _references.Add(new SymbolReference(typeKey, span, UsageKind.TypePosition));
        }
    }

    private void WalkTransitionPattern(BoundPattern pattern, string? unionTypeName)
    {
        var wasInPattern = _inPattern;
        _inPattern = true;
        switch (pattern)
        {
            case BoundAsPattern binding:
                WalkTransitionPattern(binding.Inner, unionTypeName);
                break;
            case BoundTypeCasePattern typeCase:
                WalkTypeRef(typeCase.CaseType);
                break;
            case BoundVariantPattern { Head: BoundErrorExpr head }:
                if (_hir.BindPattern(head.Syntax) is BoundTypeCasePattern typeCaseHead)
                    WalkTypeRef(typeCaseHead.CaseType);
                break;
            case BoundRecordPattern { Head: { Head: { Length: > 0 } name } recordHead } record when !name.Contains('.'):
                if (unionTypeName is not null && VariantKeyOf(unionTypeName, name) is { } variantKey)
                    WalkRecordPatternFields(record, variantKey, name,
                        _analysis.BindTypeNamed(unionTypeName, record.Location));
                else
                    WalkRecordPatternFields(record, null, name, _analysis.TypeNamedBy(recordHead));
                break;
        }
        _inPattern = wasInPattern;
    }

    private BoundTypeRef? _predicateSubjectTypeRef;

    private void WalkVerify(BoundVerify verify, string? subjectTypeName, ChannelSet? rejectionChannels = null)
    {
        WalkFulfills(verify.Fulfills, verify.Location);

        var wasInVerify = _inVerify;
        _inVerify = true;

        foreach (var assertion in verify.Rows)
            WalkAssertion(assertion, subjectTypeName, rejectionChannels);

        _inVerify = wasInVerify;
    }

    private void WalkForall(
        ImmutableArray<BoundForallBinding> bindings, BoundExpr? where,
        ImmutableArray<BoundVerifyRow> assertions, ImmutableArray<string> fulfills,
        SourceLocation location, string? subjectTypeName,
        Func<BoundForallBinding, ScopeType?>? inferredType = null)
    {
        WalkFulfills(fulfills, location);

        var locals = new Dictionary<string, BoundType?>();
        foreach (var binding in bindings)
        {
            locals[binding.Name] = inferredType?.Invoke(binding)?.Bind(_analysis);
            if (binding.WrittenType is { } writtenType)
                WalkTypeRef(writtenType);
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

    private void WalkAssertion(
        BoundVerifyRow assertion, string? subjectTypeName, ChannelSet? rejectionChannels = null)
    {
        if (assertion.ObservationIn(_hir) is { } query && assertion.WrittenSyntax?.QueryToken is { } token)
            AddRefAt(new SymbolKey(SymbolKind.Function, _hir.Name, "", query.Name), token.Location, query.Name, UsageKind.InVerify);
        if (assertion.SubjectExplicit && !string.IsNullOrEmpty(_containerFunction))
        {
            var key = new SymbolKey(SymbolKind.Function, _hir.Name, "", _containerFunction);
            var span = new SymbolSpan(_uri, assertion.Location.Line, assertion.Location.Column, "it".Length);
            _references.Add(new SymbolReference(key, span, UsageKind.SubjectKeyword));
        }

        foreach (var input in assertion.Inputs)
        {
            if (input.Slot is { Kind: BoundRowSlotKind.Parameter } parameter
                && HirBinder.Unwrap(input.Value) is BoundFieldInit { Path: [var label] } named
                && label == parameter.Name)
                AddRefAt(new SymbolKey(SymbolKind.Local, _hir.Name, _containerFunction, label),
                    named.Location, label, UsageKind.InVerify);
            WalkExpr(input.Value);
        }

        foreach (var participant in assertion.Participants)
            WalkExpr(participant);

        var expected = assertion.Expectation;
        if (expected.Equality is not null)
            WalkExpr(expected.Equality);
        if (expected.Law is not null)
            WalkExpr(expected.Law);
        if (expected.Rejects is { } head)
        {
            if (rejectionChannels is null)
                WalkExpr(head);
            else
                WalkRejectionHead(head, rejectionChannels, isCheck: false);
        }
        if (expected.Emits is { } emits)
        {
            foreach (var emit in emits)
                WalkExpr(emit);
        }
        if (expected.PatternItems is { } patternItems)
            WalkExpectationItems(patternItems, subjectTypeName, null, expected.Location);
        foreach (var payload in expected.ExpectedPayloads)
            WalkExpectationItems(payload.Items, null, payload.PayloadCase, payload.Location);
    }

    /// <summary>Walks the items of an <c>is { … }</c> list. The subject is the type <paramref name="subjectTypeName"/>
    /// or the case <paramref name="payloadCase"/> of an expected payload.</summary>
    private void WalkExpectationItems(
        ImmutableArray<BoundExpectationItem> items, string? subjectTypeName, BoundType? payloadCase, SourceLocation location)
    {
        // The items of one nested block share the names before it, so each such name is walked once per item.
        var walked = _references.Count;
        foreach (var item in items)
            if (item.Field is { } field)
            {
                WalkExpectationPath(item, field.Path, subjectTypeName, payloadCase);
                WalkExpr(field.Value);
            }
        var previousSubject = _predicateSubjectType;
        var previousBindings = _predicateSubjectBindings;
        _predicateSubjectType = subjectTypeName;
        foreach (var item in items)
            if (item.Predicate is not null)
            {
                var hasWrittenPath = item.BoundPath is { Length: > 0 };
                if (hasWrittenPath)
                    WalkExpectationPath(item, item.BoundPath!.Value, subjectTypeName, payloadCase);
                _predicateSubjectBindings = SyntaxView.Of(item.Predicate.Syntax) is { } predicateView
                    ? SubjectMemberBindings.Collect(
                        predicateView, PredicateMembers(subjectTypeName, location), _analysis,
                        node => _hir.SymbolOf(node) is BoundVariantSymbol)
                    : null;
                if (hasWrittenPath)
                    WalkBoundExpectationPredicate(item.Predicate);
                else
                    WalkExpr(item.Predicate);
            }
        var references = _references.Skip(walked).Distinct().ToList();
        _references.RemoveRange(walked, _references.Count - walked);
        _references.AddRange(references);
        _predicateSubjectType = previousSubject;
        _predicateSubjectBindings = previousBindings;
    }

    private BoundType? SubjectBoundType(string? typeName, SourceLocation location) =>
        typeName is null ? null
        : _predicateSubjectTypeRef is { Type: { } subjectType } && _predicateSubjectTypeRef.Head == typeName
            ? subjectType
            : TypeNamed(typeName, location);

    private void WalkExpectationPath(
        BoundExpectationItem item, IReadOnlyList<string> path, string? subjectTypeName, BoundType? payloadCase)
    {
        var subjectBound = payloadCase ?? SubjectBoundType(subjectTypeName, item.Location);
        var firstKey = subjectBound is null && subjectTypeName is not null && path.Count > 0
            ? FieldKeyOf(subjectTypeName, path[0])
            : null;
        WalkFieldPath(path, subjectBound, item.Location, UsageKind.InVerify, firstKey, item);
    }

    private void WalkBoundExpectationPredicate(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (unwrapped is BoundBinary binary)
        {
            // Colon-bound comparisons synthesize their LHS field path;
            // the written path was already walked at its colon site.
            if (HirBinder.Unwrap(binary.Left) is { Synthesized: true } and (BoundFieldReference or BoundPath))
            {
                WalkExpr(binary.Right);
                return;
            }
            if (binary.Syntax.Kind is SyntaxKind.BinaryPattern || binary.Synthesized)
            {
                WalkBoundExpectationPredicate(binary.Left);
                WalkBoundExpectationPredicate(binary.Right);
                return;
            }
        }
        WalkExpr(expr);
    }

    private void WalkCheck(BoundCheck check)
    {
        WalkExpr(check.Condition);
        WalkExpr(check.Rejects);
    }

    private void WalkRejectionHead(BoundExpr head, ChannelSet channels, bool isCheck)
    {
        RejectionForm? form;
        VariantDomain? owner;
        if (isCheck && channels.IsEmpty)
        {
            var reading = RejectionHeads.ReadClauseFreeReject(head, _analysis);
            form = reading.Form;
            owner = reading.Judged is { Verdict: HeadVerdict.Resolved, Kind: { } kind } ? kind.Group : null;
        }
        else
        {
            var target = RejectionForms.ResolveTarget(head, channels, _analysis.RejectionScope);
            form = target.Kind == RejectionTargetKind.NoForm ? null : target.Form;
            owner = target.IsResolved ? target.Domain : null;
        }

        var walked = _references.Count;
        WalkExpr(head);
        // Check heads can name parameters. Verify rows bind without them.
        if (form is not { } written
            || isCheck && written.Owner is { } prefix && _locals.ContainsKey(prefix.Split('.')[0])
            || RejectionMemberSpan(head, written) is not { } span)
            return;

        var resolved = owner is { DeclaringModule: { } module }
            && !_analysis.RejectionScope.Domains.IsForeignPrivate(owner)
                ? new SymbolKey(SymbolKind.Variant, module, owner.Name, written.Variant)
                : null;
        var key = resolved is not null && DeclaredInSource(resolved.Module, resolved.Container, resolved.Name)
            ? resolved
            : null;
        // A qualified head with no source case keeps the ordinary walk of its written path.
        if (key is null && written.Owner is not null)
            return;

        var attached = false;
        for (var i = _references.Count - 1; i >= walked; i--)
        {
            var reference = _references[i];
            var atMember = reference.Span.Line == span.Line && reference.Span.Column == span.Column;
            var before = reference.Span.Line < span.Line
                || reference.Span.Line == span.Line && reference.Span.Column < span.Column;
            if (!atMember && !before)
                continue;
            if (before
                    ? reference.Key == resolved
                    : reference.Key.Kind == SymbolKind.Variant && reference.Key != resolved
                        || reference.Key.Kind == SymbolKind.Type && resolved is not null)
                _references.RemoveAt(i);
            else if (atMember)
                attached = true;
        }
        if (key is not null && !attached)
            _references.Add(new SymbolReference(key, span, Effective(UsageKind.ValuePosition)));
        if (key is not null && !attached && HirBinder.Unwrap(head) is BoundRecord { Fields: var payload })
            foreach (var field in payload)
                WalkCaseField(field, key, null);
    }

    private SymbolSpan? RejectionMemberSpan(BoundExpr head, RejectionForm form)
    {
        var unwrapped = HirBinder.Unwrap(head);
        var from = unwrapped switch
        {
            BoundCall call => call.Callee.Location,
            BoundRecord record => record.Written.Location,
            _ => unwrapped.Location,
        };
        return FindLastNameSpan(from, form.Owner is { } owner ? [.. owner.Split('.'), form.Variant] : [form.Variant]);
    }

    private SourceLocation SkipTypeArguments(SourceLocation from)
    {
        var i = StartIndexAt(from);
        while (i < _tokens.Count && _tokens[i].Kind == TokenKind.Newline)
            i++;
        if (i >= _tokens.Count || _tokens[i].Kind != TokenKind.LessThan)
            return from;
        var depth = 0;
        for (; i < _tokens.Count; i++)
        {
            var token = _tokens[i];
            if (token.Kind == TokenKind.LessThan)
                depth++;
            else if (token.Kind == TokenKind.GreaterThan && --depth == 0)
                return new SourceLocation(token.Line, token.Column + RawSpanLength(token));
        }
        return from;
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

    private void WalkTag(BoundTag tag)
    {
        var key = ResolveTypeKey(tag.Name);
        var span = FindNameSpan(tag.Location, tag.Name);
        if (key is not null && span is not null)
            _references.Add(new SymbolReference(key, span, UsageKind.TagUse));

        foreach (var arg in tag.Arguments)
        {
            // Tag argument paths reference the tag's own fields
            WalkFieldPath(arg.Path, tag.Name, arg.Location, UsageKind.ValuePosition);
            WalkExpr(arg.Value);
        }
    }

    private void WalkRejectsChannel(BoundTypeRef channel)
    {
        var dot = channel.Head.LastIndexOf('.');
        if (dot > 0)
        {
            var owner = channel.Head[..dot];
            var member = channel.Head[(dot + 1)..];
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
        else if (ResolveTypeKey(channel.Head) is null && AliasRejectionKey(channel.Head) is { } bare)
        {
            if (FindNameSpan(channel.Location, channel.Head) is { } span)
                _references.Add(new SymbolReference(bare, span, Effective(UsageKind.TypePosition)));
            return;
        }
        WalkTypeRef(channel);
    }

    private static string? InlineRejectionName(BoundCheck check) =>
        check.RejectionForm is { Owner: null } form ? form.Variant : null;

    private static IEnumerable<string> InlineRejectionNames(ImmutableArray<BoundCheck> checks) =>
        checks.Select(InlineRejectionName).OfType<string>().Distinct(StringComparer.Ordinal);

    private static (string Name, ImmutableArray<BoundCheck> Checks)? CheckedTypeOf(BoundDecl declaration) => declaration switch
    {
        BoundTypeAliasDecl alias => (alias.Name, alias.Checks),
        BoundRecordDecl record => (record.Name, record.Checks),
        _ => null,
    };

    private SymbolKey? AliasRejectionKey(string name)
    {
        SymbolKey? found = null;
        foreach (var module in _boundModules.Values)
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

    private void WalkTypeRef(BoundTypeRef typeRef)
    {
        var key = ResolveTypeKey(typeRef.Head);
        if (key is not null)
        {
            var span = FindNameSpan(typeRef.Location, typeRef.Head);
            if (span is not null)
                _references.Add(new SymbolReference(key, span, Effective(UsageKind.TypePosition)));
        }

        foreach (var arg in typeRef.Arguments)
            WalkTypeRef(arg);
    }

    private void WalkExpr(BoundExpr? expr)
    {
        if (expr is null)
            return;

        switch (HirBinder.Unwrap(expr))
        {
            case BoundLiteral:
            case BoundNone:
                break;

            case BoundFieldReference { WrittenWithSelf: true, SelfObject: null } selfField:
                WalkQualifiedParts(selfField, ["self", selfField.Name], isCallTarget: false);
                break;

            case BoundFieldReference { WrittenWithSelf: true, SelfObject: { } selfObject } selfMember:
                WalkMemberAccess(selfObject, selfMember.Name, selfMember.Location, isCallTarget: false);
                break;

            case BoundReference id:
                WalkIdentifier(id);
                break;

            case BoundIt it:
                WalkSubjectKeyword(it);
                break;

            case BoundPath qualified:
                WalkQualified(qualified, isCallTarget: false);
                break;

            case BoundBinary binary:
                WalkExpr(binary.Left);
                WalkExpr(binary.Right);
                break;

            case BoundUnary unary:
                WalkExpr(unary.Operand);
                break;

            case BoundCall call:
                WalkCall(call);
                break;

            case BoundMemberAccess member:
                WalkMemberAccess(member, isCallTarget: false);
                break;

            case BoundIndex index:
                WalkExpr(index.Collection);
                WalkExpr(index.Index);
                break;

            case BoundWith with:
                WalkWith(with);
                break;

            case BoundMatch match:
                WalkMatch(match);
                break;

            case BoundTable table:
                foreach (var input in table.Inputs)
                    WalkExpr(input);
                foreach (var row in table.Rows)
                {
                    var rowLocals = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
                    for (var i = 0; i < row.Patterns.Length; i++)
                    {
                        var column = i < table.Inputs.Length ? table.Inputs[i] : null;
                        foreach (var (name, type) in CollectPatternLocals(row.Patterns[i], InferType(column)))
                            rowLocals[name] = type;
                        WalkPattern(row.Patterns[i], name => SubjectVariantKey(column, name));
                    }
                    WithLocals(_containerFunction, rowLocals, () => WalkExpr(row.Result));
                }
                break;

            case BoundRecord construct:
                WalkConstruct(construct);
                break;

            case BoundMap map:
                WalkTypeRef(map.Written);
                foreach (var entry in map.Entries)
                {
                    WalkExpr(entry.Key);
                    WalkExpr(entry.Value);
                }
                break;

            case BoundFieldInit assignment:
                WalkExpr(assignment.Value);
                break;

            case BoundIndexedFieldUpdate indexed:
                foreach (var segment in indexed.Segments)
                {
                    if (segment.Index is not null)
                        WalkExpr(segment.Index);
                }
                WalkExpr(indexed.Value);
                break;

            case BoundSome some:
                WalkExpr(some.Value);
                break;

            case BoundConditional ifExpr:
                WalkExpr(ifExpr.Condition);
                WalkExpr(ifExpr.Then);
                WalkExpr(ifExpr.Else);
                break;

            case BoundSet set:
                WalkTypeRef(set.Written);
                foreach (var element in set.Elements)
                    WalkExpr(element);
                break;

            case BoundList list:
                foreach (var element in list.Elements)
                    WalkExpr(element);
                break;

            case BoundLambda lambda:
            {
                // Each lambda parameter is a renameable local scoped to the body
                var tokens = (lambda.View as LambdaExpressionSyntax)?.ParameterTokens;
                var parameters = new Dictionary<string, BoundType?>();
                for (var i = 0; i < lambda.Parameters.Length; i++)
                {
                    var name = lambda.Parameters[i].Name;
                    AddDefinition(SymbolKind.Local, "", name, lambda,
                        tokens is not null && i < tokens.Count ? tokens[i].Location : lambda.Location);
                    parameters[name] = lambda.Parameters[i].Type;
                }
                WithLocals(_containerFunction, parameters, () => WalkExpr(lambda.Body));
                break;
            }

            case BoundRounded rounded:
                WalkExpr(rounded.Operand);
                break;

            // Statements can appear in expression position (match arm bodies)
            case BoundBlock block:
                WalkBlock(block);
                break;
        }
    }

    private bool IsPredicateLexicallyBound(SyntaxNode syntax) =>
        _predicateSubjectBindings is not null && SyntaxView.Of(syntax) is { } view
        && _predicateSubjectBindings.IsLexicallyBound(view);

    private bool IsPredicateSubjectMember(SyntaxNode syntax) =>
        _predicateSubjectBindings is not null && SyntaxView.Of(syntax) is { } view
        && _predicateSubjectBindings.Contains(view);

    private void WalkIdentifier(BoundReference id)
    {
        // A constant behind an import, such as `Shared.Limit`, is a reference written as a path.
        if (id.WrittenPath is { Count: > 1 } parts)
        {
            WalkQualifiedParts(id, parts, isCallTarget: false);
            return;
        }

        if (IsPredicateLexicallyBound(id.Syntax))
        {
            AddLocalReference(id.Name, id.Location);
            return;
        }

        if (_predicateSubjectType is not null && IsPredicateSubjectMember(id.Syntax))
        {
            var subject = SubjectBoundType(_predicateSubjectType, id.Location);
            if (((subject is null ? null : FieldKeyOf(subject, id.Name)) ?? FieldKeyOf(_predicateSubjectType, id.Name)) is { } fieldKey)
                AddRefAt(fieldKey, id.Location, id.Name, Effective(UsageKind.InVerify));
            return;
        }

        if (_fieldHost is not null && id.Symbol is BoundFieldSymbol
            && FieldKeyOf(_fieldHost, id.Name) is { } hostField)
        {
            AddRefAt(hostField, id.Location, id.Name, Effective(UsageKind.ValuePosition));
            return;
        }

        // Lexical locals shadow the remaining name classes.
        if (_locals.ContainsKey(id.Name))
        {
            foreach (var key in LocalKeys(id.Name, id is BoundParameterReference))
                AddRefAt(key, id.Location, id.Name, Effective(UsageKind.ValuePosition));
            return;
        }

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

        // A built-in type has no value, but a rejection can have its name.
        var typeKey = ResolveTypeKey(id.Name);
        if ((typeKey is null || _table.ResolveType(id.Name) is { IsBuiltIn: true })
            && AliasRejectionKey(id.Name) is { } rejectionKey)
            AddRefAt(rejectionKey, id.Location, id.Name, Effective(UsageKind.ValuePosition));
        // Types used in value position (e.g. bare enum-like usage)
        else if (typeKey is not null)
            AddRefAt(typeKey, id.Location, id.Name, Effective(UsageKind.ValuePosition));
    }

    private void WalkSubjectKeyword(BoundIt it)
    {
        if (string.IsNullOrEmpty(_containerFunction))
            return;
        var key = new SymbolKey(SymbolKind.Function, _hir.Name, "", _containerFunction);
        var span = new SymbolSpan(_uri, it.Location.Line, it.Location.Column, "it".Length);
        _references.Add(new SymbolReference(key, span, UsageKind.SubjectKeyword));
    }

    private void WalkCall(BoundCall call)
    {
        switch (HirBinder.Unwrap(call.Callee))
        {
            case BoundFieldReference { WrittenWithSelf: true, SelfObject: null } selfField:
                WalkQualifiedParts(selfField, ["self", selfField.Name], isCallTarget: true);
                break;

            case BoundFieldReference { WrittenWithSelf: true, SelfObject: { } selfObject } selfMember:
                WalkMemberAccess(selfObject, selfMember.Name, selfMember.Location, isCallTarget: true);
                break;

            case BoundReference id:
                var functionKey = ResolveFunctionKey(id.Name);
                var aliasCall = !_locals.ContainsKey(id.Name)
                                && !IsPredicateLexicallyBound(id.Syntax)
                    ? _analysis.AliasCall(id.Syntax)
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
                else if (IsPredicateLexicallyBound(id.Syntax))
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

            case BoundPath qualified:
                WalkQualified(qualified, isCallTarget: true);
                break;

            case BoundMemberAccess member when member.WrittenPath is { Count: > 0 } dottedParts:
                WalkQualifiedParts(member, dottedParts, isCallTarget: true);
                break;

            case BoundMemberAccess member:
                // UFCS: receiver.Function(args)
                WalkMemberAccess(member, isCallTarget: true);
                break;

            default:
                WalkExpr(call.Callee);
                break;
        }

        if (call.Target is BoundDeclarationSymbol target)
            foreach (var input in call.Inputs)
                if (input.Label is { } parameter)
                    AddRefAt(new SymbolKey(SymbolKind.Local, target.Module, target.Name, parameter),
                        input.Location, parameter, Effective(UsageKind.ValuePosition));
        foreach (var arg in call.Arguments)
            WalkExpr(arg);
    }

    private void WalkQualified(BoundPath qualified, bool isCallTarget) =>
        WalkQualifiedParts(qualified, qualified.Parts, isCallTarget);

    private void WalkQualifiedParts(BoundNode node, IReadOnlyList<string> parts, bool isCallTarget)
    {
        if (parts.Count == 0)
            return;

        var first = parts[0];
        var from = node.WrittenPartSpan(0)?.Start ?? node.Location;
        var firstSpan = FindNameSpan(from, first);

        if (IsPredicateLexicallyBound(node.Syntax))
        {
            AddLocalHeadReference(parts, firstSpan, from);
            return;
        }

        if (_predicateSubjectType is not null
            && IsPredicateSubjectMember(node.Syntax))
        {
            var subject = SubjectBoundType(_predicateSubjectType, from);
            WalkFieldPath(parts, subject, from, UsageKind.InVerify, subject is null ? FieldKeyOf(_predicateSubjectType, first) : null);
            return;
        }

        // Case 1: first part is a known type -> second part is a variant or example
        var typeEntry = _table.ResolveType(first, includeErrorTypes: true);
        if (typeEntry is not null && parts.Count >= 2 && !typeEntry.IsBuiltIn)
        {
            var memberName = parts[1];
            var memberKey = VariantKeyOf(first, memberName)
                ?? ExampleKeyOf(first, memberName)
                ?? FieldKeyOf(first, memberName)
                ?? (TypeCaseOf(first, memberName) is { } typeCase ? ResolveTypeKey(typeCase.Head) : null);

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
            var lastSpan = FindLastNameSpan(from, parts);
            if (lastSpan is not null)
                _references.Add(new SymbolReference(aliasKey, lastSpan, Effective(UsageKind.ValuePosition)));
            return;
        }

        if (_fieldHost is not null && PathHeadOf(node) is BoundFieldSymbol
            && FieldKeyOf(_fieldHost, first) is { } hostField)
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
            if (firstSpan is not null)
                foreach (var localKey in LocalKeys(first, PathHeadOf(node) is BoundParameterSymbol))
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

        // Case 4: a constant, bare or behind an import, and then a member of its value
        for (var length = parts.Count - 1; length > 0; length--)
        {
            if (_table.ResolveFunction(string.Join(".", parts.Take(length))) is not { Syntax: ConstDeclarationSyntax } entry)
                continue;
            var key = FunctionKeyOf(entry);
            var start = node.WrittenPartSpan(length - 1)?.Start ?? from;
            if (FindNameSpan(start, parts[length - 1]) is not { } constantSpan)
                return;
            _references.Add(new SymbolReference(key, constantSpan, Effective(UsageKind.ValuePosition)));
            if (BoundDeclOf(entry) is BoundConstDecl constant)
                WalkFieldPath(parts.Skip(length).ToList(), constant.Type.Type,
                    new SourceLocation(constantSpan.Line, constantSpan.Column + constantSpan.Length), UsageKind.ValuePosition);
            return;
        }
    }

    private static BoundSymbol? PathHeadOf(BoundNode node) => node switch
    {
        BoundPath path => path.Head,
        BoundFieldReference field => field.PathHead,
        BoundMemberAccess { Object: var receiver } when HirBinder.Unwrap(receiver) is var unwrapped =>
            PathHeadOf(unwrapped) ?? BoundModule.SymbolOf(unwrapped),
        _ => null,
    };

    private void WalkMemberAccess(BoundMemberAccess member, bool isCallTarget)
    {
        if (member.WrittenPath is { Count: > 0 } writtenParts)
        {
            WalkQualifiedParts(member, writtenParts, isCallTarget);
            return;
        }
        WalkMemberAccess(member.Object, member.Member, member.Location, isCallTarget);
    }

    private void WalkMemberAccess(BoundExpr receiver, string memberName, SourceLocation location, bool isCallTarget)
    {
        WalkExpr(receiver);
        // The receiver can spell the member too.
        location = HirBinder.Unwrap(receiver).End ?? location;

        if (isCallTarget)
        {
            // UFCS: the member is a function name
            var functionKey = ResolveFunctionKey(memberName);
            if (functionKey is not null)
            {
                var span = FindNameSpan(location, memberName);
                if (span is not null)
                    _references.Add(new SymbolReference(functionKey, span, Effective(UsageKind.ValuePosition)));
            }
            return;
        }

        // Field access: resolve the receiver's type
        var receiverType = InferType(receiver);
        if (receiverType is null)
            return;

        var fieldKey = FieldKeyOf(receiverType, memberName);
        if (fieldKey is null)
            return;

        var memberSpan = FindNameSpan(location, memberName);
        if (memberSpan is not null)
            _references.Add(new SymbolReference(fieldKey, memberSpan, Effective(UsageKind.ValuePosition)));
    }

    private void WalkWith(BoundWith with)
    {
        WalkExpr(with.Base);

        var baseType = InferType(with.Base);

        var wasInWith = _inWith;
        _inWith = true;

        foreach (var assignment in with.Updates)
        {
            switch (HirBinder.Unwrap(assignment))
            {
                case BoundFieldInit field:
                    if (baseType is not null)
                        WalkFieldPath(field.Path, baseType, field.Location, UsageKind.InWith);
                    _inWith = wasInWith;
                    WalkExpr(field.Value);
                    _inWith = true;
                    break;

                case BoundIndexedFieldUpdate indexed:
                    var currentType = baseType;
                    var searchFrom = indexed.Location;
                    foreach (var segment in indexed.Segments)
                    {
                        if (currentType is not null)
                        {
                            var key = FieldKeyOf(currentType, segment.Field);
                            var span = FindNameSpan(searchFrom, segment.Field);
                            if (span is not null)
                            {
                                searchFrom = new SourceLocation(span.Line, span.Column + span.Length);
                                if (key is not null)
                                    _references.Add(new SymbolReference(key, span, UsageKind.InWith));
                            }

                            var fieldType = FieldTypeOf(currentType, segment.Field);
                            currentType = segment.Index is not null
                                ? (fieldType is not null && (_analysis.ResolveBaseType(fieldType)?.Base ?? fieldType).TypeArguments is { Count: > 0 } held ? held[^1] : null)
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

    private void WalkMatch(BoundMatch match)
    {
        WalkExpr(match.Subject);
        var subjectType = InferType(match.Subject);
        var handling = match.Handled;
        var errors = handling is null ? null : _analysis.ErrorDomainOf(handling);

        foreach (var arm in match.Arms)
        {
            var patternLocals = CollectPatternLocals(arm.Pattern, subjectType, handling);

            if (handling is null)
                WalkPattern(arm.Pattern, name => SubjectVariantKey(match.Subject, name));
            else if (RejectionSites.IsValueArm(handling, arm.Pattern.Syntax, _analysis))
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

    private SymbolKey? SubjectVariantKey(BoundExpr? subject, string name)
    {
        if (subject is null)
            return null;
        if (_subjectUnionOf(subject) is not { } union)
            return InferType(subject) is { } declared ? VariantKeyOf(declared, name) : null;
        return union.DeclaringModule is { } module && DeclaredInSource(module, union.Name, name)
            ? new SymbolKey(SymbolKind.Variant, module, union.Name, name)
            : null;
    }

    private bool DeclaredInSource(string module, string union, string variant) =>
        _boundModules.TryGetValue(module, out var declaring)
        && declaring.Declarations.Any(declaration => declaration switch
        {
            BoundUnionDecl u when u.Name == union => u.Variants.Any(v => v.Name == variant),
            BoundEnumDecl en when en.Name == union => en.Members.Any(m => m.Name == variant),
            BoundErrorDecl e when e.Name == union => e.Variants.Any(v => v.Name == variant),
            BoundTypeAliasDecl a when a.Name == union => InlineRejectionNames(a.Checks).Contains(variant, StringComparer.Ordinal),
            BoundRecordDecl r when r.Name == union => InlineRejectionNames(r.Checks).Contains(variant, StringComparer.Ordinal),
            _ => false,
        });

    private void WalkPattern(BoundPattern pattern, Func<string, SymbolKey?> variantOf)
    {
        var wasInPattern = _inPattern;
        _inPattern = true;

        switch (pattern)
        {
            case BoundAsPattern binding:
                WalkPattern(binding.Inner, variantOf);
                break;

            case BoundWildcardPattern:
            case BoundBinderPattern:
            case BoundLiteralPattern:
            case BoundNonePattern:
                break;

            case BoundTypeCasePattern typeCase:
                // `List<Money> xs` (#1241, D8b): the type and its arguments.
                WalkTypeRef(typeCase.CaseType);
                break;

            case BoundEnumPattern enumPattern:
                if (enumPattern.WrittenPath is { Count: > 0 } enumParts)
                {
                    WalkQualifiedParts(enumPattern, enumParts, isCallTarget: false);
                }
                else if (enumPattern.Member != "_" && !HirNames.IsValueName(enumPattern.Member))
                {
                    var memberKey = variantOf(enumPattern.Member) ?? TypeCaseKey(enumPattern, enumPattern.Member);
                    if (memberKey is not null)
                        AddRefAt(memberKey, enumPattern.Location, enumPattern.Member, UsageKind.InPattern);
                }
                break;

            case BoundVariantPattern variant:
                if (variant.Head is { } callHead)
                {
                    if (callHead.WrittenName is { } targetName && targetName != "_" && !HirNames.IsValueName(targetName))
                    {
                        var ctorKey = variantOf(targetName) ?? TypeCaseKey(variant, targetName);
                        if (ctorKey is not null)
                            AddRefAt(ctorKey, callHead.Location, targetName, UsageKind.InPattern);
                        WalkPayload(variant.Payload);
                    }
                    else if (callHead.WrittenPath is { Count: > 0 } headParts)
                    {
                        WalkQualifiedParts(callHead, headParts, isCallTarget: true);
                        WalkPayload(variant.Payload);
                    }
                }
                else if (variant.WrittenPath is { Count: > 0 } variantParts)
                {
                    WalkQualifiedParts(variant, variantParts, isCallTarget: false);
                }
                else if (variant.Variant != "_" && !HirNames.IsValueName(variant.Variant))
                {
                    var variantKey = variantOf(variant.Variant) ?? TypeCaseKey(variant, variant.Variant);
                    if (variantKey is not null)
                        AddRefAt(variantKey, variant.Location, variant.Variant, UsageKind.InPattern);
                }
                break;

            case BoundSomePattern some:
                WalkSubPattern(some.Value);
                break;

            case BoundRecordPattern { Head.Head.Length: > 0 } record:
                WalkRecordPattern(record, variantOf);
                break;

            case BoundRecordPattern { Head: null } headless:
                WalkRecordPatternFields(headless, null, "", headless.Type);
                break;

            case BoundComparisonPattern comparison:
                WalkExpr(comparison.Operand);
                break;

            case BoundValuePattern { Value: var value } when HirBinder.Unwrap(value) is BoundBinary binary:
                WalkExpr(binary.Right);
                break;
        }

        _inPattern = wasInPattern;
    }

    /// <summary>The type that <paramref name="name"/> names when it is a type case of the union the pattern meets.</summary>
    private SymbolKey? TypeCaseKey(BoundPattern pattern, string name) =>
        (pattern.Slot ?? pattern.Type) is { } union
        && _analysis.VariantDomainOf(union, _injectionScope ??= _analysis.VariantInjectionScope())?.TypeCaseOf(name) is not null
            ? ResolveTypeKey(name)
            : null;

    private void WalkRecordPattern(BoundRecordPattern record, Func<string, SymbolKey?> variantOf)
    {
        var head = record.Head!;
        var headName = head.Head;
        var variantName = headName.Split('.')[^1];
        var read = head.Type;
        var variantKey = headName.Contains('.')
            ? read is null ? null : VariantKeyOf(read, variantName)
            : variantOf(variantName);
        if (variantKey is not null)
        {
            AddOwnerReference(head);
            if (FindLastNameSpan(head.Location, headName.Split('.')) is { } headSpan)
                _references.Add(new SymbolReference(variantKey, headSpan, UsageKind.InPattern));
        }
        else if (!headName.Contains('.')
                 && ResolveTypeKey(headName) is { } typeKey
                 && FindNameSpan(head.Location, headName) is { } typeSpan)
            _references.Add(new SymbolReference(typeKey, typeSpan, UsageKind.TypePosition));

        WalkRecordPatternFields(record, variantKey, variantName, read);
    }

    /// <summary>Adds the reference to the union before the case in <c>Choice.Card { … }</c>.</summary>
    private void AddOwnerReference(BoundTypeRef head)
    {
        var dot = head.Head.LastIndexOf('.');
        if (dot > 0 && ResolveTypeKey(head.Head[..dot]) is { } owner && FindNameSpan(head.Location, head.Head[..dot]) is { } span)
            _references.Add(new SymbolReference(owner, span, UsageKind.InPattern));
    }

    private void WalkRecordPatternFields(
        BoundRecordPattern record, SymbolKey? variantKey, string variantName, BoundType? read,
        ImmutableArray<(string Name, SymbolKey? Key)> throughPrefix = default)
    {
        var searchFrom = record.Head?.Location ?? record.Location;
        for (var fieldIndex = 0; fieldIndex < record.Fields.Length; fieldIndex++)
        {
            var assignment = record.Fields[fieldIndex];
            if (assignment.Path.Length == 0)
                continue;
            // When the parser desugared dotted pattern fields (`Home.City: c, Home.Zip: z`) into a nested
            // bare record pattern rooted at `.`, subsequent fields repeat the written prefix tokens before them.
            if (fieldIndex > 0 && !throughPrefix.IsDefaultOrEmpty)
                EmitRepeatedThroughPrefix(assignment.Location, throughPrefix);

            var held = read;
            SymbolKey? lastFieldKey = null;
            for (var i = 0; i < assignment.Path.Length; i++)
            {
                var field = assignment.Path[i];
                var ofCase = i == 0 && variantKey is not null;
                var key = ofCase
                    ? new SymbolKey(SymbolKind.Field, variantKey!.Module, variantName, field)
                    : held is not null ? FieldKeyOf(held, field) : null;
                var from = i == 0 ? assignment.Location : searchFrom;
                if (FindNameSpan(from, field) is { } span)
                {
                    searchFrom = new SourceLocation(span.Line, span.Column + span.Length);
                    if (key is not null)
                        _references.Add(new SymbolReference(key, span, UsageKind.InPattern));
                }
                lastFieldKey = key;
                held = held is null ? null
                    : ofCase ? assignment.Pattern.Slot ?? CaseFieldType(held, variantName, field)
                    : FieldTypeOf(held, field);
            }
            var fieldType = held;
            if (assignment.Pattern is BoundRecordPattern { Head: null } nested && IsDotAt(nested.Location))
            {
                var nextPrefix = throughPrefix.IsDefaultOrEmpty
                    ? ImmutableArray.Create((assignment.Path[^1], lastFieldKey))
                    : throughPrefix.Add((assignment.Path[^1], lastFieldKey));
                WalkRecordPatternFields(nested, null, "", fieldType ?? nested.Type, nextPrefix);
            }
            else
            {
                WalkPattern(assignment.Pattern, name => fieldType is null ? null : VariantKeyOf(fieldType, name));
            }
        }
    }

    private bool IsDotAt(SourceLocation location)
    {
        for (var i = StartIndexAt(location); i < _tokens.Count; i++)
        {
            var token = _tokens[i];
            if (token.Kind == TokenKind.Newline)
                continue;
            return token.Kind == TokenKind.Dot;
        }
        return false;
    }

    private void EmitRepeatedThroughPrefix(
        SourceLocation fieldLocation,
        ImmutableArray<(string Name, SymbolKey? Key)> prefix)
    {
        var tokenIndex = StartIndexAt(fieldLocation) - 1;
        var matched = new (SymbolKey Key, SymbolSpan Span)[prefix.Length];
        var matchedCount = 0;

        for (var p = prefix.Length - 1; p >= 0; p--)
        {
            while (tokenIndex >= 0 && _tokens[tokenIndex].Kind == TokenKind.Newline)
                tokenIndex--;
            if (tokenIndex < 0 || _tokens[tokenIndex].Kind != TokenKind.Dot)
                return;
            tokenIndex--;
            while (tokenIndex >= 0 && _tokens[tokenIndex].Kind == TokenKind.Newline)
                tokenIndex--;
            if (tokenIndex < 0 || !IsNameToken(_tokens[tokenIndex]) || _tokens[tokenIndex].Value != prefix[p].Name)
                return;
            if (prefix[p].Key is { } key)
            {
                var token = _tokens[tokenIndex];
                matched[matchedCount++] = (key, new SymbolSpan(_uri, token.Line, token.Column, RawSpanLength(token)));
            }
            tokenIndex--;
        }

        for (var i = matchedCount - 1; i >= 0; i--)
            _references.Add(new SymbolReference(matched[i].Key, matched[i].Span, UsageKind.InPattern));
    }

    private BoundType? CaseFieldType(BoundType union, string variantName, string field)
    {
        var owner = _analysis.UnionOfCase(union) ?? union;
        return VariantFieldsOf(owner, variantName) is { } fields
            && fields.FirstOrDefault(f => string.Equals(f.Name, field, StringComparison.Ordinal)).Type is { } bound
                ? _analysis.Instantiated(bound, owner)
                : null;
    }

    private bool WalkHandlingKind(BoundPattern written, RejectionHandling handling, VariantDomain? errors)
    {
        var pattern = written.Case;
        if (errors is not { DeclaringModule: { } module }
            || pattern is BoundWildcardPattern
            || RejectionSites.IsValueArm(handling, pattern.Syntax, _analysis)
            || MatchArmSubsumption.VariantName(pattern.Syntax) is not { } variant
            || ErrorVariantKey(errors, variant) is not { } variantKey)
            return false;
        BoundNode head = pattern is BoundVariantPattern { Head: { } callHead } ? callHead : pattern;
        var owner = pattern.UnionOwner;
        if (owner is not null && !_analysis.HandlingQualifierNames(pattern.Syntax, errors.Name, module))
            return false;

        var wasInPattern = _inPattern;
        _inPattern = true;
        var searchFrom = head.Location;
        if (owner is not null && FindNameSpan(head.Location, owner) is { } ownerSpan)
        {
            if (_boundModules.ContainsKey(module))
                _references.Add(new SymbolReference(
                    new SymbolKey(SymbolKind.Type, module, "", errors.Name), ownerSpan, UsageKind.InPattern));
            searchFrom = new SourceLocation(ownerSpan.Line, ownerSpan.Column + ownerSpan.Length);
        }
        if (head.WrittenName is { } idName)
            AddRefAt(variantKey, head.Location, idName, UsageKind.InPattern);
        else if (FindNameSpan(searchFrom, variant) is { } variantSpan)
            _references.Add(new SymbolReference(variantKey, variantSpan, UsageKind.InPattern));
        if (pattern is BoundVariantPattern { Head: not null } positional)
            WalkPayload(positional.Payload);
        else if (pattern is BoundRecordPattern named)
            WalkRecordPatternFields(named, variantKey, variant, _analysis.BindTypeIn(handling.Errors, handling.ErrorsModule));
        _inPattern = wasInPattern;
        return true;
    }

    private void WalkPayload(ImmutableArray<BoundPattern> arguments)
    {
        foreach (var argument in arguments)
            if (argument is not BoundBinderPattern)
                WalkSubPattern(argument);
    }

    private void WalkSubPattern(BoundPattern pattern)
    {
        var slot = pattern.Slot;
        WalkPattern(pattern, name => slot is null ? null : VariantKeyOf(slot, name));
    }

    private SymbolKey? ErrorVariantKey(VariantDomain? errors, string name) =>
        errors is { DeclaringModule: { } module } && errors.Declares(name)
        && DeclaredInSource(module, errors.Name, name)
            ? new SymbolKey(SymbolKind.Variant, module, errors.Name, name)
            : null;

    private Dictionary<string, BoundType?> CollectPatternLocals(
        BoundPattern bound, BoundType? subjectType, RejectionHandling? handling = null)
    {
        var locals = new Dictionary<string, BoundType?>(StringComparer.Ordinal);

        var bindersByName = bound.Descendants().Prepend(bound).OfType<BoundBinderPattern>().ToLookup(binder => binder.Name);
        foreach (var binding in bound.Binders)
        {
            locals[binding.Name] = bindersByName[binding.Name].Select(binder => binder.Type ?? binder.Slot).FirstOrDefault();
            AddDefinition(SymbolKind.Local, "", binding.Name, bound, binding.Location);
        }
        if (handling is not null)
        {
            if (RejectionSites.ValueBinding(handling, bound.Syntax) is { } value)
            {
                locals[value.Name] = subjectType ?? handling.SuccessType(_analysis);
                return locals;
            }
            foreach (var (name, type) in bound.PayloadBindings)
                locals[name] = type is null ? locals.GetValueOrDefault(name) : _analysis.BindType(type);
            return locals;
        }

        if (bound is BoundAsPattern { Binder: var whole })
            locals[whole.Name] = whole.Type ?? subjectType;

        if (bound.Case is BoundVariantPattern { Head: not null } or BoundRecordPattern
            && MatchArmSubsumption.VariantName(bound.Syntax) is { } variantName)
        {
            var variantFields = VariantFieldsOf(subjectType, variantName);
            foreach (var position in bound.BindingPositions)
            {
                if (position.Name == "_")
                    continue;
                BoundType? fieldType = null;
                if (variantFields is not null)
                {
                    if (position.Field is not null)
                        fieldType = variantFields.FirstOrDefault(f => string.Equals(f.Name, position.Field, StringComparison.Ordinal)).Type;
                    else if (position.Positional >= 0 && position.Positional < variantFields.Count)
                        fieldType = variantFields[position.Positional].Type;
                }
                if (position.Positional < 0 && position.Field is null && bound is BoundAsPattern { Binder: var named }
                    && named.Name == position.Name)
                    continue;
                locals[position.Name] = fieldType ?? locals.GetValueOrDefault(position.Name);
            }
        }

        return locals;
    }

    private void AddLocalReference(string name, SourceLocation location)
    {
        AddRefAt(LocalKey(name), location, name, Effective(UsageKind.ValuePosition));
    }

    private void AddLocalHeadReference(
        IReadOnlyList<string> parts,
        SymbolSpan? firstSpan,
        SourceLocation location)
    {
        var first = parts[0];
        if (firstSpan is not null)
        {
            _references.Add(new SymbolReference(LocalKey(first), firstSpan, Effective(UsageKind.ValuePosition)));
        }

        if (!_locals.TryGetValue(first, out var localType) || localType is null)
            return;

        var searchAfter = firstSpan is not null
            ? new SourceLocation(firstSpan.Line, firstSpan.Column + firstSpan.Length)
            : location;
        WalkFieldPath(parts.Skip(1).ToList(), localType, searchAfter, UsageKind.ValuePosition);
    }

    private void WalkConstruct(BoundRecord construct)
    {
        var typeName = construct.Written.Head;
        if (construct.Bare && typeName.Length == 0)
        {
            var bareType = construct.Type is { } typed && ResolvedBoundDecl(typed)?.Decl is BoundRecordDecl ? typed : null;
            foreach (var assignment in construct.Fields)
            {
                if (bareType is not null)
                    WalkFieldPath(assignment.Path, bareType, assignment.Location, UsageKind.ValuePosition);
                WalkExpr(assignment.Value);
            }
            return;
        }
        var constructType = construct.Written;
        var lastDot = typeName.LastIndexOf('.');

        if (lastDot < 0 && BareVariantKey(construct) is { } bareVariant)
        {
            AddRefAt(bareVariant, construct.Location, typeName, Effective(UsageKind.ValuePosition));
            WalkCaseAssignments(construct, bareVariant);
            return;
        }

        if (lastDot < 0)
        {
            WalkTypeRef(constructType);
            WalkFieldAssignments(construct.Fields, typeName, construct.Location, UsageKind.ValuePosition);
            return;
        }

        // Qualified construct: OrderEvent.OrderPlaced { ... } or Alias.Type { ... }
        var qualifier = typeName[..lastDot];
        var memberName = typeName[(lastDot + 1)..];

        var qualifierEntry = _table.ResolveType(qualifier, includeErrorTypes: true);
        if (qualifierEntry is not null && !qualifierEntry.IsBuiltIn)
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

                WalkCaseAssignments(construct, variantKey);
                return;
            }
        }

        // Fall back: alias-qualified type
        var typeKey = ResolveTypeKey(typeName);
        if (typeKey is not null)
        {
            var span = FindLastNameSpan(construct.Location, typeName.Split('.'));
            if (span is not null)
                _references.Add(new SymbolReference(typeKey, span, Effective(UsageKind.TypePosition)));
        }
        WalkFieldAssignments(construct.Fields, memberName, construct.Location, UsageKind.ValuePosition);
    }

    private void WalkCaseAssignments(BoundRecord construct, SymbolKey variant)
    {
        foreach (var assignment in construct.Fields)
        {
            WalkCaseField(assignment, variant, construct.Type);
            WalkExpr(assignment.Value);
        }
    }

    private void WalkCaseField(BoundFieldInit assignment, SymbolKey variant, BoundType? union)
    {
        if (assignment.Path is not [var field, ..])
            return;
        var after = WalkFieldPath([field], null, assignment.Location, UsageKind.ValuePosition,
            new SymbolKey(SymbolKind.Field, variant.Module, variant.Name, field));
        if (union is not null)
            WalkFieldPath([.. assignment.Path.Skip(1)], CaseFieldType(union, variant.Name, field), after, UsageKind.ValuePosition);
    }

    private void WalkFieldAssignments(
        IReadOnlyList<BoundFieldInit> assignments, string containerTypeName,
        SourceLocation from, UsageKind usage)
    {
        foreach (var assignment in assignments)
        {
            WalkFieldPath(assignment.Path, containerTypeName, assignment.Location, usage);
            WalkExpr(assignment.Value);
        }
    }

    private SourceLocation WalkFieldPath(
        IReadOnlyList<string> path, string containerTypeName, SourceLocation from, UsageKind usage) =>
        WalkFieldPath(path, TypeNamed(containerTypeName, from), from, usage,
            path.Count > 0 ? FieldKeyOf(containerTypeName, path[0]) : null);

    /// <param name="written">The node that knows where each part of <paramref name="path"/> is written; without it, the
    /// parts follow <paramref name="from"/>.</param>
    private SourceLocation WalkFieldPath(
        IReadOnlyList<string> path, BoundType? containerType, SourceLocation from, UsageKind usage,
        SymbolKey? firstKey = null, BoundNode? written = null)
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

            var span = FindNameSpan(written?.WrittenPartSpan(i)?.Start ?? searchFrom, segment);
            if (span is null)
                break;

            searchFrom = new SourceLocation(span.Line, span.Column + span.Length);

            if (key is not null)
                _references.Add(new SymbolReference(key, span, Effective(usage)));

            currentType = currentType is not null ? FieldTypeOf(currentType, segment) : null;
        }

        return searchFrom;
    }

    private void WalkBlock(BoundBlock block)
    {
        foreach (var statement in block.Statements)
            WalkStatement(statement);

        if (block.Result is not null)
            WalkExpr(block.Result);
    }

    private void WalkStatement(BoundStmt statement)
    {
        switch (statement)
        {
            case BoundLet let:
                AddDefinition(SymbolKind.Local, "", let.Name, let, let.Location);
                if (let.Annotation is not null)
                    WalkTypeRef(let.Annotation);
                WalkExpr(let.Value);
                // The binding is visible to subsequent statements; record its type
                _locals[let.Name] = let.Annotation is not null
                    ? let.Annotation.Type
                    : InferType(let.Value);
                break;

            case BoundReturn ret:
                WalkExpr(ret.Value);
                break;

            case BoundReject reject:
                WalkExpr(reject.Error);
                break;

            case BoundEmit emit:
                WalkExpr(emit.Event);
                break;

            case BoundIf ifStatement:
                WalkExpr(ifStatement.Condition);
                WalkBlock(ifStatement.Then);
                if (ifStatement.Else is not null)
                    WalkBlock(ifStatement.Else);
                break;

            case BoundExpressionStatement exprStatement:
                WalkExpr(exprStatement.Expression);
                break;
        }
    }

    private BoundType? InferType(BoundExpr? expr) => expr is null ? null : DeclaredTypeOf(expr) ?? HirBinder.Unwrap(expr).Type;

    private BoundType? DeclaredTypeOf(BoundExpr expr) => HirBinder.Unwrap(expr) switch
    {
        BoundFieldReference { WrittenWithSelf: true, SelfObject: { } self } member =>
            InferType(self) is { } owner ? FieldTypeOf(owner, member.Name) : null,
        BoundFieldReference { WrittenWithSelf: true } => null,
        BoundReference id => _locals.TryGetValue(id.Name, out var type) ? type : null,
        BoundMemberAccess member => InferType(member.Object) is { } owner ? FieldTypeOf(owner, member.Member) : null,
        BoundRecord construct => construct.Written.Head is { Length: > 0 } name
            ? ConstructionType(construct, name.Split('.')[0])
            : null,
        BoundWith with => InferType(with.Base),
        BoundCall call => InferCallType(call),
        BoundPath qualified when qualified.Parts.Length >= 2 =>
            // Type.Example has the type itself as its type
            _table.ResolveType(qualified.Parts[0]) is not null &&
            ExampleKeyOf(qualified.Parts[0], qualified.Parts[1]) is not null
                ? TypeNamed(qualified.Parts[0], qualified.Location)
                : null,
        _ => null,
    };

    private BoundType? InferCallType(BoundCall call) => HirBinder.Unwrap(call.Callee) switch
    {
        BoundReference { WrittenName: { } fn } => ReturnTypeOf(_table.ResolveFunction(fn)),
        BoundPath qualified =>
            ReturnTypeOf(_table.ResolveFunction(string.Join(".", qualified.Parts)))
            ?? ConstructionType(call, qualified.Parts[0]),
        BoundMemberAccess member when member.WrittenPath is { Count: > 0 } parts =>
            ReturnTypeOf(_table.ResolveFunction(string.Join(".", parts)))
            ?? ConstructionType(call, parts[0]),
        BoundMemberAccess method => ReturnTypeOf(_table.ResolveFunction(method.Member)),
        _ => null,
    };

    private static ScopeType? ForallTypeOf(BoundForallBinding binding) =>
        binding.DeclaredOrWritten;

    private BoundType? ReturnTypeOf(SymbolEntry? function) =>
        BoundDeclOf(function) is BoundFunctionDecl fn
            ? _hir.BindWritten(fn.ReturnType)
            : null;

    private BoundType? FieldTypeOf(BoundType owner, string fieldName) =>
        _hir.MemberTypeOf(owner, fieldName);

    private BoundType? ConstructionType(BoundExpr construction, string lead) =>
        _locals.ContainsKey(lead)
            ? null
            : construction.Type;

    private BoundType? TypeNamed(string typeName, SourceLocation location) =>
        typeName.Contains('.')
            ? _table.ResolveType(typeName, includeErrorTypes: true) is { IsBuiltIn: false } entry
                ? _analysis.BindTypeNamedIn(entry.Name, entry.ModuleName)
                : null
            : _analysis.BindTypeNamed(typeName, location);

    private VariantDomains.InjectionScope? _injectionScope;

    private Dictionary<string, ScopeType> PredicateMembers(string? typeName, SourceLocation location)
    {
        if (typeName is null)
            return new Dictionary<string, ScopeType>(StringComparer.Ordinal);
        var members = _predicateSubjectTypeRef is { } whole && whole.Head == typeName
            ? new Dictionary<string, ScopeType>(
                whole.PredicateFieldTypes(_analysis), StringComparer.Ordinal)
            : PredicateFieldTypes(typeName, location);
        var fields = BoundDeclOf(_table.ResolveType(typeName, includeErrorTypes: true)) switch
        {
            BoundRecordDecl record => record.Fields,
            BoundTraitDecl trait => trait.Fields,
            BoundTagDecl tag => tag.Fields,
            _ => default,
        };
        if (!fields.IsDefault)
            foreach (var field in fields)
                if (!members.ContainsKey(field.Name) && field.Type.AsScopeType is { } fieldType)
                    members[field.Name] = fieldType;
        return members;
    }

    private Dictionary<string, ScopeType> PredicateFieldTypes(string typeName, SourceLocation location)
    {
        var members = new Dictionary<string, ScopeType>(StringComparer.Ordinal);
        var bound = _analysis.BindTypeNamed(typeName, location);
        if (bound is null)
            return members;
        var resolved = ResolvedBoundDecl(bound);
        var isRecord = resolved?.Decl is BoundRecordDecl or BoundTraitDecl;
        var recordFields = resolved?.Decl switch
        {
            BoundRecordDecl record => record.Fields,
            BoundTraitDecl trait => trait.Fields,
            _ => default,
        };
        if (!recordFields.IsDefault)
        {
            foreach (var group in recordFields.GroupBy(field => field.Name, StringComparer.Ordinal).Where(g => g.Count() == 1))
            {
                var field = group.Single();
                if ((_analysis.MemberTypeOf(bound, group.Key) is { } member
                        ? ScopeType.Of(member)
                        : field.Type.AsScopeType) is { } fieldType)
                    members[group.Key] = fieldType;
            }
        }
        if (!isRecord)
        {
            foreach (var name in IntrinsicMemberCalls.UniversalProjectionNames)
                if (!members.ContainsKey(name)
                    && ScalarMemberPatterns.MemberTypeOf(bound, name, bound.Location, _analysis) is { } type)
                    members[name] = ScopeType.Of(type);
        }
        return members;
    }

    private IReadOnlyList<(string Name, BoundType? Type)>? VariantFieldsOf(BoundType? union, string variantName)
    {
        if (union is null)
            return null;
        union = _analysis.UnionOfCase(union) ?? union;
        if (_analysis.VariantDomainOf(union, _injectionScope ??= _analysis.VariantInjectionScope()) is not { } domain)
            return null;
        if (domain.TypeCaseOf(variantName) is not null)
        {
            return _analysis.CaseTypeOf(union, variantName, _injectionScope) is { } held
                   && ResolvedBoundDecl(held) is { Decl: BoundRecordDecl record, Module: var recModule }
                ? [.. record.Fields.Select(f => (f.Name, f.Type.BindIn(_analysis, recModule.Name)))]
                : null;
        }
        var declaringModuleName = _analysis.DeclaringModuleOf(union)?.Name;
        if (ResolvedBoundDecl(union) is { Decl: var decl, Module: var unionModule })
        {
            var variants = decl switch
            {
                BoundUnionDecl u => u.Variants,
                BoundErrorDecl e => unionModule.EffectiveVariantsOf(e),
                _ => default,
            };
            if (!variants.IsDefault
                && variants.FirstOrDefault(v => string.Equals(v.Name, variantName, StringComparison.Ordinal)) is { } found)
                return [.. found.Fields.Select(f => (f.Name, f.Type.BindIn(_analysis, declaringModuleName)))];
        }
        return domain.PayloadOf(variantName) is { } payload
            ? [.. payload.Select(f => (f.Name, _analysis.BindTypeIn(f.Type, declaringModuleName)))]
            : null;
    }

    private (BoundModule Module, BoundDecl Decl)? ResolvedBoundDecl(BoundType type)
    {
        if (_analysis.ResolvedDeclarationOf(type) is not { } resolved)
            return null;
        var module = ReferenceEquals(_hir.Syntax, resolved.Module)
            ? _hir
            : _boundModules.TryGetValue(resolved.Module.Name, out var known)
              && ReferenceEquals(known.Syntax, resolved.Module)
                ? known
                : _hir.Declaring(resolved.Module);
        return module.Node(resolved.Declaration) is BoundDecl decl ? (module, decl) : null;
    }

    private BoundDecl? BoundDeclOf(SymbolEntry? entry)
    {
        if (entry is null || entry.IsBuiltIn || entry.Declaration is not { } declaration)
            return null;
        if (_hir.Node(declaration) is BoundDecl ownDecl)
            return ownDecl;
        if (_boundModules.TryGetValue(entry.ModuleName, out var module)
            && module.Node(declaration) is BoundDecl decl)
            return decl;
        return _analysis.ModuleNamed(entry.ModuleName) is { } astModule
            && _hir.Declaring(astModule).Node(declaration) is BoundDecl foreignDecl
            ? foreignDecl
            : null;
    }

    private static SymbolKey FulfillsKey(string id) => new(SymbolKind.FulfillsId, "", "", id);

    private SymbolKey TypeKeyOf(SymbolEntry entry) =>
        new(BoundDeclOf(entry) is BoundTagDecl ? SymbolKind.Tag : SymbolKind.Type, entry.ModuleName, "", entry.Name);

    private SymbolKey? ResolveTypeKey(string name)
    {
        var entry = _table.ResolveType(name, includeErrorTypes: true);
        return entry is null ? null : TypeKeyOf(entry);
    }

    private SymbolKey? ResolveFunctionKey(string name)
    {
        var entry = _table.ResolveFunction(name);
        return entry is null ? null : FunctionKeyOf(entry);
    }

    /// <summary>Functions and constants share one namespace, and one kind.</summary>
    private static SymbolKey FunctionKeyOf(SymbolEntry entry) => new(SymbolKind.Function, entry.ModuleName, "", entry.Name);

    private SymbolKey? BareVariantKey(BoundExpr value) =>
        TypeChecker.BareVariantSpelling(value.Syntax) is { } name
        && _hir.BareVariantOf(value.Syntax) is { } bare
        && string.Equals(bare.Variant, name, StringComparison.Ordinal)
        && bare.Union.DeclaringModule is { } module
            ? new SymbolKey(SymbolKind.Variant, module, bare.Union.Name, name)
            : null;

    private BoundTypeRef? TypeCaseOf(string unionName, string name) =>
        BoundDeclOf(_table.ResolveType(unionName)) is BoundUnionDecl union
            ? union.TypeCases.FirstOrDefault(t => t.Arity == 0 && t.CaseName == name)
            : null;

    private SymbolKey? VariantKeyOf(string typeName, string variantName)
    {
        var entry = _table.ResolveType(typeName, includeErrorTypes: true);
        var variants = BoundDeclOf(entry) switch
        {
            BoundUnionDecl union => union.Variants.Select(v => v.Name),
            BoundEnumDecl en => en.Members.Select(m => m.Name),
            BoundErrorDecl error => error.Variants.Select(v => v.Name),
            BoundTypeAliasDecl alias => InlineRejectionNames(alias.Checks),
            BoundRecordDecl record => InlineRejectionNames(record.Checks),
            _ => null,
        };
        if (variants is null || !variants.Contains(variantName, StringComparer.Ordinal))
            return BoundDeclOf(entry) is BoundTypeAliasDecl { Base.Type: { } aliased } ? VariantKeyOf(aliased, variantName) : null;

        return new SymbolKey(SymbolKind.Variant, entry!.ModuleName, entry.Name, variantName);
    }

    private SymbolKey? ExampleKeyOf(string typeName, string exampleName)
    {
        var entry = _table.ResolveType(typeName);
        var examples = BoundDeclOf(entry) is BoundRecordDecl record ? record.Examples : default;
        if (examples.IsDefault || examples.All(e => e.Name != exampleName))
            return null;

        return new SymbolKey(SymbolKind.Example, entry!.ModuleName, entry.Name, exampleName);
    }

    private SymbolKey? FieldKeyOf(BoundType type, string fieldName)
    {
        if (type.Identity is BoundTypeIdentity.Case @case)
            return _analysis.MemberTypeOf(type, fieldName) is null
                ? null
                : new SymbolKey(SymbolKind.Field, @case.ModuleName, @case.CaseName, fieldName);
        if (ResolvedBoundDecl(type) is not { Module: var module, Decl: var decl })
            return null;
        var (name, fields) = decl switch
        {
            BoundRecordDecl record => (record.Name, record.Fields),
            BoundTraitDecl trait => (trait.Name, trait.Fields),
            _ => ((string?)null, default(ImmutableArray<BoundField>)),
        };
        return name is null || fields.All(f => f.Name != fieldName)
            ? null
            : new SymbolKey(SymbolKind.Field, module.Name, name, fieldName);
    }

    private SymbolKey? VariantKeyOf(BoundType type, string variantName)
    {
        if (ResolvedBoundDecl(_analysis.UnionOfCase(type) ?? type) is not { Module: var module, Decl: var decl })
            return null;
        var (name, variants) = decl switch
        {
            BoundUnionDecl union => (union.Name, union.Variants.Select(v => v.Name)),
            BoundEnumDecl en => (en.Name, en.Members.Select(m => m.Name)),
            BoundErrorDecl error => (error.Name, error.Variants.Select(v => v.Name)),
            BoundTypeAliasDecl alias => (alias.Name, InlineRejectionNames(alias.Checks)),
            BoundRecordDecl record => (record.Name, InlineRejectionNames(record.Checks)),
            _ => ((string?)null, (IEnumerable<string>?)null),
        };
        return name is not null && variants!.Contains(variantName, StringComparer.Ordinal)
            ? new SymbolKey(SymbolKind.Variant, module.Name, name, variantName)
            : decl is BoundTypeAliasDecl { Base.Type: { } aliased } ? VariantKeyOf(aliased, variantName) : null;
    }

    private SymbolKey? FieldKeyOf(string typeName, string fieldName)
    {
        var entry = _table.ResolveType(typeName, includeErrorTypes: true);
        var fields = BoundDeclOf(entry) switch
        {
            BoundRecordDecl record => record.Fields,
            BoundTraitDecl trait => trait.Fields,
            BoundTagDecl tag => tag.Fields,
            _ => default,
        };
        if (fields.IsDefault || fields.All(f => f.Name != fieldName))
            return null;

        return new SymbolKey(SymbolKind.Field, entry!.ModuleName, entry.Name, fieldName);
    }

    private void AddDefinition(SymbolKind kind, string container, string name, BoundNode decl, SourceLocation from)
    {
        var key = kind switch
        {
            SymbolKind.Module => ModuleSymbol(),
            SymbolKind.Local => new SymbolKey(SymbolKind.Local, _hir.Name, container.Length > 0 ? container : _containerFunction, name),
            _ => new SymbolKey(kind, _hir.Name, container, name),
        };

        var span = FindNameSpan(from, name);
        if (span is not null)
            _definitions.Add(new SymbolDefinition(key, span) { BoundDeclaration = decl });
    }

    private void AddRefAt(SymbolKey key, SourceLocation location, string name, UsageKind usage)
    {
        var span = new SymbolSpan(
            _uri, location.Line, location.Column, RawSpanLengthAt(location, name));
        _references.Add(new SymbolReference(key, span, usage));
    }

    private static int RawSpanLength(Token token) =>
        token.EndLine == token.Line
            ? Math.Max(1, token.EndColumn - token.Column)
            : Math.Max(1, token.Value.Length);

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

    private static Dictionary<string, BoundType?> FieldsAsLocals(ImmutableArray<BoundField> fields)
    {
        var locals = new Dictionary<string, BoundType?>();
        foreach (var field in fields)
            locals[field.Name] = field.Type.Type;
        return locals;
    }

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

    /// <summary>The last of <paramref name="parts"/>, which a part before it can spell too.</summary>
    private SymbolSpan? FindLastNameSpan(SourceLocation from, IReadOnlyList<string> parts)
    {
        SymbolSpan? last = null;
        foreach (var part in parts)
        {
            last = FindNameSpan(from, part);
            if (last is null)
                return null;
            from = SkipTypeArguments(new SourceLocation(last.Line, last.Column + last.Length));
        }
        return last;
    }

    private SymbolSpan? FindDottedNameSpan(SourceLocation from, string dottedName, int skip = 0)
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
                var first = _tokens[i + 2 * skip];
                var last = _tokens[j];
                var length = last.Column + RawSpanLength(last) - first.Column;
                return new SymbolSpan(_uri, first.Line, first.Column, length);
            }
        }

        return null;
    }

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

    private static readonly HashSet<TokenKind> NameTokenKinds = new()
    {
        TokenKind.Identifier, TokenKind.TypeIdentifier,
        TokenKind.Option, TokenKind.Result, TokenKind.List, TokenKind.Map,
        TokenKind.Some, TokenKind.None,
    };

    private static bool IsNameToken(Token token) => NameTokenKinds.Contains(token.Kind);
}
