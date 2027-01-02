using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CoreIr;

internal sealed partial class CoreLowerer
{
    private CoreDecision LowerMatch(BoundMatch match)
    {
        var origin = CoreOrigin.Of(match);
        var outer = _scope.HandlingSubject;
        _scope.HandlingSubject = match.Handled is null ? null : HirBinder.Unwrap(match.Subject).Syntax;
        CoreExpr subject;
        try
        {
            subject = LowerExpr(match.Subject);
        }
        finally
        {
            _scope.HandlingSubject = outer;
        }
        var handling = match.Handled is { } written ? HandlingOf(written) : null;
        var scrutinee = Declare("match", subject.Type, CoreLocalKind.Scrutinee, key: null);
        var value = new CoreLocalRef(origin, scrutinee.Type, scrutinee);
        var live = _module.LiveArmIndices(match);
        var branches = match.Arms.Select((arm, index) =>
        {
            using var frame = _scope.Push();
            var (test, bindings) = match.Handled is { } form && handling is not null
                ? HandledArm(arm.Pattern, value, form, handling)
                : Test(arm.Pattern, value);
            if (match.Fold is { } fold
                && (fold.Shape ?? MatchArmSubsumption.VariantName(arm.Pattern)) is { } name
                && fold.Children.TryGetValue(name, out var children))
                bindings = FoldBindings(fold, value, name, children, bindings);
            var guard = arm.Guard is null ? null : LowerExpr(arm.Guard);
            return new CoreBranch(CoreOrigin.Of(arm), index, test, bindings, guard, LowerExpr(arm.Body))
            {
                Shadowed = live is not null && !live.Contains(index),
            };
        }).ToImmutableArray();
        return new CoreDecision(
            origin, match.Fold?.Result ?? GivenType(match.Type, branches), CoreDecisionKind.Match, [new CoreScrutinee(CoreOrigin.Of(match.Subject), scrutinee, subject)],
            branches, handling) { IsFold = match.Fold is not null };
    }

    private ImmutableArray<CoreBinding> FoldBindings(StructuralFold fold, CoreLocalRef value, string name,
        StructuralFold.Child[] children, ImmutableArray<CoreBinding> bindings)
    {
        if (children.Length == 0) return bindings;
        var ordered = new List<CoreBinding>(bindings);
        foreach (var child in children)
        {
            var binding = bindings.FirstOrDefault(b => (b.Value switch
            {
                CorePayload payload => payload.Field,
                CoreMember member => member.Member,
                _ => null,
            }) == child.Field);
            if (binding is not null)
                ordered.Remove(binding);
            else
            {
                // Even an omitted field or a wildcard must evaluate its children.
                CoreExpr read = fold.Shape is not null
                    ? new CoreMember(value.Origin, child.Type, value, child.Field)
                    : new CorePayload(value.Origin, child.Type, value, fold.Input, name, child.Index, child.Field);
                var local = Declare("_", StructuralFold.Project(child.Type, fold.Input, fold.Result, _analysis), CoreLocalKind.Temporary, null);
                binding = new CoreBinding(value.Origin, local, read);
            }
            ordered.Add(binding with { Child = child.Route });
        }
        return [.. ordered];
    }

    private static BoundType? GivenType(BoundType? joined, ImmutableArray<CoreBranch> branches) =>
        GivenType(joined, [.. branches.Where(branch => !branch.Shadowed && branch.Rejection() is null).Select(branch => branch.Body)]);

    /// <summary>The type a branching node gives. Each branch can convert to the slot on its own, so a node whose
    /// branches all convert to it, or have its type already, gives the slot's type, not the type its branches join at.</summary>
    private static BoundType? GivenType(BoundType? joined, ImmutableArray<CoreExpr> values) =>
        values.Select(Converted).FirstOrDefault(type => type is not null) is { } slot
        && values.All(value => (Converted(value) ?? value.Type) is { } type && ModuleAnalysis.SameType(type, slot))
            ? slot
            : joined;

