using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>One verify row the evaluator runs: a runtime <see cref="VerifyEntry"/> named, placed and owned as the emitted
/// manifest's entry for the same row, whose run interprets the row. A run the evaluator cannot interpret leaves
/// <see cref="Refusal"/> set; its result then says nothing about the row.</summary>
internal sealed class CoreRowEntry
{
    internal CoreRowEntry(
        string module, CoreVerifyRow? row, string name, string block, string sourceFile, SourceLocation at, string target,
        ulong logicHash, Action<IVerificationRunContext> run)
    {
        Module = module;
        Row = row;
        Entry = new VerifyEntry(name, sourceFile, at.Line, at.Column, block, logicHash, ctx =>
        {
            Refusal = null;
            try
            {
                run(ctx);
            }
            catch (CoreEvaluationRefusal refusal)
            {
                Refusal = refusal.Reason;
                throw;
            }
        }, target);
    }

    /// <summary>The module that declares the row.</summary>
    public string Module { get; }

    /// <summary>The row's core IR; null for an entry that judges a value rather than runs a row.</summary>
    public CoreVerifyRow? Row { get; }

    /// <summary>The entry the verification executor runs.</summary>
    public VerifyEntry Entry { get; }

    /// <summary>Why the last run of the entry was refused; null when it ran.</summary>
    public string? Refusal { get; private set; }
}

/// <summary>The runs of verify rows, written as the manifest emitter writes them (<c>ManifestEmitSession</c>): each
/// subject call, expectation and message is the one the emitted entry makes, in the same order.</summary>
internal sealed partial class CoreInterpreter
{
    /// <summary>The entries of every row of the program, in the order of the emitted manifests.</summary>
    internal IReadOnlyList<CoreRowEntry> RowEntries(
        IReadOnlyDictionary<string, ulong>? targetHashes = null,
        Func<string, string, bool>? selectEntry = null,
        ISet<string>? targetFilter = null,
        ISet<string>? moduleFilter = null)
    {
        var entries = new List<CoreRowEntry>();
        if (moduleFilter is not null)
        {
            foreach (var syntax in _program.Syntax)
            {
                if (!moduleFilter.Contains(syntax.Name)) continue;
                if (_program.Module(syntax.Name) is { } module)
                    AddRowEntries(module, targetHashes, selectEntry, targetFilter, entries);
            }
            return entries;
        }
        foreach (var module in _program.Modules)
            AddRowEntries(module, targetHashes, selectEntry, targetFilter, entries);
        return entries;
    }

    internal static CoreVerifyRow? ConcreteRow(CoreProgramModule module, BoundVerifyRow written) =>
        module.GetOrBuildVerifyRows(CollectVerifyRows).TryGetValue((written.Location, written.End), out var row) ? row : null;

