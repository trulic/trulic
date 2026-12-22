using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr;

/// <summary>Lowers the typed IR of a module to the core IR: every domain construct becomes explicit control flow,
/// tests and constructions, and every name a body binds becomes a <see cref="CoreLocal"/> with an id unique in its
/// body.</summary>
internal sealed partial class CoreLowerer
{
    private readonly BoundModule _module;
    private readonly ModuleAnalysis _analysis;
    private BodyScope _scope;

    private CoreLowerer(BoundModule module)
    {
        _module = module;
        _analysis = module.Analysis;
        _scope = new BodyScope(null, null);
    }

    public static CoreModule Lower(BoundModule module) => new CoreLowerer(module).LowerModule(extraFunctions: null);

    public static CoreModule Lower(BoundModule module, IEnumerable<BoundFunctionDecl>? extraFunctions) =>
        new CoreLowerer(module).LowerModule(extraFunctions);

    public static CoreFunction LowerFunction(BoundModule module, BoundFunctionDecl function) =>
        new CoreLowerer(module).LowerFunction(function);

    public static IReadOnlyList<CoreModule> Lower(IEnumerable<BoundModule> modules) => [.. modules.Select(Lower)];

    /// <summary>A value of <paramref name="module"/> that no body holds, such as a tag's argument, lowered on its own.</summary>
    public static CoreExpr LowerValue(BoundModule module, BoundExpr value)
    {
        var lowerer = new CoreLowerer(module);
        using var body = lowerer.Enter(new BodyScope(null, self: null));
        return lowerer.LowerExpr(value);
    }

    /// <summary>The declared types of <paramref name="module"/> lowered, without its functions.</summary>
    public static CoreModule LowerTypes(BoundModule module)
    {
        var lowerer = new CoreLowerer(module);
        return new(module.Name, module,
            [.. module.Declarations.Where(d => d is not (BoundUnknownDecl or BoundFunctionDecl)).Select(lowerer.LowerDeclaration)]);
    }

    private CoreModule LowerModule(IEnumerable<BoundFunctionDecl>? extraFunctions)
    {
        var declarations = _module.Declarations.Where(d => d is not BoundUnknownDecl).Select(LowerDeclaration);
        if (extraFunctions is not null)
            declarations = declarations.Concat(extraFunctions.Select(LowerFunction));
        return new(_module.Name, _module, [.. declarations]);
    }

    private CoreDecl LowerDeclaration(BoundDecl declaration) => declaration switch
    {
        BoundFunctionDecl function => LowerFunction(function),
        BoundTypeAliasDecl alias => LowerAlias(alias),
        BoundShapeDecl shape => LowerShape(shape),
        BoundEntityDecl entity => LowerEntity(entity),
        BoundUnionDecl union => LowerUnion(union),
        BoundErrorDecl error => new CoreError(
            CoreOrigin.Of(error), error.Name, error.Visibility, [.. error.Variants.Select(LowerVariant)]),
        BoundEnumDecl @enum => new CoreEnum(
            CoreOrigin.Of(@enum), @enum.Name, @enum.Visibility,
            [.. @enum.Members.Select(member => new CoreEnumMember(CoreOrigin.Of(member), member.Name, member.Value, member.Alias))]),
        BoundTraitDecl trait => new CoreTrait(CoreOrigin.Of(trait), trait.Name, trait.Visibility, LowerFields(trait.Fields)),
        BoundTagDecl tag => new CoreTag(CoreOrigin.Of(tag), tag.Name, tag.Propagates, LowerFields(tag.Fields)),
        BoundProjectionDecl projection => LowerProjection(projection),
        BoundConstDecl constant => LowerConstant(constant),
        _ => throw new InvalidOperationException($"no core form for {declaration.GetType().Name}"),
    };

