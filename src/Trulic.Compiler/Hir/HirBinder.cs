using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Hir;

/// <summary>Binds parsed modules into the typed IR. The binder folds each decorating <c>transitions on</c> block
/// into the block it decorates, sharing the written clause nodes, and types each module of that set once; every node of
/// the written module, decorating clauses included, then reads its resolution, type, conversion, landing and scope from
/// that one typing.</summary>
internal sealed partial class HirBinder
{
    /// <summary>The typed IR of every module of <paramref name="modules"/>, in order, each bound on first read.</summary>
    public static IReadOnlyList<BoundModule> Bind(IReadOnlyList<ModuleDecl> modules) => Bind(modules, static () => []);

    /// <summary>The typed IR of <paramref name="modules"/>, as <see cref="Bind(IReadOnlyList{ModuleDecl})"/>, carrying
    /// the diagnostics <paramref name="result"/> reported for each.</summary>
    public static IReadOnlyList<BoundModule> Bind(AnalysisResult result, IReadOnlyList<ModuleDecl> modules) =>
        Bind(modules, () => result.ModuleDiagnostics);

    /// <summary>The typed IR of <paramref name="modules"/>, each module carrying its share of
    /// <paramref name="diagnostics"/>, which is read when a module's diagnostics are first read.</summary>
    public static IReadOnlyList<BoundModule> Bind(
        IReadOnlyList<ModuleDecl> modules, Func<IReadOnlyList<ModuleDiagnostic>> diagnostics) =>
        new BoundModuleList(modules, diagnostics);

    /// <summary>The typed IR of <paramref name="modules"/>, as <see cref="Bind(IReadOnlyList{ModuleDecl}, Func{IReadOnlyList{ModuleDiagnostic}})"/>,
    /// read from <paramref name="analyses"/>, an analysis of <paramref name="view"/>: the modules with each decorating
    /// block folded in sharing its written clauses, one per module of <paramref name="modules"/> and in its order.</summary>
    internal static IReadOnlyList<BoundModule> Bind(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<ModuleDecl> view, ModuleAnalysisSet analyses,
        Func<IReadOnlyList<ModuleDiagnostic>> diagnostics) =>
        new BoundModuleList(modules, diagnostics, (view, analyses));

    /// <summary>The typed IR of <paramref name="module"/> bound over <paramref name="modules"/>, which need not
    /// contain it.</summary>
    public static BoundModule Bind(ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var view = TransitionDecoration.Expand(
            [module, .. modules.Where(other => !ReferenceEquals(other, module))], shareWrittenClauses: true);
        var analysis = ModuleAnalysis.Build(view[0], view);
        return new HirBinder(module, analysis).BindModule(static () => []);
    }

    /// <summary>The typed IR of <paramref name="module"/> read from <paramref name="analysis"/>, an analysis of that
    /// module as it stands, such as one a check of another module's type is read with.</summary>
    internal static BoundModule BindOver(ModuleDecl module, ModuleAnalysis analysis) =>
        new HirBinder(module, analysis).BindModule(static () => []);

    /// <summary>The typed IR of each of <paramref name="declarations"/>, declarations of <paramref name="module"/>, read
    /// from <paramref name="analysis"/> as <see cref="BindOver"/> reads them, without binding the rest of the module.</summary>
    internal static ImmutableArray<BoundDecl> BindDeclarationsOver(
        ModuleDecl module, ModuleAnalysis analysis, IEnumerable<AstNode> declarations)
    {
        var binder = new HirBinder(module, analysis);
        return [.. declarations.Select(binder.BindDeclaration)];
    }

    private sealed class BoundModuleList : IReadOnlyList<BoundModule>
    {
        private readonly ModuleDecl[] _modules;
        private readonly Func<IReadOnlyList<ModuleDiagnostic>> _diagnostics;
        private readonly Lazy<(IReadOnlyList<ModuleDecl> View, ModuleAnalysisSet Analyses)> _facts;
        private readonly Lazy<BoundModule>[] _bound;