    private static BoundType? Converted(CoreExpr value) => value switch
    {
        CoreConversion or CoreLanding => value.Type,
        CoreBlock { Result: { } result } => Converted(result),
        CoreConditional conditional => GivenType(null, [conditional.Then, conditional.Else]),
        CoreDecision decision => GivenType(null, decision.Branches),
        _ => null,
    };

    private CoreHandling HandlingOf(RejectionHandling handling) => new(
        handling.SuccessType(_analysis),
        _analysis.BindTypeIn(handling.Errors, handling.ErrorsModule) ?? _analysis.BindType(handling.Errors),
        [.. handling.Kinds], handling.SubjectEmits,
        handling.Owners is { Count: > 0 } owners ? [.. owners.Select(HandlingOf)] : []);

    /// <summary>An arm of a <c>match</c> over a rejecting call: a wildcard takes every result, a value arm tests the
    /// success value, and a kind arm tests the rejection (or its <c>Kind</c> when an alias combines error owners).</summary>
    private (CoreTest Test, ImmutableArray<CoreBinding> Bindings) HandledArm(
        BoundPattern pattern, CoreExpr result, RejectionHandling form, CoreHandling handling)
    {
        var origin = CoreOrigin.Of(pattern);
        if (pattern.Case is BoundWildcardPattern && pattern is not BoundAsPattern)
            return (new CoreTrue(origin), []);
        var valueArm = RejectionSites.ValueBinding(form, pattern.Syntax) is not null
            || RejectionSites.IsValueArm(form, pattern.Syntax, _analysis);
        CoreExpr inner;
        if (valueArm)
        {
            inner = new CoreResultValue(origin, handling.Success, result);
        }
        else
        {
            CoreExpr error = new CoreResultError(origin, handling.Errors, result);
            inner = handling.Owners.Length > 0
                ? new CoreRejectionKind(origin, MultiOwnerKindType(pattern, handling), error)
                : error;
        }
        var (test, bindings) = Test(pattern, inner);
        return (All(origin, [new CoreResultTest(origin, result, IsError: !valueArm), test]), bindings);
    }

    private static BoundType? MultiOwnerKindType(BoundPattern pattern, CoreHandling handling)
    {
        var casePattern = pattern.Case;
        if (casePattern is BoundVariantPattern variant)
        {
            if (OwnerOf(variant.Symbol) is { } symbolOwner)
                return symbolOwner;
            if (variant.UnionOwner is { } unionName
                && handling.Owners.FirstOrDefault(owner => owner.Errors?.Name.Head == unionName) is { Errors: { } matched })
                return matched;
            if (handling.Owners.FirstOrDefault(owner => owner.Kinds.Contains(variant.Variant)) is { Errors: { } byKind })
                return byKind;
        }
        return casePattern.Slot ?? pattern.Slot;
    }

    private CoreDecision LowerTable(BoundTable table)
    {
        var origin = CoreOrigin.Of(table);
        var scrutinees = table.Inputs.Select((input, column) =>
        {
            var value = LowerExpr(input);
            return new CoreScrutinee(CoreOrigin.Of(input), Declare($"column{column}", value.Type, CoreLocalKind.Scrutinee, key: null), value);
        }).ToImmutableArray();
        var live = _module.LiveRowIndices(table);
        var branches = table.Rows.Select((row, index) =>
        {
            using var frame = _scope.Push();
            var tests = ImmutableArray.CreateBuilder<CoreTest>();
            var bindings = ImmutableArray.CreateBuilder<CoreBinding>();
            for (var column = 0; column < row.Patterns.Length && column < scrutinees.Length; column++)
            {
                var local = scrutinees[column].Local;
                Collect(row.Patterns[column], new CoreLocalRef(CoreOrigin.Of(row.Patterns[column]), local.Type, local), tests, bindings);
            }
            return new CoreBranch(CoreOrigin.Of(row), index, All(CoreOrigin.Of(row), tests.ToImmutable()), bindings.ToImmutable(), null, LowerExpr(row.Result))
            {
                Shadowed = live is not null && !live.Contains(index),
            };
        }).ToImmutableArray();
        return new CoreDecision(origin, GivenType(table.Type, branches), CoreDecisionKind.Table, scrutinees, branches, null);
    }