    private CoreFunction LowerFunction(BoundFunctionDecl function)
    {
        using var body = Enter(new BodyScope(CallerChannels(function), self: null));
        var parameters = function.Parameters
            .Select(parameter => Declare(parameter.Name, parameter.Type.Type, CoreLocalKind.Parameter, parameter))
            .ToImmutableArray();
        var checks = function.Checks.Select(LowerCheck).ToImmutableArray();
        var lowered = function.Body is null ? null : LowerBody(function.Body);
        if (lowered is not null && !function.CommandEvents.IsEmpty)
        {
            CoreBlock? otherwise = null;
            foreach (var (when, events) in function.CommandEvents.Reverse())
            {
                var origin = CoreOrigin.Of(when);
                var emit = new CoreBlock(origin, null,
                    [.. events.Select(value => new CoreEmit(CoreOrigin.Of(value), LowerExpr(value)))], null);
                otherwise = new CoreBlock(origin, null, [new CoreIf(origin, LowerExpr(when), emit, otherwise)], null);
            }
            var block = lowered.Block;
            lowered = lowered with { Block = block with { Statements = [.. otherwise!.Statements, .. block.Statements] } };
        }
        var locals = _scope.Locals;
        return new CoreFunction(
            CoreOrigin.Of(function), function.Name, function.Visibility, function.Kind, parameters,
            function.Capabilities, function.ReturnType.Type, [.. function.Rejects.Select(rejects => rejects.Type)],
            checks, lowered, locals, LowerVerifyBlocks(function.Verify, RowSubject(function)),
            LowerForallBlocks(function.Forall, RowSubject(function)));
    }

    /// <summary>The value a row of <paramref name="function"/> checks: what it answers on success, so an extern that
    /// answers <c>Result&lt;T, E&gt;</c> is checked as a <c>T</c>.</summary>
    private BoundType? RowSubject(BoundFunctionDecl function) =>
        function.Synthesized ? function.ReturnType.Type : _module.SuccessTypeOf(function);

    private CoreConstant LowerConstant(BoundConstDecl constant)
    {
        using var body = Enter(new BodyScope(null, self: null));
        var value = LowerExpr(constant.Value);
        return new CoreConstant(
            CoreOrigin.Of(constant), constant.Name, constant.Visibility, constant.Type.Type, value, _scope.Locals);
    }

    private CoreTypeAlias LowerAlias(BoundTypeAliasDecl alias)
    {
        using var body = Enter(new BodyScope(null, self: null));
        var value = Declare("value", alias.Base.Type, CoreLocalKind.State, key: null);
        var checks = alias.Checks.Select(LowerCheck).ToImmutableArray();
        return new CoreTypeAlias(
            CoreOrigin.Of(alias), alias.Name, alias.Visibility, alias.Base.Type, value, checks, _scope.Locals,
            LowerVerifyBlocks(alias.Verify, DeclaredType(alias)));
    }

    private CoreShape LowerShape(BoundShapeDecl shape)
    {
        var (fields, checks, locals, examples) = LowerRecordParts(shape);
        return new CoreShape(
            CoreOrigin.Of(shape), shape.Name, shape.Visibility, shape.TypeParameters, fields, checks, locals,
            LowerStateMachine(shape, shape.Transitions), examples);
    }

    private CoreEntity LowerEntity(BoundEntityDecl entity)
    {
        var (fields, checks, locals, examples) = LowerRecordParts(entity);
        return new CoreEntity(
            CoreOrigin.Of(entity), entity.Name, entity.Visibility, entity.TypeParameters, fields, checks, locals,
            LowerStateMachine(entity, entity.Transitions), examples, entity.Identity);
    }

    private (ImmutableArray<CoreField> Fields, ImmutableArray<CoreCheck> Checks, ImmutableArray<CoreLocal> Locals,
        ImmutableArray<CoreExample> Examples) LowerRecordParts(BoundRecordDecl record)
    {
        var fields = LowerFields(record.Fields);
        var owner = DeclaredType(record);
        using var body = Enter(new BodyScope(null, origin => new CoreSelf(origin, owner)));
        var checks = record.Checks.Select(LowerCheck).ToImmutableArray();
        return (fields, checks, _scope.Locals, [.. record.Examples.Select(example => LowerExample(example, owner))]);
    }

