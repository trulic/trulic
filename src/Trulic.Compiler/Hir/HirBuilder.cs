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

namespace Trulic.Compiler.Hir;

/// <summary>Binds parsed modules into the typed IR. Each module is bound over the whole set it was analysed with,
/// from that analysis's name resolution and typing; the IR then carries every fact a reader needs.</summary>
internal sealed partial class HirBuilder
{
    /// <summary>The typed IR of every module of <paramref name="modules"/>, in order, each bound on first read.</summary>
    public static IReadOnlyList<BoundModule> Build(IReadOnlyList<ModuleDecl> modules) => new BoundModuleList(modules, null);

    /// <summary>The typed IR of the modules <paramref name="result"/> analysed, each bound on first read. A name the
    /// analysis resolved only after its rewrites keeps that resolution, and a <c>match</c> over a rejecting call keeps
    /// the rejection handling the analysis gave it.</summary>
    public static IReadOnlyList<BoundModule> Build(AnalysisResult result, IReadOnlyList<ModuleDecl> modules) =>
        new BoundModuleList(modules, result);

    /// <summary>The typed IR of <paramref name="module"/> bound over <paramref name="modules"/>, which need not
    /// contain it.</summary>
    public static BoundModule Build(ModuleDecl module, IReadOnlyList<ModuleDecl> modules) =>
        new HirBuilder(module, ModuleAnalysis.Build(module, modules), null, null).BindModule(ImmutableArray<Diagnostic>.Empty);

    private sealed class BoundModuleList : IReadOnlyList<BoundModule>
    {
        private readonly ModuleDecl[] _modules;
        private readonly AnalysisResult? _result;
        private readonly Lazy<ModuleAnalysisSet> _analyses;
        private readonly Lazy<BoundModule>[] _bound;

        public BoundModuleList(IReadOnlyList<ModuleDecl> modules, AnalysisResult? result)
        {
            _modules = [.. modules];
            _result = result;
            _analyses = new(() => ModuleAnalysisSet.Build(_modules));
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
            var analysis = _analyses.Value.For(module);
            ModuleAnalysis? pipeline = null;
            if (_result?.Analyses is { } analysed && analysed.Modules.Count == _modules.Length)
            {
                try { pipeline = analysed.For(analysed.Modules[index]); }
                catch (ArgumentException) { pipeline = null; }
            }
            var diagnostics = _result is null
                ? ImmutableArray<Diagnostic>.Empty
                : _result.ModuleDiagnostics.Where(report => string.Equals(report.ModuleName, module.Name, StringComparison.Ordinal))
                    .Select(report => report.Diagnostic).ToImmutableArray();
            var handling = pipeline is null ? null : RejectionSites.HandlingFormsByLocation(pipeline.Module);
            return new HirBuilder(module, analysis, pipeline, handling).BindModule(diagnostics);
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
    private readonly ModuleAnalysis? _pipelineAnalysis;
    private readonly TypedModule _typed;
    private readonly TypedModule? _pipeline;
    private readonly IReadOnlyDictionary<SourceLocation, RejectionHandling>? _handling;
    private readonly Dictionary<AstNode, BoundNode> _bySyntax = new(ByReference.Instance);

    private HirBuilder(
        ModuleDecl module, ModuleAnalysis analysis, ModuleAnalysis? pipelineAnalysis,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? handling)
    {
        _module = module;
        _analysis = analysis;
        _pipelineAnalysis = pipelineAnalysis;
        _typed = analysis.Typed;
        _pipeline = pipelineAnalysis?.Typed;
        _handling = handling;
    }

    private BoundModule BindModule(ImmutableArray<Diagnostic> diagnostics)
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
            [.. _typed.ReferencedTypes], _analysis, _bySyntax, rootValues, _pipelineAnalysis);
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
            BindTypes(shape.TraitImpls), BindFields(shape.Fields), BindChecks(shape.Checks),
            shape.Transitions is null ? null : BindTransitions(shape.Transitions),
            BindExamples(shape.Examples), BindTags(shape.Tags), BindImplementations(shape.ImplementBlocks)),
        EntityDecl entity => new BoundEntityDecl(
            entity, entity.Name, entity.Visibility, DocOf(entity.Doc), [.. entity.TypeParams],
            BindTypes(entity.TraitImpls), BindFields(entity.Fields), BindChecks(entity.Checks),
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

    private BoundFunctionDecl BindFunction(FunctionDecl function) => new(
        function, function.Name, function.Visibility, DocOf(function.Doc), function.Kind,
        BindParameters(function.Params), BindDeclaredType(function.ReturnType), BindTags(function.ReturnTags),
        [.. function.RejectsChannels.Select(BindDeclaredType)], [.. function.Capabilities],
        BindChecks(function.Checks), BindVerifyBlocks(function.VerifyBlocks), BindForallBlocks(function.ForallBlocks),
        function.Body is null ? null : BindBlock(function.Body), [.. function.Fulfills], function.Because);

    private ImmutableArray<BoundTypeRef> BindTypes(IEnumerable<TypeRef> types) => [.. types.Select(BindDeclaredType)];

    /// <summary>A type in a declaration position: the type the typing pass gives it there, else the type it names in
    /// this module.</summary>
    private BoundTypeRef BindDeclaredType(TypeRef type) =>
        Register(new BoundTypeRef(type, _typed.TypeOf(type) ?? _analysis.BindType(type)));

    /// <summary>A type inside a value or a pattern: only the type the typing pass gives it there.</summary>
    private BoundTypeRef BindWrittenType(TypeRef type) => Register(new BoundTypeRef(type, _typed.TypeOf(type)));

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
                binding, binding.Name, ForallBindingTypes.Resolved(binding, _typed), _typed.TypeOf(binding))))],
            block.Where is null ? null : BindExpr(block.Where),
            BindRows(block.Assertions), [.. block.Fulfills])))];

    private ImmutableArray<BoundVerifyRow> BindRows(IEnumerable<VerifyAssertion> rows) => [.. rows.Select(BindRow)];

    private BoundVerifyRow BindRow(VerifyAssertion row)
    {
        var inputs = row.Inputs.Select(input => Register(new BoundRowInput(
            input, BindExpr(input), _typed.RowSlotOf(row, input) is { } slot ? Slot(slot) : null))).ToImmutableArray();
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
            row, inputs, [.. _typed.RowSlotsOf(row).Select(Slot)], expectation, row.SubjectExplicit, row.StartsFromState));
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

    private BoundTransitions BindTransitions(TransitionsBlock block) => Register(new BoundTransitions(
        block, block.TargetField, [.. block.Capabilities], block.InitState,
        block.InitRecord is null ? null : BindFieldInits(block.InitRecord),
        [.. block.Entries.Select(BindTransitionEntry)],
        [.. block.Never.Select(never => Register(new BoundNeverTransition(
            never, [.. never.SourceVariants], never.TargetVariant, never.Because, never.Ever, never.FromInit)))],
        [.. block.Handles.Select(group => Register(new BoundHandlesGroup(
            group, BindDeclaredType(group.Union), [.. group.Facts.Select(BindTransitionEntry)],
            TransitionRejections.FactChannelType(group, _analysis))))],
        BindVerifyBlocks(block.VerifyBlocks), BindForallBlocks(block.ForallBlocks),
        block.WholeRecord, block.Decorated, block.Decorating));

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
            arrow.StatedRationale, arrow.EnteredCase, arrow.FromInit, arrow.FromAny));
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