    private static Dictionary<(SourceLocation Location, SourceLocation? End), CoreVerifyRow> CollectVerifyRows(CoreModule module)
    {
        var rows = new Dictionary<(SourceLocation, SourceLocation?), CoreVerifyRow>();
        static void AddBlocks(ImmutableArray<CoreVerifyBlock> blocks, Dictionary<(SourceLocation, SourceLocation?), CoreVerifyRow> dest)
        {
            for (var b = 0; b < blocks.Length; b++)
            {
                var blockRows = blocks[b].Rows;
                for (var r = 0; r < blockRows.Length; r++)
                {
                    var row = blockRows[r];
                    var key = (row.Origin.Location, row.Origin.End);
                    if (!dest.ContainsKey(key))
                        dest[key] = row;
                }
            }
        }
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case CoreFunction fn when !fn.Verify.IsEmpty:
                    AddBlocks(fn.Verify, rows);
                    break;
                case CoreTypeAlias alias when !alias.Verify.IsEmpty:
                    AddBlocks(alias.Verify, rows);
                    break;
                case CoreRecordDecl { Transitions: { } machine } when !machine.Verify.IsEmpty:
                    AddBlocks(machine.Verify, rows);
                    break;
                case CoreUnion { Transitions: { } machine } when !machine.Verify.IsEmpty:
                    AddBlocks(machine.Verify, rows);
                    break;
            }
        }
        return rows;
    }

    private void AddRowEntries(
        CoreProgramModule module,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        Func<string, string, bool>? selectEntry,
        ISet<string>? targetFilter,
        List<CoreRowEntry> entries)
    {
        var bound = module.Core.Source;
        if (!ManifestSurface.EmitsManifest(bound))
            return;
        CoreVerifyRow? RowOf(BoundVerifyRow written) => ConcreteRow(module, written);
        ulong HashOf(string target) => targetHashes is not null && targetHashes.TryGetValue(target, out var hash) ? hash : 0UL;

        foreach (var func in bound.DeclarationsOf<BoundFunctionDecl>())
        {
            if (func.Verify.Length == 0) continue;
            var target = $"{bound.Name}.{func.Name}";
            if (targetFilter is not null && !targetFilter.Contains(target)) continue;
            foreach (var block in func.Verify)
            {
                for (var i = 0; i < block.Rows.Length; i++)
                {
                    var entryName = VerifyEntryNaming.EntryName(func.Name, block.Name, i, block.Rows.Length);
                    if (selectEntry is not null && !selectEntry(target, entryName)) continue;
                    var written = block.Rows[i];
                    var row = RowOf(written);
                    entries.Add(new CoreRowEntry(
                        bound.Name, row, entryName, block.Name,
                        module.SourceFile, written.Location, target, HashOf(target),
                        ctx => RunRow(ctx, module, row, written, frame => FunctionRow(ctx, module, func, written, row!, frame))));
                }
            }
        }
        foreach (var alias in bound.DeclarationsOf<BoundTypeAliasDecl>())
        {
            if (alias.Verify.Length == 0) continue;
            var target = CheckOwners.CheckTarget(bound.Name, alias.Name);
            if (targetFilter is not null && !targetFilter.Contains(target)) continue;
            var hash = HashOf(CheckOwners.DeclarationTarget(target));
            foreach (var block in alias.Verify)
            {
                for (var i = 0; i < block.Rows.Length; i++)
                {
                    var entryName = VerifyEntryNaming.AliasEntryName(alias.Name, block.Name, i, block.Rows.Length);
                    if (selectEntry is not null && !selectEntry(target, entryName)) continue;
                    var written = block.Rows[i];
                    var row = RowOf(written);
                    entries.Add(new CoreRowEntry(
                        bound.Name, row, entryName, block.Name,
                        module.SourceFile, written.Location, target, hash,
                        ctx => RunRow(ctx, module, row, written, frame => AliasRow(ctx, module, alias, written, row!, frame))));
                }
            }
        }
        foreach (var (host, transitions) in ManifestSurface.TransitionDeclsWithVerify(bound))
        {
            var target = $"{bound.Name}.{host.Name}";
            if (targetFilter is not null && !targetFilter.Contains(target)) continue;
            foreach (var block in transitions.Verify)
            {
                for (var i = 0; i < block.Rows.Length; i++)
                {
                    var entryName = VerifyEntryNaming.EntryName(host.Name, block.Name, i, block.Rows.Length);
                    if (selectEntry is not null && !selectEntry(target, entryName)) continue;
                    var written = block.Rows[i];
                    var row = RowOf(written);
                    var index = i;
                    entries.Add(new CoreRowEntry(
                        bound.Name, row, entryName, block.Name,
                        module.SourceFile, written.Location, target, HashOf(target),
                        ctx => RunRow(ctx, module, row, written, frame =>
                        {
                            if (written.ContinuesHistory)
                            {
                                frame.It = VerificationContext.Unrecorded(() =>
                                {
                                    object? state = null;
                                    foreach (var (prior, step) in block.StateStepsBefore(index))
                                    {
                                        var core = RowOf(prior) ?? throw Refuse(row!, "a history step has no core IR");
                                        var earlier = new Frame(module, CoreProgram.FrameSizeOf(core.Locals))
                                        {
                                            InRow = true, HasIt = prior.ContinuesHistory, It = state,
                                        };
                                        TransitionRow(ctx, module, host.Name, prior, core, earlier, carry: step);
                                        state = earlier.It;
                                    }
                                    return state;
                                });
                                frame.HasIt = true;
                            }
                            if (written.ObservationIn(bound) is { } query)
                                FunctionRow(ctx, module, query, written, row!, frame);
                            else
                                TransitionRow(ctx, module, host.Name, written, row!, frame);
                        })));
                }
            }
        }
        foreach (var judged in ManifestSurface.ValueJudgements(bound))
        {
            var target = $"{bound.Name}.{judged.OwnerName}";
            var name = judged.ExampleName is { } example
                ? VerifyEntryNaming.ExampleEntryName(judged.OwnerName, example)
                : VerifyEntryNaming.SeedEntryName(judged.OwnerName);
            if (selectEntry is not null && !selectEntry(target, name)) continue;
            entries.Add(new CoreRowEntry(
                bound.Name, null, name, judged.ExampleName is null ? "init" : "example", module.SourceFile, judged.At, target, HashOf(target),
                ctx => JudgeValue(ctx, module, judged)));
        }
    }

    /// <summary>Runs one row as the emitted entry's <c>Run</c> does: under the run, a thrown exception reported as the
    /// row unverified.</summary>
    private void RunRow(IVerificationRunContext ctx, CoreProgramModule module, CoreVerifyRow? row, BoundVerifyRow written, Action<Frame> run)
    {
        if (written.IsFactSequence && written.Expectation.Emits is not null)
            throw Refuse("an event expectation runs the live fact API");
        if (written.GivenCount is not null)
            throw Refuse("a flow history uses the generated project route");
        if (row is null)
            throw Refuse($"the verify row at {written.Location} has no core IR");
        BeginRun(ctx.CancellationToken);
        var frame = RentFrame(module, CoreProgram.FrameSizeOf(row.Locals));
        frame.InRow = true;
        VerificationContext.SetCurrent(ctx);
        try
        {
            run(frame);
        }
        catch (Exception ex) when (ex is not CoreEvaluationRefusal && !VerificationContext.IsOperationalFailure(ex))
        {
            if (CoreEvaluationRefusal.Within(ex) is { } inner)
                throw inner;
            if (IsEvaluatorFault(ex))
                throw new CoreEvaluationRefusal($"the evaluator failed with {ex.GetType().Name}: {ex.Message}");
            VerificationContext.RecordException(ex);
            ctx.Unverified(ex.Message);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
            ReturnFrame(frame);
        }
    }

    /// <summary>Whether <paramref name="exception"/> is a fault of the evaluator, not of the program it runs. Typed C# of
    /// a checked program never throws these, so the evaluator refuses the row rather than report it unverified.</summary>
    private static bool IsEvaluatorFault(Exception exception) =>
        exception is InvalidCastException or NullReferenceException or KeyNotFoundException;

    private readonly Dictionary<CoreVerifyRow, string> _rowModules = new(ReferenceComparer<CoreVerifyRow>.Instance);

    private string ModuleOf(CoreVerifyRow row)
    {
        if (!_rowModules.TryGetValue(row, out var name))
        {
            foreach (var module in _program.LoweredModules)
                foreach (var each in CoreWalk.DescendantsAndSelf(module.Core).OfType<CoreVerifyRow>())
                    _rowModules[each] = module.Name;
            _rowModules.TryGetValue(row, out name);
        }
        return name ?? string.Empty;
    }

    private void JudgeValue(IVerificationRunContext ctx, CoreProgramModule module, ManifestSurface.ValueJudgement judged)
    {
        BeginRun(ctx.CancellationToken);
        VerificationContext.SetCurrent(ctx);
        try
        {
            var read = judged.ExampleName is { } example
                ? $"the example {judged.OwnerName}.{example}"
                : $"the initial state of {judged.OwnerName}";
            try
            {
                if (judged.ExampleName is { } name)
                {
                    var owner = module.Analysis.BindTypeNamed(judged.OwnerName) ?? throw Refuse($"{read} has no owner type");
                    var at = _program.Declaration(module.Name, judged.OwnerName)?.Decl ?? throw Refuse($"the owner of {read} has no core IR");
                    _ = ExampleValue(owner, name, at, new Frame(module, 1));
                }
                else
                {
                    var machine = MachineOf(module, judged.OwnerName, at: null);
                    _ = Seed(machine, machine.Core);
                }
            }
            catch (Exception thrown) when (thrown is not CoreEvaluationRefusal && !VerificationContext.IsOperationalFailure(thrown))
            {
                throw Refuse($"{read} throws when first read");
            }
            ctx.Pass();
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }
    }

    // ── Functions ───────────────────────────────────────────────────────────────────────────────────────────────

    private void FunctionRow(
        IVerificationRunContext ctx, CoreProgramModule module, BoundFunctionDecl func, BoundVerifyRow written, CoreVerifyRow row, Frame frame)
    {
        var expected = written.Expectation;
        var core = row.Expectation;
        var function = _program.Function(module.Name, func.Name) ?? throw Refuse(row, $"the function {func.Name} has no core IR");
        var declared = function.Declared;
        var declaredRejects = declared.Synthesized
            ? (declared.Rejects.Length == 1 ? declared.Rejects[0] : null)
            : declared.EffectiveRejectsType;
        if (expected.Rejects is not null && core.Rejects is not null && declared.Checks.Length > 0 && declaredRejects is null)
            throw Refuse(row, "a row that expects a rejection the function's checks throw");

        using var inputs = new RowValues();
        var arguments = PrepareRow(ctx, function, row, frame, inputs);
        object? Call()
        {
            var begun = VerificationContext.BeginSubject(function.Target);
            return VerificationContext.EndSubject(begun, InvokeEntry(function, arguments, caller: null, frame.Capabilities));
        }

        var returnsResult = func.Synthesized ? func.Rejects.Length > 0 : func.ReturnsResult;
        var subjectType = func.Synthesized ? func.ReturnType.Type : module.Core.Source.SuccessTypeOf(func);
        var names = NamesOf(module);

        if (expected.Rejects is not null && core.Rejects is { } rejectsCore)
        {
            var channels = function.Channels;
            if (channels is { ListsChannels: true })
                ChannelRejectsCheck(ctx, Call, expected, rejectsCore, channels, names, frame);
            else
                RejectsCheck(ctx, Call, expected, rejectsCore, declaredRejects?.Spelling, channels, names, module, frame);
        }
        else if (core.Emits is { } events)
        {
            EmitsCheck(ctx, Call, expected, core, events, subjectType, returnsResult, function.Emits, module, frame);
        }
        else if (core.Value is { } value)
        {
            if (UnwrapSuccess(ctx, Call(), returnsResult, function.Emits) is not { } actual)
                return;
            Comparison(ctx, value, expected.Equality is not null, subjectType, core.Comparison, actual.Value, frame);
        }
        else if (core.Items is { } items)
        {
            if (UnwrapSuccess(ctx, Call(), returnsResult, function.Emits) is not { } actual)
                return;
            PatternItems(ctx, items, expected.PatternItems!.Value, actual.Value, frame);
        }
        else
        {
            _ = Call();
            ctx.Pass();
        }
    }

    private sealed class RowValues : IDisposable
    {
        private Collation? _owned;

        internal object? Supply(string name, object? value) =>
            name == "Collation" && value is string identifier ? _owned = Collation.For(identifier) : value;

        public void Dispose() => _owned?.Dispose();
    }

    private object?[] PrepareRow(IVerificationRunContext ctx, CoreProgramFunction function, CoreVerifyRow row, Frame frame, RowValues inputs)
    {
        var arguments = new object?[function.Declared.Parameters.Length];
        var capabilities = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var input in row.Inputs)
        {
            if (input.Slot is not { } slot) throw Refuse(row, "an input without a slot");
            var value = Eval(input.Value, frame);
            if (slot.Kind == BoundRowSlotKind.Capability)
                capabilities.Add(slot.Name, inputs.Supply(slot.Name, value));
            else
                arguments[row.Slots.IndexOf(slot)] = value;
        }
        foreach (var name in function.Declared.Capabilities)
            if (!capabilities.ContainsKey(name) && ContextCapability(ctx, name, row) is { } run)
                capabilities.Add(name, run.Value);
        frame.Capabilities = capabilities;
        return arguments;
    }

    private static IEnumerable<(BoundRowSlot Slot, CoreExpr Input)> WrittenSlots(CoreVerifyRow row)
    {
        var inputs = row.Inputs.Where(input => input.Slot is not null).ToList();
        foreach (var slot in row.Slots)
            if (inputs.FirstOrDefault(input => input.Slot!.Name == slot.Name && input.Slot.Kind == slot.Kind) is { } input)
                yield return (input.Slot!, input.Value);
    }

    private readonly Dictionary<string, RejectionScope> _names = new(StringComparer.Ordinal);

    private RejectionScope NamesOf(CoreProgramModule module)
    {
        if (!_names.TryGetValue(module.Name, out var names))
        {
            names = RejectionScope.For(module.Syntax, _program.Syntax.Where(other => !ReferenceEquals(other, module.Syntax)).ToList());
            _names[module.Name] = names;
        }
        return names;
    }

    private static CoreInterpreter.Box? UnwrapSuccess(IVerificationRunContext ctx, object? result, bool returnsResult, bool emits)
    {
        var inner = result;
        if (returnsResult)
        {
            var outcome = ResultOf(result, null!);
            if (FailOnError(ctx, outcome))
                return null;
            inner = outcome.Value;
        }
        return new Box(emits ? OutcomeOf(inner).Result : inner);
    }

    private static DomainOutcome<object?> OutcomeOf(object? value) =>
        value as DomainOutcome<object?> ?? throw Refuse($"{Kind(value)} where a domain outcome is held");

    private static bool FailOnError(IVerificationRunContext ctx, Result<object?, object?> result)
    {
        if (!result.IsError)
            return false;
        ctx.Fail("rejects " + (TrulicRender.Describe(result.Error) ?? "<error>"), "<value>");
        return true;
    }

    // ── Expectations ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>How an expected value is compared: as its value, as the value its alias refused, or converted to the
    /// numeric join both sides are compared at.</summary>
    private readonly record struct Expectation(object? Value, object? Raw, bool Refused, BoundType? ComparisonType);

    /// <summary>The expectation <paramref name="value"/> gives. A <paramref name="written"/> value, one the row states,
    /// refuses where a check of its construction throws.</summary>
    private Expectation ExpectationOf(CoreExpr value, bool written, BoundType? target, Frame frame)
    {
        if (!written || !BuildsCheckedValue(value))
            return BuiltExpectationOf(value, target, frame);
        try
        {
            return BuiltExpectationOf(value, target, frame);
        }
        catch (Exception refusal) when (refusal is AliasValidationException or RecordValidationException or LandingRejectionException)
        {
            throw Refuse(value, "an expected value whose construction throws on refusal");
        }
    }

    private Expectation BuiltExpectationOf(CoreExpr value, BoundType? target, Frame frame)
    {
        var analysis = frame.Analysis;
        if (value is CoreLanding { ContainerElements: false, Failure: not CoreCheckFailure.RejectsToCaller, Operand: CoreConversion conversion } landing
            && landing.Type is { } alias && Resolve(alias, analysis) is { } resolved
            && conversion.Conversion is BoundConversionKind.ToAlias or BoundConversionKind.Path or BoundConversionKind.Contents)
        {
            if (BelowAliasEntry(conversion.Operand, conversion.Operand.Type, conversion.Conversion, alias, frame) is { } entry)
            {
                var top = Math.Min(entry.Hops, resolved.AliasPath.Count - 1);
                var lifted = entry.Value;
                try
                {
                    for (var i = top - 1; i >= 0; i--)
                        lifted = CastToAlias(resolved.AliasPath[i], lifted, frame, landing);
                    return new Expectation(lifted, entry.Value, false, null);
                }
                catch (Exception refusal) when (refusal is AliasValidationException or RecordValidationException or LandingRejectionException)
                {
                    return new Expectation(null, entry.Value, true, null);
                }
            }
        }
        var own = value;
        while (own is CoreConversion { Operand.Type: { } inner, Type: { } outer } narrowing
               && ConversionLattice.UnaliasedType(inner, analysis) is { } held
               && ConversionLattice.UnaliasedType(outer, analysis) is { } slot
               && !ModuleAnalysis.SameType(held, slot)
               && ConversionLattice.ComparisonJoin(held, slot, analysis) is { } wider
               && ModuleAnalysis.SameType(wider, held))
            own = narrowing.Operand;
        if (target is not null && own.Type is { } source
            && ConversionLattice.HasNumericComparisonValue(source, analysis)
            && ConversionLattice.HasNumericComparisonValue(target, analysis)
            && ConversionLattice.ComparisonJoin(source, target, analysis) is { } common)
        {
            var converted = ComparisonValue(Eval(own, frame), source, common, frame, own);
            return new Expectation(converted, null, false, common);
        }
        return new Expectation(Eval(value, frame), null, false, null);
    }

    /// <summary><paramref name="value"/> of <paramref name="source"/> converted to the comparison type
    /// <paramref name="target"/>, as the emitted comparison converts it.</summary>
    private object? ComparisonValue(object? value, BoundType source, BoundType target, Frame frame, CoreNode at) =>
        ConvertContainer(value, source, target, frame, depth: 0, at) is { } converted
            ? converted.Value
            : throw Refuse(at, "a numeric comparison join with no conversion");

    /// <summary>Whether a check that throws on refusal runs where the row builds <paramref name="value"/>.</summary>
    private static bool BuildsCheckedValue(CoreExpr value) => value switch
    {
        CoreLanding landing => landing.Failure == CoreCheckFailure.Throws || BuildsCheckedValue(landing.Operand),
        CoreAliasCreate create => create.Failure == CoreCheckFailure.Throws || BuildsCheckedValue(create.Argument),
        CoreRecord record => record.Recheck.Failure == CoreCheckFailure.Throws || record.Fields.Any(field => BuildsCheckedValue(field.Value)),
        CoreRecordUpdate update => update.Recheck.Failure == CoreCheckFailure.Throws || update.Updates.Any(field => BuildsCheckedValue(field.Value)),
        CoreListUpdate listUpdate => BuildsCheckedValue(listUpdate.List) || BuildsCheckedValue(listUpdate.Value),
        CoreMapUpdate mapUpdate => BuildsCheckedValue(mapUpdate.Map) || BuildsCheckedValue(mapUpdate.Value),
        CoreCaseConstruct construct => construct.Payload.Any(field => BuildsCheckedValue(field.Value)),
        CoreSetLiteral set => set.Elements.Any(BuildsCheckedValue),
        CoreListLiteral list => list.Elements.Any(BuildsCheckedValue),
        CoreMapLiteral map => map.Entries.Any(entry => BuildsCheckedValue(entry.Key) || BuildsCheckedValue(entry.Value)),
        CoreSome some => BuildsCheckedValue(some.Value),
        CoreConversion conversion => BuildsCheckedValue(conversion.Operand),
        CoreConditional conditional => BuildsCheckedValue(conditional.Then) || BuildsCheckedValue(conditional.Else),
        CoreDecision decision => decision.Branches.Any(branch => BuildsCheckedValue(branch.Body)),
        CoreBlock { Result: { } result } block when block.Statements.All(s => s is CoreLet) => BuildsCheckedValue(result),
        _ => false,
    };

    /// <summary>The way a literal expectation is compared: as an exact number, as the value below its aliases, or as
    /// the values themselves.</summary>
    private enum CastKind
    {
        None,
        Rational,
        Plain,
    }

    private static CastKind LiteralCast(CoreExpr value, BoundType? target, ModuleAnalysis analysis)
    {
        if (LiteralOf(value) is not { } literal || HoldsTypeCases(target, analysis))
            return CastKind.None;
        return literal.Kind switch
        {
            LiteralKind.Decimal or LiteralKind.Integer or LiteralKind.HexByte => CastKind.Rational,
            LiteralKind.Boolean or LiteralKind.String => CastKind.Plain,
            _ => CastKind.None,
        };

        static CoreLiteral? LiteralOf(CoreExpr node) => node switch
        {
            CoreLiteral found => found,
            CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: var operand } when LiteralOf(operand) is { Kind: LiteralKind.Integer or LiteralKind.Decimal } negated => negated,
            CoreConversion conversion => LiteralOf(conversion.Operand),
            CoreLanding landing => LiteralOf(landing.Operand),
            _ => null,
        };
    }

    private static bool HoldsTypeCases(BoundType? type, ModuleAnalysis analysis) =>
        type is not null && analysis.ResolveBaseType(type)?.Base is { } resolved
        && analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is { HasTypeCases: true };

    private object? BelowAliases(object? value, BoundType? type, ModuleAnalysis analysis)
    {
        if (type is null || Resolve(type, analysis) is not { } resolved)
            return value;
        for (var i = 1; i < resolved.AliasPath.Count; i++)
            value = value is EvaluatedAlias alias ? alias.Value : throw Refuse($"{Kind(value)} read below an alias");
        return value;
    }

    private static object? Cast(CastKind cast, object? value) =>
        cast == CastKind.Rational ? ToRational(value, null) : value;

    /// <summary>Compares <paramref name="actual"/> with <paramref name="value"/>, and fails the row on a mismatch. A match
    /// passes the row, or with <paramref name="more"/> leaves it to the checks that follow.</summary>
    private bool Comparison(
        IVerificationRunContext ctx, CoreExpr value, bool written, BoundType? actualType, string op, object? actual, Frame frame,
        bool more = false)
    {
        var expectation = ExpectationOf(value, written, actualType, frame);
        var compared = actual;
        if (expectation.ComparisonType is { } comparison && actualType is not null)
            compared = ComparisonValue(actual, actualType, comparison, frame, value);
        return expectation.ComparisonType is not null
            ? ComparisonCheck(ctx, op, CastKind.Plain, compared, expectation, expectation.ComparisonType, frame, more)
            : ComparisonCheck(ctx, op, LiteralCast(value, actualType, frame.Analysis), compared, expectation, actualType, frame, more);
    }

    private bool ComparisonCheck(
        IVerificationRunContext ctx, string op, CastKind cast, object? actual, Expectation expected, BoundType? declared, Frame frame,
        bool more = false)
    {
        if (!ComparisonHolds(op, cast, actual, expected, declared, frame))
        {
            var render = TrulicRender.Describe(expected.Refused ? expected.Raw : expected.Value);
            ctx.Fail(TrulicRender.Describe(actual) ?? "null", op == "==" ? render ?? "null" : $"{op} {render ?? "null"}");
            return false;
        }
        if (!more)
            ctx.Pass();
        return true;
    }

    private bool ComparisonHolds(string op, CastKind cast, object? actual, Expectation expected, BoundType? declared, Frame frame)
    {
        object? left, right;
        if (cast == CastKind.None)
        {
            left = actual;
            right = expected.Refused ? expected.Raw : expected.Value;
        }
        else
        {
            left = Cast(cast, BelowAliases(actual, declared, frame.Analysis));
            right = expected.Refused ? Cast(cast, expected.Raw) : Cast(cast, BelowAliases(expected.Value, declared, frame.Analysis));
        }
        return op switch
        {
            "==" => Equals(left, right),
            "!=" => !Equals(left, right),
            "<" => TrulicOrdering.Compare(left, right) < 0,
            "<=" => TrulicOrdering.Compare(left, right) <= 0,
            ">" => TrulicOrdering.Compare(left, right) > 0,
            ">=" => TrulicOrdering.Compare(left, right) >= 0,
            _ => throw Refuse($"the comparison `{op}`"),
        };
    }

    // ── is { … } ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Matches <paramref name="subject"/> against the items, and fails the row on a mismatch. A match passes the
    /// row, or with <paramref name="more"/> leaves it to the checks that follow.</summary>
    private bool PatternItems(
        IVerificationRunContext ctx, ImmutableArray<CoreExpectationItem> items, ImmutableArray<BoundExpectationItem> written, object? subject,
        Frame frame, bool more = false, string at = "")
    {
        var (outerIt, outerHas) = (frame.It, frame.HasIt);
        frame.It = subject;
        frame.HasIt = true;
        try
        {
            string? mismatch = null;
            for (var index = 0; index < items.Length; index++)
            {
                var item = items[index];
                var writtenItem = index < written.Length ? written[index] : null;
                if (item.Read is { } read && item.Value is { } value)
                {
                    var label = string.Join(".", item.Path);
                    var fieldType = read.Type;
                    var expectation = ExpectationOf(value, writtenItem?.Field is not null, fieldType, frame);
                    object? actual;
                    if (expectation.ComparisonType is { } comparison && fieldType is not null)
                    {
                        actual = ComparisonValue(Eval(read, frame), fieldType, comparison, frame, read);
                    }
                    else
                    {
                        if (mismatch is not null)
                            continue;
                        actual = Eval(read, frame);
                    }
                    if (mismatch is not null)
                        continue;
                    var declared = expectation.ComparisonType ?? fieldType;
                    var cast = expectation.ComparisonType is not null ? CastKind.Plain : LiteralCast(value, fieldType, frame.Analysis);
                    if (!ComparisonHolds("==", cast, actual, expectation, declared, frame))
                        mismatch = label;
                }
                else if (item.Predicate is { } predicate)
                {
                    if (mismatch is not null)
                        continue;
                    // A sampled claim passes here on each input, so only a mismatch spells its item.
                    if (!AsBool(Eval(predicate, frame), predicate))
                        mismatch = writtenItem?.PredicateSpelling ?? string.Join(".", item.Path);
                }
            }
            if (mismatch is not null)
            {
                ctx.Fail($"mismatch at {at}{mismatch}", "<pattern>");
                return false;
            }
            if (!more)
                ctx.Pass();
            return true;
        }
        finally
        {
            frame.It = outerIt;
            frame.HasIt = outerHas;
        }
    }

    // ── emits ───────────────────────────────────────────────────────────────────────────────────────────────────

    private void EmitsCheck(
        IVerificationRunContext ctx, Func<object?> call, BoundExpectation written, CoreExpectation core, ImmutableArray<CoreExpr> events,
        BoundType? subjectType, bool returnsResult, bool carriesEvents, CoreProgramModule module, Frame frame)
    {
        // Each expectation is judged before the call, so a refusal leaves no half-run row.
        var expectedCases = events.Select(each => EmittedCaseOf(each, module.Analysis)).ToList();
        var outcomeValue = call();
        DomainOutcome<object?> outcome;
        if (returnsResult)
        {
            var result = ResultOf(outcomeValue, core);
            if (FailOnError(ctx, result))
                return;
            outcome = EventsOf(result.Value);
        }
        else
        {
            outcome = EventsOf(outcomeValue);
        }
        var actual = outcome.Result;
        var emitted = outcome.Events.ToList();

        // The result is checked first, as a row without `emits` checks it; the events follow.
        if (core.Value is { } value
            && !Comparison(ctx, value, written.Equality is not null, subjectType, core.Comparison, actual, frame, more: true))
            return;
        if (core.Items is { } items && !PatternItems(ctx, items, written.PatternItems!.Value, actual, frame, more: true))
            return;

        if (emitted.Count != events.Length)
        {
            ctx.Fail($"events.Count = {emitted.Count}", $"events.Count = {events.Length}");
            return;
        }

        DomainOutcome<object?> EventsOf(object? value) => carriesEvents ? OutcomeOf(value) : new DomainOutcome<object?>(value, []);

        for (var i = 0; i < events.Length; i++)
        {
            var expected = expectedCases[i];
            if (emitted[i] is not EvaluatedCase held || held.Owner != expected.Owner || held.CaseName != expected.Case)
            {
                ctx.Fail(HostTypeNames.NameOf(emitted[i]) ?? "<null>", expected.Case);
                return;
            }
            for (var f = 0; f < expected.Stated.Count; f++)
            {
                var stated = expected.Stated[f];
                var name = stated.Field ?? (f < expected.Payload.Count ? expected.Payload[f].Name : null);
                if (name is null)
                    continue;
                var fieldType = expected.Payload.FirstOrDefault(declared => declared.Name == name).Type;
                if (!PayloadFieldHolds(ctx, held.Field(name), stated.Value, fieldType, $"events[{i}].{name}", frame))
                    return;
            }
            if (events[i] is CoreCaseConstruct { Items: { IsEmpty: false } eventItems }
                && !PatternItems(ctx, eventItems, BoundRecord.ItemsOf(written.Emits?[i]), held, frame, more: true, $"events[{i}]."))
                return;
        }
        ctx.Pass();
    }

    private sealed record EmittedCase(string Owner, string Case, IReadOnlyList<(string Name, BoundType? Type)> Payload, IReadOnlyList<CoreFieldValue> Stated);

    /// <summary>The case an <c>emits</c> expectation names, with the payload it states.</summary>
    private static EmittedCase EmittedCaseOf(CoreExpr expected, ModuleAnalysis analysis)
    {
        var scope = analysis.VariantInjectionScope();
        string? caseName = null;
        IReadOnlyList<CoreFieldValue> stated = [];
        BoundType? owner = null;
        switch (expected)
        {
            case CoreCaseConstruct construct:
                (caseName, stated, owner) = (construct.Case, construct.Payload, construct.Type ?? construct.Owner);
                break;
        }
        if (caseName is null
            || owner is null
            || analysis.ResolveBaseType(owner)?.Base is not { } union
            || analysis.VariantDomainOf(union, scope) is not { DeclaringModule: not null } domain
            || domain.PayloadOf(caseName) is not { } fields)
            throw Refuse(expected, "an `emits` expectation the run does not compare as a case");
        if (domain.HasTypeCases)
            throw Refuse(expected, "an `emits` expectation of a union with type cases");
        var generic = union.TypeArguments.Count > 0 && analysis.GenericUnionOf(union) is not null;
        var payload = fields
            .Select(field => (field.Name, analysis.BindTypeIn(field.Type, domain.DeclaringModule!) is { } bound
                ? generic ? analysis.Instantiated(bound, union) : bound
                : null))
            .ToList();
        return new EmittedCase($"{domain.DeclaringModule}.{domain.Name}", caseName, payload, stated);
    }

    /// <summary>Whether the field a case holds equals the value the row states for it; a stated value its slot refuses
    /// leaves the row unverified.</summary>
    private bool PayloadFieldHolds(IVerificationRunContext ctx, object? field, CoreExpr value, BoundType? fieldType, string label, Frame frame)
    {
        _ = fieldType;
        object? expected;
        try
        {
            expected = Eval(value, frame);
        }
        catch (Exception refusal) when (refusal is not CoreEvaluationRefusal && !VerificationContext.IsOperationalFailure(refusal))
        {
            if (CoreEvaluationRefusal.Within(refusal) is { } inner)
                throw inner;
            if (IsEvaluatorFault(refusal))
                throw new CoreEvaluationRefusal($"the evaluator failed with {refusal.GetType().Name}: {refusal.Message}");
            ctx.Unverified($"{label} states a value the slot refused: " + refusal.Message);
            return false;
        }
        if (!Equals(field, expected))
        {
            ctx.Fail(TrulicRender.Describe(field) ?? "null", TrulicRender.Describe(expected) ?? "null", label);
            return false;
        }
        return true;
    }

    // ── rejects ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static Result<object?, object?>? ErrorGuard(IVerificationRunContext ctx, Func<object?> call, CoreNode at)
    {
        var result = ResultOf(call(), at);
        if (!result.IsError)
        {
            ctx.Fail("<ok>", "<rejection>");
            return null;
        }
        return result;
    }

    private static string ActualRejection(object? error) => HostTypeNames.NameOf(error) ?? "<null>";

    private static bool IsKind(object? error, VariantDomain group, string variant)
    {
        var owner = $"{group.DeclaringModule}.{group.Name}";
        return error switch
        {
            EvaluatedCase @case => @case.Owner == owner && @case.CaseName == variant,
            EvaluatedInlineRejection inline => inline.Owner == owner && inline.Variant == variant,
            _ => BuiltInCaseOf(error) == (group.Name, variant),
        };
    }

    /// <summary>A <c>rejects</c> row. <paramref name="errorOf"/> reads the author's error out of the rejection, as a
    /// transition's row reads <c>RejectedError</c>; the rejection itself renders when it holds none.</summary>
    private void RejectsCheck(
        IVerificationRunContext ctx, Func<object?> call, BoundExpectation written, CoreExpr rejects, string? declaredErrorType, ChannelSet? channels,
        RejectionScope names, CoreProgramModule module, Frame frame, Func<object?, object?>? errorOf = null)
    {
        if (ErrorGuard(ctx, call, rejects) is not { } guarded)
            return;
        var error = errorOf is null ? guarded.Error : errorOf(guarded.Error);
        string Actual() => errorOf is null
            ? ActualRejection(error)
            : HostTypeNames.NameOf(error) ?? guarded.Error?.ToString() ?? string.Empty;
        var target = channels is not null
            ? written.RejectsTarget(channels, names)
            : written.RejectsTarget(declaredErrorType, names);
        if (target.Kind is RejectionTargetKind.NoForm or RejectionTargetKind.UnknownChannel)
        {
            ctx.Unverified(target.Kind == RejectionTargetKind.NoForm
                ? "the `rejects` expectation names no error member"
                : "the error this call rejects with names no declared type");
            return;
        }
        if (!target.IsResolved)
        {
            var spelled = target.Form.Owner is null ? target.Form.Variant : $"{target.Form.Owner}.{target.Form.Variant}";
            var message = declaredErrorType is null
                ? $"{spelled} is not a member of the error this call rejects with"
                : $"{spelled} is not a member of {declaredErrorType}, the error this call rejects with";
            var actual = declaredErrorType is null ? Actual() : $"{declaredErrorType}." + Actual();
            ctx.Fail(actual, spelled, message);
            return;
        }
        var form = target.Form;
        var domain = target.Domain!;
        if (!IsKind(error, domain, form.Variant))
        {
            ctx.Fail(Actual(), form.Variant);
            return;
        }
        if (!PayloadHolds(ctx, form, domain, written, rejects, error, domain.DeclaringModule!, frame))
            return;
        ctx.Pass();
    }

    private void ChannelRejectsCheck(
        IVerificationRunContext ctx, Func<object?> call, BoundExpectation written, CoreExpr rejects, ChannelSet channels, RejectionScope names, Frame frame)
    {
        if (ErrorGuard(ctx, call, rejects) is not { } result)
            return;
        if (written.RejectsForm is not { } form)
        {
            ctx.Unverified("the `rejects` expectation names no error member");
            return;
        }
        var error = channels.Groups.Count > 1
            ? result.Error is IRejectionUnion union ? union.Kind : throw Refuse(rejects, "a rejection union that holds no kind")
            : result.Error;
        var judged = RejectionHeads.Judge(form, channels, names);
        if (judged.Verdict != HeadVerdict.Resolved || judged.Kind is not { } kind)
        {
            var message = $"{form.Spelling} is not a rejection of {channels.Spelling}, the channels this call rejects with";
            ctx.Fail(ActualRejection(result.Error), form.Spelling, message);
            return;
        }
        if (!IsKind(error, kind.Group, kind.Variant.Name))
        {
            ctx.Fail(HostTypeNames.NameOf(error) ?? "<null>", form.Variant);
            return;
        }
        if (!PayloadHolds(ctx, form, kind.Group, written, rejects, error, kind.Group.DeclaringModule ?? frame.Module.Name, frame))
            return;
        ctx.Pass();
    }

    /// <summary>Whether each payload field a <c>rejects</c> expectation states equals the field of the rejection, and
    /// then each of its <c>is { … }</c> items holds on the rejection.</summary>
    private bool PayloadHolds(
        IVerificationRunContext ctx, RejectionForm form, VariantDomain domain, BoundExpectation written, CoreExpr rejects, object? rejected,
        string module, Frame frame)
    {
        if (!form.HasPayload)
            return true;
        var fields = domain.PayloadFieldNames(form.Variant) ?? [];
        var stated = rejects is CoreCaseConstruct construct ? construct.Payload : [];
        var items = new List<(string Field, CoreExpr Value)>();
        for (var i = 0; i < stated.Length; i++)
        {
            var field = stated[i].Field is { } name
                ? fields.FirstOrDefault(declared => string.Equals(declared, name, StringComparison.Ordinal))
                : i < fields.Count ? fields[i] : null;
            if (field is not null)
                items.Add((field, stated[i].Value));
        }
        var patternItems = rejects is CoreCaseConstruct { Items: var held } ? held : [];
        if (items.Count == 0 && patternItems.IsEmpty)
            return true;
        if (rejected is not EvaluatedCase @case)
            throw Refuse(rejects, "a rejection payload of a value that is no case");
        foreach (var (field, value) in items)
        {
            var fieldType = frame.Analysis.PayloadFieldTypeIn(domain, form.Variant, field, module);
            if (!PayloadFieldHolds(ctx, @case.Field(field), value, fieldType, $"{form.Variant}.{field}", frame))
                return false;
        }
        return patternItems.IsEmpty
            || PatternItems(ctx, patternItems, BoundRecord.ItemsOf(written.Rejects), @case, frame, more: true, $"{form.Variant}.");
    }

    // ── Aliases ─────────────────────────────────────────────────────────────────────────────────────────────────

    private void AliasRow(
        IVerificationRunContext ctx, CoreProgramModule module, BoundTypeAliasDecl alias, BoundVerifyRow written, CoreVerifyRow row, Frame frame)
    {
        var aliasType = module.Analysis.BindTypeNamed(alias.Name) ?? throw Refuse(row, $"the alias {alias.Name} has no type");
        var baseBound = alias.Base.Type;
        object? Input()
        {
            var input = Eval(row.Inputs[0].Value, frame);
            (ctx as IVerificationAliasRecorder)?.AliasInput(input);
            VerificationContext.BeginSubject(null);
            VerificationContext.ReplayBegins();
            return input;
        }
        object? Cast(object? input) => VerificationContext.EndSubject(true, CastToAlias(aliasType, input, frame, row));

        if (written.Expectation.RejectsKind is { } kind)
        {
            var identity = alias.RowRejectionIdentity(written.Expectation, module.Analysis, NamesOf(module)) ?? kind;
            try
            {
                _ = Cast(Input());
                ctx.Fail("<value>", $"rejects {kind}");
            }
            catch (AliasValidationException refused)
            {
                (ctx as IVerificationAliasRecorder)?.AliasOutcome(null, refused.RejectionKind);
                if (refused.RejectionKind == identity)
                    ctx.Pass();
                else
                    ctx.Fail("rejects " + refused.RejectionKind, $"rejects {identity}");
            }
            return;
        }

        var cast = Cast(Input());
        var actual = cast is EvaluatedAlias held ? held.Value : throw Refuse(row, $"{Kind(cast)} where the alias {alias.Name} is held");
        (ctx as IVerificationAliasRecorder)?.AliasOutcome(actual, null);
        var expectedCore = row.Expectation.Value ?? throw Refuse(row, "an alias row with no expected value");
        var expected = Eval(expectedCore, frame);
        ComparisonCheck(ctx, "==", LiteralCast(expectedCore, baseBound, frame.Analysis), actual, new Expectation(expected, null, false, null), baseBound, frame);
    }
}