    private (CoreTest Test, ImmutableArray<CoreBinding> Bindings) Test(BoundPattern pattern, CoreExpr value)
    {
        var tests = ImmutableArray.CreateBuilder<CoreTest>();
        var bindings = ImmutableArray.CreateBuilder<CoreBinding>();
        Collect(pattern, value, tests, bindings);
        return (All(CoreOrigin.Of(pattern), tests.ToImmutable()), bindings.ToImmutable());
    }

    private static CoreTest All(CoreOrigin origin, ImmutableArray<CoreTest> tests)
    {
        var flat = tests.SelectMany(test => test switch
        {
            CoreTrue => [],
            CoreAll all => all.Tests,
            _ => [test],
        }).ToImmutableArray();
        return flat.Length switch
        {
            0 => new CoreTrue(origin),
            1 => flat[0],
            _ => new CoreAll(origin, flat),
        };
    }

    /// <summary>Adds the tests <paramref name="pattern"/> makes of <paramref name="value"/> and the locals it binds, outer
    /// tests first, so each access a later test or binding reads is safe once the earlier tests hold.</summary>
    private void Collect(
        BoundPattern pattern, CoreExpr value, ImmutableArray<CoreTest>.Builder tests, ImmutableArray<CoreBinding>.Builder bindings)
    {
        var origin = CoreOrigin.Of(pattern);
        switch (pattern)
        {
            case BoundWildcardPattern:
                return;
            case BoundBinderPattern binder:
                bindings.Add(new CoreBinding(origin, DeclareBinder(binder, binder.Type ?? binder.Slot ?? value.Type), value));
                return;
            case BoundAsPattern @as:
            {
                Collect(@as.Inner, value, tests, bindings);
                var binderType = @as.Binder.Type
                    ?? (@as.Inner is BoundTypeCasePattern typeCase ? typeCase.CaseType.Type : null)
                    ?? @as.Inner.Slot ?? @as.Slot ?? value.Type;
                CoreExpr boundValue;
                if (@as.Inner is not BoundTypeCasePattern
                    && binderType?.Identity is not BoundTypeIdentity.Case
                    && binderType is not null
                    && value.Type is not null
                    && AliasUnwrapHops(value.Type, binderType) is > 0 and var hops)
                {
                    boundValue = new CoreConversion(origin, binderType, value, new BoundConversionKind.ToBase(hops));
                }
                else
                {
                    boundValue = @as.Inner is BoundTypeCasePattern
                        || binderType?.Identity is BoundTypeIdentity.Case
                        || (binderType is not null && value.Type is not null && !ModuleAnalysis.SameType(binderType, value.Type))
                            ? new CoreNarrowed(origin, binderType, value)
                            : value;
                }
                bindings.Add(new CoreBinding(origin, DeclareBinder(@as.Binder, binderType), boundValue));
                return;
            }
            case BoundLiteralPattern literal:
                tests.Add(new CoreEqualsTest(origin, value, LowerExpr(literal.Value)));
                return;
            case BoundValuePattern constant:
                tests.Add(ConstantTest(origin, value, LowerExpr(constant.Value)));
                return;
            case BoundEnumPattern member:
                tests.Add(new CoreEnumTest(origin, value, OwnerOf(member.Symbol) ?? member.Slot ?? value.Type, member.Member));
                return;
            case BoundVariantPattern variant:
            {
                var owner = OwnerOf(variant.Symbol) ?? variant.Slot ?? value.Type;
                tests.Add(new CoreCaseTest(origin, value, owner, variant.Variant));
                var fields = VariantFields(owner, variant.Variant);
                for (var i = 0; i < variant.Payload.Length; i++)
                {
                    var below = variant.Payload[i];
                    var field = variant.Positions.FirstOrDefault(position => ReferenceEquals(position.Pattern, below))?.Field?.Name
                        ?? (fields is not null && i < fields.Count ? fields[i] : null);
                    var payloadType = below.Slot ?? (field is null || owner is null ? null : CaseFieldType(owner, variant.Variant, field));
                    Collect(below, new CorePayload(CoreOrigin.Of(below), payloadType, value, owner, variant.Variant, i, field), tests, bindings);
                }
                return;
            }
            case BoundRecordPattern record:
                CollectRecord(record, value, tests, bindings);
                return;
            case BoundSomePattern some:
                tests.Add(new CoreOptionTest(origin, value, IsSome: true));
                Collect(some.Value, new CoreOptionValue(CoreOrigin.Of(some.Value), some.Value.Slot ?? OptionPayload(value.Type), value), tests, bindings);
                return;
            case BoundNonePattern:
                tests.Add(new CoreOptionTest(origin, value, IsSome: false));
                return;
            case BoundComparisonPattern comparison:
            {
                var operand = LowerExpr(comparison.Operand);
                tests.Add(OperatorOf(comparison.Operator) is { } op
                    ? new CoreCompareTest(origin, value, op, operand, ModeOf(value.Type, operand.Type))
                    : new CoreEqualsTest(origin, value, new CoreUnresolved(origin, null, $"comparison `{comparison.Operator}`", [operand])));
                return;
            }
            case BoundTypeCasePattern typeCase:
                tests.Add(new CoreTypeCaseTest(origin, value, typeCase.CaseType.Type));
                return;
        }
    }

