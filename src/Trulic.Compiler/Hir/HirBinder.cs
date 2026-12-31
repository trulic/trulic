using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>Binds parsed modules into the typed IR. The binder folds each decorating <c>transitions on</c> block
/// into the block it decorates, sharing the written clause nodes, and types each module of that set once; every node of
/// the written module, decorating clauses included, then reads its resolution, type, conversion, landing and scope from
/// that one typing.</summary>
internal sealed partial class HirBinder
{
    private const int BoundCachePerHead = 4;
    private static readonly ConditionalWeakTable<ParsedModule, List<BoundCacheEntry>> BoundCache = new();
    private sealed record BoundCacheEntry(ParsedModule[] Modules, IReadOnlyList<BoundModule> Bound);

    // Bind(modules) exposes no diagnostics. Reuse the typing alone when this run reported any.
    internal static void RegisterAnalyzed(IReadOnlyList<ParsedModule> modules, ModuleAnalysisSet analyses,
        IReadOnlyList<BoundModule>? cleanBound)
    {
        if (modules.Count == 0 || TryGetCachedBound(modules) is not null) return;
        var snapshot = modules.ToArray();
        Cache(snapshot, cleanBound ?? new BoundModuleList(snapshot, static () => [], analyses));
    }

    internal static void CacheSingleModule(ParsedModule module, BoundModule bound) => Cache([module], [bound]);

    private static IReadOnlyList<BoundModule> Cache(ParsedModule[] snapshot, IReadOnlyList<BoundModule> bound)
    {
        var list = BoundCache.GetValue(snapshot[0], static _ => []);
        lock (list)
        {
            foreach (var entry in list)
                if (SameModuleSequence(entry.Modules, snapshot))
                    return entry.Bound;
            list.Insert(0, new BoundCacheEntry(snapshot, bound));
            if (list.Count > BoundCachePerHead)
                list.RemoveAt(BoundCachePerHead);
            return bound;
        }
    }

    internal static IReadOnlyList<BoundModule>? TryGetCachedBound(IReadOnlyList<ParsedModule> modules)
    {
        if (modules.Count == 0) return null;
        if (BoundCache.TryGetValue(modules[0], out var existing))
        {
            lock (existing)
            {
                for (var i = 0; i < existing.Count; i++)
                    if (SameModuleSequence(existing[i].Modules, modules))
                        return existing[i].Bound;
            }
        }
        return null;
    }

    private static bool SameModuleSequence(ParsedModule[] a, IReadOnlyList<ParsedModule> b)
    {
        if (a.Length != b.Count) return false;
        for (var i = 0; i < a.Length; i++)
            if (!ReferenceEquals(a[i], b[i]))
                return false;
        return true;
    }

    /// <summary>The typed IR of every module of <paramref name="modules"/>, in order, each bound on first read.</summary>
    public static IReadOnlyList<BoundModule> Bind(IReadOnlyList<ParsedModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        if (modules.Count == 0) return Array.Empty<BoundModule>();

        if (TryGetCachedBound(modules) is { } existing) return existing;
        var snapshot = modules.ToArray();
        return Cache(snapshot, new BoundModuleList(snapshot, static () => []));
    }

    internal static IReadOnlyList<BoundModule> ReuseOrBind(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<BoundModule>? bound)
    {
        if (bound is null || bound.Count != modules.Count) return Bind(modules);
        for (var i = 0; i < modules.Count; i++)
            if (!ReferenceEquals(bound[i].Syntax, modules[i]))
                return Bind(modules);
        return bound;
    }

    /// <summary>The typed IR of <paramref name="modules"/>, as <see cref="Bind(IReadOnlyList{ParsedModule})"/>, carrying
    /// the diagnostics <paramref name="result"/> reported for each.</summary>
    public static IReadOnlyList<BoundModule> Bind(AnalysisResult result, IReadOnlyList<ParsedModule> modules) =>
        Bind(modules, () => result.ModuleDiagnostics);

    /// <summary>The typed IR of <paramref name="modules"/>, each module carrying its share of
    /// <paramref name="diagnostics"/>, which is read when a module's diagnostics are first read.</summary>
    public static IReadOnlyList<BoundModule> Bind(
        IReadOnlyList<ParsedModule> modules, Func<IReadOnlyList<ModuleDiagnostic>> diagnostics) =>
        new BoundModuleList(modules, diagnostics);

    /// <summary>The typed IR of <paramref name="modules"/>, as <see cref="Bind(IReadOnlyList{ParsedModule}, Func{IReadOnlyList{ModuleDiagnostic}})"/>,
    /// read from <paramref name="analyses"/>, one per module of <paramref name="modules"/> and in its order.</summary>
    internal static IReadOnlyList<BoundModule> Bind(
        IReadOnlyList<ParsedModule> modules, ModuleAnalysisSet analyses,
        Func<IReadOnlyList<ModuleDiagnostic>> diagnostics) =>
        new BoundModuleList(modules, diagnostics, analyses);

