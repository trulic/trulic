using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static partial class TaintAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, SymbolTable symbols)
        => Analyze(module, symbols, allModuleTables: null, new[] { module });

    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, SymbolTable symbols,
        IReadOnlyDictionary<string, SymbolTable>? allModuleTables,
        IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        return AnalyzeCore(HirBinder.Bind(module, allModules), symbols, allModuleTables);
    }

    internal static IReadOnlyList<Diagnostic> Analyze(
        BoundModule hir,
        IReadOnlyDictionary<string, SymbolTable>? allModuleTables = null) =>
        AnalyzeWithOwner(hir, allModuleTables);

    internal static IReadOnlyList<Diagnostic> AnalyzeWithOwner(
        BoundModule hir,
        IReadOnlyDictionary<string, SymbolTable>? allModuleTables = null)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        SymbolTable? symbols = null;
        if (allModuleTables is not null)
            allModuleTables.TryGetValue(hir.Name, out symbols);
        return AnalyzeCore(hir, symbols, allModuleTables);
    }

    private static List<Diagnostic> AnalyzeCore(
        BoundModule hir,
        SymbolTable? symbols,
        IReadOnlyDictionary<string, SymbolTable>? allModuleTables)
    {
        var diagnostics = new List<Diagnostic>();
        if (!HasAnyTagDeclaration(hir, symbols))
        {
            CheckUnknownTagReferences(hir, ctx: null, diagnostics);
            return diagnostics;
        }
        var ctx = new TaintContext(hir, symbols, allModuleTables);

        CheckUnknownTagReferences(hir, ctx, diagnostics);
        if (Destinations.Bind(hir, ctx, diagnostics) is not null)
            CheckInitializers(hir, ctx, diagnostics);

        foreach (var func in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            AnalyzeFunction(func, ctx, diagnostics);
        }

        var records = hir.DeclarationsOf<BoundRecordDecl>().Where(r => r.Transitions is not null)
            .ToDictionary(r => r.Transitions!.Syntax);
        foreach (var owner in BoundTransitionOwner.Of(hir))
        {
            records.TryGetValue(owner.Block.Syntax, out var record);
            var parameters = owner.Lent?.BoundParameters ?? owner.Command?.Parameters ?? [];
            if (ctx.Policy is not null && owner.Command?.OtherwiseRejects is { } otherwise)
                WalkExpression(otherwise, null, ctx, ArrowScope(ctx, parameters, record, null, null, null, [], null), null, diagnostics);
            foreach (var arrow in owner.Arrows)
            {
                var fact = owner.Facts?.Facts.FirstOrDefault(item => item.Arrows.Contains(arrow));
                var locals = ArrowScope(ctx, fact?.Parameters ?? parameters, record, arrow, null, null, [], null);
                if (ctx.Policy is not null)
                {
                    if (owner.Facts is { } group && fact?.HeadPattern is { } head
                        && ctx.Bind(group.Union) is { } union)
                    {
                        var fields = ctx.VariantDomainOf(union)?.PayloadOf(fact.Name);
                        var payload = fields?.ToDictionary(field => field.Name, field => new HashSet<string>(ctx.Tracked(field)));
                        BindPayloadPattern(locals, head, [], payload, union, ctx);
                    }
                    if (arrow.Guard is { } guard)
                        WalkExpression(guard, null, ctx, locals, null, diagnostics);
                    WalkChecks(arrow.Checks, null, ctx, locals, diagnostics);
                }
                if (arrow.Target is { } target)
                {
                    if (ctx.Policy is not null && record is not null && owner.Block.TargetField is { } governed
                        && record.Fields.FirstOrDefault(field => field.Name == governed) is { } field)
                        CheckFieldValue(record, field, target, ctx, locals, diagnostics);
                    WalkExpression(target, null, ctx, locals, null, diagnostics);
                }
                if (record is not null && !arrow.Updates.IsEmpty)
                    CheckFieldAssignments(record.Name, arrow.Updates, null, ctx, locals, diagnostics);
                foreach (var value in arrow.WrittenValues)
                    WalkExpression(value, null, ctx, locals, null, diagnostics);
            }
        }

        return diagnostics;
    }

    private static bool HasAnyTagDeclaration(BoundModule hir, SymbolTable? symbols)
    {
        foreach (var decl in hir.Declarations)
            if (decl is BoundTagDecl) return true;
        foreach (var m in hir.Analysis.BuiltOver)
            if (VariantDomains.TryModuleSyntax(m) is { } syntax
                && syntax.Declarations.OfType<TagDeclarationSyntax>().Any())
                return true;
        if (symbols is not null)
            foreach (var entry in symbols.AllTypes)
                if (entry.Syntax is TagDeclarationSyntax) return true;
        return false;
    }

    private static void CheckUnknownTagReferences(BoundModule hir, TaintContext? ctx, List<Diagnostic> diagnostics)
    {
        foreach (var (tag, _) in hir.TagApplications())
            if (ctx?.HasTag(tag.Name) != true)
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownTagReference,
                    $"Unknown tag '@{tag.Name}': no tag named '{tag.Name}' is declared in this module or imported. "
                    + $"Declare it with `tag {tag.Name}`, or import it.",
                    DiagnosticSeverity.Error,
                    tag.Location));
    }

    private sealed class TaintContext
    {
        private readonly BoundModule _hir;
        private readonly IReadOnlyCollection<string>? _protectedTags;
        private readonly TraitProtection? _protectedTraits;
        private readonly SymbolTable? _symbols;
        private readonly string _moduleName;
        private readonly IReadOnlyDictionary<string, SymbolTable>? _allTables;
        private readonly Dictionary<string, TaintContext> _moduleContexts;
        private readonly Dictionary<string, string> _tagKeys = new(StringComparer.Ordinal);

        public Destinations? Policy { get; set; }
        public ImmutableArray<string> SourceOf(BoundRecordDecl record, string trait, string field)
        {
            foreach (var listed in record.TraitsIn(_hir))
                if (listed.Module.Name + "." + listed.Trait.Name == trait)
                    return record.SourceOf(listed.Trait, field);
            return [];
        }

        public BoundRecordDecl? Record(string name) => _hir.Declaration<BoundRecordDecl>(name);

        private HashSet<string>? _growingTypes;
        public bool GrowsRecursively(string name) =>
            (_growingTypes ??= new(SurfaceRulesAnalyzer.GrowingGenericTypes(_hir), StringComparer.Ordinal)).Contains(name);

        public string Key(string name)
        {
            if (_tagKeys.TryGetValue(name, out var key)) return key;
            var owner = _hir.ResolveTag(name)?.Module.Name ?? ModuleName;
            return _tagKeys[name] = owner + "." + name;
        }

        public string Key(BoundTag tag) => HidesValues ? tag.Site :
            ContextForModule(_hir.TagAsWritten(tag).Scope.Name).Key(tag.Name);

        public string Key(TagApplicationSyntax tag) => HidesValues ? TagBindings.Site(tag.Node, tag.Name ?? "") :
            ContextForModule(ModuleSyntax.Of(tag.Node.Tree)?.Name ?? ModuleName).Key(tag.Name ?? "");

        public IEnumerable<string> Tracked(IEnumerable<BoundTag> tags) => tags.Select(Key).Where(IsPropagating);
        public IEnumerable<string> Tracked(VariantField field) => field.Tags.Select(Key).Where(IsPropagating);
        private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _fieldTagsCache = new();
        private readonly Dictionary<BoundTypeIdentity, Dictionary<string, HashSet<string>>> _boundFieldTagsCache = new();
        private readonly Dictionary<string, HashSet<string>> _containmentTagsCache = new();
        private VariantDomains.InjectionScope? _injectionScope;

        public Dictionary<(string Module, string Name), HashSet<string>> OutputTagsCache { get; }

        public HashSet<(string Module, string Name)> InProgress { get; }

        public string ModuleName => _moduleName;

        public ModuleAnalysis Analysis => _hir.Analysis;

        public SymbolTable? Symbols => _symbols;

        /// <summary>Whether this follows the values that a page hides, instead of the tags that propagate.</summary>
        public bool HidesValues => _protectedTags is not null;

        public TaintContext(
            BoundModule hir,
            SymbolTable? symbols,
            IReadOnlyDictionary<string, SymbolTable>? allModuleTables,
            IReadOnlyCollection<string>? protectedTags = null,
            TraitProtection? protectedTraits = null)
        {
            _protectedTags = protectedTags;
            _protectedTraits = protectedTraits;
            _hir = hir;
            _symbols = symbols;
            _moduleName = hir.Name;
            _allTables = allModuleTables;
            _moduleContexts = new Dictionary<string, TaintContext> { [hir.Name] = this };
            OutputTagsCache = new Dictionary<(string Module, string Name), HashSet<string>>();
            InProgress = new HashSet<(string Module, string Name)>();
        }

        private TaintContext(
            BoundModule hir,
            SymbolTable? symbols,
            string moduleName,
            TaintContext sessionRoot)
        {
            _hir = hir;
            _symbols = symbols;
            _moduleName = moduleName;
            _protectedTags = sessionRoot._protectedTags;
            _protectedTraits = sessionRoot._protectedTraits;
            _allTables = sessionRoot._allTables;
            _moduleContexts = sessionRoot._moduleContexts;
            OutputTagsCache = sessionRoot.OutputTagsCache;
            InProgress = sessionRoot.InProgress;

            Policy = sessionRoot.Policy;
        }

        public TaintContext ContextForModule(string moduleName)
        {
            if (_moduleContexts.TryGetValue(moduleName, out var cached))
                return cached;
            if (string.Equals(moduleName, _hir.Name, StringComparison.Ordinal))
                return this;
            var targetMod = _hir.Analysis.ModuleNamed(moduleName);
            if (targetMod is null)
                return this;

            SymbolTable? table = null;
            if (_allTables is not null)
                _allTables.TryGetValue(moduleName, out table);

            var ctx = new TaintContext(_hir.Declaring(targetMod), table, moduleName, this);
            _moduleContexts[moduleName] = ctx;
            return ctx;
        }

        public void AddCheckPayloads(CheckedType type, Dictionary<string, HashSet<string>> flow)
        {
            foreach (var check in type.Checks)
                AddPayload(_hir.CheckOf(check).Rejects, null, this, new LocalScope(), flow);
        }

        public BoundFunctionDecl? FindFunction(string name) =>
            _hir.Declaration<BoundFunctionDecl>(name);

        public BoundConstDecl? FindConstant(string name) =>
            _hir.Declaration<BoundConstDecl>(name);

        /// <summary>An example of the shape or entity <paramref name="owner"/>, with the context of its module.</summary>
        public (BoundExample Example, TaintContext Home)? FindExample(BoundType owner, string name)
        {
            if (Analysis.ResolvedDeclarationOf(owner) is not { Declaration: RecordDeclarationSyntax { Name: { } record } } declared)
                return null;
            var home = ContextForModule(declared.Module.Name);
            return home._hir.Declaration<BoundRecordDecl>(record)?.Examples.FirstOrDefault(each => each.Name == name) is { } example
                ? (example, home)
                : null;
        }

        /// <summary>The claim whose binder <paramref name="reference"/> reads.</summary>
        public BoundForall? ClaimOf(BoundReference reference) =>
            reference is BoundParameterReference { Synthesized: false }
            && reference.Syntax.FirstAncestor(SyntaxKind.VerifyForallBlock) is { } block
            && _hir.Node(block) is BoundForall claim && claim.Bindings.Any(binding => binding.Name == reference.Name)
                ? claim
                : null;

        public BoundType? Bind(WrittenType? type) =>
            type is null ? null : _hir.Analysis.BindType(type);

        public BoundType? Bind(BoundTypeRef? type) =>
            type is null ? null : type.Type ?? type.Bind(_hir.Analysis);

        public VariantDomain? VariantDomainOf(BoundType type) =>
            _hir.Analysis.VariantDomainOf(type, _injectionScope ??= _hir.Analysis.VariantInjectionScope());

        private Dictionary<BoundFunctionDecl, Dictionary<string, HashSet<string>>>[]? _payloads;

        public Dictionary<string, HashSet<string>>? ProtectedFlow(BoundFunctionDecl function, PayloadKind kind)
        {
            if (_protectedTags is null)
                return null;
            _payloads ??= [new(SameSyntax.Instance), new(SameSyntax.Instance)];
            var cache = _payloads[(int)kind];
            if (cache.TryGetValue(function, out var cached))
                return cached;

            // A recursive handler can read the same summary before the walk reaches a protected rejection.
            cache[function] = new() { [AnyPayload] = new(_protectedTags) };
            return cache[function] = PayloadFlow(function, this, kind);
        }

        public bool IsPropagating(string key)
        {
            if (_protectedTags is not null) return _protectedTags.Contains(key);
            var dot = key.LastIndexOf('.');
            return dot > 0 && ContextForModule(key.Substring(0, dot))._hir.ResolveTag(TagName(key))?.Declaration.Propagates == true;
        }

        public bool HasTag(string tagName) => _hir.ResolveTag(tagName) is not null;

        public (BoundType Owner, int Length)? ExampleRoot(BoundPath path)
        {
            if (path.Symbol is BoundExampleSymbol named)
                return (named.Owner, path.Parts.Length);
            if (path.Symbol is BoundMemberSymbol { ExampleOwner: { } owner })
                return (owner, Analysis.ExampleRoot(path.Parts)?.Length ?? 2);

            // A dotted call binds its receiver as a prefix without the call's member symbol.
            return path.Synthesized && path.Symbol is null
                && _hir.PathValueRootOf(path) is { Symbol: BoundExampleSymbol example } root
                ? (example.Owner, root.Parts)
                : null;
        }

        /// <summary>The fields of <paramref name="record"/> with the tags this analysis reads. A tag of the record
        /// protects the value of each field and does not propagate from it.</summary>
        public ImmutableArray<BoundField> FieldsOf(BoundRecordDecl record) =>
            _protectedTraits is null ? record.Fields : _protectedTraits.FieldsOf(_hir, record);

        public Dictionary<string, HashSet<string>>? GetFieldTags(string typeName)
        {
            if (_fieldTagsCache.TryGetValue(typeName, out var cached))
                return cached.Count > 0 ? cached : null;

            Dictionary<string, HashSet<string>> fieldTags;
            if (_symbols is not null)
            {
                var resolved = _symbols.ResolveType(typeName);
                fieldTags = PropagatingFieldTags(resolved?.Syntax, resolved?.ModuleName);
            }
            else if (_hir.Analysis.BindType(WrittenType.Simple(typeName)) is { } bound)
            {
                fieldTags = GetFieldTags(bound) ?? new Dictionary<string, HashSet<string>>();
            }
            else
            {
                fieldTags = new Dictionary<string, HashSet<string>>();
            }
            _fieldTagsCache[typeName] = fieldTags;
            return fieldTags.Count > 0 ? fieldTags : null;
        }

        public Dictionary<string, HashSet<string>>? GetFieldTags(BoundType type)
        {
            if (_boundFieldTagsCache.TryGetValue(type.Identity, out var cached))
                return cached.Count > 0 ? cached : null;

            Dictionary<string, HashSet<string>> fieldTags;
            if (type.Identity is BoundTypeIdentity.Case @case
                && _hir.Analysis.UnionOfCase(type) is { } union)
            {
                var payload = _hir.Analysis.VariantDomainOf(union, _injectionScope ??= _hir.Analysis.VariantInjectionScope())
                    ?.PayloadOf(@case.CaseName);
                fieldTags = PropagatingFieldTags(
                    payload is null ? new Dictionary<string, HashSet<string>>() : CollectFieldTags(payload),
                    _hir.Analysis.DeclaringModuleOf(union)?.Name);
            }
            else
            {
                var declaration = _hir.Analysis.ResolvedDeclarationOf(type);
                fieldTags = PropagatingFieldTags(declaration?.Declaration, declaration?.Module.Name);
            }
            _boundFieldTagsCache[type.Identity] = fieldTags;
            return fieldTags.Count > 0 ? fieldTags : null;
        }

        private Dictionary<string, HashSet<string>> PropagatingFieldTags(
            DeclarationSyntax? declaration, string? declaringModule)
        {
            var defining = declaringModule is null ? this : ContextForModule(declaringModule);
            return PropagatingFieldTags(declaration switch
            {
                RecordDeclarationSyntax record when _protectedTags is null => CollectFieldTags(record.Fields),
                RecordDeclarationSyntax { Name: { } name } when defining._hir.Declaration<BoundRecordDecl>(name) is { } declared =>
                    CollectFieldTags(defining.FieldsOf(declared)),
                TraitDeclarationSyntax trait when Policy is not null => CollectFieldTags(trait.Fields),
                TraitDeclarationSyntax { Name: { } name } when _protectedTraits is not null
                    && defining._hir.Declaration<BoundTraitDecl>(name) is { } trait =>
                    _protectedTraits.FieldsOf(defining._moduleName, trait).Distinct().ToDictionary(field => field, _ => new HashSet<string>(_protectedTags!)),
                _ => new Dictionary<string, HashSet<string>>(),
            }, declaringModule);
        }

        private Dictionary<string, HashSet<string>> PropagatingFieldTags(
            Dictionary<string, HashSet<string>> rawFieldTags, string? declaringModule)
        {
            // Filter to propagating tags, judged where the type is defined.
            var definingCtx = declaringModule is not null ? ContextForModule(declaringModule) : this;
            var fieldTags = new Dictionary<string, HashSet<string>>();
            foreach (var pair in rawFieldTags)
            {
                var propagating = new HashSet<string>();
                foreach (var tag in pair.Value)
                    if (definingCtx.IsPropagating(tag))
                        propagating.Add(tag);
                if (propagating.Count > 0)
                    fieldTags[pair.Key] = propagating;
            }
            return fieldTags;
        }

        public IReadOnlyList<VariantField>? GetVariantFields(BoundCall call, string typeName, string variantName)
        {
            if (call.Target is BoundVariantSymbol variantSym
                && VariantDomainOf(variantSym.Owner)?.PayloadOf(variantSym.Name) is { } boundFields)
                return boundFields;
            if (_symbols is not null)
                return VariantDomains
                    .DomainOf(_symbols.ResolveType(typeName, includeErrorTypes: true), _symbols)
                    ?.PayloadOf(variantName);
            return _hir.Analysis.BindType(WrittenType.Simple(typeName)) is { } bound
                ? VariantDomainOf(bound)?.PayloadOf(variantName)
                : null;
        }

        public IReadOnlyList<VariantField>? ProtectedPayload(BoundCall call) =>
            _protectedTags is not null && call.Target is BoundVariantSymbol variant
                ? VariantDomainOf(variant.Owner)?.PayloadOf(variant.Name)
                : null;

        public BoundType? CaseType(BoundType union, string name) =>
            Analysis.CaseTypeOf(union, name, _injectionScope ??= Analysis.VariantInjectionScope());

        public Dictionary<SyntaxNode, LocalScope> ProtectedFoldBinders { get; } = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

        public HashSet<string> ChildFieldTags(StructuralFold fold, BoundExpr subject)
        {
            var tags = new HashSet<string>();
            var cases = fold.Shape is null ? new HashSet<string?>(fold.InputNodes(_hir, subject)
                .Select(node => node.Case), StringComparer.Ordinal) : null;
            if (cases?.Contains(null) == true) cases = null;
            foreach (var item in fold.Children)
            {
                if (item.Value.Length == 0 || cases?.Contains(item.Key) == false) continue;
                var owner = fold.Shape is not null ? fold.Input : CaseType(fold.Input, item.Key);
                if (owner is null || GetFieldTags(owner) is not { } fields) continue;
                foreach (var child in item.Value)
                    if (fields.TryGetValue(child.Field, out var direct))
                        tags.UnionWith(direct);
            }
            return tags;
        }

        public HashSet<string> Contents(BoundType? type)
        {
            var tags = new HashSet<string>();
            var seen = new HashSet<BoundTypeIdentity>();
            Visit(type);
            return tags;

            void Visit(BoundType? held)
            {
                if (held is null) return;
                foreach (var argument in held.TypeArguments) Visit(argument);
                if (!seen.Add(held.Identity)) return;
                if (Analysis.ResolveBaseType(held)?.Base is { } underlying)
                    Visit(underlying);
                if (Analysis.ResolvedDeclarationOf(held) is not { } declaration) return;
                var home = ContextForModule(declaration.Module.Name);
                if (declaration.Declaration is RecordDeclarationSyntax or TraitDeclarationSyntax)
                    foreach (var field in home.Record(declaration.Name) is { } shape ? home.FieldsOf(shape)
                        : home._hir.Declaration<BoundTraitDecl>(declaration.Name)?.Fields ?? [])
                    {
                        tags.UnionWith(home.Tracked(field.Tags));
                        Visit(Analysis.MemberTypeOf(held, field.Name));
                    }
                else if (home.VariantDomainOf(held) is { } domain)
                    foreach (var variant in domain.EffectiveVariants)
                    {
                        if (variant.TypeCase is { } member) Visit(home.Bind(member));
                        foreach (var field in variant.Fields)
                        {
                            tags.UnionWith(home.Tracked(field));
                            Visit(home.Bind(field.Type));
                        }
                    }
            }
        }

        public HashSet<string> GetContainmentTags(string typeName)
        {
            if (_containmentTagsCache.TryGetValue(typeName, out var cached))
                return cached;

            var tags = new HashSet<string>();
            // The guide hides individual fields when it spells a record. Only a read projects the tag onto a result.
            var fieldTags = _protectedTags is null ? GetFieldTags(typeName) : null;
            if (fieldTags is not null)
            {
                foreach (var fieldTagSet in fieldTags.Values)
                    tags.UnionWith(fieldTagSet);
            }
            _containmentTagsCache[typeName] = tags;
            return tags;
        }

        private Dictionary<string, HashSet<string>> CollectFieldTags(
            ImmutableArray<BoundField> fields)
        {
            var fieldTags = new Dictionary<string, HashSet<string>>();
            foreach (var field in fields)
            {
                if (field.Tags.Length > 0)
                    fieldTags[field.Name] = new HashSet<string>(field.Tags.Select(Key));
            }
            return fieldTags;
        }

        private Dictionary<string, HashSet<string>> CollectFieldTags(
            IReadOnlyList<FieldDeclarationSyntax> fields)
        {
            var fieldTags = new Dictionary<string, HashSet<string>>();
            foreach (var field in fields)
            {
                if (field.Name is { } name && field.Tags.Count > 0)
                    fieldTags[name] = new HashSet<string>(field.Tags.Select(Key));
            }
            return fieldTags;
        }

        private Dictionary<string, HashSet<string>> CollectFieldTags(
            IReadOnlyList<VariantField> fields)
        {
            var fieldTags = new Dictionary<string, HashSet<string>>();
            foreach (var field in fields)
            {
                if (field.Tags.Count > 0)
                    fieldTags[field.Name] = new HashSet<string>(field.Tags.Select(Key));
            }
            return fieldTags;
        }
    }

    private static LocalScope ArrowScope(TaintContext context, IEnumerable<BoundParameter> parameters,
        BoundRecordDecl? record, BoundTransitionArrow? arrow, IReadOnlyDictionary<string, BoundExpr>? arguments,
        ProtectedResults.ProtectedState? carried, IReadOnlyCollection<string> protectedTags,
        Dictionary<string, HashSet<string>>? payloadTags)
    {
        var locals = new LocalScope();
        if (record is not null)
            foreach (var field in context.FieldsOf(record))
            {
                var tags = new HashSet<string>(context.Tracked(field.Tags));
                if (carried?.Has(field.Name) == true)
                    tags.UnionWith(protectedTags);
                var type = context.Bind(field.Type);
                locals.Bind(field.Name, context.Policy is null ? tags : [.. tags, .. context.Contents(type)], tags, type);
            }
        if (arrow is { SourcePatterns.Length: > 0 })
        {
            var direct = new HashSet<string>();
            if (carried?.Whole == true || record?.Transitions?.TargetField is { } field && carried?.Has(field) == true)
                direct.UnionWith(protectedTags);
            var payload = record is null ? payloadTags : null;
            foreach (var source in arrow.SourcePatterns)
                BindPayloadPattern(locals, source, direct, payload, source.Slot, context);
        }
        foreach (var parameter in parameters)
        {
            var tags = new HashSet<string>(context.Tracked(parameter.Tags));
            if (arguments is not null && arguments.TryGetValue(parameter.Name, out var value))
                tags.UnionWith(InferExpressionTags(value, null, context, new LocalScope()));
            var type = context.Bind(parameter.Type);
            locals.Bind(parameter.Name, context.Policy is null ? tags : [.. tags, .. context.Contents(type)], tags, type);
        }
        return locals;
    }

    private static void BindPayloadPattern(LocalScope scope, BoundPattern pattern, HashSet<string> direct,
        Dictionary<string, HashSet<string>>? payload, BoundType? type, TaintContext context)
    {
        if (payload is not { Count: > 0 })
        {
            BindArmPattern(pattern, direct, direct, type, context, scope);
            return;
        }
        var tags = new HashSet<string>(direct);
        foreach (var carried in payload.Values)
            tags.UnionWith(carried);
        BindArmPattern(pattern, tags, tags, type, context, scope);
        if (pattern is BoundAsPattern binding)
            scope.FactPayload = (binding.Name, payload);
        foreach (var position in pattern.Case.Positions)
        {
            if (position.Field is not { } field)
                continue;
            var selected = new HashSet<string>(direct);
            if (payload.TryGetValue(field.Name, out var carried))
                selected.UnionWith(carried);
            selected.UnionWith(context.Tracked(field));
            BindArmPattern(position.Pattern, selected, selected, position.Pattern.Slot, context, scope);
        }
    }

    private static void AnalyzeFunction(
        BoundFunctionDecl func,
        TaintContext ctx,
        List<Diagnostic> diagnostics)
    {

        if (func.Body is null)
            return;

        var declaredReturnTags = func.ReturnTags.Length > 0
            ? new HashSet<string>(func.ReturnTags.Select(ctx.Key))
            : null;

        // Let-bound locals carry inferred tags so rebinding can't launder taint.
        var locals = ctx.Policy?.Summarizing == true ? ParameterScope(func, ctx) : new LocalScope();
        if (ctx.Policy is not null)
            WalkChecks(func.Checks, func, ctx, locals, diagnostics);
        WalkBlock(func.Body, isReturnPosition: true, func, ctx, locals, declaredReturnTags, diagnostics);
    }

    private static void WalkBlock(
        BoundBlock block,
        bool isReturnPosition,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        foreach (var stmt in block.Statements)
            WalkStatement(stmt, func, ctx, locals, declaredReturnTags, diagnostics);

        if (block.Result is null)
            return;

        WalkExpression(block.Result, func, ctx, locals, declaredReturnTags, diagnostics);
        if (isReturnPosition && func is not null && declaredReturnTags is not null)
        {
            CheckReturnPath(block.Result, func, ctx, locals, declaredReturnTags, diagnostics);
        }
    }

    private static void WalkMatchStatement(
        BoundMatch match,
        bool isReturnPosition,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        WalkExpression(match.Subject, func, ctx, locals, declaredReturnTags, diagnostics);
        var subject = InferMatchSubject(match, func, ctx, locals);
        foreach (var arm in match.Arms)
        {
            var armScope = ArmScope(subject, arm, ctx, locals);
            if (arm.Guard is not null)
                WalkExpression(arm.Guard, func, ctx, armScope, declaredReturnTags, diagnostics);
            switch (HirBinder.Unwrap(arm.Body))
            {
                case BoundBlock { Form: BoundBlockForm.Block } armBlock:
                    WalkBlock(armBlock, isReturnPosition, func, ctx,
                        armScope, declaredReturnTags, diagnostics);
                    break;

                case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner }
                    when HirBinder.Unwrap(inner) is BoundMatch nested:
                    WalkMatchStatement(nested, isReturnPosition, func, ctx,
                        armScope, declaredReturnTags, diagnostics);
                    break;

                case BoundBlock { Form: BoundBlockForm.Statement, Statements: [var stmt] }:
                    WalkStatement(stmt, func, ctx, armScope, declaredReturnTags, diagnostics);
                    break;

                case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }:
                    WalkExpression(expr, func, ctx, armScope, declaredReturnTags, diagnostics);
                    break;

                default:
                    WalkExpression(arm.Body, func, ctx, armScope, declaredReturnTags, diagnostics);
                    break;
            }
        }
    }

    private static void WalkStatement(
        BoundStmt stmt,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        switch (stmt)
        {
            case BoundLet let:
                WalkExpression(let.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                BindLet(let, func, ctx, locals);
                break;

            case BoundReturn ret:
                WalkExpression(ret.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                if (func is not null && declaredReturnTags is not null)
                    CheckReturnPath(ret.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BoundIf ifs:
                WalkExpression(ifs.Condition, func, ctx, locals, declaredReturnTags, diagnostics);
                // Branch-local lets must not leak out: each branch walks a copy.
                WalkBlock(ifs.Then, isReturnPosition: true, func, ctx,
                    new LocalScope(locals), declaredReturnTags, diagnostics);
                if (ifs.Else is not null)
                    WalkBlock(ifs.Else, isReturnPosition: true, func, ctx,
                        new LocalScope(locals), declaredReturnTags, diagnostics);
                break;

            case BoundReject rejectStmt:
                WalkExpression(rejectStmt.Error, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BoundEmit emitStmt:
                WalkExpression(emitStmt.Event, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BoundExpressionStatement exprStmt when HirBinder.Unwrap(exprStmt.Expression) is BoundMatch stmtMatch:
                WalkMatchStatement(stmtMatch, isReturnPosition: true, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BoundExpressionStatement exprStmt:
                WalkExpression(exprStmt.Expression, func, ctx, locals, declaredReturnTags, diagnostics);
                break;
        }
    }

    private static void WalkExpression(
        BoundNode node,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        var current = node is BoundExpr boundExpr ? HirBinder.Unwrap(boundExpr) : node;
        switch (current)
        {
            case BoundBlock { Form: BoundBlockForm.Block } block:
                WalkBlock(block, isReturnPosition: false, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }:
                WalkExpression(expr, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            // `_ => return expr` — the arm exits the function: a real return path.
            case BoundBlock { Form: BoundBlockForm.Statement, Statements: [var stmt] }:
                WalkStatement(stmt, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BoundRecord construct:
                CheckFieldAssignments(construct.Written.Head, construct.Fields,
                    func, ctx, locals, diagnostics, targetType: ctx.Policy is null ? construct.Type
                        : FieldNameAnalyzer.PayloadCaseOf(construct, ctx.Analysis) ?? construct.Type);
                foreach (var assignment in construct.Fields)
                    foreach (var child in HirWalk.EvaluatedChildren(assignment))
                        WalkExpression(child, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BoundCall call:
                ctx.Policy?.Call(call, func, ctx, locals, diagnostics);
                CheckVariantConstructionArgs(call, func, ctx, locals, diagnostics);
                WalkExpression(call.Callee, func, ctx, locals, declaredReturnTags, diagnostics);
                foreach (var arg in call.Arguments)
                {
                    if (HirBinder.Unwrap(arg) is BoundLambda lambda)
                    {
                        WalkLambda(lambda, CallbackScope(call, lambda, func, ctx, locals),
                            func, ctx, declaredReturnTags, diagnostics);
                    }
                    else
                    {
                        WalkExpression(arg, func, ctx, locals, declaredReturnTags, diagnostics);
                    }
                }
                break;

            case BoundLambda standaloneLambda:
                WalkLambda(standaloneLambda, LambdaScope(standaloneLambda, [], locals, ctx),
                    func, ctx, declaredReturnTags, diagnostics);
                break;

            case BoundWith with:
                WalkExpression(with.Base, func, ctx, locals, declaredReturnTags, diagnostics);
                if ((HirBinder.Unwrap(with.Base).Type ?? with.Type)?.Identity is BoundTypeIdentity.Declared declared)
                    CheckFieldAssignments(declared.Name, with.Updates,
                        func, ctx, locals, diagnostics, ctx.ContextForModule(declared.ModuleName), with.Base.Type ?? with.Type);
                foreach (var update in with.Updates)
                {
                    foreach (var child in HirWalk.EvaluatedChildren(update))
                        WalkExpression(child, func, ctx, locals, declaredReturnTags, diagnostics);
                }
                break;

            case BoundMatch match:
                WalkExpression(match.Subject, func, ctx, locals, declaredReturnTags, diagnostics);
                var matchSubject = InferMatchSubject(match, func, ctx, locals);
                foreach (var arm in match.Arms)
                {
                    var armScope = ArmScope(matchSubject, arm, ctx, locals);
                    if (arm.Guard is not null)
                        WalkExpression(arm.Guard, func, ctx, armScope, declaredReturnTags, diagnostics);
                    if (HirBinder.Unwrap(arm.Body) is BoundBlock { Form: BoundBlockForm.Block } armBlock)
                        WalkBlock(armBlock, isReturnPosition: false, func, ctx,
                            armScope, declaredReturnTags, diagnostics);
                    else
                        WalkExpression(arm.Body, func, ctx, armScope, declaredReturnTags, diagnostics);
                }
                break;

            case BoundTable table:
            {
                var columns = InferTableColumns(table, func, ctx, locals);
                foreach (var row in table.Rows)
                    WalkExpression(row.Result, func, ctx, RowScope(columns, row, ctx, locals),
                        declaredReturnTags, diagnostics);
                break;
            }

            default:
                foreach (var child in HirWalk.EvaluatedChildren(current))
                    WalkExpression(child, func, ctx, locals, declaredReturnTags, diagnostics);
                break;
        }
    }

    private sealed record ChildResults(StructuralFold Fold, HashSet<string> Tags, Func<string, HashSet<string>> Read, HashSet<string> Inherited);

    private readonly record struct MatchSubject(
        HashSet<string> Tags,
        HashSet<string> DirectTags,
        BoundType? Type,
        RejectionHandling? Handled = null,
        Dictionary<string, HashSet<string>>? RejectionTags = null,
        Func<string, HashSet<string>>? Select = null,
        ChildResults? Results = null);

    private static MatchSubject InferMatchSubject(
        BoundMatch match,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals)
    {
        var handling = match.Handled;
        var subject = new MatchSubject(InferExpressionTags(match.Subject, func, ctx, locals),
            InferDirectTags(match.Subject, func, ctx, locals),
            ResolveSubjectType(match.Subject, func, ctx, locals),
            handling,
            handling is null ? null : InferRejectionTags(match.Subject, func, ctx, locals),
            !locals.TracksFields(ctx) && match.Fold is null ? null : field => Project(match.Subject, field, func, ctx, locals));
        if (match.Fold is not { } fold) return subject;

        // Any case can occur below a protected child, even if its parent ignores the result.
        var inherited = ctx.ChildFieldTags(fold, match.Subject);
        subject.Tags.UnionWith(inherited);
        var whole = new HashSet<string>();
        return SolveFold(ctx, fold.Result, whole, subject.Tags, _ => [],
            read => subject with { Results = new ChildResults(fold, whole, read, inherited) },
            (iteration, path) =>
            {
                var tags = new HashSet<string>();
                foreach (var arm in match.Arms)
                {
                    if (HirBinder.Unwrap(arm.Body) is not BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } result })
                        continue;
                    tags.UnionWith(ReturnedTags(result, path, func, ctx, ArmScope(iteration, arm, ctx, locals)));
                }
                return tags;
            });
    }

    private static Dictionary<string, HashSet<string>> InferRejectionTags(
        BoundExpr subject,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals)
    {
        if (HirBinder.Unwrap(subject) is not BoundCall call)
            return [];
        if (AppliedCallee(call, ctx) is { Callee.IsExtern: false } applied
            && applied.Context.ProtectedFlow(applied.Callee, PayloadKind.Rejection) is { Count: > 0 } flow)
            return flow.ToDictionary(pair => pair.Key,
                pair => ExpandSummaryAtCallSite(pair.Value, applied.Arguments, func, ctx, locals), StringComparer.Ordinal);

        var tags = new HashSet<string>();
        if (call.Receiver is { } receiver)
            tags.UnionWith(InferExpressionTags(receiver, func, ctx, locals));
        else if (HirBinder.Unwrap(call.Callee) is BoundMemberAccess member)
            tags.UnionWith(InferExpressionTags(member.Object, func, ctx, locals));
        foreach (var argument in call.Arguments)
            tags.UnionWith(InferExpressionTags(argument, func, ctx, locals));
        var carried = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal) { [AnyPayload] = tags };
        if (ctx.HidesValues && !call.Synthesized && LandingSites.AliasCalled(call.Syntax, ctx.Analysis) is { } alias)
            ctx.ContextForModule(alias.Declaring.Name).AddCheckPayloads(CheckedType.Of(alias.Alias), carried);
        return carried;
    }

    private static LocalScope ArmScope(
        MatchSubject subject,
        BoundMatchArm arm,
        TaintContext ctx,
        LocalScope locals)
    {
        var scope = new LocalScope(locals, projectFields: subject.Results is not null);
        if (subject.Handled is { } handling)
        {
            if (arm.Pattern is BoundAsPattern { Inner: BoundWildcardPattern, Binder: var value })
                scope.Bind(value.Name,
                    new HashSet<string>(subject.Tags),
                    new HashSet<string>(subject.DirectTags),
                    subject.Type ?? handling.SuccessType(ctx.Analysis));
            else if (arm.Pattern is BoundAsPattern || arm.Pattern.Case.WrittenName is null)
            {
                var owner = RejectionSites.ArmOwner(handling, arm.Pattern.Syntax) ?? handling;
                var domain = ctx.Analysis.ErrorDomainOf(owner);
                var fields = RejectionFields(arm.Pattern, domain, subject.RejectionTags!, ctx);
                var tags = new HashSet<string>();
                foreach (var carried in fields.Values)
                    tags.UnionWith(carried);
                if (arm.Pattern is BoundAsPattern binding)
                    scope.Bind(binding.Name, tags, tags, binding.Binder.Type ?? ctx.Bind(owner.Errors), fields);
                BindVariantPattern(arm.Pattern.Case, tags, ctx.Bind(owner.Errors), ctx, scope, domain, fields);
            }
            return scope;
        }
        BindTopPattern(arm.Pattern, subject, ctx, scope);
        if (subject.Results is { } results)
        {
            foreach (var (binder, route) in results.Fold.ChildBindings(arm.Pattern))
            {
                // The field protects every projection. Its contents contribute only through the child result.
                var protection = scope.GetDirectTags(binder.Name);
                HashSet<string> Select(string path)
                {
                    if (route == StructuralFold.Route.List && path is Cardinality or MappedCount) return new(protection);
                    var tags = route == StructuralFold.Route.Direct ? results.Read(path)
                        : path.StartsWith(Element + "|", StringComparison.Ordinal)
                            ? results.Read(path.Substring(Element.Length + 1)) : new(results.Tags);
                    tags.UnionWith(protection);
                    return tags;
                }

                var tags = new HashSet<string>(results.Tags);
                tags.UnionWith(protection);
                scope.Bind(binder.Name, tags, tags, binder.Type, select: Select);
            }

            // Keep the bindings from the return analysis, including the let values in scope at the fold.
            if (ctx.HidesValues)
                foreach (var binder in arm.Pattern.Binders)
                    if (scope.TryGetTags(binder.Name, out var tags) && tags.Any(ctx.IsPropagating))
                        ctx.ProtectedFoldBinders[binder.Syntax] = scope;
        }
        return scope;
    }

    private static List<MatchSubject> InferTableColumns(
        BoundTable table,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals) =>
        table.Inputs
            .Select(column => new MatchSubject(
                InferExpressionTags(column, func, ctx, locals),
                InferDirectTags(column, func, ctx, locals),
                ResolveSubjectType(column, func, ctx, locals),
                Select: !locals.TracksFields(ctx) ? null : field => Project(column, field, func, ctx, locals)))
            .ToList();

    private static LocalScope RowScope(
        List<MatchSubject> columns,
        BoundTableRow row,
        TaintContext ctx,
        LocalScope locals)
    {
        var scope = new LocalScope(locals);
        for (var i = 0; i < row.Patterns.Length && i < columns.Count; i++)
            BindTopPattern(row.Patterns[i], columns[i], ctx, scope);
        return scope;
    }

    private static void BindTopPattern(BoundPattern pattern, MatchSubject subject, TaintContext ctx, LocalScope scope)
    {
        if (pattern is not BoundAsPattern && pattern.WrittenName is not null) return;
        var select = subject.Select;
        if (subject.Results is { } results && select is { } project)
        {
            var prefix = FoldNode + (results.Fold.Shape is null ? MatchArmSubsumption.VariantName(pattern) : "") + "|";
            select = field => [.. results.Inherited, .. project(prefix + field)];
        }
        BindArmPattern(pattern, subject.Tags, subject.DirectTags, subject.Type, ctx, scope, select, foldRoot: subject.Results is not null);
    }

    private static BoundType? ResolveSubjectType(
        BoundExpr subject,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals)
    {
        var core = HirBinder.Unwrap(subject);
        if (core is BoundReference { SelfObject: null } reference)
            return DeclaredTypeOf(reference.Name, func, ctx, locals) ?? core.Type;

        if (core.Type is { } typed)
            return typed;

        return core switch
        {
            BoundCall call when AppliedCallee(call, ctx) is { } applied =>
                applied.Context.Bind(applied.Callee.ReturnType),
            // An update yields its base's type, so a chained `with` resolves.
            BoundWith with => ResolveSubjectType(with.Base, func, ctx, locals),
            BoundMemberAccess member when ResolveSubjectType(member.Object, func, ctx, locals) is { } objectType =>
                ctx.Analysis.MemberTypeOf(objectType, member.Member),
            _ => null,
        };
    }

    private static BoundType? LetType(
        BoundLet let, BoundFunctionDecl? func, TaintContext ctx, LocalScope locals) =>
        let.Annotation is not null
            ? ctx.Bind(let.Annotation)
            : let.Type ?? ResolveSubjectType(let.Value, func, ctx, locals);

    private static void BindArmPattern(
        BoundPattern pattern,
        HashSet<string> subjectTags,
        HashSet<string> subjectDirect,
        BoundType? subjectType,
        TaintContext ctx,
        LocalScope scope,
        Func<string, HashSet<string>>? select = null,
        bool foldRoot = false)
    {
        if (!foldRoot && select is { } project && subjectType is not null
            && pattern is BoundVariantPattern or BoundRecordPattern
            && MatchArmSubsumption.VariantName(pattern) is { } variantName
            && ctx.VariantDomainOf(subjectType)?.PayloadOf(variantName) is not null)
        {
            // Different cases can give the same field name to sets with different equality fields.
            select = path => project(path.EndsWith("|" + Cardinality, StringComparison.Ordinal)
                ? PayloadCase + variantName + "/" + path : path);
        }
        switch (pattern)
        {
            case BoundAsPattern binding:
                BindName(binding.Binder);
                BindArmPattern(binding.Inner, subjectTags, subjectDirect, subjectType, ctx, scope, select);
                break;

            case BoundBinderPattern binder:
                BindName(binder);
                break;

            case BoundSomePattern some:
                var item = select?.Invoke(Element) ?? subjectTags;
                BindArmPattern(some.Value, item, subjectDirect, some.Value.Slot, ctx, scope,
                    select is null ? null : path => select(Element + "|" + path));
                break;

            // Variant destructuring: `Type.Variant(p, ...)` or bare `Variant(p, ...)`.
            case BoundVariantPattern { Payload.Length: > 0 } variant:
                BindVariantPattern(variant, subjectTags, subjectType, ctx, scope, select: select);
                break;

            case BoundRecordPattern { Scalar: null } record
                when (record.Head is { } head ? head.Type : record.Slot ?? subjectType) is { } read:
                var owner = read.Identity is BoundTypeIdentity.Case ? read : ctx.Analysis.ResolveBaseType(read)?.Base ?? read;
                foreach (var field in record.Fields)
                {
                    BoundType? held = owner;
                    var steps = new List<string>();
                    foreach (var name in field.Path)
                    {
                        steps.Add(select is null ? name : Qualify(held, name, ctx));
                        held = held is null ? null : ctx.Analysis.MemberTypeOf(held, name);
                    }
                    var path = string.Join("|", steps);
                    var tags = select?.Invoke(path) ?? new HashSet<string>(subjectTags);
                    tags.UnionWith(FieldTags(owner, field.Path, ctx));
                    BindArmPattern(field.Pattern, tags, tags, held, ctx, scope,
                        select is null ? null : name => select(path + "|" + name));
                }
                break;

            case BoundRecordPattern record:
                BindVariantPattern(record, subjectTags, subjectType, ctx, scope, select: select);
                break;
        }

        void BindName(BoundBinderPattern binder)
        {
            var type = binder.Type ?? binder.Slot ?? subjectType;
            var whole = new HashSet<string>(subjectTags);
            if (scope.TracksFields(ctx)) whole.UnionWith(ctx.Contents(type));
            scope.Bind(binder.Name, whole, new(subjectDirect), type, select: select);
        }
    }

    private static void BindVariantPattern(
        BoundPattern pattern,
        HashSet<string> subjectTags,
        BoundType? subjectType,
        TaintContext ctx,
        LocalScope scope,
        VariantDomain? errors = null,
        Dictionary<string, HashSet<string>>? payload = null,
        Func<string, HashSet<string>>? select = null)
    {
        var variant = pattern switch
        {
            BoundVariantPattern vp => vp.Variant,
            BoundRecordPattern { Head: not null } rp => rp.WrittenTypeName.Split('.')[^1],
            _ => null,
        };
        var owner = pattern.UnionOwner is { } written
            ? (pattern is BoundVariantPattern { Symbol: BoundVariantSymbol vs } ? vs.Owner : null)
              ?? ctx.Analysis.BindPatternQualifier(pattern.Syntax)
              ?? (subjectType?.Identity is BoundTypeIdentity.Declared { Name: var subjectName }
                  && string.Equals(written, subjectName, StringComparison.Ordinal)
                      ? subjectType
                      : null)
            : subjectType;
        var domain = errors ?? (owner is not null ? ctx.VariantDomainOf(owner) : null);
        var fields = variant is not null ? domain?.PayloadOf(variant) : null;
        var declaringModule = domain?.DeclaringModule;

        IEnumerable<(VariantField? Field, BoundPattern Pattern)> positions = pattern switch
        {
            BoundVariantPattern vp => vp.Payload
                .Select((argument, i) => (
                    Field: fields is not null && i < fields.Count ? fields[i] : (VariantField?)null,
                    Pattern: argument)),
            BoundRecordPattern rp => rp.Fields
                .Where(assignment => assignment.Path.Length == 1)
                .Select(assignment => (
                    Field: fields?.FirstOrDefault(f => string.Equals(f.Name, assignment.Path[0], StringComparison.Ordinal)),
                    Pattern: assignment.Pattern)),
            _ => Enumerable.Empty<(VariantField?, BoundPattern)>(),
        };

        var tagContext = declaringModule is { } declaring ? ctx.ContextForModule(declaring) : ctx;
        foreach (var (field, subPattern) in positions)
        {
            if (field is not null && payload?.TryGetValue(field.Name, out var carried) == true)
            {
                BindArmPattern(subPattern, carried, carried, tagContext.Bind(field.Type), ctx, scope);
                continue;
            }
            var tags = field is null || select is null ? subjectTags : select(field.Name);
            BoundType? fieldType = null;
            if (field is not null)
            {
                fieldType = tagContext.Bind(field.Type);
                foreach (var tagName in field.Tags.Select(tagContext.Key))
                {
                    if (!tagContext.IsPropagating(tagName))
                        continue;
                    if (ReferenceEquals(tags, subjectTags))
                        tags = new HashSet<string>(subjectTags);
                    tags.Add(tagName);
                }
            }

            BindArmPattern(subPattern, tags, tags, fieldType, ctx, scope,
                select is null || field is null ? null : name => [.. tagContext.Tracked(field), .. select(field.Name + "|" + name)]);
        }
    }

    private static CollectionOperationContract? Operation(BoundCall call) =>
        call.Callee.WrittenMemberAccess is (_, var name) && IntrinsicMemberCalls.IsReserved(name)
            ? IntrinsicCallSignatures.CollectionOperation(name) : null;

    private static LocalScope CallbackScope(BoundCall call, BoundLambda lambda, BoundFunctionDecl? func,
        TaintContext ctx, LocalScope locals)
    {
        var receiver = call.Receiver ?? (HirBinder.Unwrap(call.Callee) is BoundMemberAccess member ? member.Object : null);
        var project = locals.TracksFields(ctx);
        var step = receiver is null || !project ? Element : CallbackElement(receiver, func, ctx, locals);
        var elements = receiver is null ? [] : !project
            ? InferExpressionTags(receiver, func, ctx, locals)
            : Project(receiver, step, func, ctx, locals);
        Func<string, HashSet<string>>? select = receiver is null || !project ? null
            : path => Project(receiver, step + "|" + path, func, ctx, locals);
        if (Operation(call) is { CallbackKind: CollectionCallbackKind.Zip } && call.Arguments.Length == 2)
        {
            var right = call.Arguments[0];
            var other = !project ? InferExpressionTags(right, func, ctx, locals)
                : Project(right, Element, func, ctx, locals);
            return LambdaScope(lambda, other, locals, ctx, elements,
                path => Project(right, Element + "|" + path, func, ctx, locals), select);
        }
        if (!project || Operation(call) is not { CallbackKind: CollectionCallbackKind.Fold or CollectionCallbackKind.Reduce } operation)
            return LambdaScope(lambda, elements, locals, ctx, select: select);

        var seed = operation.SeedArgumentIndex;
        var initial = seed >= 0 && seed < call.Arguments.Length ? call.Arguments[seed] : null;
        var whole = initial is null ? new HashSet<string>(elements) : InferExpressionTags(initial, func, ctx, locals);
        return SolveFold(ctx, lambda.Parameters.FirstOrDefault().Type, whole, elements,
            path => initial is null ? select?.Invoke(path) ?? new(elements) : Project(initial, path, func, ctx, locals),
            read => LambdaScope(lambda, elements, locals, ctx, whole, select, read),
            (iteration, path) => LambdaResult(lambda, func, ctx, iteration, path));
    }

    private static TScope SolveFold<TScope>(TaintContext ctx, BoundType? resultType,
        HashSet<string> whole, HashSet<string> inputs, Func<string, HashSet<string>> seed,
        Func<Func<string, HashSet<string>>, TScope> bind, Func<TScope, string?, HashSet<string>> result)
    {
        var fields = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var solving = false;
        string? projection = null;

        // A fold can move data between fields over several steps. Solve only the paths it reads.
        HashSet<string> Read(string path)
        {
            if (fields.TryGetValue(path, out var known)) return new(known);
            // Only a dependency deeper than the field being solved can extend the path indefinitely.
            if (projection is not null && path.Count(c => c == '|') > projection.Count(c => c == '|')
                && RepeatsStep(resultType, path, ctx))
                return [.. whole.Concat(inputs).Select(Uncertain)];

            var tags = seed(path);
            fields.Add(path, tags);
            if (!solving) Solve();
            return new(tags);
        }

        void Solve()
        {
            solving = true;
            bool changed;
            do
            {
                var count = fields.Count;
                var iteration = bind(Read);
                changed = Include(whole, result(iteration, null));
                foreach (var field in fields.ToArray())
                {
                    projection = field.Key;
                    changed |= Include(field.Value, result(iteration, field.Key));
                }
                projection = null;
                changed |= count != fields.Count;
            } while (changed);
            solving = false;
        }

        static bool Include(HashSet<string> current, HashSet<string> next)
        {
            var count = current.Count;
            current.UnionWith(next);
            return current.Count != count;
        }

        Solve();
        return bind(Read);
    }

    private static HashSet<string> LambdaResult(BoundLambda lambda, BoundFunctionDecl? func, TaintContext ctx, LocalScope scope,
        string? path = null)
    {
        if (!lambda.HasBlockBody) return ReturnedTags(lambda.Body, path, func, ctx, scope);
        var output = new HashSet<string>();
        CollectReturnPathTags((BoundBlock)HirBinder.Unwrap(lambda.Body), true, func, ctx, scope, output, path);
        return output;
    }

    private static void WalkLambda(BoundLambda lambda, LocalScope scope, BoundFunctionDecl? func, TaintContext ctx,
        HashSet<string>? declaredReturnTags, List<Diagnostic> diagnostics)
    {
        // A return in the callback gives the callback's result.
        WalkExpression(lambda.Body, func, ctx, scope, lambda.HasBlockBody ? null : declaredReturnTags, diagnostics);
    }

    private static LocalScope LambdaScope(BoundLambda lambda, HashSet<string> elements, LocalScope locals,
        TaintContext ctx, HashSet<string>? accumulator = null, Func<string, HashSet<string>>? select = null,
        Func<string, HashSet<string>>? selectAccumulator = null)
    {
        var scope = new LocalScope(locals);
        for (var i = 0; i < lambda.Parameters.Length; i++)
        {
            var parameter = lambda.Parameters[i];
            var direct = i == 0 && accumulator is not null ? accumulator : elements;
            var whole = !scope.TracksFields(ctx) ? direct : new HashSet<string>(direct.Concat(ctx.Contents(parameter.Type)));
            scope.Bind(parameter.Name, whole, direct, parameter.Type, select: i == 0 && accumulator is not null ? selectAccumulator : select);
        }
        return scope;
    }

    private static void CheckReturnPath(
        BoundExpr returned,
        BoundFunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string> declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        var inferred = InferExpressionTags(returned, func, ctx, locals);

        foreach (var tag in inferred.OrderBy(t => t, StringComparer.Ordinal))
        {
            if (ctx.Policy is { } policy)
            {
                var blocked = false;
                foreach (var destination in declaredReturnTags)
                    blocked |= policy.Check(tag, new Destination(destination, func.Name + ".return"),
                        returned.Location, func, ctx, diagnostics);
                if (blocked) continue;
            }
            if (declaredReturnTags.Contains(KnownSource(tag)))
                continue;

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TagDeclassificationViolation,
                $"Propagating tag '@{TagName(tag)}' on the returned value violates the " +
                    $"declassification contract of function '{func.Name}': " +
                    $"its return type is not annotated with '@{TagName(tag)}'",
                DiagnosticSeverity.Error,
                returned.Location));
        }
    }

    private static void CheckFieldAssignments(
        string targetTypeName,
        IEnumerable<BoundExpr> assignments,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        List<Diagnostic> diagnostics,
        TaintContext? targetContext = null, BoundType? targetType = null)
    {
        // Check if the target shape has field-level tag annotations
        var targetFieldTags = (targetContext ?? ctx).GetFieldTags(targetTypeName);

        foreach (var assignment in assignments)
        {
            if (AssignedField(assignment) is not { } target) continue;

            if (ctx.Policy is null)
                Check(target.Value, []);
            else
            {
                var home = targetContext ?? ctx;
                var owner = targetType ?? home.Analysis.BindType(WrittenType.Simple(targetTypeName));
                foreach (var write in Destinations.Writes(owner, assignment, home))
                    Check(write.Value, write.Targets);
            }

            void Check(BoundExpr value, ImmutableArray<Destination> destinations)
            {
                foreach (var tag in InferExpressionTags(value, func, ctx, locals).OrderBy(t => t, StringComparer.Ordinal))
                {
                    if (ctx.Policy is { } policy)
                    {
                        var blocked = false;
                        foreach (var destination in destinations)
                            blocked |= policy.Check(tag, destination, value.Location, func, ctx, diagnostics);
                        if (blocked || policy.Summarizing) continue;
                    }
                    if (targetFieldTags?.TryGetValue(target.Field, out var tags) == true && tags.Contains(KnownSource(tag)))
                        continue;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagPropagationViolation,
                        $"Propagating tag '@{TagName(tag)}' on data flows into field '{target.Field}' " +
                            $"of '{targetTypeName}' which is not tagged with '@{TagName(tag)}'",
                        DiagnosticSeverity.Warning,
                        target.Location));
                }
            }
        }
    }

    private static (string Field, BoundExpr Value, SourceLocation Location)? AssignedField(
        BoundExpr assignment) =>
        HirBinder.Unwrap(assignment) switch
        {
            BoundFieldInit { Path.Length: > 0 } field =>
                (field.Path[0], field.Value, field.Location),
            BoundIndexedFieldUpdate { Segments.Length: > 0 } indexed =>
                (indexed.Segments[0].Field, indexed.Value, indexed.Location),
            _ => null,
        };

    private static void CheckVariantConstructionArgs(
        BoundCall call,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        List<Diagnostic> diagnostics)
    {
        string typeName, variantName;
        if (call.Target is BoundVariantSymbol variant && ctx.VariantDomainOf(variant.Owner) is { } domain)
            (typeName, variantName) = (domain.Name, variant.Name);
        else if (call.WrittenCallPath is { Count: >= 2 } parts)
            (typeName, variantName) = (string.Join(".", parts.Take(parts.Count - 1)), parts[parts.Count - 1]);
        else
            return;

        var variantFields = ctx.GetVariantFields(call, typeName, variantName);
        if (variantFields is null)
            return;

        var displayName = $"{typeName}.{variantName}";
        var argCount = Math.Min(call.Arguments.Length, variantFields.Count);
        for (var i = 0; i < argCount; i++)
        {
            var value = call.Arguments[i];
            var field = variantFields[i];

            var valueTags = InferExpressionTags(value, func, ctx, locals);
            if (valueTags.Count == 0)
                continue;

            foreach (var tag in valueTags.OrderBy(t => t, StringComparer.Ordinal))
            {
                if (ctx.Policy is { } policy)
                {
                    var blocked = false;
                    foreach (var destination in field.Tags)
                        blocked |= policy.Check(tag, new Destination(ctx.Key(destination), displayName + "." + field.Name),
                            value.Location, func, ctx, diagnostics);
                    if (blocked || policy.Summarizing) continue;
                }
                var fieldIsTagged = false;
                foreach (var fieldTag in field.Tags.Select(ctx.Key))
                {
                    if (fieldTag == KnownSource(tag))
                    {
                        fieldIsTagged = true;
                        break;
                    }
                }
                if (!fieldIsTagged)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagPropagationViolation,
                        $"Propagating tag '@{TagName(tag)}' on data flows into field '{field.Name}' " +
                            $"of '{displayName}' which is not tagged with '@{TagName(tag)}'",
                        DiagnosticSeverity.Warning,
                        value.Location));
                }
            }
        }
    }

    private static HashSet<string> InferExpressionTags(
        BoundExpr expr,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals)
    {
        var tags = new HashSet<string>();

        if (WrittenTags(expr, [], ctx) is { } written)
            return [.. written];

        switch (HirBinder.Unwrap(expr))
        {
            // Expression-statement wrappers (match arm bodies) are transparent.
            case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner }:
                tags.UnionWith(InferExpressionTags(inner, func, ctx, locals));
                break;

            case BoundFieldReference field when func is null && locals.TryGetTags(field.Name, out var fieldTagsInScope):
                tags.UnionWith(fieldTagsInScope);
                break;

            case BoundConstReference { Symbol: BoundDeclarationSymbol constant }:
                tags.UnionWith(ConstantTags(constant, [], ctx));
                break;

            case BoundReference { SelfObject: null } reference:
                if (locals.TryGetTags(reference.Name, out var localTags))
                {
                    tags.UnionWith(localTags);
                    break;
                }
                tags.UnionWith(FilterTags(reference, ctx));

                // Parameter with propagating tags
                var param = func?.Parameters.FirstOrDefault(p => p.Name == reference.Name);
                if (param is not null)
                {
                    foreach (var tag in param.Tags)
                        if (ctx.IsPropagating(ctx.Key(tag)))
                            tags.Add(ctx.Key(tag));

                    tags.UnionWith(ctx.Policy is null ? ContainmentTags(param.Type.Head, ctx) : ctx.Contents(reference.Type));
                }
                break;

            case BoundPath { Head: BoundPatternBinderSymbol, Parts: [var binding, var name, ..] }
                when locals.FieldTags(binding, name) is { } pathTags:
                tags.UnionWith(pathTags);
                break;

            case BoundMemberAccess { Object: BoundBinderReference or BoundLocalReference } member
                when locals.FieldTags(((BoundReference)member.Object).Name, member.Member) is { } heldTags:
                tags.UnionWith(heldTags);
                break;

            case BoundMemberAccess { Object: BoundParameterReference parameter } member
                when locals.FactPayload is { } payload && payload.Binding == parameter.Name:
                if (payload.Fields.TryGetValue(member.Member, out var carried))
                    tags.UnionWith(carried);
                if (ctx.Policy is not null) tags.UnionWith(ctx.Contents(member.Type));
                break;

            case BoundMemberAccess member when locals.TracksFields(ctx):
                tags.UnionWith(InferDirectTags(member, func, ctx, locals));
                tags.UnionWith(ctx.Contents(member.Type));
                break;

            case BoundMemberAccess member:
                if (ResolveSubjectType(member.Object, func, ctx, locals) is { } objectType &&
                    ctx.GetFieldTags(objectType) is { } fieldTags)
                {
                    if (fieldTags.TryGetValue(member.Member, out var fieldTagSet))
                        tags.UnionWith(fieldTagSet);
                    tags.UnionWith(objectType.Identity is BoundTypeIdentity.Case
                        ? InferExpressionTags(member.Object, func, ctx, locals)
                        : InferDirectTags(member.Object, func, ctx, locals));
                }
                else
                {
                    tags.UnionWith(InferExpressionTags(member.Object, func, ctx, locals));
                }
                break;

            case BoundCall call:
                if (AppliedCallee(call, ctx) is { } applied)
                {
                    var summary = InferCalleeOutputSummary(applied.Callee, applied.Context);
                    tags.UnionWith(ExpandSummaryAtCallSite(summary, applied.Arguments, func, ctx, locals));
                }
                else if (locals.TracksFields(ctx) && HirBinder.Unwrap(call.Callee) is BoundMemberAccess { Member: "get" })
                    tags.UnionWith(Project(call, Element, func, ctx, locals));
                else if (locals.TracksFields(ctx) && HirBinder.Unwrap(call.Callee) is BoundMemberAccess walk
                    && (walk.Member == "remove" || Operation(call)?.ResultKind is CollectionResultKind.Walk
                        or CollectionResultKind.ElementOption or CollectionResultKind.StringList))
                {
                    tags.UnionWith(InferExpressionTags(walk.Object, func, ctx, locals));
                    if (Operation(call)?.ResultKind == CollectionResultKind.Walk)
                        tags.UnionWith(Project(call, Cardinality, func, ctx, locals));
                }
                else if (locals.TracksFields(ctx) && Operation(call) is
                    { ResultKind: CollectionResultKind.LambdaList or CollectionResultKind.Zipped or CollectionResultKind.NumericSelector
                        or CollectionResultKind.Boolean or CollectionResultKind.Integer
                        or CollectionResultKind.FoldSeed or CollectionResultKind.ReduceElement } operation
                    && operation.CallbackArgumentIndex < call.Arguments.Length && operation.CallbackArgumentIndex >= 0
                    && HirBinder.Unwrap(call.Arguments[operation.CallbackArgumentIndex]) is BoundLambda callback)
                {
                    var scope = CallbackScope(call, callback, func, ctx, locals);
                    // The number of callback invocations can affect the result even when the element is ignored.
                    if (HirBinder.Unwrap(call.Callee) is BoundMemberAccess collection)
                        tags.UnionWith(Project(collection.Object,
                            operation.ResultKind == CollectionResultKind.LambdaList ? MappedCount : Cardinality, func, ctx, locals));
                    if (operation.CallbackKind == CollectionCallbackKind.Zip && call.Arguments.Length == 2)
                        tags.UnionWith(Project(call.Arguments[0], Cardinality, func, ctx, locals));
                    tags.UnionWith(LambdaResult(callback, func, ctx, scope));
                    if (operation.SeedArgumentIndex >= 0 && operation.SeedArgumentIndex < call.Arguments.Length)
                        tags.UnionWith(InferExpressionTags(call.Arguments[operation.SeedArgumentIndex], func, ctx, locals));
                    if (operation.ResultKind == CollectionResultKind.ReduceElement)
                        tags.UnionWith(InferExpressionTags(call.Callee, func, ctx, locals));
                }
                else
                {
                    tags.UnionWith(InferExpressionTags(call.Callee, func, ctx, locals));
                    if (ctx.Policy is not null && call.Target is BoundVariantSymbol variant
                        && ctx.VariantDomainOf(variant.Owner)?.PayloadOf(variant.Name) is { } payloadFields)
                        foreach (var field in payloadFields)
                            tags.UnionWith(ctx.Tracked(field));
                    var fields = ctx.ProtectedPayload(call);
                    for (var i = 0; i < call.Arguments.Length; i++)
                    {
                        if (fields is not null && i < fields.Count && ctx.Tracked(fields[i]).Any())
                            continue;
                        var supplied = InferExpressionTags(call.Arguments[i], func, ctx, locals);
                        if (ctx.Policy is not null && call.Target is BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol)
                            tags.UnionWith(supplied.Select(Uncertain));
                        else
                            tags.UnionWith(supplied);
                    }
                }
                break;

            case BoundBinary bin:
                // The union rule: `a + b` carries the tags of both operands.
                tags.UnionWith(InferExpressionTags(bin.Left, func, ctx, locals));
                tags.UnionWith(InferExpressionTags(bin.Right, func, ctx, locals));
                break;

            case BoundUnary un:
                tags.UnionWith(InferExpressionTags(un.Operand, func, ctx, locals));
                break;

            case BoundConditional ife:
                // Explicit flows only: the value comes from a branch, not the condition.
                tags.UnionWith(InferExpressionTags(ife.Then, func, ctx, locals));
                tags.UnionWith(InferExpressionTags(ife.Else, func, ctx, locals));
                break;

            case BoundMatch match:
                var matchSubject = InferMatchSubject(match, func, ctx, locals);
                foreach (var arm in match.Arms)
                {
                    var armScope = ArmScope(matchSubject, arm, ctx, locals);
                    // A braced arm gives no value: its `return` leaves the function.
                    if (HirBinder.Unwrap(arm.Body) is not BoundBlock { Form: BoundBlockForm.Block })
                        tags.UnionWith(InferExpressionTags(arm.Body, func, ctx, armScope));
                }
                break;

            case BoundLambda lambda:
                tags.UnionWith(LambdaResult(lambda, func, ctx, LambdaScope(lambda, [], locals, ctx)));
                break;

            case BoundWith with:
                tags.UnionWith(InferExpressionTags(with.Base, func, ctx, locals));
                foreach (var update in with.Updates)
                {
                    if (ctx.Policy is not null)
                    {
                        foreach (var write in Destinations.Writes(with.Base.Type ?? with.Type, update, ctx))
                            tags.UnionWith(InferExpressionTags(write.Value, func, ctx, locals));
                    }
                    else if (AssignedField(update) is { } field)
                        tags.UnionWith(InferExpressionTags(field.Value, func, ctx, locals));
                }
                break;

            case BoundSome some:
                tags.UnionWith(InferExpressionTags(some.Value, func, ctx, locals));
                break;

            case BoundIndex index:
                tags.UnionWith(InferExpressionTags(index.Collection, func, ctx, locals));
                break;

            case BoundSet set:
                foreach (var element in set.Elements)
                    tags.UnionWith(InferExpressionTags(element, func, ctx, locals));
                break;

            case BoundList list:
                foreach (var element in list.Elements)
                    tags.UnionWith(InferExpressionTags(element, func, ctx, locals));
                break;

            case BoundTable table:
            {
                var columns = InferTableColumns(table, func, ctx, locals);
                foreach (var row in table.Rows)
                    tags.UnionWith(InferExpressionTags(row.Result, func, ctx, RowScope(columns, row, ctx, locals)));
                break;
            }

            case BoundRounded rounded:
                tags.UnionWith(InferExpressionTags(rounded.Operand, func, ctx, locals));
                break;

            case BoundRecord construct:
                tags.UnionWith(ctx.Policy is null ? ContainmentTags(construct.Written.Head, ctx) : ctx.Contents(construct.Type));
                foreach (var assignment in construct.Fields)
                    tags.UnionWith(InferExpressionTags(assignment.Value, func, ctx, locals));
                break;

            case BoundMap map:
                foreach (var entry in map.Entries)
                {
                    if (entry.Key is not null) tags.UnionWith(InferExpressionTags(entry.Key, func, ctx, locals));
                    tags.UnionWith(InferExpressionTags(entry.Value, func, ctx, locals));
                }
                break;

            case BoundFieldInit field:
                tags.UnionWith(InferExpressionTags(field.Value, func, ctx, locals));
                break;

            case BoundErrorExpr invalid when ctx.Policy is not null:
                foreach (var child in invalid.Children)
                    tags.UnionWith(InferExpressionTags(child, func, ctx, locals).Select(Uncertain));
                break;
        }

        return tags;
    }

    private static HashSet<string> InferDirectTags(
        BoundExpr expr,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals)
    {
        switch (HirBinder.Unwrap(expr))
        {
            case BoundReference { SelfObject: null } reference:
                if (locals.IsBound(reference.Name))
                    return new HashSet<string>(locals.GetDirectTags(reference.Name));

                var directTags = FilterTags(reference, ctx);
                var param = func?.Parameters.FirstOrDefault(p => p.Name == reference.Name);
                if (param is not null)
                {
                    foreach (var tag in param.Tags)
                        if (ctx.IsPropagating(ctx.Key(tag)))
                            directTags.Add(ctx.Key(tag));
                }
                return directTags;

            case BoundMemberAccess member when locals.TracksFields(ctx):
                return Project(member.Object, member.Member, func, ctx, locals);

            // A page shows what a public field of a built record takes, so a read of the record can give it.
            case BoundRecord { Type: { } built } record when ctx.HidesValues:
                var protectedFields = ctx.GetFieldTags(built);
                return [.. record.Fields.Where(field => protectedFields?.ContainsKey(field.Path[0]) != true)
                    .SelectMany(field => InferExpressionTags(field.Value, func, ctx, locals))];

            // A fresh construct's taint is entirely structural.
            case BoundRecord or BoundMap:
                return new HashSet<string>();

            default:
                return InferExpressionTags(expr, func, ctx, locals);
        }
    }

    /// <summary>Binds the name of <paramref name="let"/> to its value. A page keeps the fields of a built record apart, so
    /// a read of a public field shows a value that another field does not protect.</summary>
    private static void BindLet(BoundLet let, BoundFunctionDecl? func, TaintContext ctx, LocalScope locals)
    {
        Dictionary<string, HashSet<string>>? fields = null;
        var type = LetType(let, func, ctx, locals);
        Func<string, HashSet<string>>? select = null;
        if (type is not null && (ctx.Analysis.ResolvedDeclarationOf(type) is not null
            || (ctx.Analysis.ResolveBaseType(type)?.Base ?? type).TypeArguments.Count > 0))
        {
            var before = new LocalScope(locals);
            select = path => Project(let.Value, path, func, ctx, before);
        }
        // An annotation can name a trait, whose field can read another field of the record.
        if (ctx.HidesValues && let.Annotation is null && HirBinder.Unwrap(let.Value) is BoundRecord { Type: { } built } record)
        {
            var protectedFields = ctx.GetFieldTags(built);
            fields = record.Fields.GroupBy(field => field.Path[0], StringComparer.Ordinal).ToDictionary(field => field.Key,
                field => new HashSet<string>(field.SelectMany(part => InferExpressionTags(part.Value, func, ctx, locals))
                    .Concat(protectedFields?.TryGetValue(field.Key, out var own) == true ? own : [])), StringComparer.Ordinal);
        }
        locals.Bind(let.Name,
            InferExpressionTags(let.Value, func, ctx, locals),
            InferDirectTags(let.Value, func, ctx, locals),
            type, fields, select);
    }

    /// <summary>The function <paramref name="call"/> applies, with the arguments it passes in the function's parameter
    /// order: a receiver call such as <c>x.Mark()</c> passes its receiver first.</summary>
    private static (BoundFunctionDecl Callee, TaintContext Context, ImmutableArray<BoundExpr> Arguments)? AppliedCallee(
        BoundCall call, TaintContext ctx)
    {
        if (call.Target is BoundDeclarationSymbol target)
        {
            var targetCtx = ctx.ContextForModule(target.Module);
            if (targetCtx.FindFunction(target.Name) is { } boundFn)
                return (boundFn, targetCtx, call.AllArguments);
        }

        if (ctx.Symbols is not null && !call.IsReceiverCall)
        {
            var callee = HirBinder.Unwrap(call.Callee);
            var name = callee.WrittenName ?? (callee.WrittenPath is { } parts ? string.Join(".", parts) : null);
            if (name is not null && ctx.Symbols.ResolveFunction(name) is { Syntax: FunctionDeclarationSyntax } entry)
            {
                var targetCtx = ctx.ContextForModule(entry.ModuleName);
                if (targetCtx.FindFunction(entry.Name) is { } boundFn)
                    return (boundFn, targetCtx, call.Arguments);
            }
        }

        return null;
    }

    // A field projection depends on tags of the argument itself, not on tags of sibling fields.
    private static string ParamMarker(int index, bool direct = false) =>
        (direct ? "\u0001field:" : "\u0001param:") + index;

    private static bool TryParseParamMarker(string tag, out int index, out bool direct)
    {
        index = -1;
        direct = tag.StartsWith("\u0001field:", StringComparison.Ordinal);
        if (!direct && !tag.StartsWith("\u0001param:", StringComparison.Ordinal)) return false;
        var dot = tag.IndexOf('.');
        var start = "\u0001param:".Length;
        return int.TryParse(dot < 0 ? tag.Substring(start) : tag.Substring(start, dot - start), out index);
    }

    /// <summary>The tags that a read of <paramref name="path"/> of a module constant carries: the constant's own
    /// propagating tags, and those its value takes from what it reads.</summary>
    private static HashSet<string> ConstantTags(BoundDeclarationSymbol constant, ImmutableArray<string> path, TaintContext ctx)
    {
        var owner = ctx.ContextForModule(constant.Module);
        var key = (constant.Module, $"const {string.Join(".", path.Insert(0, constant.Name))}");
        if (owner.OutputTagsCache.TryGetValue(key, out var cached))
            return cached;
        if (owner.FindConstant(constant.Name) is not { } declaration || !owner.InProgress.Add(key))
            return [];
        try
        {
            var tags = new HashSet<string>(owner.Tracked(declaration.Tags));
            tags.UnionWith(FieldTags(declaration.Value.Type, path, owner));
            tags.UnionWith(PartTags(declaration.Value, path, owner));
            owner.OutputTagsCache[key] = tags;
            return tags;
        }
        finally
        {
            owner.InProgress.Remove(key);
        }
    }

    /// <summary>The tags that a read of <paramref name="path"/> below <paramref name="read"/> carries when the source
    /// writes the value: in a named example, or in a constant for a page. Null for any other value.</summary>
    private static HashSet<string>? WrittenTags(BoundExpr read, ImmutableArray<string> path, TaintContext ctx) =>
        HirBinder.Unwrap(read) switch
        {
            BoundExampleReference { Symbol: BoundExampleSymbol example } => ExampleTags(example, path, ctx),
            BoundPath nested when ctx.ExampleRoot(nested) is var (owner, start) =>
                ExampleTags(new(owner, nested.Parts[start - 1]), nested.Parts.RemoveRange(0, start).AddRange(path), ctx),
            BoundConstReference { Symbol: BoundDeclarationSymbol constant } when ctx.HidesValues || ctx.Policy is not null => ConstantTags(constant, path, ctx),
            BoundMemberAccess member => WrittenTags(member.Object, path.Insert(0, member.Member), ctx),
            _ => null,
        };

    private static HashSet<string> ExampleTags(BoundExampleSymbol read, ImmutableArray<string> path, TaintContext ctx)
    {
        var tags = FieldTags(read.Owner, path, ctx);
        if (ctx.FindExample(read.Owner, read.Name) is not var (example, home))
            return tags;
        var key = (home.ModuleName, $"example {read.Owner.Name.Head}.{read.Name}.{string.Join(".", path)}");
        if (!home.OutputTagsCache.TryGetValue(key, out var written))
        {
            if (!home.InProgress.Add(key))
                return tags;
            try
            {
                home.OutputTagsCache[key] = written = PartTags(example.Fields, path, home);
            }
            finally
            {
                home.InProgress.Remove(key);
            }
        }
        tags.UnionWith(written);
        return tags;
    }

    /// <summary>The tags of the values that <paramref name="fields"/> write to <paramref name="path"/>.</summary>
    private static HashSet<string> PartTags(ImmutableArray<BoundFieldInit> fields, ImmutableArray<string> path, TaintContext ctx)
    {
        var tags = new HashSet<string>();
        foreach (var field in fields)
        {
            var shared = Math.Min(field.Path.Length, path.Length);
            if (field.Path.Take(shared).SequenceEqual(path.Take(shared)))
                tags.UnionWith(PartTags(field.Value, path.RemoveRange(0, shared), ctx));
        }
        return tags;
    }

    private static HashSet<string> PartTags(BoundExpr value, ImmutableArray<string> path, TaintContext ctx) =>
        WrittenTags(value, path, ctx)
        ?? (path.Length > 0 && HirBinder.Unwrap(value) is BoundRecord record
            ? PartTags(record.Fields, path, ctx)
            : InferExpressionTags(value, null, ctx, new LocalScope()));

    /// <summary>The tags that the fields along <paramref name="path"/> declare, from a value of
    /// <paramref name="owner"/>.</summary>
    private static HashSet<string> FieldTags(BoundType? owner, ImmutableArray<string> path, TaintContext ctx)
    {
        var tags = new HashSet<string>();
        foreach (var name in path)
        {
            if (owner is null)
                break;
            if (ctx.GetFieldTags(owner)?.TryGetValue(name, out var field) == true)
                tags.UnionWith(field);
            owner = ctx.Analysis.MemberTypeOf(owner, name);
        }
        return tags;
    }

    /// <summary>The tags that the filter of a claim gives its binder <paramref name="reference"/>: those of the other
    /// values in each condition that reads it, because the condition can make the binder the value or a bound of
    /// it.</summary>
    private static HashSet<string> FilterTags(BoundReference reference, TaintContext ctx)
    {
        var tags = new HashSet<string>();
        if (!ctx.HidesValues || ctx.ClaimOf(reference) is not { Where: { } filter } claim)
            return tags;
        var key = (ctx.ModuleName, $"forall {claim.Location} {reference.Name}");
        if (!ctx.InProgress.Add(key))
            return tags;
        try
        {
            foreach (var conjunct in RestatedGuards.Conjuncts(filter))
                if (ReadsBinder(conjunct))
                    AddOthers(conjunct);
            return tags;
        }
        finally
        {
            ctx.InProgress.Remove(key);
        }

        bool ReadsBinder(BoundNode node) =>
            HirWalk.DescendantsAndSelf(node).Any(each => each is BoundParameterReference read && read.Name == reference.Name);

        void AddOthers(BoundNode node)
        {
            if (ReadsBinder(node))
                foreach (var child in HirWalk.Children(node))
                    AddOthers(child);
            else if (node is BoundExpr other)
                tags.UnionWith(InferExpressionTags(other, null, ctx, new LocalScope()));
        }
    }

    private static HashSet<string> InferCalleeOutputSummary(BoundFunctionDecl callee, TaintContext ctx, string? field = null)
    {
        var key = (ctx.ModuleName, field is null ? callee.Name : callee.Name + "." + field);
        if (ctx.OutputTagsCache.TryGetValue(key, out var cached))
            return cached;

        var summary = new HashSet<string>();
        foreach (var tag in callee.ReturnTags)
            if (ctx.IsPropagating(ctx.Key(tag)))
                summary.Add(ctx.Key(tag));

        var active = (ctx.ModuleName, callee.Name);
        if (!ctx.InProgress.Add(active))
        {
            if (ctx.Policy is null)
                return callee.ReturnTags.Length > 0 ? summary : AllFlowsSummary(callee, ctx);
            summary.UnionWith(AllFlowsSummary(callee, ctx).Select(Uncertain));
            return summary;
        }

        try
        {
            if (callee.Body is not null)
                CollectReturnPathTags(callee.Body, isReturnPosition: true, callee, ctx, ParameterScope(callee, ctx), summary, field);
            else if (callee.ReturnTags.Length == 0)
            {
                summary = AllFlowsSummary(callee, ctx);
                if (ctx.Policy is not null) summary = new HashSet<string>(summary.Select(Uncertain));
            }

            ctx.OutputTagsCache[key] = summary;
            return summary;
        }
        finally
        {
            ctx.InProgress.Remove(active);
        }
    }

    /// <summary>The scope of <paramref name="callee"/>'s body: each parameter carries its own propagating tags, the
    /// tags of the fields its type contains, and a marker for its index.</summary>
    private static LocalScope ParameterScope(BoundFunctionDecl callee, TaintContext ctx)
    {
        var locals = new LocalScope();
        for (var i = 0; i < callee.Parameters.Length; i++)
        {
            var parameter = callee.Parameters[i];
            var direct = new HashSet<string>();
            foreach (var tag in parameter.Tags)
                if (ctx.IsPropagating(ctx.Key(tag)))
                    direct.Add(ctx.Key(tag));
            var whole = new HashSet<string>(direct) { ParamMarker(i) };
            whole.UnionWith(ctx.Policy is null ? ContainmentTags(parameter.Type.Head, ctx) : ctx.Contents(ctx.Bind(parameter.Type)));
            direct.Add(ParamMarker(i, direct: true));
            locals.Bind(parameter.Name, whole, direct, ctx.Bind(parameter.Type));
        }
        return locals;
    }

    private static HashSet<string> AllFlowsSummary(BoundFunctionDecl callee, TaintContext ctx)
    {
        var summary = PropagatingParamTags(callee, ctx);
        for (var i = 0; i < callee.Parameters.Length; i++)
            summary.Add(ParamMarker(i));
        return summary;
    }

    private static HashSet<string> ExpandSummaryAtCallSite(
        HashSet<string> summary,
        ImmutableArray<BoundExpr> arguments,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals)
    {
        var tags = new HashSet<string>();
        foreach (var entry in summary)
        {
            var uncertain = entry.StartsWith(Unknown, StringComparison.Ordinal);
            var dependency = uncertain ? entry.Substring(Unknown.Length) : entry;
            if (TryParseParamMarker(dependency, out var index, out var direct))
            {
                if (index < arguments.Length)
                {
                    var dot = dependency.IndexOf('.');
                    var inputs = dot >= 0 ? Project(arguments[index], dependency.Substring(dot + 1), func, ctx, locals)
                        : direct ? InferDirectTags(arguments[index], func, ctx, locals)
                        : InferExpressionTags(arguments[index], func, ctx, locals);
                    tags.UnionWith(uncertain ? inputs.Select(Uncertain) : inputs);
                }
            }
            else
            {
                tags.Add(entry);
            }
        }
        return tags;
    }

    /// <summary>Apply the same return dependencies to the tags a consumer protects, including tags
    /// that do not propagate for contract checks.</summary>
    internal sealed class ProtectedResults
    {
        private readonly Dictionary<BoundFunctionDecl, TaintContext> _contexts = new(SameSyntax.Instance);
        private readonly Dictionary<string, TaintContext> _modules = new(StringComparer.Ordinal);
        private readonly IReadOnlyCollection<string> _protectedTags;

        public ProtectedResults(IReadOnlyList<BoundModule> modules, IReadOnlyCollection<string> protectedTags, bool protectedFields)
        {
            _protectedTags = protectedTags;
            if (!protectedFields && !modules.Any(module => module.TagApplications().Any(application => protectedTags.Contains(application.Tag.Site))
                || BoundTransitionOwner.Of(module).Any(owner =>
                    (owner.Lent?.BoundParameters ?? owner.Command?.Parameters ?? [])
                        .Any(parameter => parameter.Tags.Any(tag => protectedTags.Contains(tag.Site))))))
                return;
            var traits = new TraitProtection(modules, protectedTags);
            foreach (var module in modules)
            {
                var context = _modules[module.Name] = new TaintContext(module, null, null, protectedTags, traits);
                foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
                    _contexts[function] = context;
            }
        }

        public bool IsEmpty => _modules.Count == 0;

        public bool HidesFoldRead(BoundFunctionDecl function, BoundExpr value)
        {
            var root = HirBinder.UnwrapConversions(value);
            while (root is BoundMemberAccess part) root = HirBinder.UnwrapConversions(part.Object);
            if ((root is BoundPath path ? path.Head : BoundModule.SymbolOf(root)) is not BoundPatternBinderSymbol binder
                || !_contexts.TryGetValue(function, out var context)) return false;
            InferCalleeOutputSummary(function, context);
            return context.ProtectedFoldBinders.TryGetValue(binder.Binder, out var scope)
                && (value is not BoundMemberAccess || InferExpressionTags(value, function, context, scope).Overlaps(_protectedTags));
        }

        /// <summary>Whether a protected value flows into an expression of <paramref name="module"/> that reads no
        /// parameter, such as a row input, with the protected values of the modules it imports.</summary>
        public static Func<BoundExpr, bool> FlowInto(BoundModule module) =>
            Reaching(module) is { IsEmpty: false } results ? results.FlowOf(module, []) : _ => false;

        /// <summary>The protected values of <paramref name="module"/> and of the modules it imports.</summary>
        public static ProtectedResults Reaching(BoundModule module) =>
            new(module.WithImports(), module.Analysis.RedactingTags, protectedFields: false);

        /// <summary>The values <paramref name="node"/> gives a protected field or parameter of what it builds, copies or
        /// calls.</summary>
        public IEnumerable<BoundExpr> GivenToProtected(BoundModule module, BoundNode node)
        {
            if (IsEmpty)
                return [];
            switch (node)
            {
                case BoundRecord construct when (FieldNameAnalyzer.PayloadCaseOf(construct, module.Analysis) ?? construct.Type) is { } built:
                    return GivenToProtected(module, built, construct.Fields);
                case BoundWith with when (HirBinder.Unwrap(with.Base).Type ?? with.Type) is { } copied:
                    return GivenToProtected(module, copied, with.Updates);
                case BoundCall call:
                    var context = _modules[module.Name];
                    if (context.ProtectedPayload(call) is { } payload)
                        return call.Arguments.Where((_, i) => i < payload.Count && payload[i].Tags.Any(tag => _protectedTags.Contains(TagBindings.Site(tag.Node, tag.Name ?? ""))));
                    return AppliedCallee(call, context) is { } applied
                        ? applied.Arguments.Where((_, i) => i < applied.Callee.Parameters.Length
                            && applied.Callee.Parameters[i].Tags.Any(tag => _protectedTags.Contains(tag.Site)))
                        : [];
                default:
                    return [];
            }
        }

        /// <summary>The values <paramref name="assignments"/> give a protected field of <paramref name="owner"/>, or a
        /// position inside one.</summary>
        public IEnumerable<BoundExpr> GivenToProtected(BoundModule module, BoundType owner, IEnumerable<BoundExpr> assignments)
        {
            if (IsEmpty)
                yield break;
            var context = _modules[module.Name];
            foreach (var assignment in assignments)
            {
                (IEnumerable<(string Field, bool Item)> path, BoundExpr? value) = HirBinder.Unwrap(assignment) switch
                {
                    BoundFieldInit field => (field.Path.Select(name => (name, false)), field.Value),
                    BoundIndexedFieldUpdate indexed => (indexed.Segments.Select(segment => (segment.Field, segment.Index is not null)), indexed.Value),
                    _ => ([], (BoundExpr?)null),
                };
                BoundType? at = owner;
                foreach (var (field, item) in path)
                {
                    if (at is null)
                        break;
                    var holder = context.Analysis.ResolveBaseType(at)?.Base ?? at;
                    if (context.GetFieldTags(holder)?.ContainsKey(field) == true)
                    {
                        yield return value!;
                        break;
                    }
                    at = context.Analysis.MemberTypeOf(holder, field) is { } held
                        ? item ? LandingSites.ElementOf(held, context.Analysis) : held
                        : null;
                }
            }
        }

        internal sealed record ProtectedState(HashSet<string> Fields, bool Whole)
        {
            public bool Has(string field) => Whole || Fields.Contains(field);
        }

        public Func<BoundExpr, bool> FlowOf(BoundModule module, IEnumerable<BoundParameter> parameters,
            BoundRecordDecl? record = null, IReadOnlyDictionary<string, BoundExpr>? arguments = null,
            ProtectedState? carried = null, BoundTransitionArrow? arrow = null)
        {
            var context = _modules[module.Name];
            var locals = ArrowScope(context, parameters, record, arrow, arguments, carried, _protectedTags,
                record is null && carried is not null ? ProtectedPayload(carried) : null);
            return value => InferExpressionTags(value, null, context, locals).Overlaps(_protectedTags);
        }

        /// <summary>Reads of handled rejections or fold results in arguments to other calls. The binder identifies each name
        /// even when another arm uses the same spelling.</summary>
        public Func<BoundExpr, BoundMemberAccess?, bool> HandledReads(BoundFunctionDecl function)
        {
            if (function.Body is null || !_contexts.TryGetValue(function, out var context))
                return (_, _) => false;
            var scopes = new Dictionary<SyntaxNode, LocalScope>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
            foreach (var match in HirWalk.DescendantsAndSelf(function.Body).OfType<BoundMatch>())
            {
                if (match.Handled is null)
                    continue;
                var locals = ParameterScope(function, context);
                var subject = InferMatchSubject(match, function, context, locals);
                foreach (var arm in match.Arms)
                {
                    var scope = ArmScope(subject, arm, context, locals);
                    foreach (var binder in arm.Pattern.Binders)
                        scopes[binder.Syntax] = scope;
                }
            }
            return (value, member) => (value is BoundPath path ? path.Head : BoundModule.SymbolOf(value)) is BoundPatternBinderSymbol binder
                && (scopes.TryGetValue(binder.Binder, out var scope)
                    ? InferExpressionTags(member ?? value, function, context, scope).Overlaps(_protectedTags)
                    : HidesFoldRead(function, member ?? value));
        }

        private Dictionary<string, HashSet<string>> ProtectedPayload(ProtectedState? carried) =>
            carried?.Fields.ToDictionary(name => name, _ => new HashSet<string>(_protectedTags), StringComparer.Ordinal)
                ?? new(StringComparer.Ordinal);

        public (HashSet<string> Fields, bool Whole) FactResult(
            BoundModule module, BoundRecordDecl? record, BoundTransitions block, BoundList sequence, BoundExpr? from,
            ProtectedState? carried, Action<BoundTransitionArrow, Func<BoundExpr, bool>> visit)
        {
            var context = _modules[module.Name];
            var analysis = module.Analysis;
            if (TransitionFacts.GroupOf(block, sequence, analysis, TransitionFacts.UnionsIn(analysis)) is not { } group
                || context.Bind(group.Union) is not { } union)
                return ([], true);

            var domain = context.VariantDomainOf(union);
            var fields = record is null ? [] : context.FieldsOf(record);
            var current = new HashSet<string>();
            var state = ProtectedPayload(carried);
            if (carried?.Whole == true)
                current.UnionWith(_protectedTags);
            foreach (var field in fields)
            {
                state[field.Name] = new HashSet<string>(context.Tracked(field.Tags));
                if (carried?.Has(field.Name) == true)
                    state[field.Name].UnionWith(_protectedTags);
            }
            if (from is not null)
                AddState(from, new LocalScope(), current, state);
            if (block.TargetField is { } governed && state.TryGetValue(governed, out var initial))
                current.UnionWith(initial);
            foreach (var element in sequence.Elements)
            {
                // A function can return any case. Only a constructor binds its arguments directly to payload fields.
                var variant = TransitionFacts.KnownCaseOf(element, union);
                var arrows = TransitionFacts.ArrowsOf(group, variant);
                if (arrows.Count == 0) return ([], true);
                if (block.TargetField is { } targetField)
                    state[targetField] = current;
                var next = new HashSet<string>();
                var writes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (var (fact, arrow) in arrows)
                {
                    var scope = new LocalScope();
                    foreach (var field in fields)
                        scope.Bind(field.Name, state[field.Name], state[field.Name], context.Bind(field.Type));
                    foreach (var source in arrow.SourcePatterns)
                        BindPayloadPattern(scope, source, current, record is null ? state : null, source.Slot, context);
                    if (fact.HeadPattern is { } head)
                        BindFact(scope, head, element, variant is null ? null : domain?.PayloadOf(variant), context);

                    visit(arrow, value => InferExpressionTags(value, null, context, scope).Overlaps(_protectedTags));

                    // Each update reads the state before this fact. Join the possible arrows before the next fact.
                    if (arrow.Target is { } target)
                        AddState(target, scope, next, writes);
                    else
                        next.UnionWith(current);
                    foreach (var update in arrow.Updates)
                        AddWrite(update, scope, writes);
                }
                current = next;
                if (record is null && arrows.All(pair => pair.Arrow.Target is not null))
                    state.Clear();
                foreach (var write in writes)
                {
                    if (arrows.Any(pair => !pair.Arrow.Updates.Any(update => update.Path is [var name] && name == write.Key))
                        && state.TryGetValue(write.Key, out var previous))
                        write.Value.UnionWith(previous);
                    state[write.Key] = write.Value;
                }
            }
            if (block.TargetField is { } fieldName)
                state[fieldName] = current;
            var hidden = new HashSet<string>(state.Where(pair => pair.Value.Overlaps(_protectedTags)).Select(pair => pair.Key), StringComparer.Ordinal);
            return (hidden, record is null && current.Overlaps(_protectedTags));

            void AddState(BoundExpr value, LocalScope scope, HashSet<string> tags, Dictionary<string, HashSet<string>> writes)
            {
                if (record is null && HirBinder.Unwrap(value) is BoundRecord target)
                    foreach (var field in target.Fields)
                        AddWrite(field, scope, writes);
                else
                    tags.UnionWith(InferExpressionTags(value, null, context, scope));
            }

            void AddWrite(BoundFieldInit update, LocalScope scope, Dictionary<string, HashSet<string>> writes)
            {
                if (update.Path.Length == 0) return;
                var name = update.Path[0];
                if (!writes.TryGetValue(name, out var tags))
                    writes[name] = tags = [];
                tags.UnionWith(InferExpressionTags(update.Value, null, context, scope));
            }
        }

        private static void BindFact(LocalScope scope, BoundPattern head, BoundExpr element,
            IReadOnlyList<VariantField>? fields, TaintContext context)
        {
            var input = new LocalScope();
            if (fields is not { Count: > 0 })
            {
                var tags = InferExpressionTags(element, null, context, input);
                BindArmPattern(head, tags, tags, element.Type, context, scope);
                return;
            }
            var payload = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            for (var i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                var value = HirBinder.Unwrap(element) switch
                {
                    BoundCall call when i < call.Arguments.Length => call.Arguments[i],
                    BoundRecord record => record.Fields.FirstOrDefault(f => f.Path is [var name] && name == field.Name)?.Value,
                    _ => null,
                };
                var carried = value is null ? [] : InferExpressionTags(value, null, context, input);
                carried.UnionWith(context.Tracked(field));
                payload[field.Name] = carried;
            }
            BindPayloadPattern(scope, head, [], payload, element.Type, context);
        }

        public bool Contains(BoundFunctionDecl? function) =>
            function is not null && _contexts.TryGetValue(function, out var context)
                && InferCalleeOutputSummary(function, context).Overlaps(_protectedTags);

        /// <summary>Whether a read of <paramref name="constant"/> discloses a protected value: the constant carries a
        /// protected tag, or its value reads one. Here every protected tag propagates, whether its declaration says
        /// <c>propagates</c> or not.</summary>
        public bool Contains(BoundDeclarationSymbol constant) =>
            _modules.TryGetValue(constant.Module, out var context)
            && ConstantTags(constant, [], context).Overlaps(_protectedTags);

        /// <summary>Whether <paramref name="value"/>, a named example or a binder of a claim, holds a protected
        /// value.</summary>
        public bool Contains(BoundModule module, BoundExpr value) =>
            _modules.TryGetValue(module.Name, out var context)
            && InferExpressionTags(value, null, context, new LocalScope()).Overlaps(_protectedTags);

        /// <summary>Whether <paramref name="reads"/> holds for <paramref name="node"/> or for a part of it. A read of one
        /// field of a named example or a constant counts by that field, not by the whole value.</summary>
        public bool AnyRead(BoundModule module, BoundNode node, Func<BoundNode, bool> reads) =>
            node is BoundMemberAccess member && _modules.TryGetValue(module.Name, out var context)
                && WrittenTags(member, [], context) is { } tags
                ? tags.Overlaps(_protectedTags)
                : reads(node) || HirWalk.Children(node).Any(child => AnyRead(module, child, reads));

        private readonly HashSet<SyntaxNode> _protectedReceivers = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

        public void ProtectReceiver(BoundVerifyRow row) => _protectedReceivers.Add(row.Syntax);
        public bool ProtectsReceiver(BoundVerifyRow row) => _protectedReceivers.Contains(row.Syntax);

        public HashSet<int>? Arguments(BoundFunctionDecl? function, BoundVerifyRow row)
        {
            if (function is null || !_contexts.TryGetValue(function, out var context))
                return null;
            HashSet<int>? hidden = ProtectsReceiver(row) ? [0] : null;
            foreach (var input in row.Inputs)
            {
                if (input.Slot is not { Kind: BoundRowSlotKind.Parameter } slot)
                    continue;
                var value = HirBinder.Unwrap(input.Value) is BoundFieldInit named ? named.Value : input.Value;
                if (!InferExpressionTags(value, function, context, new LocalScope()).Overlaps(_protectedTags))
                    continue;
                for (var i = 0; i < function.Parameters.Length; i++)
                    if (function.Parameters[i].Name == slot.Name)
                        (hidden ??= []).Add(i);
            }
            return hidden;
        }

        public bool HidesExpectation(BoundFunctionDecl? function, BoundVerifyRow row) =>
            Contains(function) || (Arguments(function, row) is { } hidden && DependsOn(function, hidden));

        /// <summary>The payload fields of the values of <paramref name="kind"/> a row of <paramref name="function"/>
        /// expects that a page hides: those the function fills from a protected value, or from an input the row
        /// protects.</summary>
        public HiddenPayloadFields? HiddenPayload(BoundFunctionDecl? function, BoundVerifyRow row, PayloadKind kind) =>
            HiddenPayload(function, kind, () => Arguments(function, row));

        /// <summary>The payload fields of the values of <paramref name="kind"/> a call of <paramref name="function"/>
        /// produces that a page hides, when the call passes a protected value at each of
        /// <paramref name="protectedArguments"/>; null means every argument.</summary>
        public HiddenPayloadFields? HiddenPayload(
            BoundFunctionDecl? function, IReadOnlyCollection<int>? protectedArguments, PayloadKind kind) =>
            HiddenPayload(function, kind, () => protectedArguments, everyArgument: protectedArguments is null);

        private HiddenPayloadFields? HiddenPayload(
            BoundFunctionDecl? function, PayloadKind kind, Func<IReadOnlyCollection<int>?> protectedArguments, bool everyArgument = false)
        {
            if (function is null || !_contexts.TryGetValue(function, out var context))
                return null;
            var flow = context.ProtectedFlow(function, kind)!;
            IReadOnlyCollection<int>? arguments = null;
            var argumentsRead = false;
            var hidden = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in flow)
            {
                if (pair.Value.Overlaps(_protectedTags))
                {
                    hidden.Add(pair.Key);
                    continue;
                }
                foreach (var tag in pair.Value)
                {
                    if (!TryParseParamMarker(tag, out var index, out _))
                        continue;
                    if (!argumentsRead)
                        (arguments, argumentsRead) = (protectedArguments(), true);
                    if (everyArgument || arguments?.Contains(index) == true)
                    {
                        hidden.Add(pair.Key);
                        break;
                    }
                }
            }
            return hidden.Count == 0
                ? null
                : new HiddenPayloadFields(hidden, new HashSet<string>(flow.Keys.Where(key => key != AnyPayload), StringComparer.Ordinal));
        }

        public bool DependsOn(BoundFunctionDecl? function, IReadOnlyCollection<int>? protectedArguments)
        {
            if (function is null || !_contexts.TryGetValue(function, out var context))
                return false;
            foreach (var tag in InferCalleeOutputSummary(function, context))
                if (TryParseParamMarker(tag, out var index, out _)
                    && (protectedArguments is null || protectedArguments.Contains(index)))
                    return true;
            return false;
        }
    }

    private static HashSet<string> ReturnedTags(BoundExpr value, string? field, BoundFunctionDecl? func,
        TaintContext ctx, LocalScope locals) => field is null
        ? InferExpressionTags(value, func, ctx, locals)
        : Project(value, field, func, ctx, locals);

    private static void CollectReturnPathTags(
        BoundBlock block,
        bool isReturnPosition,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string> output, string? field = null)
    {
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case BoundLet let:
                    BindLet(let, func, ctx, locals);
                    break;

                case BoundReturn ret:
                    output.UnionWith(ReturnedTags(ret.Value, field, func, ctx, locals));
                    break;

                case BoundIf ifs:
                    CollectReturnPathTags(ifs.Then, isReturnPosition, func, ctx,
                        new LocalScope(locals), output, field);
                    if (ifs.Else is not null)
                        CollectReturnPathTags(ifs.Else, isReturnPosition, func, ctx,
                            new LocalScope(locals), output, field);
                    break;

                case BoundExpressionStatement exprStmt when HirBinder.Unwrap(exprStmt.Expression) is BoundMatch match:
                    CollectMatchStatementReturnTags(match, isReturnPosition: true, func, ctx, locals, output, field);
                    break;
            }
        }

        if (block.Result is null)
            return;

        if (isReturnPosition)
            output.UnionWith(ReturnedTags(block.Result, field, func, ctx, locals));
    }

    private static void CollectMatchStatementReturnTags(
        BoundMatch match,
        bool isReturnPosition,
        BoundFunctionDecl? func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string> output, string? field = null)
    {
        var subject = InferMatchSubject(match, func, ctx, locals);
        foreach (var arm in match.Arms)
        {
            var armScope = ArmScope(subject, arm, ctx, locals);
            switch (HirBinder.Unwrap(arm.Body))
            {
                case BoundBlock { Form: BoundBlockForm.Block } armBlock:
                    CollectReturnPathTags(armBlock, isReturnPosition, func, ctx,
                        armScope, output, field);
                    break;

                case BoundBlock { Form: BoundBlockForm.Statement, Statements: [BoundReturn ret] }:
                    output.UnionWith(ReturnedTags(ret.Value, field, func, ctx, armScope));
                    break;

                case BoundBlock { Form: BoundBlockForm.Statement, Statements: [BoundIf armIf] }:
                    CollectReturnPathTags(armIf.Then, isReturnPosition, func, ctx,
                        new LocalScope(armScope), output, field);
                    if (armIf.Else is not null)
                        CollectReturnPathTags(armIf.Else, isReturnPosition, func, ctx,
                            new LocalScope(armScope), output, field);
                    break;

                case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner }
                    when HirBinder.Unwrap(inner) is BoundMatch nested:
                    CollectMatchStatementReturnTags(nested, isReturnPosition, func, ctx, armScope, output, field);
                    break;
            }
        }
    }

    private static HashSet<string> PropagatingParamTags(BoundFunctionDecl func, TaintContext ctx)
    {
        var tags = new HashSet<string>();
        foreach (var param in func.Parameters)
        {
            foreach (var tag in param.Tags)
            {
                if (ctx.IsPropagating(ctx.Key(tag)))
                    tags.Add(ctx.Key(tag));
            }
        }
        return tags;
    }

    private sealed class LocalScope
    {
        private static readonly HashSet<string> Empty = new();

        private readonly Dictionary<string, HashSet<string>> _tags;
        private readonly Dictionary<string, HashSet<string>> _directTags;
        private readonly Dictionary<string, BoundType> _types;
        private Dictionary<string, Dictionary<string, HashSet<string>>>? _fields;
        private Dictionary<string, Func<string, HashSet<string>>>? _selectors;
        private Dictionary<BoundExpr, Dictionary<string, HashSet<string>>>? _projected;
        public (string Binding, Dictionary<string, HashSet<string>> Fields)? FactPayload { get; set; }

        public LocalScope()
        {
            _tags = new Dictionary<string, HashSet<string>>();
            _directTags = new Dictionary<string, HashSet<string>>();
            _types = new Dictionary<string, BoundType>();
        }

        private readonly bool _projectFields;

        public bool TracksFields(TaintContext context) => _projectFields || context.Policy is not null;

        public LocalScope(LocalScope parent, bool projectFields = false)
        {
            _projectFields = projectFields || parent._projectFields;
            _tags = new Dictionary<string, HashSet<string>>(parent._tags);
            _directTags = new Dictionary<string, HashSet<string>>(parent._directTags);
            _types = new Dictionary<string, BoundType>(parent._types);
            FactPayload = parent.FactPayload;
            if (parent._fields is not null)
                _fields = new(parent._fields);
            if (parent._selectors is not null)
                _selectors = new(parent._selectors);
        }

        /// <summary>The tags of one field of the value that <paramref name="name"/> holds, when the binding knows them.</summary>
        public HashSet<string>? FieldTags(string name, string field) =>
            _fields?.TryGetValue(name, out var fields) == true && fields.TryGetValue(field, out var tags) ? tags : null;

        // Adjacent callbacks can each read both fields of the previous result. Cache the shared paths
        // in the scope of the receiver, before the next callback binds its parameters.
        public HashSet<string> Projected(BoundExpr source, string path, BoundFunctionDecl? caller, TaintContext context)
        {
            _projected ??= new(SameSyntax.Instance);
            if (!_projected.TryGetValue(source, out var fields))
                _projected[source] = fields = new(StringComparer.Ordinal);
            if (!fields.TryGetValue(path, out var tags))
                fields[path] = tags = ProjectCore(source, path, caller, context,
                    TracksFields(context) ? this : new LocalScope(this, projectFields: true));
            return new(tags);
        }

        public Func<string, HashSet<string>>? Selector(string name) =>
            _selectors?.TryGetValue(name, out var select) == true ? select : null;

        public void Bind(string name, HashSet<string> tags, HashSet<string> directTags, BoundType? declaredType,
            Dictionary<string, HashSet<string>>? fields = null, Func<string, HashSet<string>>? select = null)
        {
            _projected = null;
            if (select is null)
                _selectors?.Remove(name);
            else
                (_selectors ??= new())[name] = select;
            if (fields is null)
                _fields?.Remove(name);
            else
                (_fields ??= new())[name] = fields;
            _tags[name] = tags;
            _directTags[name] = directTags;
            if (declaredType is not null)
                _types[name] = declaredType;
            else
                _types.Remove(name);
        }

        public bool TryGetTags(string name, out HashSet<string> tags) =>
            _tags.TryGetValue(name, out tags!);

        public bool IsBound(string name) => _tags.ContainsKey(name);

        public HashSet<string> GetDirectTags(string name) =>
            _directTags.TryGetValue(name, out var direct) ? direct : Empty;

        public BoundType? GetDeclaredType(string name) =>
            _types.TryGetValue(name, out var type) ? type : null;
    }

    private static BoundType? DeclaredTypeOf(
        string name, BoundFunctionDecl? func, TaintContext ctx, LocalScope locals)
    {
        if (locals.IsBound(name))
            return locals.GetDeclaredType(name);
        var param = func?.Parameters.FirstOrDefault(p => p.Name == name);
        return param is null ? null : ctx.Bind(param.Type);
    }

    private static HashSet<string> ContainmentTags(string typeName, TaintContext ctx) =>
        ctx.GetContainmentTags(typeName);
}