    /// <summary>A constant pattern that names a case or an enum member tests the case, not equality.</summary>
    private static CoreTest ConstantTest(CoreOrigin origin, CoreExpr value, CoreExpr expected) => expected switch
    {
        CoreCaseConstruct { Payload.IsEmpty: true } @case => new CoreCaseTest(origin, value, @case.Owner, @case.Case),
        CoreSymbolRef { Kind: CoreSymbolKind.EnumMember, Symbol: BoundVariantSymbol member } =>
            new CoreEnumTest(origin, value, member.Owner, member.Name),
        _ => new CoreEqualsTest(origin, value, expected),
    };

    private void CollectRecord(
        BoundRecordPattern record, CoreExpr value, ImmutableArray<CoreTest>.Builder tests, ImmutableArray<CoreBinding>.Builder bindings)
    {
        var origin = CoreOrigin.Of(record);
        var head = record.Head?.Type;
        BoundType? caseOwner = null;
        string? caseName = null;
        var subject = value;
        if (head?.Identity is BoundTypeIdentity.Case @case)
        {
            caseOwner = _analysis.BindTypeNamedIn(@case.UnionName, @case.ModuleName) ?? record.Slot;
            caseName = @case.CaseName;
            tests.Add(new CoreCaseTest(origin, value, caseOwner, caseName));
        }
        else if (head is not null && record.Slot is { } slot && !ModuleAnalysis.SameType(head, slot)
                 && _analysis.ResolvedDeclarationOf(slot)?.Kind is TypeDeclarationKind.Union or TypeDeclarationKind.Trait)
        {
            tests.Add(new CoreTypeCaseTest(origin, value, head));
            subject = new CoreNarrowed(origin, head, value);
        }
        var fields = caseOwner is null || caseName is null ? null : VariantFields(caseOwner, caseName);
        foreach (var field in record.Fields)
        {
            var current = subject;
            for (var i = 0; i < field.Path.Length; i++)
            {
                var name = field.Path[i];
                var last = i == field.Path.Length - 1;
                if (i == 0 && caseOwner is not null && caseName is not null)
                {
                    var index = fields?.Select((declared, at) => (declared, at)).FirstOrDefault(pair => pair.declared == name).at ?? -1;
                    var payloadType = last ? field.Pattern.Slot : null;
                    current = new CorePayload(CoreOrigin.Of(field), payloadType ?? CaseFieldType(caseOwner, caseName, name), current, caseOwner, caseName, index, name);
                    continue;
                }
                var memberType = last && field.Pattern.Slot is { } slotType
                    ? slotType
                    : current.Type is { } owner ? _module.MemberTypeOf(owner, name) : null;
                current = MemberRead(CoreOrigin.Of(field), memberType, current, name);
            }
            Collect(field.Pattern, current, tests, bindings);
        }
    }

    private CoreLocal DeclareBinder(BoundBinderPattern binder, BoundType? type)
    {
        var local = Declare(binder.Name, type ?? binder.Type ?? binder.Slot, CoreLocalKind.PatternBinder, binder);
        if (binder.Symbol is BoundPatternBinderSymbol { Binder: var declared })
            _scope.Alias(declared, local);
        return local;
    }

