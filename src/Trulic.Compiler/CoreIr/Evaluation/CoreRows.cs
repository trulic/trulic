using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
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
    internal IReadOnlyList<CoreRowEntry> RowEntries(IReadOnlyDictionary<string, ulong>? targetHashes = null)
    {
        var entries = new List<CoreRowEntry>();
        foreach (var module in _program.Modules)
            AddRowEntries(module, targetHashes, entries);
        return entries;
    }

    private void AddRowEntries(CoreProgramModule module, IReadOnlyDictionary<string, ulong>? targetHashes, List<CoreRowEntry> entries)
    {
        var syntax = module.Syntax;
        if (!ManifestSurface.EmitsManifest(syntax, () => module.Analysis))
            return;
        var rows = CoreWalk.DescendantsAndSelf(module.Core).OfType<CoreVerifyRow>()
            .GroupBy(row => (row.Origin.Location, row.Origin.End))
            .ToDictionary(group => group.Key, group => group.First());
        CoreVerifyRow? RowOf(VerifyAssertion assertion) =>
            rows.TryGetValue((assertion.Location, assertion.End), out var row) ? row : null;
        ulong HashOf(string target) => targetHashes is not null && targetHashes.TryGetValue(target, out var hash) ? hash : 0UL;

        foreach (var func in syntax.Declarations.OfType<FunctionDecl>().Where(f => f.VerifyBlocks.Count > 0))
        {
            var target = $"{syntax.Name}.{func.Name}";
            foreach (var block in func.VerifyBlocks)
            {
                for (var i = 0; i < block.Assertions.Count; i++)
                {
                    var assertion = block.Assertions[i];
                    var row = RowOf(assertion);
                    entries.Add(new CoreRowEntry(
                        syntax.Name, row, VerifyEntryNaming.EntryName(func.Name, block.Name, i, block.Assertions.Count), block.Name,
                        module.SourceFile, assertion.Location, target, HashOf(target),
                        ctx => RunRow(ctx, row, assertion, frame => FunctionRow(ctx, module, func, assertion, row!, frame))));
                }
            }
        }
        foreach (var alias in syntax.Declarations.OfType<TypeAliasDecl>().Where(a => a.VerifyBlocks.Count > 0))
        {
            var target = CheckOwners.CheckTarget(syntax.Name, alias.Name);
            var hash = HashOf(CheckOwners.DeclarationTarget(target));
            foreach (var block in alias.VerifyBlocks)
            {
                for (var i = 0; i < block.Assertions.Count; i++)
                {
                    var assertion = block.Assertions[i];
                    var row = RowOf(assertion);
                    entries.Add(new CoreRowEntry(
                        syntax.Name, row, VerifyEntryNaming.AliasEntryName(alias.Name, block.Name, i, block.Assertions.Count), block.Name,
                        module.SourceFile, assertion.Location, target, hash,
                        ctx => RunRow(ctx, row, assertion, frame => AliasRow(ctx, module, alias, assertion, row!, frame))));
                }
            }
        }
        foreach (var (declName, transitions) in ManifestSurface.TransitionDeclsWithVerify(syntax))
        {
            var target = $"{syntax.Name}.{declName}";
            foreach (var block in transitions.VerifyBlocks)
            {
                for (var i = 0; i < block.Assertions.Count; i++)
                {
                    var assertion = block.Assertions[i];
                    var row = RowOf(assertion);
                    entries.Add(new CoreRowEntry(
                        syntax.Name, row, VerifyEntryNaming.EntryName(declName, block.Name, i, block.Assertions.Count), block.Name,
                        module.SourceFile, assertion.Location, target, HashOf(target),
                        ctx => RunRow(ctx, row, assertion, frame => TransitionRow(ctx, module, declName, assertion, row!, frame))));
                }
            }
        }
        foreach (var judged in ManifestSurface.ValueJudgements(syntax, () => module.Analysis))
        {
            var target = $"{syntax.Name}.{judged.OwnerName}";
            var name = judged.Example is { } example
                ? VerifyEntryNaming.ExampleEntryName(judged.OwnerName, example.Name)
                : VerifyEntryNaming.SeedEntryName(judged.OwnerName);
            entries.Add(new CoreRowEntry(
                syntax.Name, null, name, judged.Example is null ? "init" : "example", module.SourceFile, judged.At, target, HashOf(target),
                ctx => JudgeValue(ctx, module, judged)));
        }
    }

    /// <summary>Runs one row as the emitted entry's <c>Run</c> does: under the run, a thrown exception reported as the
    /// row unverified.</summary>
    private void RunRow(IVerificationRunContext ctx, CoreVerifyRow? row, VerifyAssertion assertion, Action<Frame> run)
    {
        if (row is null)
            throw Refuse($"the verify row at {assertion.Location} has no core IR");
        _budget.Reset();
        _budget.CancellationToken = ctx.CancellationToken;
        var module = _program.Module(ModuleOf(row)) ?? throw Refuse(row, "the row's module has no core IR");
        var frame = new Frame(module, CoreProgram.FrameSizeOf(row.Locals)) { InRow = true };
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
        }
    }

    /// <summary>Whether <paramref name="exception"/> is a fault of the evaluator, not of the program it runs. Typed C# of
    /// a checked program never throws these, so the evaluator refuses the row rather than report it unverified.</summary>
    private static bool IsEvaluatorFault(Exception exception) =>
        exception is InvalidCastException or NullReferenceException or KeyNotFoundException;

    private readonly Dictionary<CoreVerifyRow, string> _rowModules = new(ReferenceComparer<CoreVerifyRow>.Instance);

    private string ModuleOf(CoreVerifyRow row)
    {
        if (_rowModules.Count == 0)
            foreach (var module in _program.Modules)
                foreach (var each in CoreWalk.DescendantsAndSelf(module.Core).OfType<CoreVerifyRow>())
                    _rowModules[each] = module.Name;
        return _rowModules.TryGetValue(row, out var name) ? name : string.Empty;
    }

    private void JudgeValue(IVerificationRunContext ctx, CoreProgramModule module, ManifestSurface.ValueJudgement judged)
    {
        _budget.Reset();
        _budget.CancellationToken = ctx.CancellationToken;
        if (judged.Example is not { } example)
            throw Refuse("the initial state of transitions");
        var owner = module.Analysis.BindType(TypeRef.Simple(judged.OwnerName))
            ?? throw Refuse($"the example {judged.OwnerName}.{example.Name} has no owner type");
        VerificationContext.SetCurrent(ctx);
        try
        {
            try
            {
                var at = _program.Declaration(module.Name, judged.OwnerName)?.Decl ?? throw Refuse($"the example owner {judged.OwnerName} has no core IR");
                _ = ExampleValue(owner, example.Name, at, new Frame(module, 1));
            }
            catch (Exception thrown) when (thrown is not CoreEvaluationRefusal && !VerificationContext.IsOperationalFailure(thrown))
            {
                // The emitted example is a static field: what it throws reaches the run as its type initializer's failure.
                throw Refuse($"the example {judged.OwnerName}.{example.Name} throws when its type is first used");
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
        IVerificationRunContext ctx, CoreProgramModule module, FunctionDecl func, VerifyAssertion assertion, CoreVerifyRow row, Frame frame)
    {
        var expected = assertion.Expected;
        var core = row.Expectation;
        var function = _program.Function(module.Name, func.Name) ?? throw Refuse(row, $"the function {func.Name} has no core IR");
        var declaredRejects = ExternContracts.GetEffectiveRejects(func);
        if (expected.RejectsValue is not null && core.Rejects is not null && func.Checks.Count > 0 && declaredRejects is null)
            throw Refuse(row, "a row that expects a rejection the function's checks throw");

        object? Call()
        {
            // The emitted row opens each collation it states before its call, and the call lists every argument,
            // then each other capability the row states, then each one the function takes from the run.
            var slots = WrittenSlots(row).ToList();
            var opened = OpenCollations(slots.Where(each => each.Slot.Kind == BoundRowSlotKind.Capability)
                .Select(each => (each.Slot.Name, each.Input)).ToList(), frame);
            try
            {
                var begun = VerificationContext.BeginSubject(function.Target);
                var arguments = new List<object?>();
                var stated = new List<(string Name, CoreExpr Value)>();
                foreach (var (slot, input) in slots)
                {
                    switch (slot.Kind)
                    {
                        case BoundRowSlotKind.Parameter:
                            arguments.Add(Eval(input, frame));
                            break;
                        case BoundRowSlotKind.Capability:
                            stated.Add((slot.Name, input));
                            break;
                        default:
                            throw Refuse(input, $"a row that fills a {slot.Kind} slot of a function");
                    }
                }
                var capabilities = RowCapabilities(ctx, function.Declared, stated, frame, row, opened);
                return VerificationContext.EndSubject(begun, InvokeEntry(function, arguments.ToArray(), caller: null, capabilities));
            }
            finally
            {
                Close(opened);
            }
        }

        var returnsResult = ExternContracts.ReturnsResult(func);
        var successType = returnsResult ? ExternContracts.GetSuccessType(func) : func.ReturnType;
        var subjectType = module.Analysis.BindType(successType);
        var names = NamesOf(module);

        if (expected.RejectsValue is { } rejects && core.Rejects is { } rejectsCore)
        {
            var channels = function.Channels;
            if (channels is { ListsChannels: true })
                ChannelRejectsCheck(ctx, Call, rejects, rejectsCore, channels, names, frame);
            else
                RejectsCheck(ctx, Call, rejects, rejectsCore, declaredRejects?.Format(), channels, names, module, frame);
        }
        else if (core.Emits is { } events)
        {
            EmitsCheck(ctx, Call, expected, core, events, subjectType, returnsResult, module, frame);
        }
        else if (core.Value is { } value)
        {
            if (UnwrapSuccess(ctx, Call(), returnsResult, function.Emits) is not { } actual)
                return;
            Comparison(ctx, value, expected.EqualityValue, subjectType, core.Comparison, actual.Value, frame);
        }
        else if (core.Items is { } items)
        {
            if (UnwrapSuccess(ctx, Call(), returnsResult, function.Emits) is not { } actual)
                return;
            PatternItems(ctx, items, expected.PatternItems!, actual.Value, frame);
        }
        else
        {
            _ = Call();
            ctx.Pass();
        }
    }

    /// <summary>Each input a row writes, with the slot it fills, in the order of the slots.</summary>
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
        value as DomainOutcome<object?> ?? throw Refuse($"a {Kind(value)} where a domain outcome is held");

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

    private Expectation ExpectationOf(CoreExpr value, AstNode? written, BoundType? target, Frame frame)
    {
        var analysis = frame.Analysis;
        if (value is CoreLanding { ContainerElements: false, Failure: not CoreCheckFailure.RejectsToCaller, Operand: CoreConversion conversion } landing
            && landing.Type is { } alias && Resolve(alias, analysis) is { } resolved
            && conversion.Conversion is BoundConversionKind.ToAlias or BoundConversionKind.Path or BoundConversionKind.Contents)
        {
            if (written is not null && BuildRefuses(conversion.Operand))
                throw Refuse(value, "an expected value whose construction throws on refusal");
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
        if (written is not null && BuildRefuses(value))
            throw Refuse(value, "an expected value whose construction throws on refusal");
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
    private static bool BuildRefuses(CoreExpr value) => value switch
    {
        CoreLanding landing => landing.Failure == CoreCheckFailure.Throws || BuildRefuses(landing.Operand),
        CoreAliasCreate create => create.Failure == CoreCheckFailure.Throws || BuildRefuses(create.Argument),
        CoreRecord record => record.Recheck.Failure == CoreCheckFailure.Throws || record.Fields.Any(field => BuildRefuses(field.Value)),
        CoreRecordUpdate update => update.Recheck.Failure == CoreCheckFailure.Throws || update.Updates.Any(field => BuildRefuses(field.Value)),
        CoreListUpdate listUpdate => BuildRefuses(listUpdate.List) || BuildRefuses(listUpdate.Value),
        CoreMapUpdate mapUpdate => BuildRefuses(mapUpdate.Map) || BuildRefuses(mapUpdate.Value),
        CoreCaseConstruct construct => construct.Payload.Any(field => BuildRefuses(field.Value)),
        CoreListLiteral list => list.Elements.Any(BuildRefuses),
        CoreMapLiteral map => map.Entries.Any(entry => BuildRefuses(entry.Key) || BuildRefuses(entry.Value)),
        CoreSome some => BuildRefuses(some.Value),
        CoreConversion conversion => BuildRefuses(conversion.Operand),
        CoreConditional conditional => BuildRefuses(conditional.Then) || BuildRefuses(conditional.Else),
        CoreDecision decision => decision.Branches.Any(branch => BuildRefuses(branch.Body)),
        CoreBlock { Result: { } result } block when block.Statements.All(s => s is CoreLet) => BuildRefuses(result),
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
            value = value is EvaluatedAlias alias ? alias.Value : throw Refuse($"a {Kind(value)} read below an alias");
        return value;
    }

    private static object? Cast(CastKind cast, object? value) =>
        cast == CastKind.Rational ? ToRational(value, null) : value;

    private void Comparison(
        IVerificationRunContext ctx, CoreExpr value, AstNode? written, BoundType? actualType, string op, object? actual, Frame frame)
    {
        var expectation = ExpectationOf(value, written, actualType, frame);
        var compared = actual;
        if (expectation.ComparisonType is { } comparison && actualType is not null)
            compared = ComparisonValue(actual, actualType, comparison, frame, value);
        if (expectation.ComparisonType is not null)
            ComparisonCheck(ctx, op, CastKind.Plain, compared, expectation, expectation.ComparisonType, frame);
        else
            ComparisonCheck(ctx, op, LiteralCast(value, actualType, frame.Analysis), compared, expectation, actualType, frame);
    }

    private void ComparisonCheck(
        IVerificationRunContext ctx, string op, CastKind cast, object? actual, Expectation expected, BoundType? declared, Frame frame)
    {
        if (!ComparisonHolds(op, cast, actual, expected, declared, frame))
        {
            var render = TrulicRender.Describe(expected.Refused ? expected.Raw : expected.Value);
            ctx.Fail(TrulicRender.Describe(actual) ?? "null", op == "==" ? render ?? "null" : $"{op} {render ?? "null"}");
        }
        else
        {
            ctx.Pass();
        }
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

    private void PatternItems(
        IVerificationRunContext ctx, ImmutableArray<CoreExpectationItem> items, IReadOnlyList<VerifyPatternItem> written, object? subject,
        Frame frame)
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
                var writtenItem = index < written.Count ? written[index] : null;
                if (item.Read is { } read && item.Value is { } value)
                {
                    var label = string.Join(".", item.Path);
                    var fieldType = read.Type;
                    var expectation = ExpectationOf(value, writtenItem?.Field?.Value, fieldType, frame);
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
                    var label = writtenItem?.Predicate is { } authored ? TrulicExpressionFormatter.Format(authored) : string.Join(".", item.Path);
                    if (!AsBool(Eval(predicate, frame), predicate))
                        mismatch = label;
                }
            }
            if (mismatch is null)
                ctx.Pass();
            else
                ctx.Fail($"mismatch at {mismatch}", "<pattern>");
        }
        finally
        {
            frame.It = outerIt;
            frame.HasIt = outerHas;
        }
    }

    // ── emits ───────────────────────────────────────────────────────────────────────────────────────────────────

    private void EmitsCheck(
        IVerificationRunContext ctx, Func<object?> call, VerifyExpectation written, CoreExpectation core, ImmutableArray<CoreExpr> events,
        BoundType? subjectType, bool returnsResult, CoreProgramModule module, Frame frame)
    {
        // Each expectation is judged before the call, so a refusal leaves no half-run row.
        var expectedCases = events.Select(each => EmittedCaseOf(each, module.Analysis)).ToList();
        var outcomeValue = call();
        DomainOutcome<object?> outcome;
        if (returnsResult)
        {
            var result = ResultOf(outcomeValue, core.Value ?? (CoreNode)events[0]);
            if (FailOnError(ctx, result))
                return;
            outcome = OutcomeOf(result.Value);
        }
        else
        {
            outcome = OutcomeOf(outcomeValue);
        }
        var actual = outcome.Result;
        var emitted = outcome.Events.ToList();

        if (core.Value is { } value)
        {
            var expectation = ExpectationOf(value, written.EqualityValue, subjectType, frame);
            var compared = actual;
            if (expectation.ComparisonType is { } comparison && subjectType is not null)
                compared = ComparisonValue(actual, subjectType, comparison, frame, value);
            var declared = expectation.ComparisonType ?? subjectType;
            var cast = expectation.ComparisonType is not null ? CastKind.Plain : LiteralCast(value, subjectType, frame.Analysis);
            if (!ComparisonHolds("==", cast, compared, expectation, declared, frame))
            {
                var render = TrulicRender.Describe(expectation.Refused ? expectation.Raw : expectation.Value);
                ctx.Fail(TrulicRender.Describe(actual) ?? "null", render ?? "null");
                return;
            }
        }

        if (emitted.Count != events.Length)
        {
            ctx.Fail($"events.Count = {emitted.Count}", $"events.Count = {events.Length}");
            return;
        }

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
            _ => false,
        };
    }

    /// <summary>A <c>rejects</c> row. <paramref name="errorOf"/> reads the author's error out of the rejection, as a
    /// transition's row reads <c>RejectedError</c>; the rejection itself renders when it holds none.</summary>
    private void RejectsCheck(
        IVerificationRunContext ctx, Func<object?> call, AstNode written, CoreExpr rejects, string? declaredErrorType, ChannelSet? channels,
        RejectionScope names, CoreProgramModule module, Frame frame, Func<object?, object?>? errorOf = null)
    {
        if (ErrorGuard(ctx, call, rejects) is not { } guarded)
            return;
        var error = errorOf is null ? guarded.Error : errorOf(guarded.Error);
        string Actual() => errorOf is null
            ? ActualRejection(error)
            : HostTypeNames.NameOf(error) ?? guarded.Error?.ToString() ?? string.Empty;
        var target = channels is not null
            ? RejectionForms.ResolveTarget(written, channels, names)
            : RejectionForms.ResolveTarget(written, declaredErrorType, names);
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
        if (!PayloadHolds(ctx, form, domain, rejects, error, domain.DeclaringModule!, frame))
            return;
        ctx.Pass();
    }

    private void ChannelRejectsCheck(
        IVerificationRunContext ctx, Func<object?> call, AstNode written, CoreExpr rejects, ChannelSet channels, RejectionScope names, Frame frame)
    {
        if (ErrorGuard(ctx, call, rejects) is not { } result)
            return;
        if (RejectionForms.Resolve(written) is not { } form)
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
        if (!PayloadHolds(ctx, form, kind.Group, rejects, error, kind.Group.DeclaringModule ?? frame.Module.Name, frame))
            return;
        ctx.Pass();
    }

    /// <summary>Whether each payload field a <c>rejects</c> expectation states equals the field of the rejection.</summary>
    private bool PayloadHolds(
        IVerificationRunContext ctx, RejectionForm form, VariantDomain domain, CoreExpr rejects, object? rejected, string module, Frame frame)
    {
        if (!form.HasPayload)
            return true;
        var fields = domain.PayloadOf(form.Variant) ?? [];
        var stated = rejects is CoreCaseConstruct construct ? construct.Payload : [];
        var items = new List<(FieldDecl Field, CoreExpr Value)>();
        for (var i = 0; i < stated.Length; i++)
        {
            var field = stated[i].Field is { } name
                ? fields.FirstOrDefault(declared => string.Equals(declared.Name, name, StringComparison.Ordinal))
                : i < fields.Count ? fields[i] : null;
            if (field is not null)
                items.Add((field, stated[i].Value));
        }
        if (items.Count == 0)
            return true;
        if (rejected is not EvaluatedCase @case)
            throw Refuse(rejects, "a rejection payload of a value that is no case");
        foreach (var (field, value) in items)
        {
            if (!PayloadFieldHolds(ctx, @case.Field(field.Name), value, frame.Analysis.BindTypeIn(field.Type, module), $"{form.Variant}.{field.Name}", frame))
                return false;
        }
        return true;
    }

    // ── Aliases ─────────────────────────────────────────────────────────────────────────────────────────────────

    private void AliasRow(
        IVerificationRunContext ctx, CoreProgramModule module, TypeAliasDecl alias, VerifyAssertion assertion, CoreVerifyRow row, Frame frame)
    {
        var aliasType = module.Analysis.BindType(TypeRef.Simple(alias.Name)) ?? throw Refuse(row, $"the alias {alias.Name} has no type");
        var baseBound = module.Analysis.BindType(alias.BaseType);
        object? Input()
        {
            var input = Eval(row.Inputs[0].Value, frame);
            VerificationContext.BeginSubject(null);
            VerificationContext.ReplayBegins();
            return input;
        }
        object? Cast(object? input) => VerificationContext.EndSubject(true, CastToAlias(aliasType, input, frame, row));

        if (assertion.Expected.RejectsValue is { } rejection)
        {
            var kind = TransitionGraph.ResolveVariantName(rejection);
            var identity = AliasRejectionKinds.RowIdentity(
                rejection, AliasRejectionKinds.ChainOf(alias, module.Syntax, module.Analysis), NamesOf(module)) ?? kind;
            try
            {
                _ = Cast(Input());
                ctx.Fail("<value>", $"rejects {kind}");
            }
            catch (AliasValidationException refused)
            {
                if (refused.RejectionKind == identity)
                    ctx.Pass();
                else
                    ctx.Fail("rejects " + refused.RejectionKind, $"rejects {identity}");
            }
            return;
        }

        var cast = Cast(Input());
        var actual = cast is EvaluatedAlias held ? held.Value : throw Refuse(row, $"a {Kind(cast)} where the alias {alias.Name} is held");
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
        // The arguments past the parameters state the capabilities in the order the function takes them.
        var capabilityNames = function.Declared.Capabilities;
        var extra = call.Arguments.Skip(parameters).ToList();
        if (extra.Count > capabilityNames.Length)
            throw Refuse(call, $"a row's call of {function.Target} with {call.Arguments.Length} arguments");
        var stated = extra.Select((value, i) => (capabilityNames[i], value)).ToList();
        var ctx = VerificationContext.Current ?? throw Refuse(call, "a row's call outside a run");
        // The emitted call runs inside `Disposing(collation, ...)` for each collation it states, opened before the
        // arguments.
        var opened = OpenCollations(stated, frame);
        try
        {
            for (var i = 0; i < arguments.Length; i++)
                arguments[i] = Eval(call.Arguments[i], frame);
            return InvokeEntry(function, arguments, frame, RowCapabilities(ctx, function.Declared, stated, frame, call, opened));
        }
        finally
        {
            Close(opened);
        }
    }

    /// <summary>Each collation a row states, opened from the locale text it names, as the emitted row opens it.</summary>
    private Dictionary<string, object?>? OpenCollations(IReadOnlyList<(string Name, CoreExpr Value)> stated, Frame frame)
    {
        Dictionary<string, object?>? opened = null;
        foreach (var (written, value) in stated)
        {
            if ((Capabilities.Resolve(written) ?? written) != "Collation")
                continue;
            opened ??= new Dictionary<string, object?>(StringComparer.Ordinal);
            opened["Collation"] = Eval(value, frame) switch
            {
                Collation collation => collation,
                string text => Collation.For(text),
                _ => throw Refuse(value, "a collation of no locale text"),
            };
        }
        return opened;
    }

    private static void Close(Dictionary<string, object?>? opened)
    {
        foreach (var each in opened?.Values ?? Enumerable.Empty<object?>())
            (each as IDisposable)?.Dispose();
    }

    /// <summary>The capabilities a row gives <paramref name="func"/>: each it states, in order, then each other one the
    /// function takes from the run, as the emitted row's call lists them.</summary>
    private Dictionary<string, object?>? RowCapabilities(
        IVerificationRunContext ctx, Hir.BoundFunctionDecl func, IReadOnlyList<(string Name, CoreExpr Value)> stated, Frame frame, CoreNode at,
        IReadOnlyDictionary<string, object?>? opened)
    {
        if (stated.Count == 0 && (func.Kind != FunctionKind.Contextual || func.Capabilities.Length == 0))
            return null;
        var capabilities = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in opened ?? new Dictionary<string, object?>())
            capabilities[pair.Key] = pair.Value;
        foreach (var (written, value) in stated)
        {
            var capability = Capabilities.Resolve(written) ?? written;
            if (!capabilities.ContainsKey(capability))
                capabilities[capability] = OwnedCapability(capability, value, frame);
        }
        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var written in func.Capabilities)
            {
                var capability = Capabilities.Resolve(written) ?? written;
                if (!capabilities.ContainsKey(capability) && ContextCapability(ctx, capability, at) is { } run)
                    capabilities[capability] = run.Value;
            }
        }
        return capabilities;
    }
}