        public BoundModuleList(
            IReadOnlyList<ModuleDecl> modules, Func<IReadOnlyList<ModuleDiagnostic>> diagnostics,
            (IReadOnlyList<ModuleDecl> View, ModuleAnalysisSet Analyses)? typed = null)
        {
            _modules = [.. modules];
            _diagnostics = diagnostics;
            _facts = typed is { } known
                ? new(() => known)
                : new(() =>
                {
                    var view = TransitionDecoration.Expand(_modules, shareWrittenClauses: true);
                    return (view, ModuleAnalysisSet.Build(view));
                });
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
            var (view, analyses) = _facts.Value;
            return new HirBinder(module, analyses.For(view[index])).BindModule(() => [.. _diagnostics()
                .Where(report => string.Equals(report.ModuleName, module.Name, StringComparison.Ordinal))
                .Select(report => report.Diagnostic)]);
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

    private readonly ModuleDecl _module;
    private readonly ModuleAnalysis _analysis;
    private readonly BoundFacts _facts;
    private readonly Dictionary<AstNode, BoundNode> _bySyntax = new(ByReference.Instance);
    private readonly Dictionary<AstNode, BoundExpr> _slotted = new(ByReference.Instance);
    private HashSet<string>? _recordFields;
    private HashSet<string>? _capabilities;

    private HirBinder(ModuleDecl module, ModuleAnalysis analysis)
    {
        _module = module;
        _analysis = analysis;
        _facts = analysis.Facts;
    }

    private BoundModule BindModule(Func<ImmutableArray<Diagnostic>> diagnostics)
    {
        var imports = _module.Imports
            .Select(import => Register(new BoundImport(import, import.ModulePath, import.Alias, [.. import.TypeList])))
            .ToImmutableArray();
        var declarations = _module.Declarations.Select(BindDeclaration).ToImmutableArray();
        var rootValues = new Dictionary<SourceLocation, BoundExpr>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(_module))
        {
            var value = root.Node is FieldAssignment named ? named.Value : root.Node;
            if (rootValues.ContainsKey(value.Location) || TypeOf(value) is null)
                continue;
            rootValues[value.Location] = _bySyntax.TryGetValue(value, out var known) && known is BoundExpr expression
                ? expression
                : Unwrap(BindExpr(value));
        }
        return new BoundModule(
            _module, imports, declarations, diagnostics,
            [.. _facts.ReferencedTypes], _analysis, _bySyntax, _slotted, rootValues);
    }

    private T Register<T>(T node) where T : BoundNode
    {
        if (!_bySyntax.ContainsKey(node.Syntax))
            _bySyntax[node.Syntax] = node;
        return node;
    }

    private static string? DocOf(DocComment? doc) => doc?.Text;