    private CoreUnion LowerUnion(BoundUnionDecl union) => new(
        CoreOrigin.Of(union), union.Name, union.Visibility, union.TypeParameters,
        [.. union.Variants.Select(LowerVariant)], [.. union.TypeCases.Select(typeCase => typeCase.Type)],
        LowerStateMachine(union, union.Transitions));

    private CoreVariant LowerVariant(BoundVariant variant) =>
        new(CoreOrigin.Of(variant), variant.Name, LowerFields(variant.Fields));

    private ImmutableArray<CoreField> LowerFields(ImmutableArray<BoundField> fields) => [.. fields.Select(field =>
    {
        using var body = Enter(new BodyScope(null, self: null));
        return new CoreField(CoreOrigin.Of(field), field.Name, field.Type.Type, field.Default is null ? null : LowerExpr(field.Default));
    })];

    private CoreProjection LowerProjection(BoundProjectionDecl projection)
    {
        using var body = Enter(new BodyScope(null, self: null));
        var init = LowerBody(projection.Init);
        var handlers = projection.Handlers.Select(handler =>
        {
            using var frame = _scope.Push();
            var @event = Declare(handler.Binding, null, CoreLocalKind.PatternBinder, key: null);
            return new CoreProjectionHandler(CoreOrigin.Of(handler), handler.Variant, @event, LowerBody(handler.Body));
        }).ToImmutableArray();
        var locals = _scope.Locals;
        return new CoreProjection(
            CoreOrigin.Of(projection), projection.Name, projection.EventUnion.Type, init, handlers, locals,
            LowerVerifyBlocks(projection.Verify, init.Block.Result?.Type ?? init.Block.Type));
    }

    private CoreExample LowerExample(BoundExample example, BoundType? owner)
    {
        using var body = Enter(new BodyScope(null, self: null));
        var type = example.Type?.Type ?? owner;
        return new CoreExample(
            CoreOrigin.Of(example), example.Name, type, [.. example.Fields.Select(field => LowerFieldValue(field, type))]);
    }

    private CoreBody LowerBody(BoundBlock block)
    {
        var lowered = LowerBlock(block);
        return new CoreBody(CoreOrigin.Of(block), lowered, RejectsToCaller(lowered));
    }

    private CoreCheck LowerCheck(BoundCheck check)
    {
        var condition = LowerExpr(check.Condition);
        var rejects = LowerExpr(check.Rejects);
        return new CoreCheck(
            CoreOrigin.Of(check), check.Label, condition, rejects, check.Because,
            RejectsToCaller(condition) || RejectsToCaller(rejects));
    }

    /// <summary>Whether a landing or a record check under <paramref name="node"/> rejects through the caller.</summary>
    internal static bool RejectsToCaller(CoreNode node) => CoreWalk.DescendantsAndSelf(node).Any(descendant => descendant switch
    {
        CoreLanding landing => landing.Failure == CoreCheckFailure.RejectsToCaller,
        CoreAliasCreate create => create.Failure == CoreCheckFailure.RejectsToCaller,
        CoreRecord record => record.Recheck.Failure == CoreCheckFailure.RejectsToCaller,
        CoreRecordUpdate update => update.Recheck.Failure == CoreCheckFailure.RejectsToCaller,
        _ => false,
    });

    /// <summary>The verify blocks of a declaration whose rows check a value of <paramref name="subject"/>.</summary>
    private ImmutableArray<CoreVerifyBlock> LowerVerifyBlocks(ImmutableArray<BoundVerify> blocks, BoundType? subject) => [.. blocks.Select(block =>
        new CoreVerifyBlock(CoreOrigin.Of(block), block.Name, [.. block.Rows.Select(row =>
        {
            using var body = Enter(RowScope(row.ObservationIn(_module) is { } query ? _module.SuccessTypeOf(query) : subject));
            return LowerRow(row);
        })], block.Fulfills))];