    /// <summary>The typed IR of <paramref name="module"/> bound over <paramref name="modules"/>, which need not
    /// contain it.</summary>
    public static BoundModule Bind(ParsedModule module, IReadOnlyList<ParsedModule> modules)
    {
        for (var i = 0; i < modules.Count; i++)
            if (ReferenceEquals(modules[i], module))
                return Bind(modules)[i];
        return Bind([module, .. modules])[0];
    }

    /// <summary>Bind one member of a scope whose transition fold the caller shares across requests for different modules.</summary>
    internal static BoundModule Bind(ParsedModule module, IReadOnlyList<ParsedModule> scope, TransitionFold fold) =>
        BindOver(module, ModuleAnalysis.Build(module, scope, fold));

    /// <summary>The typed IR of <paramref name="module"/> read from <paramref name="analysis"/>, an analysis of that
    /// module as it stands, such as one a check of another module's type is read with.</summary>
    internal static BoundModule BindOver(ParsedModule module, ModuleAnalysis analysis) =>
        new HirBinder(module, analysis).BindModule(static () => []);

    internal static BoundModule BindOver(
        ParsedModule module, ModuleAnalysis analysis, Func<IReadOnlyList<ModuleDiagnostic>> diagnostics) =>
        new HirBinder(module, analysis).BindModule(() => [.. diagnostics()
            .Where(report => string.Equals(report.ModuleName, module.Name, StringComparison.Ordinal))
            .Select(report => report.Diagnostic)]);

    /// <summary>Binds only the changed function declaration at <paramref name="declarationIndex"/>, reusing all
    /// sibling declarations and imports from <paramref name="baseline"/>.</summary>
    internal static BoundModule BindSingleFunction(
        ParsedModule module,
        ModuleAnalysis analysis,
        BoundModule baseline,
        ImmutableArray<BoundDecl> strippedBaselineDecls,
        int declarationIndex,
        Func<IReadOnlyList<ModuleDiagnostic>> diagnostics) =>
        new HirBinder(module, analysis).BindSingleFunctionModule(baseline, strippedBaselineDecls, declarationIndex, () => [.. diagnostics()
            .Where(report => string.Equals(report.ModuleName, module.Name, StringComparison.Ordinal))
            .Select(report => report.Diagnostic)]);

    /// <summary>The typed IR of each of <paramref name="declarations"/>, declarations of <paramref name="module"/>, read
    /// from <paramref name="analysis"/> as <see cref="BindOver"/> reads them, without binding the rest of the module.</summary>
    internal static ImmutableArray<BoundDecl> BindDeclarationsOver(
        ParsedModule module, ModuleAnalysis analysis, IEnumerable<DeclarationSyntax> declarations)
    {
        var binder = new HirBinder(module, analysis);
        return [.. declarations.Select(binder.BindDeclaration)];
    }

    /// <summary>As <see cref="BindDeclarationsOver(ParsedModule, ModuleAnalysis, IEnumerable{DeclarationSyntax})"/>, for
    /// raw <see cref="SyntaxNode"/> declarations.</summary>
    internal static ImmutableArray<BoundDecl> BindDeclarationsOver(
        ParsedModule module, ModuleAnalysis analysis, IEnumerable<SyntaxNode> declarations)
    {
        var binder = new HirBinder(module, analysis);
        return [.. declarations.Select(node => SyntaxView.Of(node) is DeclarationSyntax decl
            ? binder.BindDeclaration(decl)
            : binder.Register<BoundDecl>(new BoundUnknownDecl(node)))];
    }

    private sealed class BoundModuleList : IReadOnlyList<BoundModule>
    {
        private readonly ParsedModule[] _modules;
        private readonly Func<IReadOnlyList<ModuleDiagnostic>> _diagnostics;
        private readonly Lazy<ModuleAnalysisSet> _analyses;
        private readonly Lazy<BoundModule>[] _bound;

        public BoundModuleList(
            IReadOnlyList<ParsedModule> modules, Func<IReadOnlyList<ModuleDiagnostic>> diagnostics,
            ModuleAnalysisSet? analyses = null)
        {
            _modules = [.. modules];
            _diagnostics = diagnostics;
            _analyses = analyses is not null
                ? new(() => analyses)
                : new(() => ModuleAnalysisSet.Build(_modules));
            _bound = new Lazy<BoundModule>[_modules.Length];
            for (var i = 0; i < _bound.Length; i++)
            {
                var index = i;
                _bound[i] = new(() => BindAt(index));
            }
        }

        private BoundModule BindAt(int index)
        {
            var module = _modules[index];
            var set = _analyses.Value;
            var analysis = set.For(module);
            var bound = new HirBinder(module, analysis).BindModule(() => [.. _diagnostics()
                .Where(report => string.Equals(report.ModuleName, module.Name, StringComparison.Ordinal))
                .Select(report => report.Diagnostic)]);
            if (!analysis.ReadsShadowedSubjectsByName && analysis.HeadReadWhole is null && analysis.SingleFunction is null)
                set.RegisterBound(module, bound);
            return bound;
        }

        public BoundModule this[int index] => _bound[index].Value;

        public int Count => _bound.Length;