internal sealed partial class CoreInterpreter
{
    /// <summary>A call written in a row: through the function's own entry, each capability it takes read from the run.</summary>
    private object? RowCallValue(CoreCall call, BoundDeclarationSymbol target, Frame frame)
    {
        var function = _program.Function(target.Module, target.Name)
            ?? throw Refuse(call, $"the function {target.Module}.{target.Name} has no core IR");
        var parameters = function.Declared.Parameters.Length;
        if (call.Arguments.Length < parameters)
            throw Refuse(call, $"a row's call of {function.Target} with {call.Arguments.Length} arguments");
        var arguments = new object?[parameters];
        var ctx = VerificationContext.Current ?? throw Refuse(call, "a row's call outside a run");
        using var values = new RowValues();
        var capabilities = new Dictionary<string, object?>(StringComparer.Ordinal);
        // The manifest opens an explicit collation around the call and disposes it on return.
        foreach (var (name, input) in call.Overrides())
            if (name == "Collation")
                capabilities.Add(name, values.Supply(name, Eval(input, frame)));
        for (var i = 0; i < arguments.Length; i++)
        {
            var slot = call.SlotAt(i);
            arguments[slot] = Eval(call.Arguments[slot], frame);
        }
        foreach (var (name, input) in call.Overrides())
            if (name != "Collation")
                capabilities.Add(name, Eval(input, frame));
        foreach (var name in function.Declared.Capabilities)
        {
            if (capabilities.ContainsKey(name)) continue;
            if (frame.Capabilities is { } held && held.TryGetValue(name, out var inherited))
                capabilities.Add(name, inherited);
            else if (ContextCapability(ctx, name, call) is { } run)
                capabilities.Add(name, run.Value);
        }
        return frame.UnwrapsCalls
            ? SuccessOf(function, InvokeBody(function, arguments, capabilities), call)
            : InvokeEntry(function, arguments, frame, capabilities);
    }
}