    private ImmutableArray<CoreForallBlock> LowerForallBlocks(ImmutableArray<BoundForall> blocks, BoundType? subject) => [.. blocks.Select(block =>
    {
        using var body = Enter(RowScope(subject));
        var binders = block.Bindings
            .Select(binding => Declare(binding.Name, binding.Type, CoreLocalKind.ForallBinder, binding))
            .ToImmutableArray();
        var where = block.Where is null ? null : LowerExpr(block.Where);
        var rows = block.Rows.Select(row =>
        {
            using var frame = _scope.Push();
            return LowerRow(row);
        }).ToImmutableArray();
        return new CoreForallBlock(CoreOrigin.Of(block), block.Name, binders, where, rows, block.Fulfills, _scope.Locals);
    })];

    /// <summary>The scope of a row whose subject is a value of <paramref name="subject"/>: a bare field name in its
    /// <c>is { … }</c> expectation reads that field of the subject.</summary>
    private static BodyScope RowScope(BoundType? subject) =>
        new(null, origin => new CoreIt(origin, subject)) { Subject = subject };

    private CoreVerifyRow LowerRow(BoundVerifyRow row)
    {
        var inputs = row.Inputs
            .Select(input => new CoreRowInput(CoreOrigin.Of(input), input.Slot, LowerExpr(input.Value)))
            .Concat(row.Participants.Select(item => new CoreRowInput(CoreOrigin.Of(item), null, LowerExpr(item))))
            .ToImmutableArray();
        var expected = row.Expectation;
        var expectation = new CoreExpectation(
            CoreOrigin.Of(expected),
            expected.Equality is null ? null : LowerExpr(expected.Equality),
            expected.Comparison,
            expected.PatternItems is { } items ? LowerItems(items) : null,
            expected.Rejects is null ? null : LowerExpr(expected.Rejects),
            expected.Emits is { } emits ? [.. emits.Select(LowerExpr)] : null)
        {
            Law = expected.Law is null ? null : LowerExpr(expected.Law),
        };
        return new CoreVerifyRow(CoreOrigin.Of(row), inputs, expectation, row.SubjectExplicit, row.StartsFromState, _scope.Locals)
        {
            Slots = row.Slots,
        };
    }

    /// <summary>The items of an <c>is { … }</c> expectation, each read on the subject <see cref="BodyScope.Self"/> names.</summary>
    private ImmutableArray<CoreExpectationItem> LowerItems(ImmutableArray<BoundExpectationItem> items) =>
        [.. items.Select(item => new CoreExpectationItem(
            CoreOrigin.Of(item),
            item.Field is { } field ? field.Path : item.BoundPath ?? ImmutableArray<string>.Empty,
            item.Field is null ? null : LowerExpr(item.Field.Value),
            item.Predicate is null ? null : LowerExpr(item.Predicate))
        {
            Read = item.Field is { } read ? SubjectRead(CoreOrigin.Of(read), read.Path) : null,
        })];

    /// <summary>The read of <paramref name="path"/> on the row's subject, part by part.</summary>
    private CoreExpr? SubjectRead(CoreOrigin origin, ImmutableArray<string> path)
    {
        if (_scope.Self is not { } subject)
            return null;
        var current = subject(origin);
        foreach (var part in path)
            current = MemberRead(origin, current.Type is { } owner ? _module.MemberTypeOf(owner, part) : null, current, part);
        return current;
    }

    /// <summary>The channels a function rejects through, when they are well formed and carry a kind.</summary>
    private ChannelSet? CallerChannels(BoundFunctionDecl function)
    {
        if (function.Kind == FunctionKind.Extern)
            return null;
        var channels = function.ChannelsIn(_analysis.RejectionDomains);
        return channels is { HasProblem: false, Groups.Count: > 0, Kinds.Count: > 0 } ? channels : null;
    }