        public IEnumerator<BoundModule> GetEnumerator()
        {
            for (var i = 0; i < _bound.Length; i++)
                yield return _bound[i].Value;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private readonly ParsedModule _module;
    private readonly ModuleAnalysis _analysis;
    private readonly BoundFacts _facts;
    private readonly Dictionary<SyntaxNode, BoundNode> _bySyntax = new(ByReference.Instance);
    private readonly Dictionary<SyntaxNode, BoundExpr> _slotted = new(ByReference.Instance);
    private HashSet<string>? _recordFields;
    private HashSet<string>? _capabilities;
    private BoundType? _predicateSubject;

    private HirBinder(ParsedModule module, ModuleAnalysis analysis, BoundFacts? facts = null)
    {
        _module = module;
        _analysis = analysis;
        _facts = facts ?? analysis.Facts;
    }

    private BoundModule BindModule(Func<ImmutableArray<Diagnostic>> diagnostics)
    {
        var syntax = _module.SyntaxTree is { } tree ? ModuleSyntax.Of(tree) : null;
        ImmutableArray<BoundImport> imports = syntax is null
            ? ImmutableArray<BoundImport>.Empty
            : [.. syntax.Imports.Select(import => Register(new BoundImport(
                import.Node, import.ModulePath ?? "", import.Alias, [.. import.TypeList])))];
        ImmutableArray<BoundDecl> declarations = syntax is null
            ? ImmutableArray<BoundDecl>.Empty
            : [.. syntax.Declarations.Select(BindDeclaration)];
        var rootValues = new Dictionary<SourceLocation, BoundExpr>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(_module))
        {
            var value = root.Node switch
            {
                FieldAssignmentSyntax { Value: { } assigned } => assigned,
                FieldExpectationSyntax { Value: { } expected } => expected,
                _ => root.Node,
            };
            if (rootValues.ContainsKey(value.Location) || TypeOf(value) is null)
                continue;
            rootValues[value.Location] = _bySyntax.TryGetValue(value.Node, out var known) && known is BoundExpr expression
                ? expression
                : Unwrap(BindExpr(value));
        }
        return new BoundModule(
            _module, imports, declarations, diagnostics,
            [.. _facts.ReferencedTypes], _analysis, _bySyntax, _slotted, rootValues);
    }

    private BoundModule BindSingleFunctionModule(
        BoundModule baseline,
        ImmutableArray<BoundDecl> strippedBaselineDecls,
        int declarationIndex,
        Func<ImmutableArray<Diagnostic>> diagnostics)
    {
        var syntax = _module.SyntaxTree is { } tree ? ModuleSyntax.Of(tree) : null;
        if (syntax is null
            || strippedBaselineDecls.IsDefaultOrEmpty
            || (uint)declarationIndex >= (uint)syntax.Declarations.Count
            || syntax.Declarations.Count != strippedBaselineDecls.Length
            || syntax.Declarations[declarationIndex] is not FunctionDeclarationSyntax onlyFn)
            return BindModule(diagnostics);

        var decls = strippedBaselineDecls.SetItem(declarationIndex, BindDeclaration(onlyFn));
        // A reader finds a kept declaration by its syntax in either tree.
        for (var i = 0; i < decls.Length; i++)
            if (i != declarationIndex)
                _bySyntax[decls[i].Syntax] = _bySyntax[syntax.Declarations[i].Node] = decls[i];
        var rootValues = new Dictionary<SourceLocation, BoundExpr>();
        foreach (var root in ExpressionRootEnumerator.EnumerateFunction(_module, onlyFn))
        {
            var value = root.Node switch
            {
                FieldAssignmentSyntax { Value: { } assigned } => assigned,
                FieldExpectationSyntax { Value: { } expected } => expected,
                _ => root.Node,
            };
            if (rootValues.ContainsKey(value.Location) || TypeOf(value) is null)
                continue;
            rootValues[value.Location] = _bySyntax.TryGetValue(value.Node, out var known) && known is BoundExpr expression
                ? expression
                : Unwrap(BindExpr(value));
        }
        return new BoundModule(
            _module, baseline.Imports, decls, diagnostics,
            [.. _facts.ReferencedTypes], _analysis, _bySyntax, _slotted, rootValues)
        {
            SingleDeclarationIndex = declarationIndex,
            BeforeChange = baseline,
        };
    }

    private T Register<T>(T node) where T : BoundNode
    {
        if (!node.Synthesized && !_bySyntax.ContainsKey(node.Syntax))
            _bySyntax[node.Syntax] = node;
        return node;
    }

    private static string? DocOf(DocCommentSyntax? doc) => doc?.Text;

    private static BoundTypeRef MissingTypeRef(SourceLocation location) =>
        new(Synthesis.NoSyntax, null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };

    private static BoundErrorExpr MissingExpr(SourceLocation location) =>
        new(Synthesis.NoSyntax, null, [])
        {
            Synthesized = true,
            SynthesizedAt = location,
        };

    private static BoundBlock EmptyBlock(SourceLocation location) =>
        new(Synthesis.NoSyntax, null, [], null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };

    private BoundDecl BindDeclaration(DeclarationSyntax declaration) => Register<BoundDecl>(declaration switch
    {
        ShapeDeclarationSyntax shape => new BoundShapeDecl(
            shape.Node, shape.Name ?? "", shape.Visibility, DocOf(shape.Doc), [.. shape.TypeParams],
            BindTypes(shape.TraitImpls), BindFields(shape.Fields), BindRecordChecks(shape.Fields, shape.Checks),
            shape.Transitions is null ? null : BindTransitions(shape, shape.Transitions),
            BindExamples(shape.Examples), BindTags(shape.Tags), BindImplementations(shape.ImplementBlocks)),
        EntityDeclarationSyntax entity => new BoundEntityDecl(
            entity.Node, entity.Name ?? "", entity.Visibility, DocOf(entity.Doc), [.. entity.TypeParams],
            BindTypes(entity.TraitImpls), BindFields(entity.Fields), BindRecordChecks(entity.Fields, entity.Checks),
            entity.Transitions is null ? null : BindTransitions(entity, entity.Transitions),
            BindExamples(entity.Examples), BindTags(entity.Tags), BindImplementations(entity.ImplementBlocks),
            entity.ExplicitIdentityFields is null ? null : [.. entity.ExplicitIdentityFields],
            IdentityFieldsOf(entity)),
        UnionDeclarationSyntax union => new BoundUnionDecl(
            union.Node, union.Name ?? "", union.Visibility, DocOf(union.Doc), [.. union.TypeParams],
            BindVariants(union.Variants), BindTypes(union.TypeCases),
            union.Transitions is null ? null : BindTransitions(union, union.Transitions)),
        ErrorDeclarationSyntax error => new BoundErrorDecl(
            error.Node, error.Name ?? "", error.Visibility, DocOf(error.Doc), BindVariants(error.Variants)),
        EnumDeclarationSyntax @enum => new BoundEnumDecl(
            @enum.Node, @enum.Name ?? "", @enum.Visibility, DocOf(@enum.Doc),
            [.. @enum.EffectiveDiscriminants().Select(pair =>
                Register(new BoundEnumMember(
                    pair.Member.Node, pair.Member.Name ?? "", pair.Value, pair.Member.Alias, DocOf(pair.Member.Doc))))]),
        TypeAliasDeclarationSyntax alias => BindTypeAlias(alias),
        TraitDeclarationSyntax trait => new BoundTraitDecl(
            trait.Node, trait.Name ?? "", trait.Visibility, DocOf(trait.Doc), BindFields(trait.Fields)),
        TagDeclarationSyntax tag => new BoundTagDecl(
            tag.Node, tag.Name ?? "", tag.Propagates, tag.Redacts, [.. tag.Destinations.Select(d => d.Value)], BindFields(tag.Fields), DocOf(tag.Doc)),
        FunctionDeclarationSyntax function => BindFunction(function),
        ProjectionDeclarationSyntax projection => BindProjection(projection),
        ConstDeclarationSyntax constant => new BoundConstDecl(
            constant.Node, constant.Name ?? "", constant.Visibility, DocOf(constant.Doc),
            constant.Type is { } constType ? BindDeclaredType(constType) : MissingTypeRef(constant.Location),
            BindTags(constant.Tags),
            constant.Value is { } value ? BindExpr(value) : MissingExpr(constant.Location)),
        _ => new BoundUnknownDecl(declaration.Node),
    });

    private BoundTypeAliasDecl BindTypeAlias(TypeAliasDeclarationSyntax alias)
    {
        var subject = alias.Name is { } name ? _analysis.BindTypeNamed(name, alias.Location) : null;
        using var predicateScope = WithPredicateSubject(subject);
        return new BoundTypeAliasDecl(
            alias.Node, alias.Name ?? "", alias.Visibility, DocOf(alias.Doc),
            alias.BaseType is { } baseType ? BindDeclaredType(baseType) : MissingTypeRef(alias.Location),
            BindChecks(alias.Checks), BindVerifyBlocks(alias.VerifyBlocks));
    }

    private BoundProjectionDecl BindProjection(ProjectionDeclarationSyntax projection)
    {
        var initLoc = projection.InitLocation ?? projection.Location;
        var initEnd = projection.InitEnd;
        var initTypeRef = new BoundTypeRef(
            Synthesis.NoSyntax,
            BoundType.Made("_Init", new BoundTypeIdentity.BuiltIn("_Init"), [], initLoc))
        {
            Synthesized = true,
            SynthesizedAt = initLoc,
        };
        var initRecord = new BoundRecord(
            Synthesis.NoSyntax, null, initTypeRef, BindFieldInits(projection.Init), Bare: false)
        {
            Synthesized = true,
            SynthesizedAt = initLoc,
            SynthesizedEnd = initEnd,
        };
        var initBlock = new BoundBlock(Synthesis.NoSyntax, null, [], initRecord)
        {
            Synthesized = true,
            SynthesizedAt = initLoc,
            SynthesizedEnd = initEnd,
        };
        return new BoundProjectionDecl(
            projection.Node,
            projection.Name ?? "",
            projection.EventUnion is { } eventUnion ? BindDeclaredType(eventUnion) : MissingTypeRef(projection.Location),
            projection.Rejects is null ? null : BindDeclaredType(projection.Rejects),
            initBlock,
            [.. projection.Handlers.Select(handler => Register(new BoundWhenHandler(
                handler.Node, handler.EventVariantName ?? "", handler.BindingName ?? "",
                handler.Body is { } body ? BindBlock(body) : EmptyBlock(handler.Location))))],
            BindVerifyBlocks(projection.VerifyBlocks));
    }