    private BoundDecl BindDeclaration(AstNode declaration) => Register<BoundDecl>(declaration switch
    {
        ShapeDecl shape => new BoundShapeDecl(
            shape, shape.Name, shape.Visibility, DocOf(shape.Doc), [.. shape.TypeParams],
            BindTypes(shape.TraitImpls), BindFields(shape.Fields), BindRecordChecks(shape.Fields, shape.Checks),
            shape.Transitions is null ? null : BindTransitions(shape.Transitions),
            BindExamples(shape.Examples), BindTags(shape.Tags), BindImplementations(shape.ImplementBlocks)),
        EntityDecl entity => new BoundEntityDecl(
            entity, entity.Name, entity.Visibility, DocOf(entity.Doc), [.. entity.TypeParams],
            BindTypes(entity.TraitImpls), BindFields(entity.Fields), BindRecordChecks(entity.Fields, entity.Checks),
            entity.Transitions is null ? null : BindTransitions(entity.Transitions),
            BindExamples(entity.Examples), BindTags(entity.Tags), BindImplementations(entity.ImplementBlocks),
            entity.ExplicitIdentityFields is null ? null : [.. entity.ExplicitIdentityFields],
            [.. EntityIdentityAnalyzer.IdentityFieldsOf(entity)]),
        UnionDecl union => new BoundUnionDecl(
            union, union.Name, union.Visibility, DocOf(union.Doc), [.. union.TypeParams],
            BindVariants(union.Variants), BindTypes(union.TypeCases),
            union.Transitions is null ? null : BindTransitions(union.Transitions)),
        ErrorDecl error => new BoundErrorDecl(error, error.Name, error.Visibility, DocOf(error.Doc), BindVariants(error.Variants)),
        EnumDecl @enum => new BoundEnumDecl(
            @enum, @enum.Name, @enum.Visibility, DocOf(@enum.Doc),
            [.. @enum.EffectiveDiscriminants().Select(pair =>
                Register(new BoundEnumMember(pair.Member, pair.Member.Name, pair.Value, pair.Member.Alias, DocOf(pair.Member.Doc))))]),
        TypeAliasDecl alias => new BoundTypeAliasDecl(
            alias, alias.Name, alias.Visibility, DocOf(alias.Doc), BindDeclaredType(alias.BaseType),
            BindChecks(alias.Checks), BindVerifyBlocks(alias.VerifyBlocks)),
        TraitDecl trait => new BoundTraitDecl(trait, trait.Name, trait.Visibility, DocOf(trait.Doc), BindFields(trait.Fields)),
        TagDecl tag => new BoundTagDecl(tag, tag.Name, tag.Propagates, [.. tag.Blocks], BindFields(tag.Fields)),
        FunctionDecl function => BindFunction(function),
        ProjectionDecl projection => new BoundProjectionDecl(
            projection, projection.Name, BindDeclaredType(projection.EventUnion),
            projection.Rejects is null ? null : BindDeclaredType(projection.Rejects),
            BindBlock(projection.InitBlock),
            [.. projection.Handlers.Select(handler => Register(new BoundWhenHandler(
                handler, handler.EventVariantName, handler.BindingName, BindBlock(handler.Body))))],
            BindVerifyBlocks(projection.VerifyBlocks)),
        _ => new BoundUnknownDecl(declaration),
    });

    private BoundFunctionDecl BindFunction(FunctionDecl function)
    {
        using var capabilities = Using(function.Capabilities);
        return new(
            function, function.Name, function.Visibility, DocOf(function.Doc), function.Kind,
            BindParameters(function.Params), BindDeclaredType(function.ReturnType), BindTags(function.ReturnTags),
            [.. function.RejectsChannels.Select(BindDeclaredType)], [.. function.Capabilities],
            BindChecks(function.Checks), BindVerifyBlocks(function.VerifyBlocks), BindForallBlocks(function.ForallBlocks),
            function.Body is null ? null : BindBlock(function.Body), [.. function.Fulfills], function.Because);
    }