    private BoundType? DeclaredType(BoundDecl declaration)
    {
        var typeParameters = declaration switch
        {
            BoundRecordDecl record => record.TypeParameters,
            BoundUnionDecl union => union.TypeParameters,
            _ => ImmutableArray<string>.Empty,
        };
        if (typeParameters.IsEmpty)
            return _analysis.BindTypeNamed(declaration.Name, declaration.Location);
        var typeArgs = typeParameters
            .Select(parameter => BoundType.Made(
                parameter,
                new BoundTypeIdentity.TypeParameter(_module.Name, declaration.Name, parameter),
                [],
                declaration.Location))
            .ToArray();
        return BoundType.Made(
            declaration.Name, new BoundTypeIdentity.Declared(_module.Name, declaration.Name), typeArgs, declaration.Location);
    }

    private BodyScope.Restore Enter(BodyScope scope)
    {
        var restore = new BodyScope.Restore(this, _scope);
        _scope = scope;
        return restore;
    }

    private CoreLocal Declare(string name, BoundType? type, CoreLocalKind kind, BoundNode? key) => _scope.Declare(name, type, kind, key);

    /// <summary>The locals of one body or operation: a monotonic id counter, the lexical frames a name resolves in, and
    /// the declaration each local came from.</summary>
    private sealed class BodyScope
    {
        private readonly List<CoreLocal> _locals = [];
        private readonly Dictionary<object, CoreLocal> _byDeclaration = new(ByReference.Instance);
        private readonly List<Dictionary<string, CoreLocal>> _frames = [new(StringComparer.Ordinal)];

        public BodyScope(ChannelSet? channels, Func<CoreOrigin, CoreExpr>? self)
        {
            Channels = channels;
            Self = self;
        }

        /// <summary>The channels a landing in this body may reject through, outside a lambda.</summary>
        public ChannelSet? Channels { get; }

        /// <summary>The value a bare field name reads its field from.</summary>
        public Func<CoreOrigin, CoreExpr>? Self { get; set; }

        public int LambdaDepth { get; set; }

        /// <summary>The written subject of the <c>match</c> that handles the rejections of the call it is, by identity.</summary>
        public object? HandlingSubject { get; set; }

        /// <summary>The type of the value a verify row checks, which <c>it</c> names.</summary>
        public BoundType? Subject { get; set; }

        public ImmutableArray<CoreLocal> Locals => [.. _locals];

        /// <summary>Declares a local; <paramref name="declared"/> is the node that declares it, which later reads of it
        /// find it by, or null for a local the lowering names.</summary>
        public CoreLocal Declare(string name, BoundType? type, CoreLocalKind kind, BoundNode? declared, SourceLocation? at = null)
        {
            var key = declared?.Syntax;
            var local = new CoreLocal(_locals.Count, name, type, kind, declared?.Location ?? at);
            _locals.Add(local);
            if (kind is not (CoreLocalKind.Scrutinee or CoreLocalKind.Temporary))
                _frames[_frames.Count - 1][name] = local;
            if (key is not null)
                _byDeclaration[key] = local;
            return local;
        }

        public void Alias(object key, CoreLocal local) => _byDeclaration[key] = local;

        public CoreLocal? ByDeclaration(object? key) =>
            key is not null && _byDeclaration.TryGetValue(key, out var local) ? local : null;

        public CoreLocal? ByName(string name)
        {
            for (var i = _frames.Count - 1; i >= 0; i--)
                if (_frames[i].TryGetValue(name, out var local))
                    return local;
            return null;
        }

        public Frame Push()
        {
            _frames.Add(new Dictionary<string, CoreLocal>(StringComparer.Ordinal));
            return new Frame(this);
        }

        public readonly struct Frame(BodyScope scope) : IDisposable
        {
            public void Dispose() => scope._frames.RemoveAt(scope._frames.Count - 1);
        }

        public readonly struct Restore(CoreLowerer lowerer, BodyScope outer) : IDisposable
        {
            public void Dispose() => lowerer._scope = outer;
        }
    }

    private sealed class ByReference : IEqualityComparer<object>
    {
        public static readonly ByReference Instance = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