    private static ImmutableArray<string> IdentityFieldsOf(EntityDeclarationSyntax entity)
    {
        if (entity.ExplicitIdentityFields is { } explicitFields)
        {
            var fieldNames = new HashSet<string>(
                entity.Fields.Select(f => f.Name).OfType<string>(), StringComparer.Ordinal);
            return explicitFields.All(fieldNames.Contains)
                ? [.. explicitFields]
                : ImmutableArray<string>.Empty;
        }

        var name = entity.Name ?? "";
        var idx = name.IndexOf('<');
        var entityNameBase = idx >= 0 ? name.Substring(0, idx) : name;
        var candidates = entity.Fields
            .Select(f => f.Name)
            .OfType<string>()
            .Where(f => string.Equals(f, "Id", StringComparison.Ordinal)
                     || string.Equals(f, entityNameBase + "Id", StringComparison.Ordinal))
            .ToList();

        return candidates.Count == 1 ? [candidates[0]] : ImmutableArray<string>.Empty;
    }

    private BoundFunctionDecl BindFunction(FunctionDeclarationSyntax function)
    {
        using var capabilities = Using(function.Capabilities);
        var returnType = function.ReturnType is { } ret ? BindDeclaredType(ret) : MissingTypeRef(function.Location);
        var subject = function.FunctionKind == FunctionKind.Extern
            && function.ReturnType is { Name: "Result", TypeArgs: [var success, _] }
            ? _analysis.BindType(success)
            : returnType.Type;
        using var predicateScope = WithPredicateSubject(subject);
        return new(
            function.Node, function.Name ?? "", function.Visibility, DocOf(function.Doc), function.FunctionKind,
            BindParameters(function.Params), returnType, BindTags(function.ReturnTags),
            [.. function.RejectsChannels.Select(BindDeclaredType)], [.. function.Capabilities],
            BindChecks(function.Checks), BindVerifyBlocks(function.VerifyBlocks), BindForallBlocks(function.ForallBlocks),
            function.Body is null ? null : BindBlock(function.Body), [.. function.Fulfills], function.Because) { Tags = BindTags(function.Tags) };
    }

    /// <summary>The checks of a shape or an entity, which read the record's fields.</summary>
    private ImmutableArray<BoundCheck> BindRecordChecks(
        IReadOnlyList<FieldDeclarationSyntax> fields, IEnumerable<CheckClauseSyntax> checks)
    {
        var outer = _recordFields;
        _recordFields = new HashSet<string>(
            fields.Select(field => field.Name).OfType<string>(), StringComparer.Ordinal);
        try
        {
            return BindChecks(checks);
        }
        finally
        {
            _recordFields = outer;
        }
    }

    /// <summary>Puts <paramref name="capabilities"/> in force until the result is disposed.</summary>
    private Restore Using(IEnumerable<string> capabilities)
    {
        var outer = _capabilities;
        _capabilities = new HashSet<string>(
            capabilities.Where(capability => Capabilities.DeclaredType(capability) is not null), StringComparer.Ordinal);
        return new Restore(() => _capabilities = outer);
    }

    private Restore WithPredicateSubject(BoundType? subject)
    {
        var outer = _predicateSubject;
        _predicateSubject = subject;
        return new Restore(() => _predicateSubject = outer);
    }

    private readonly struct Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    private ImmutableArray<BoundTypeRef> BindTypes(IEnumerable<TypeReferenceSyntax> types) => [.. types.Select(BindDeclaredType)];

    /// <summary>A type in a declaration position: the type the typing gives it there, else the type it names in this
    /// module.</summary>
    private BoundTypeRef BindDeclaredType(TypeReferenceSyntax type) =>
        Register(new BoundTypeRef(type.Node, _facts.TypeOf(type) ?? _analysis.BindType(type)));

    /// <summary>A type inside a value or a pattern: only the type the typing gives it there.</summary>
    private BoundTypeRef BindWrittenType(TypeReferenceSyntax type) =>
        Register(new BoundTypeRef(type.Node, _facts.TypeOf(type)));

    private ImmutableArray<BoundField> BindFields(IEnumerable<FieldDeclarationSyntax> fields) => [.. fields.Select(field =>
        Register(new BoundField(
            field.Node, field.Name ?? "",
            field.Type is { } fieldType ? BindDeclaredType(fieldType) : MissingTypeRef(field.Location),
            BindTags(field.Tags), DocOf(field.Doc), Default: null)))];

    private ImmutableArray<BoundParameter> BindParameters(IEnumerable<ParameterSyntax> parameters) => [.. parameters.Select(parameter =>
        Register(new BoundParameter(
            parameter.Node, parameter.Name ?? "",
            parameter.Type is { } paramType ? BindDeclaredType(paramType) : MissingTypeRef(parameter.Location),
            BindTags(parameter.Tags))))];