    /// <summary>The checks of a shape or an entity, which read the record's fields.</summary>
    private ImmutableArray<BoundCheck> BindRecordChecks(IReadOnlyList<FieldDecl> fields, IEnumerable<CheckClause> checks)
    {
        var outer = _recordFields;
        _recordFields = new HashSet<string>(fields.Select(field => field.Name), StringComparer.Ordinal);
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

    private readonly struct Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    private ImmutableArray<BoundTypeRef> BindTypes(IEnumerable<TypeRef> types) => [.. types.Select(BindDeclaredType)];

    /// <summary>A type in a declaration position: the type the typing gives it there, else the type it names in this
    /// module.</summary>
    private BoundTypeRef BindDeclaredType(TypeRef type) =>
        Register(new BoundTypeRef(type, _facts.TypeOf(type) ?? _analysis.BindType(type)));

    /// <summary>A type inside a value or a pattern: only the type the typing gives it there.</summary>
    private BoundTypeRef BindWrittenType(TypeRef type) => Register(new BoundTypeRef(type, _facts.TypeOf(type)));

    private ImmutableArray<BoundField> BindFields(IEnumerable<FieldDecl> fields) => [.. fields.Select(field => Register(new BoundField(
        field, field.Name, BindDeclaredType(field.Type), BindTags(field.Tags), DocOf(field.Doc),
        field.Default is null ? null : BindExpr(field.Default))))];

    private ImmutableArray<BoundParameter> BindParameters(IEnumerable<ParamDecl> parameters) => [.. parameters.Select(parameter =>
        Register(new BoundParameter(parameter, parameter.Name, BindDeclaredType(parameter.Type), BindTags(parameter.Tags))))];

    private ImmutableArray<BoundVariant> BindVariants(IEnumerable<UnionVariant> variants) => [.. variants.Select(variant =>
        Register(new BoundVariant(variant, variant.Name, BindFields(variant.Fields), DocOf(variant.Doc))))];

    private ImmutableArray<BoundTag> BindTags(IEnumerable<TagApplication> tags) => [.. tags.Select(tag =>
        Register(new BoundTag(tag, tag.Name, BindFieldInits(tag.Args))))];

    private ImmutableArray<BoundImplementation> BindImplementations(IEnumerable<ImplementBlock> blocks) => [.. blocks.Select(block =>
        Register(new BoundImplementation(block, block.TraitName,
            [.. block.Mappings.Select(mapping => (mapping.TraitField, mapping.SourcePath.ToImmutableArray()))])))];

    private ImmutableArray<BoundCheck> BindChecks(IEnumerable<CheckClause> checks) => [.. checks.Select(check =>
        Register(new BoundCheck(check, check.Label, BindExpr(check.Condition), BindExpr(check.RejectsExpr), check.Because)))];

    private ImmutableArray<BoundExample> BindExamples(IEnumerable<ExampleBlock> examples) => [.. examples.Select(example =>
        Register(new BoundExample(example, example.Name, example.Type is null ? null : BindDeclaredType(example.Type),
            BindFieldInits(example.Assignments), DocOf(example.Doc))))];

    private ImmutableArray<BoundFieldInit> BindFieldInits(IEnumerable<FieldAssignment> assignments) =>
        [.. assignments.Select(assignment => (BoundFieldInit)Unwrap(BindExpr(assignment)))];

    private ImmutableArray<BoundVerify> BindVerifyBlocks(IEnumerable<VerifyBlock> blocks) => [.. blocks.Select(block =>
        Register(new BoundVerify(block, block.Name, BindRows(block.Assertions), [.. block.Fulfills], DocOf(block.Doc))))];

    private ImmutableArray<BoundForall> BindForallBlocks(IEnumerable<ForallBlock> blocks) => [.. blocks.Select(block =>
        Register(new BoundForall(
            block, block.Name,
            [.. block.Bindings.Select(binding => Register(new BoundForallBinding(
                binding, binding.Name, ForallBindingTypes.Resolved(binding, _facts), _facts.TypeOf(binding),
                _facts.UsedAtTwoTypes(binding))))],
            block.Where is null ? null : BindExpr(block.Where),
            BindRows(block.Assertions), [.. block.Fulfills])))];

    private ImmutableArray<BoundVerifyRow> BindRows(IEnumerable<VerifyAssertion> rows) => [.. rows.Select(BindRow)];

    private BoundVerifyRow BindRow(VerifyAssertion row)
    {
        var inputs = row.Inputs.Select(input => Register(new BoundRowInput(
            input, BindExpr(input), _facts.RowSlotOf(row, input) is { } slot ? Slot(slot) : null))).ToImmutableArray();
        var expected = row.Expected;
        var expectation = Register(new BoundExpectation(
            expected,
            expected.EqualityValue is null ? null : BindExpr(expected.EqualityValue),
            expected.ComparisonOp,
            expected.PatternItems is null ? null : [.. expected.PatternItems.Select(item => Register(new BoundExpectationItem(
                item,
                item.Field is null ? null : (BoundFieldInit)Unwrap(BindExpr(item.Field)),
                item.Predicate is null ? null : BindExpr(item.Predicate),
                item.BoundPath is null ? null : [.. item.BoundPath])))],
            expected.RejectsValue is null ? null : BindExpr(expected.RejectsValue),
            expected.EmitsValues is null ? null : [.. expected.EmitsValues.Select(BindExpr)],
            expected.TaggedWith is null ? null : BindTags(expected.TaggedWith),
            expected.NotTagged));
        return Register(new BoundVerifyRow(
            row, inputs, [.. _facts.RowSlotsOf(row).Select(Slot)], expectation, row.SubjectExplicit, row.StartsFromState));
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

    private BoundTransitions BindTransitions(TransitionsBlock block)
    {
        var typed = TypedBlock(block);
        using var capabilities = Using(typed.Capabilities);
        return BindTransitions(block, typed);
    }

    private BoundTransitions BindTransitions(TransitionsBlock block, TransitionsBlock typed)
    {
        ImmutableArray<BoundFieldInit>? initRecord = block.InitRecord is null ? null : BindFieldInits(block.InitRecord);
        ImmutableArray<BoundTransitionEntry> entries = [.. block.Entries.Select(BindTransitionEntry)];
        return BindTransitions(block, typed, initRecord, entries);
    }

    private BoundTransitions BindTransitions(
        TransitionsBlock block, TransitionsBlock typed, ImmutableArray<BoundFieldInit>? initRecord,
        ImmutableArray<BoundTransitionEntry> entries) => Register(new BoundTransitions(
        block, block.TargetField, [.. block.Capabilities], block.InitState,
        initRecord,
        entries,
        [.. block.Never.Select(never => Register(new BoundNeverTransition(
            never, [.. never.SourceVariants], never.TargetVariant, never.Because, never.Ever, never.FromInit)))],
        [.. block.Handles.Select(group => Register(new BoundHandlesGroup(
            group, BindDeclaredType(group.Union), [.. group.Facts.Select(BindTransitionEntry)],
            TransitionRejections.FactChannelType(group, _analysis))))],
        BindVerifyBlocks(block.VerifyBlocks), BindForallBlocks(block.ForallBlocks),
        block.WholeRecord, typed.Decorated, typed.Decorating)
    {
        Folded = typed,
        CapabilitiesInForce = [.. typed.Capabilities],
        Lent = typed.Decorating ? [.. typed.Entries.Select(folded => LentTransition(folded, typed, entries))] : [],
        StartState = block.InitState ?? (typed.Decorating ? typed.InitState : null),
    });

    /// <summary>A transition of the folded block, read with the clauses of the entry the decorating block writes for
    /// it or, in a module bound after its decorations were folded in, of the entry that holds them.</summary>
    private BoundLentTransition LentTransition(
        TransitionEntry folded, TransitionsBlock typed, ImmutableArray<BoundTransitionEntry> entries)
    {
        var decoration = entries.FirstOrDefault(entry => entry.Name == folded.Name && entry.Clauses is not null);
        var expanded = decoration is null
            ? entries.FirstOrDefault(entry => ReferenceEquals(entry.Syntax, folded))
              ?? entries.FirstOrDefault(entry => entry.Name == folded.Name && entry.Arrows.Any(arrow => arrow.Inherited))
            : null;
        var at = decoration?.Syntax ?? folded;
        var parameters = ImmutableArray.CreateBuilder<BoundLentParameter>(folded.Params.Count);
        var boundParams = ImmutableArray.CreateBuilder<BoundParameter>(folded.Params.Count);
        for (var i = 0; i < folded.Params.Count; i++)
        {
            var written = folded.Params[i];
            var own = i < folded.LentParameters ? null
                : decoration?.Parameters.FirstOrDefault(parameter => parameter.Name == written.Name)
                  ?? (expanded is not null && i < expanded.Parameters.Length ? expanded.Parameters[i] : null);
            if (own is not null)
            {
                parameters.Add(new BoundLentParameter(own.Name, own.Type.Type, own));
                boundParams.Add(own);
            }
            else
            {
                var boundType = _facts.TypeOf(written.Type) ?? _analysis.BindType(written.Type);
                parameters.Add(new BoundLentParameter(written.Name, boundType, null));
                boundParams.Add(new BoundParameter(written, written.Name, new BoundTypeRef(written.Type, boundType), BindTags(written.Tags)));
            }
        }
        var moves = folded.Arrows.Any(arrow => arrow.Inherited);
        var site = moves && folded.Arrows.Count > 0
            ? TransitionOwners.ProjectedArrow(typed, folded, folded.Arrows[0])
            : null;
        return new BoundLentTransition(
            folded.Name, at.Location, at.End, folded.LentParameters, parameters.MoveToImmutable(),
            decoration?.Clauses ?? expanded?.Arrows.FirstOrDefault(arrow => arrow.Inherited),
            moves)
        {
            LentFrom = folded.LentFrom ?? -1,
            OverloadName = TransitionChains.OverloadName(typed, folded),
            ArrowSiteLocation = site?.Location ?? at.Location,
            ArrowSiteEnd = site is not null ? site.End : at.End,
            Doc = DocOf(folded.Doc),
            Rationale = folded.StatedRationale,
            BoundParameters = boundParams.MoveToImmutable(),
        };
    }

    /// <summary>The block as the binder typed it: a decorating block folded into the block it decorates.</summary>
    private TransitionsBlock TypedBlock(TransitionsBlock block)
    {
        var declarations = _module.Declarations;
        var typed = _analysis.Module.Declarations;
        for (var i = 0; i < declarations.Count && i < typed.Count; i++)
            if (ReferenceEquals(TransitionOwnership.BlockOf(declarations[i]), block))
                return TransitionOwnership.BlockOf(typed[i]) ?? block;
        return block;
    }

    private BoundTransitionEntry BindTransitionEntry(TransitionEntry entry)
    {
        if (_bySyntax.TryGetValue(entry, out var known) && known is BoundTransitionEntry bound)
            return bound;
        return Register(new BoundTransitionEntry(
            entry, entry.Name, BindParameters(entry.Params),
            [.. entry.Arrows.Select(BindArrow)],
            entry.Clauses is null ? null : BindArrow(entry.Clauses),
            DocOf(entry.Doc), entry.StatedRationale,
            entry.OtherwiseRejects is null ? null : BindExpr(entry.OtherwiseRejects),
            entry.HeadPattern is null ? null : BindPattern(entry.HeadPattern, null, null),
            entry.Binding));
    }

    private BoundTransitionArrow BindArrow(TransitionArrow arrow)
    {
        if (_bySyntax.TryGetValue(arrow, out var known) && known is BoundTransitionArrow bound)
            return bound;
        return Register(new BoundTransitionArrow(
            arrow, [.. arrow.SourceVariants],
            arrow.SourcePatterns is null ? [] : [.. arrow.SourcePatterns.Select(pattern => BindPattern(pattern, null, null))],
            arrow.TargetVariant is null ? null : BindExpr(arrow.TargetVariant),
            arrow.Guard is null ? null : BindExpr(arrow.Guard),
            BindChecks(arrow.Checks), BindFieldInits(arrow.WithUpdates), [.. arrow.Fulfills],
            arrow.StatedRationale, arrow.FromInit, arrow.FromAny)
        {
            Inherited = arrow.Inherited,
            ClauseCopy = arrow.ClauseCopy,
        });
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