    private static BoundType? OwnerOf(BoundSymbol? symbol) => symbol is BoundVariantSymbol variant ? variant.Owner : null;

    private static BoundType? OptionPayload(BoundType? option) =>
        option is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } ? payload : null;

    private BoundType? CaseFieldType(BoundType owner, string @case, string field) => _analysis.CaseFieldType(owner, @case, field);

    private CoreExpr LowerWith(BoundWith with)
    {
        var origin = CoreOrigin.Of(with);
        var receiver = LowerExpr(with.Base);
        var updates = with.Updates.Select((update, order) => HirBinder.Unwrap(update) switch
        {
            BoundFieldInit field => new Update(field, [.. field.Path.Select(name => (name, (BoundExpr?)null))], field.Value, order),
            BoundIndexedFieldUpdate indexed => new Update(indexed, [.. indexed.Segments.Select(segment => (segment.Field, segment.Index))], indexed.Value, order),
            var other => new Update(other, [], other, order),
        }).ToList();
        var declared = with.Type ?? receiver.Type;
        var resolution = declared is null ? null : _analysis.ResolveBaseType(declared);
        var innerType = resolution?.Base ?? declared;
        var unwrapped = UnwrapAliasIfNeeded(origin, innerType, resolution, receiver);
        var written = new List<(int Order, CoreExpr Value)>();
        var built = BuildUpdate(origin, innerType, unwrapped, updates, topRecheck: RecheckOf(declared, land: true), written);
        return WrapAliasIfNeeded(origin, declared, resolution, InWrittenOrder(built, updates, written));
    }

    /// <summary><paramref name="built"/> with the values it reads in written order, when a nested or indexed path
    /// rebuilds a field in one place and so can run a value before one written ahead of it (ADR-0072).</summary>
    private static CoreRecordUpdate InWrittenOrder(
        CoreRecordUpdate built, IReadOnlyList<Update> updates, List<(int Order, CoreExpr Value)> written)
    {
        if (written.Count < 2 || !updates.Any(update => update.Path.Length > 1 || update.Path.Any(segment => segment.Index is not null)))
            return built;
        return built with
        {
            Written = [.. written.Select((entry, at) => (entry, at)).OrderBy(pair => pair.entry.Order).ThenBy(pair => pair.at).Select(pair => pair.entry.Value)],
        };
    }

    /// <summary>One written update: the path of fields, each with an optional index, the value at its end, and its
    /// position among the updates of its <c>with</c>.</summary>
    private sealed record Update(BoundNode Written, ImmutableArray<(string Field, BoundExpr? Index)> Path, BoundExpr Value, int Order = 0);

    /// <summary>Builds <paramref name="receiver"/> with <paramref name="updates"/> as an explicit copy: each top-level
    /// field takes its new value, a nested path becomes an update of that field's value, and an indexed segment becomes
    /// a list or map update. Nested and element rebuilds re-check by throwing and wrap any alias layers explicitly.</summary>
    private CoreRecordUpdate BuildUpdate(
        CoreOrigin origin, BoundType? type, CoreExpr receiver, IReadOnlyList<Update> updates, CoreRecheck topRecheck,
        List<(int Order, CoreExpr Value)>? written = null)
    {
        CoreExpr Lowered(BoundExpr value, int order)
        {
            var lowered = LowerExpr(value);
            written?.Add((order, lowered));
            return lowered;
        }

        var fields = ImmutableArray.CreateBuilder<CoreFieldValue>();
        foreach (var group in updates.Where(update => update.Path.Length > 0).GroupBy(update => update.Path[0].Field))
        {
            var name = group.Key;
            var fieldType = type is null ? null : _module.MemberTypeOf(type, name);
            var items = group.ToList();
            var at = CoreOrigin.Of(items[0].Written);
            if (items.Count == 1 && items[0].Path.Length == 1 && items[0].Path[0].Index is null)
            {
                var value = Lowered(items[0].Value, items[0].Order);
                fields.Add(new CoreFieldValue(at, name, fieldType ?? value.Type, value));
                continue;
            }
            var fieldResolution = fieldType is null ? null : _analysis.ResolveBaseType(fieldType);
            var fieldBase = fieldResolution?.Base ?? fieldType;
            CoreExpr current = UnwrapAliasIfNeeded(at, fieldBase, fieldResolution, new CoreMember(at, fieldType, receiver, name));
            var statements = ImmutableArray.CreateBuilder<CoreStmt>();
            var nested = new List<Update>();
            var indexedRun = new List<Update>();

            void FlushNested()
            {
                if (nested.Count == 0)
                    return;
                current = BuildUpdate(at, fieldBase, current, nested, RecheckOf(fieldBase, land: false), written);
                nested.Clear();
            }

            void FlushIndexed()
            {
                if (indexedRun.Count == 0)
                    return;
                var (isMap, element) = CollectionElement(fieldBase);
                var batches = GroupIndexedItems(indexedRun);
                // Every item reads its element from the collection the update starts from, not from the items set
                // before it, so the collection is bound once and read by each item that rebuilds an element.
                if (batches.Exists(batch => batch[0].Path.Length > 1) && current is not CoreLocalRef)
                {
                    var colLocal = Declare("collection", fieldBase ?? current.Type, CoreLocalKind.Temporary, key: null);
                    statements.Add(new CoreLet(at, colLocal, current));
                    current = new CoreLocalRef(at, colLocal.Type, colLocal);
                }
                var start = current;
                foreach (var batch in batches)
                {
                    var first = batch[0];
                    var elemAt = CoreOrigin.Of(first.Written);
                    var position = Lowered(first.Path[0].Index!, first.Order);
                    CoreExpr replacement;
                    if (first.Path.Length == 1)
                    {
                        replacement = Lowered(first.Value, first.Order);
                    }
                    else
                    {
                        if (position is not (CoreLocalRef or CoreLiteral))
                        {
                            var idxLocal = Declare("index", position.Type, CoreLocalKind.Temporary, key: null);
                            statements.Add(new CoreLet(elemAt, idxLocal, position));
                            position = new CoreLocalRef(elemAt, idxLocal.Type, idxLocal);
                        }
                        var elemResolution = element is null ? null : _analysis.ResolveBaseType(element);
                        var elemBase = elemResolution?.Base ?? element;
                        var elemRead = UnwrapAliasIfNeeded(elemAt, elemBase, elemResolution, new CoreIndex(elemAt, element, start, position));
                        var subUpdates = batch.Select(item => item with { Path = item.Path.RemoveAt(0) }).ToList();
                        var elemUpdate = BuildUpdate(elemAt, elemBase, elemRead, subUpdates, RecheckOf(elemBase, land: false), written);
                        replacement = WrapAliasIfNeeded(elemAt, element, elemResolution, elemUpdate);
                    }
                    current = isMap
                        ? new CoreMapUpdate(elemAt, fieldBase, current, position, replacement)
                        : new CoreListUpdate(elemAt, fieldBase, current, position, replacement);
                }
                indexedRun.Clear();
            }

            foreach (var item in items)
            {
                if (item.Path[0].Index is null)
                {
                    FlushIndexed();
                    if (item.Path.Length == 1)
                    {
                        current = UnwrapAliasIfNeeded(at, fieldBase, fieldResolution, Lowered(item.Value, item.Order));
                        nested.Clear();
                    }
                    else
                    {
                        nested.Add(item with { Path = item.Path.RemoveAt(0) });
                    }
                    continue;
                }
                FlushNested();
                indexedRun.Add(item);
            }
            FlushNested();
            FlushIndexed();
            current = WrapAliasIfNeeded(at, fieldType, fieldResolution, current);
            if (statements.Count > 0)
                current = new CoreBlock(at, fieldType ?? current.Type, statements.ToImmutable(), current);
            fields.Add(new CoreFieldValue(at, name, fieldType ?? current.Type, current));
        }
        var updated = fields.Select(field => field.Field).ToImmutableHashSet();
        var copied = DeclaredFieldNames(type, receiver.Type);
        return new CoreRecordUpdate(
            origin, type, receiver, fields.ToImmutable(), [.. copied.Where(name => !updated.Contains(name))],
            topRecheck);
    }

    private IEnumerable<string> DeclaredFieldNames(BoundType? type, BoundType? receiverType)
    {
        var caseType = type?.Identity is BoundTypeIdentity.Case ? type
            : receiverType?.Identity is BoundTypeIdentity.Case ? receiverType
            : null;
        if (caseType?.Identity is BoundTypeIdentity.Case @case
            && _analysis.BindTypeNamedIn(@case.UnionName, @case.ModuleName) is { } owner
            && VariantFields(owner, @case.CaseName) is { } variantFields)
            return variantFields;
        return (type is null ? null : _analysis.ResolvedDeclarationOf(type)) is { IsRecord: true } record ? record.FieldNames : [];
    }

    private static List<List<Update>> GroupIndexedItems(IReadOnlyList<Update> items)
    {
        var grouped = new List<(List<Update> Updates, int Last)>();
        for (var at = 0; at < items.Count; at++)
        {
            var item = items[at];
            var match = item.Path.Length == 1
                ? -1
                : grouped.FindIndex(other =>
                    other.Updates[0].Path.Length > 1
                    && FieldNameAnalyzer.SameIndex(other.Updates[0].Path[0].Index?.Syntax, item.Path[0].Index?.Syntax)
                    && !other.Updates.Exists(existing => SubpathsOverlap(existing.Path, item.Path)));
            if (match < 0)
                grouped.Add(([item], at));
            else
                grouped[match] = ([.. grouped[match].Updates, item], at);
        }
        return [.. grouped.OrderBy(entry => entry.Last).Select(entry => entry.Updates)];
    }

    private static bool SubpathsOverlap(
        ImmutableArray<(string Field, BoundExpr? Index)> a, ImmutableArray<(string Field, BoundExpr? Index)> b)
    {
        for (var i = 1; i < a.Length && i < b.Length; i++)
        {
            if (a[i].Field != b[i].Field || a[i].Index is not null || b[i].Index is not null)
                return false;
        }
        return true;
    }

    private static (bool IsMap, BoundType? Element) CollectionElement(BoundType? collection) => collection switch
    {
        { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [_, var value] } => (true, value),
        { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] } => (false, element),
        { TypeArguments: [var element] } => (false, element),
        _ => (false, null),
    };

    private static CoreExpr UnwrapAliasIfNeeded(
        CoreOrigin origin, BoundType? baseType, ResolvedBoundType? resolution, CoreExpr value) =>
        resolution is { AliasHops: > 0 }
            ? new CoreConversion(origin, baseType, value, new BoundConversionKind.ToBase(resolution.AliasHops))
            : value;

    private int AliasUnwrapHops(BoundType source, BoundType target)
    {
        if (_analysis.ResolveBaseType(source) is not { AliasHops: > 0 } resolved)
            return 0;
        for (var i = 1; i < resolved.AliasPath.Count; i++)
            if (ModuleAnalysis.SameType(resolved.AliasPath[i], target))
                return i;
        return 0;
    }

    private CoreExpr WrapAliasIfNeeded(
        CoreOrigin origin, BoundType? declaredType, ResolvedBoundType? resolution, CoreExpr value)
    {
        if (declaredType is null || resolution is not { AliasHops: > 0 })
            return value;
        CoreExpr converted = new CoreConversion(
            origin, declaredType, value, new BoundConversionKind.ToAlias(resolution.AliasHops));
        var aliases = ImmutableArray.CreateBuilder<CoreLandingAlias>(resolution.AliasHops);
        for (var i = resolution.AliasHops - 1; i >= 0; i--)
            if (resolution.AliasPath[i].Identity is BoundTypeIdentity.Declared declared
                && AliasIn(declared.ModuleName, declared.Name) is { HasChecks: true })
                aliases.Add(new CoreLandingAlias(declared.ModuleName, declared.Name, []));
        if (aliases.Count == 0)
            return converted;
        return new CoreLanding(origin, declaredType, converted, aliases.ToImmutable(), CoreCheckFailure.Throws);
    }
}