    private ImmutableArray<BoundVariant> BindVariants(IEnumerable<UnionVariantSyntax> variants) => [.. variants.Select(variant =>
        Register(new BoundVariant(variant.Node, variant.Name ?? "", BindFields(variant.Fields), DocOf(variant.Doc))))];

    private ImmutableArray<BoundTag> BindTags(IEnumerable<TagApplicationSyntax> tags) => [.. tags.Select(tag =>
        Register(new BoundTag(tag.Node, tag.Name ?? "", BindFieldInits(tag.Args))))];

    private ImmutableArray<BoundImplementation> BindImplementations(IEnumerable<ImplementBlockSyntax> blocks) => [.. blocks.Select(block =>
        Register(new BoundImplementation(block.Node, block.TraitName ?? "",
            [.. block.Mappings.Select(mapping => (mapping.TraitField ?? "", mapping.SourcePath.ToImmutableArray()))])))];

    private ImmutableArray<BoundCheck> BindChecks(IEnumerable<CheckClauseSyntax> checks) => [.. checks.Select(check =>
        Register(new BoundCheck(
            check.Node, check.Label,
            check.Condition is { } cond ? BindExpr(cond) : MissingExpr(check.Location),
            check.RejectsExpr is { } rej ? BindExpr(rej) : MissingExpr(check.Location),
            check.Because)))];

    private ImmutableArray<BoundExample> BindExamples(IEnumerable<ExampleBlockSyntax> examples) => [.. examples.Select(example =>
        Register(new BoundExample(
            example.Node, example.Name ?? "", example.Type is null ? null : BindDeclaredType(example.Type),
            BindFieldInits(example.Assignments), DocOf(example.Doc))))];

    private ImmutableArray<BoundFieldInit> BindFieldInits(IEnumerable<FieldAssignmentSyntax> assignments) =>
        [.. assignments.Select(assignment => (BoundFieldInit)Unwrap(BindExpr(assignment)))];

    private ImmutableArray<BoundVerify> BindVerifyBlocks(IEnumerable<VerifyBlockSyntax> blocks) => [.. blocks.Select(block =>
        Register(new BoundVerify(
            block.Node, block.Name ?? "", BindRows(block.Assertions), [.. block.Fulfills], DocOf(block.Doc), block.Because)))];

    private ImmutableArray<BoundForall> BindForallBlocks(IEnumerable<ForallBlockSyntax> blocks) => [.. blocks.Select(block =>
        Register(new BoundForall(
            block.Node, block.Name ?? "",
            [.. block.Bindings.Select(binding => Register(new BoundForallBinding(
                binding.Node, binding.Name ?? "", ForallBindingTypes.Resolved(binding, _facts), _facts.TypeOf(binding),
                _facts.UsedAtTwoTypes(binding))))],
            block.Where is null ? null : BindExpr(block.Where),
            BindRows(block.Assertions), [.. block.Fulfills], DocOf(block.Doc), block.Because)))];

    private ImmutableArray<BoundVerifyRow> BindRows(IEnumerable<VerifyRowSyntax> rows) => [.. rows.Select(BindRow)];

    private BoundVerifyRow BindRow(VerifyRowSyntax row)
    {
        var inputs = row.Inputs.Select(input => Register(new BoundRowInput(
            input.Node, BindExpr(input), _facts.RowSlotOf(row, input) is { } slot ? Slot(slot) : null))).ToImmutableArray();
        using Restore? observation = row.Query is { } name && _analysis.FunctionsByName.TryGetValue(name, out var query)
            ? WithPredicateSubject(_analysis.BindType(ExternContracts.GetSuccessType(query))) : null;
        // A transition row of a generic host runs the instance that its subject spells.
        using Restore? instance = _predicateSubject is { TypeArguments.Count: 0 } host && inputs.Length > 0
            && Unwrap(inputs[0].Value).Type is { TypeArguments.Count: > 0 } spelled && spelled.Identity == host.Identity
            ? WithPredicateSubject(spelled) : null;
        var expectation = row.Expected is { } expected
            ? BindExpectation(expected)
            : new BoundExpectation(Synthesis.NoSyntax, null, "==", null, null, null)
            {
                Synthesized = true,
                SynthesizedAt = row.Location,
            };
        return Register(new BoundVerifyRow(
            row.Node, inputs, [.. _facts.RowSlotsOf(row).Select(Slot)], expectation, row.SubjectExplicit, row.StartsFromState)
        {
            Participants = row.Given is { } given ? [.. given.Concat(row.Results ?? []).Select(BindExpr)] : [],
        });
    }

    private BoundExpectation BindExpectation(VerifyExpectationSyntax expected) => Register(new BoundExpectation(
        expected.Node,
        expected.EqualityValue is null ? null : BindExpr(expected.EqualityValue),
        expected.ComparisonOp,
        expected.PatternItems is null ? null : [.. expected.PatternItems.Select(BindExpectationItem)],
        expected.RejectsValue is null ? null : BindExpr(expected.RejectsValue),
        expected.EmitsValues is null ? null : [.. expected.EmitsValues.Select(BindExpr)])
    {
        NeverRejects = expected.NeverRejects,
        Law = expected.Law is null ? null : BindExpr(expected.Law),
    });

    /// <summary>The <c>is { … }</c> items of an expected event or rejection, each read against the case
    /// <paramref name="caseType"/>.</summary>
    private ImmutableArray<BoundExpectationItem> BindPayloadItems(IReadOnlyList<FieldExpectationSyntax> items, BoundType? caseType)
    {
        if (items.Count == 0)
            return [];
        using var predicateScope = WithPredicateSubject(caseType);
        return [.. items.Select(BindExpectationItem)];
    }

    private BoundExpectationItem BindExpectationItem(FieldExpectationSyntax item)
    {
        if (item.Value is { } val)
        {
            ImmutableArray<string> path = item.Path is { } itemPath ? [.. itemPath] : ImmutableArray<string>.Empty;
            var field = new BoundFieldInit(
                item.Node, TypeOf(item), path, Key: null, BindExpr(val));
            return Register(new BoundExpectationItem(item.Node, field, Predicate: null, BoundPath: null));
        }
        if (item.BoundPath is { } boundPath && item.Predicate is { } comparison)
        {
            var predicate = BindFieldExpectationPredicate(comparison, boundPath);
            return Register(new BoundExpectationItem(item.Node, Field: null, predicate, [.. boundPath]));
        }
        return Register(new BoundExpectationItem(
            item.Node, Field: null, item.Predicate is null ? null : BindExpr(item.Predicate), BoundPath: null));
    }

    private static BoundRowSlot Slot(RowSlot slot) => new(
        slot.Name,
        slot.Kind switch
        {
            RowSlotKind.Receiver => BoundRowSlotKind.Receiver,
            RowSlotKind.Capability => BoundRowSlotKind.Capability,
            _ => BoundRowSlotKind.Parameter,
        },
        slot.Declared,
        slot.Type);

    private BoundTransitions BindTransitions(DeclarationSyntax host, TransitionsBlockSyntax block)
    {
        var decoration = _analysis.TransitionFold.Of(host);
        var isDecorating = decoration is { Refused: false };
        var isRefusedDecoration = decoration is { Refused: true };
        var isDecorated = host is UnionDeclarationSyntax union && _analysis.TransitionFold.IsDecorated(union);
        ImmutableArray<string> capabilitiesInForce = isDecorating
            ? decoration!.CapabilitiesInForce
            : [.. block.Capabilities];
        using var capabilities = Using(capabilitiesInForce);
        var hostType = host.Name is { } hostName ? _analysis.BindTypeNamed(hostName, host.Location) : null;
        using var predicateScope = WithPredicateSubject(hostType);
        ImmutableArray<BoundFieldInit>? initRecord = block.InitRecord is null ? null : BindFieldInits(block.InitRecord);
        ImmutableArray<BoundTransitionEntry> entries = [.. block.Entries.Select(BindTransitionEntry)];
        return Register(new BoundTransitions(
            block.Node, block.TargetField, [.. block.Capabilities], block.InitState,
            initRecord,
            entries,
            [.. block.Never.Select(never => Register(new BoundNeverTransition(
                never.Node, [.. never.SourceVariants], never.TargetVariant ?? "", never.Because, never.Ever, never.FromInit)))],
            [.. block.Handles.Select(group => Register(new BoundHandlesGroup(
                group.Node,
                group.Union is { } groupUnion ? BindDeclaredType(groupUnion) : MissingTypeRef(group.Location),
                [.. group.Facts.Select(BindFactEntry)],
                TransitionRejections.FactChannelType(group, _analysis)) {
                    Key = [.. group.Key],
                    Identity = host is EntityDeclarationSyntax entity && group.Key.Count > 0 ? IdentityFieldsOf(entity) : [],
                }))],
            BindVerifyBlocks(block.VerifyBlocks), BindForallBlocks(block.ForallBlocks),
            block.WholeRecord, isDecorated, isDecorating)
        {
            RefusedDecoration = isRefusedDecoration,
            CapabilitiesInForce = capabilitiesInForce,
            Lent = isDecorating ? [.. decoration!.Transitions.Select(lent => BindLentTransition(block, lent, decoration, entries))] : [],
            StartState = block.InitState ?? (isDecorating ? decoration!.InitState : null),
            HasLentError = isDecorating && decoration!.HasLentError,
            LentErrorUnion = isDecorating ? decoration!.LentErrorUnion : null,
            LentErrorModule = isDecorating ? decoration!.LentErrorModule : null,
        });
    }

    private BoundLentTransition BindLentTransition(
        TransitionsBlockSyntax block,
        TransitionFold.LentTransition lent,
        TransitionFold.Decoration decoration,
        ImmutableArray<BoundTransitionEntry> entries)
    {
        var boundDecoration = lent.Decoration is null
            ? null
            : entries.FirstOrDefault(entry => ReferenceEquals(entry.Syntax, lent.Decoration.Node));
        var parameters = ImmutableArray.CreateBuilder<BoundLentParameter>(lent.Parameters.Length);
        var boundParams = ImmutableArray.CreateBuilder<BoundParameter>(lent.Parameters.Length);
        for (var i = 0; i < lent.Parameters.Length; i++)
        {
            var written = lent.Parameters[i];
            var own = i < lent.LentParameters ? null
                : boundDecoration?.Parameters.FirstOrDefault(parameter => parameter.Name == written.Name);
            if (own is not null)
            {
                parameters.Add(new BoundLentParameter(own.Name, own.Type.Type, own));
                boundParams.Add(own);
            }
            else
            {
                var boundType = (written.Type.Syntax is { } typeSyntax ? _facts.TypeOf(typeSyntax) : null)
                    ?? _analysis.BindType(written.Type);
                var boundTypeRef = written.Type.Syntax is { } ts
                    ? new BoundTypeRef(ts.Node, boundType)
                    : new BoundTypeRef(Synthesis.NoSyntax, boundType)
                    {
                        Synthesized = true,
                        SynthesizedAt = written.Type.Location,
                    };
                parameters.Add(new BoundLentParameter(written.Name, boundType, null));
                boundParams.Add(new BoundParameter(written.Syntax.Node, written.Name, boundTypeRef, BindTags(written.Tags)));
            }
        }
        // A decorating clause shares syntax across overloads, but each signature gives it its own types.
        var clauses = lent.Decoration?.Clauses is { } writtenClauses && _facts.FactsFor(lent) is { } facts
            ? new HirBinder(_module, _analysis, facts)
            {
                _capabilities = _capabilities,
                _predicateSubject = _predicateSubject,
                _recordFields = _recordFields,
            }.BindArrow(writtenClauses)
            : boundDecoration?.Clauses;
        var hasClausesOrLinks = clauses is { HasClausesOrLinks: true };
        var isPlain = clauses is null || (clauses.Checks.Length == 0 && clauses.Updates.Length == 0 && clauses.Events.IsEmpty);
        var arrowSiteLocation = !lent.Moves ? lent.Location
            : hasClausesOrLinks ? lent.Location
            : block.Location;
        var arrowSiteEnd = !lent.Moves ? lent.End
            : isPlain ? null
            : lent.End;
        return new BoundLentTransition(
            lent.Declared.Name ?? "", lent.Location, lent.End, lent.LentParameters, parameters.MoveToImmutable(),
            clauses, lent.Moves)
        {
            UnionEmits = lent.Declared.Arrows.Any(a => a.Events.Count != 0),
            LentFrom = lent.At,
            OverloadName = decoration.NameOf(lent),
            ArrowSiteLocation = arrowSiteLocation,
            ArrowSiteEnd = arrowSiteEnd,
            Doc = DocOf(lent.Doc),
            Rationale = lent.Rationale,
            BoundParameters = boundParams.MoveToImmutable(),
        };
    }

    private BoundTransitionEntry BindTransitionEntry(TransitionSyntax entry)
    {
        if (_bySyntax.TryGetValue(entry.Node, out var known) && known is BoundTransitionEntry bound)
            return bound;
        return Register(new BoundTransitionEntry(
            entry.Node, entry.Name ?? "", BindParameters(entry.Params),
            [.. entry.Arrows.Select(BindArrow)],
            entry.Clauses is null ? null : BindArrow(entry.Clauses),
            DocOf(entry.Doc), entry.StatedRationale,
            entry.OtherwiseRejects is null ? null : BindExpr(entry.OtherwiseRejects),
            HeadPattern: null,
            Binding: null));
    }

    private BoundTransitionEntry BindFactEntry(FactSyntax fact)
    {
        if (_bySyntax.TryGetValue(fact.Node, out var known) && known is BoundTransitionEntry bound)
            return bound;
        return Register(new BoundTransitionEntry(
            fact.Node, fact.Name ?? "", [],
            [.. fact.Arrows.Select(BindArrow)],
            Clauses: null,
            DocOf(fact.Doc), Rationale: null,
            OtherwiseRejects: null,
            fact.HeadPattern is null ? null : BindPattern(fact.HeadPattern, null, null, topLevel: true),
            fact.Binding));
    }

    private BoundTransitionArrow BindArrow(TransitionArrowSyntax arrow)
    {
        if (_bySyntax.TryGetValue(arrow.Node, out var known) && known is BoundTransitionArrow bound)
            return bound;
        var hasSourcePatterns = !arrow.FromAny
            && arrow.Sources.Any(p => p is not (WildcardPatternSyntax or NameExpressionSyntax or NamePatternSyntax or CasePatternSyntax { Parts.Count: 1 }));
        ImmutableArray<BoundPattern> sourcePatterns = hasSourcePatterns
            ? [.. arrow.Sources.Select(pattern => BindPattern(pattern, null, null, topLevel: true))]
            : [];
        return Register(new BoundTransitionArrow(
            arrow.Node, [.. arrow.SourceVariants],
            sourcePatterns,
            arrow.TargetVariant is null ? null : BindExpr(arrow.TargetVariant),
            arrow.Guard is null ? null : BindExpr(arrow.Guard),
            BindChecks(arrow.Checks), BindFieldInits(arrow.WithUpdates), [.. arrow.Fulfills],
            arrow.StatedRationale, arrow.FromInit, arrow.FromAny) { Events = [.. arrow.Events.Select(BindExpr)] });
    }

    private sealed class ByReference : IEqualityComparer<SyntaxNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(SyntaxNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
