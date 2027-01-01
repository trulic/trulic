using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

/// <summary>A value of a row as a page shows it: <see cref="Spelling"/> is null when the page hides it, and
/// <see cref="Bound"/> is the value as written, whose type the page shows.</summary>
internal sealed record DisclosedValue(string? Spelling, BoundExpr Bound);

/// <summary>An input of a row as a page shows it: the label of a named input, the input as shown, and the value it
/// passes.</summary>
internal sealed record DisclosedInput(string? Label, DisclosedValue Shown, DisclosedValue Value);

/// <summary>A verify row as a page shows it, each value spelled with the values a page hides replaced.
/// <see cref="From"/> is the state a row of facts starts from; <see cref="NotAllowed"/> is the transition a row that
/// expects <c>NotAllowed</c> calls and the state it calls it on.</summary>
internal sealed record DisclosedRow(
    IReadOnlyList<DisclosedInput> Inputs,
    string? From,
    DisclosedValue? Equality,
    IReadOnlyList<string>? Emits,
    IReadOnlyList<(string? Path, DisclosedValue Value)>? Items,
    DisclosedValue? Rejects,
    (string Entry, string Subject)? NotAllowed)
{
    /// <summary>The condition of an <c>assert</c> law, or null for every other row.</summary>
    public DisclosedValue? Law { get; init; }
}

internal static class DocRowDisclosure
{
    /// <summary><paramref name="row"/> as a page shows it, with each value that <see cref="Hidden"/> lists
    /// replaced.</summary>
    public static DisclosedRow Disclose(
        BoundVerifyRow row, BoundFunctionDecl? function, bool transitionRows, BoundModule module,
        IReadOnlyCollection<string> redactingTagNames, DocTaggedFields fields, TaintAnalyzer.ProtectedResults results)
    {
        var (taggedRedacted, shownRedacted, payloadRedacted, _) =
            Hidden(row, function, transitionRows, module, redactingTagNames, fields, results);
        DisclosedValue Disclosed(BoundExpr display, BoundExpr bound) =>
            new(shownRedacted is not null && (shownRedacted.Contains(display.Syntax) || shownRedacted.Contains(HirBinder.Unwrap(display).Syntax))
                ? null
                : DocBoundSpelling.Format(display, shownRedacted), bound);
        DisclosedValue DisclosedExpr(BoundExpr bound) => Disclosed(bound, bound);

        var inputs = row.Inputs.Select(input => HirBinder.Unwrap(input.Value) switch
        {
            BoundFieldInit { IsMapEntry: false } named => new DisclosedInput(
                string.Join(".", named.Path), DisclosedExpr(named.Value), DisclosedExpr(named.Value)),
            BoundFieldInit named => new DisclosedInput(
                null, Disclosed(input.Value, named.Value), DisclosedExpr(named.Value)),
            _ => new DisclosedInput(null, DisclosedExpr(input.Value), DisclosedExpr(input.Value)),
        }).ToList();

        var bound = row.Expectation;
        var from = row.HasFromState ? row.Inputs[1].Value : null;
        (string, string)? notAllowed =
            bound.RejectsNotAllowed
            && row.Inputs.Length == 1
            && row.CalledTransition is { } entryName
            && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall { Arguments.Length: > 0 } call
                ? (entryName, DocBoundSpelling.Format(call.Arguments[0], taggedRedacted))
                : null;
        return new DisclosedRow(
            inputs,
            from is null ? null : DocBoundSpelling.Format(from, shownRedacted),
            bound.Equality is { } equality ? DisclosedExpr(equality) : null,
            bound.Emits is { } emits
                ? emits.Select(v => DocBoundSpelling.Format(v, payloadRedacted)).ToList()
                : null,
            bound.PatternItems is { } items
                ? items.Select(item => item switch
                {
                    { Field: { } field } => ((string?)string.Join(".", field.Path), DisclosedExpr(field.Value)),
                    { Predicate: { } predicate } => (null, DisclosedExpr(predicate)),
                    _ => throw new InvalidOperationException("a pattern item is a field or a predicate"),
                }).ToList()
                : null,
            bound.Rejects is { } rejected
                ? new DisclosedValue(IsHidden(rejected, payloadRedacted) ? null : DocBoundSpelling.Format(rejected, payloadRedacted), rejected)
                : null,
            notAllowed)
        {
            Law = bound.Law is { } law ? DisclosedExpr(law) : null,
        };
    }

    /// <summary>The values of <paramref name="row"/> that a page hides. <c>Tagged</c> holds each value of a tagged field
    /// or a protected argument. <c>Shown</c> adds the inputs of a protected parameter, the expected value that depends on
    /// a protected value and each condition that reads one. <c>All</c> adds the payload fields that the function fills
    /// from a protected value. An expected value that still names a protected value states what the inputs give, so
    /// <c>NamesProtected</c> is set and both then hide the literals of the inputs. <paramref name="function"/> is the
    /// function the row calls, or null for a row of a type alias or a <c>transitions</c> block.</summary>
    public static (HashSet<SyntaxNode>? Tagged, HashSet<SyntaxNode>? Shown, HashSet<SyntaxNode>? All, bool NamesProtected) Hidden(
        BoundVerifyRow row, BoundFunctionDecl? function, bool transitionRows, BoundModule module,
        IReadOnlyCollection<string> redactingTagNames, DocTaggedFields fields, TaintAnalyzer.ProtectedResults results)
    {
        var tagged = fields.CollectRedacted(module, row, ProtectedArguments(row, transitionRows, module, redactingTagNames));
        if (results.IsEmpty)
            return (tagged, tagged, tagged, false);
        var binders = row.Synthesized || row.Syntax.Parent is not { } parent || module.Node(parent) is not BoundForall claim ? []
            : ProtectedBinders(claim, function, transitionRows, module, redactingTagNames, fields);
        // The tagged values above hold each pattern item that tests a protected field of the result.
        bool ReadsAt(BoundNode node) => node is not (BoundFieldReference or BoundPath { Head: BoundFieldSymbol })
            && ReadsHiddenAt(node, binders, results, module, fields);
        bool Reads(BoundNode node) => results.AnyRead(module, node, ReadsAt);
        tagged = With(tagged, row.Inputs.Append<BoundNode>(row.Expectation).SelectMany(part => BesideProtected(part, Reads)));
        var shown = AddShownRedactions(row, tagged, RedactedInputs(function, redactingTagNames, row), results.HidesExpectation(function, row));
        shown = With(shown, Conditions(row.Expectation).Where(Reads));
        var all = AddPayloadRedactions(row.Expectation,
            results.HiddenPayload(function, row, PayloadKind.Event),
            results.HiddenPayload(function, row, PayloadKind.Rejection), module.Analysis, shown);
        if (!Names(row.Expectation))
            return (tagged, shown, all, false);
        var literals = row.Inputs.SelectMany(input => HirWalk.DescendantsAndSelf(input)).OfType<BoundLiteral>().ToList();
        return (tagged, With(shown, literals), With(all, literals), true);

        bool Names(BoundNode node) => !(node is BoundExpr value && IsHidden(value, all))
            && (node is BoundMemberAccess || ReadsAt(node) ? Reads(node) : HirWalk.Children(node).Any(Names));
    }

    /// <summary>The parts of <paramref name="value"/> that share an expression with a protected value, such as the number
    /// in <c>Pin == 4711</c>: together they can state it. A record, a case or a list only holds its parts, so each of them
    /// counts alone. <paramref name="reads"/> says whether a part reads a protected value.</summary>
    public static IEnumerable<BoundExpr> BesideProtected(BoundNode value, Func<BoundNode, bool> reads)
    {
        var part = value is BoundExpr written ? HirBinder.Unwrap(written) : value;
        return part is not BoundExpr expression || expression is BoundRecord or BoundWith or BoundFieldInit or BoundMap or BoundSet or BoundList
                or BoundSome or BoundCall { Target: BoundVariantSymbol or BoundTransitionSymbol }
            ? HirWalk.Children(part).SelectMany(held => BesideProtected(held, reads))
            : reads(expression) ? Others(expression) : [];

        IEnumerable<BoundExpr> Others(BoundExpr expression)
        {
            if (!reads(expression) || expression is BoundMatch or BoundTable or BoundBlock)
                return expression.Synthesized ? [] : [expression];
            var operands = Operands(expression).ToList();
            return operands.Exists(operand => reads(operand)) ? operands.SelectMany(Others) : [];
        }

        // A named argument, a map entry and an index of an update hold values, and are no value themselves.
        static IEnumerable<BoundExpr> Operands(BoundNode node) =>
            (node is BoundCall call ? call.AllArguments : HirWalk.Children(node)).SelectMany(child =>
                child is BoundExpr written && HirBinder.Unwrap(written) is var operand and not BoundFieldInit ? [operand] : Operands(child));
    }

    /// <summary>The law and the conditions of the pattern items that <paramref name="expected"/> checks.</summary>
    private static IEnumerable<BoundExpr> Conditions(BoundExpectation expected) =>
        HirWalk.DescendantsAndSelf(expected).OfType<BoundExpectationItem>().Select(item => item.Predicate).Append(expected.Law).OfType<BoundExpr>();

    private static HashSet<SyntaxNode>? With(HashSet<SyntaxNode>? existing, IEnumerable<BoundExpr> values)
    {
        var added = values.Where(value => !value.Synthesized).Select(value => value.Syntax).ToList();
        if (added.Count == 0)
            return existing;
        var combined = new HashSet<SyntaxNode>(existing ?? [], RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        combined.UnionWith(added);
        return combined;
    }

    /// <summary>The binders of <paramref name="claim"/> that its rows pass where a page hides the input: to a protected
    /// parameter or a tagged field.</summary>
    public static HashSet<string> ProtectedBinders(
        BoundForall claim, BoundFunctionDecl? function, bool transitionRows, BoundModule module,
        IReadOnlyCollection<string> redactingTagNames, DocTaggedFields fields)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in claim.Rows)
        {
            var hidden = AddShownRedactions(row,
                fields.CollectRedacted(module, row, ProtectedArguments(row, transitionRows, module, redactingTagNames)),
                RedactedInputs(function, redactingTagNames, row), result: false);
            if (hidden is null)
                continue;
            names.UnionWith(HirWalk.DescendantsAndSelf(row)
                .Where(node => hidden.Contains(node.Syntax)).SelectMany(HirWalk.DescendantsAndSelf)
                .OfType<BoundParameterReference>().Select(read => read.Name));
        }
        return names;
    }

    private static bool IsHidden(BoundExpr value, HashSet<SyntaxNode>? hidden) =>
        hidden is not null && (hidden.Contains(value.Syntax) || hidden.Contains(HirBinder.Unwrap(value).Syntax));

    /// <summary><paramref name="existing"/> with the payload values of the expected events and the expected rejection
    /// of <paramref name="expectation"/> that <paramref name="events"/> and <paramref name="rejections"/> hide.</summary>
    public static HashSet<SyntaxNode>? AddPayloadRedactions(
        BoundExpectation expectation, TaintAnalyzer.HiddenPayloadFields? events, TaintAnalyzer.HiddenPayloadFields? rejections,
        ModuleAnalysis analysis, HashSet<SyntaxNode>? existing)
    {
        if (events is null && rejections is null)
            return existing;
        var combined = existing is null
            ? new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance)
            : new HashSet<SyntaxNode>(existing, RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        if (events is not null && expectation.Emits is { } emits)
            foreach (var emitted in emits)
                HidePayloadFields(emitted, events, analysis, combined);
        if (rejections is not null && expectation.Rejects is { } rejected)
            HidePayloadFields(rejected, rejections, analysis, combined);
        return combined;
    }

    /// <summary>Adds to <paramref name="hidden"/> the payload values of <paramref name="value"/> that
    /// <paramref name="fields"/> hides. The case, the other fields and a bare case stay shown; a value the page cannot
    /// read field by field is hidden whole.</summary>
    private static void HidePayloadFields(
        BoundExpr value, TaintAnalyzer.HiddenPayloadFields fields, ModuleAnalysis analysis, HashSet<SyntaxNode> hidden)
    {
        switch (HirBinder.Unwrap(value))
        {
            case BoundRecord record when record.Written.CaseName is { Length: > 0 } caseName
                && TaintAnalyzer.PayloadCaseKey(record, caseName, analysis) is { } recordCase:
                foreach (var field in record.Fields)
                    if (fields.Hides(recordCase, field.Path[0]))
                        hidden.Add(field.Value.Syntax);
                HidePayloadItems(record, recordCase, caseName, fields, analysis, hidden);
                break;
            case BoundCall { Target: BoundVariantSymbol variant } call
                when TaintAnalyzer.PayloadCaseKey(variant.Owner, variant.Name) is { } callCase:
                var payload = analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name);
                for (var i = 0; i < call.Arguments.Length; i++)
                {
                    var argument = HirBinder.Unwrap(call.Arguments[i]);
                    var name = argument is BoundFieldInit { Path: [var label, ..] } ? label
                        : payload is { } declared && i < declared.Count ? declared[i].Name : null;
                    if (fields.Hides(callCase, name))
                        hidden.Add(argument is BoundFieldInit named ? named.Value.Syntax : argument.Syntax);
                }
                break;
            case var bare when BoundModule.SymbolOf(bare) is BoundVariantSymbol:
                break;
            default:
                hidden.Add(value.Syntax);
                break;
        }
    }

    /// <summary>Adds the <c>is { … }</c> items of <paramref name="record"/> that test a hidden field. An item that names
    /// no field may read any of them, so it is hidden when the case hides one.</summary>
    private static void HidePayloadItems(
        BoundRecord record, string recordCase, string caseName, TaintAnalyzer.HiddenPayloadFields fields, ModuleAnalysis analysis,
        HashSet<SyntaxNode> hidden)
    {
        if (record.Items.IsEmpty)
            return;
        var anyHidden = (record.PayloadCase is { } payloadCase && analysis.UnionOfCase(payloadCase) is { } union
                ? analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.PayloadFieldNames(caseName)
                : null) is not { } declared
            || declared.Any(name => fields.Hides(recordCase, name));
        foreach (var item in record.Items)
        {
            var head = item.Field is { Path: [var first, ..] } ? first : item.WrittenSyntax?.Path is [var written, ..] ? written : null;
            if (head is null ? !anyHidden : !fields.Hides(recordCase, head))
                continue;
            if (item.Field is { } stated)
                hidden.Add(stated.Value.Syntax);
            else if (item.Predicate is { } predicate)
                hidden.Add(predicate.Syntax);
        }
    }

    /// <summary>The indexes of the inputs of <paramref name="row"/>, a row of <paramref name="function"/>, that bind a
    /// parameter whose tags redact it.</summary>
    public static HashSet<int>? RedactedInputs(BoundFunctionDecl? function, IReadOnlyCollection<string> redactingTagNames, BoundVerifyRow row)
    {
        if (function is null)
            return null;
        var redacting = RedactingParameters(function, redactingTagNames);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < row.Inputs.Length; i++)
            if (row.Inputs[i].Slot is { Kind: BoundRowSlotKind.Parameter } slot && redacting.Contains(slot.Name))
                (indexes ??= []).Add(i);
        return indexes;
    }

    public static HashSet<string> RedactingParameters(BoundFunctionDecl function, IReadOnlyCollection<string> redactingTagNames) =>
        new(function.Parameters
            .Where(parameter => DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames))
            .Select(parameter => parameter.Name), StringComparer.Ordinal);

    public static Func<BoundCall, IReadOnlyCollection<int>?> ProtectedArguments(
        BoundVerifyRow row, bool transitionRows, BoundModule hir, IReadOnlyCollection<string> redactingTagNames)
    {
        var transitionHead = transitionRows && row.CalledTransition is not null && row.Inputs.Length > 0
            ? HirBinder.Unwrap(row.Inputs[0].Value) as BoundCall
            : null;
        var rejectsHead = row.Expectation.Rejects is { } rejects
            ? HirBinder.Unwrap(rejects) as BoundCall
            : null;
        return call =>
            (transitionHead is not null && ReferenceEquals(call.Syntax, transitionHead.Syntax))
            || (rejectsHead is not null && ReferenceEquals(call.Syntax, rejectsHead.Syntax))
                ? null
                : ProtectedArguments(call, hir, redactingTagNames);
    }

    internal static BoundFunctionDecl? CalledFunction(BoundCall call, BoundModule hir) =>
        (call.Target ?? (HirBinder.Unwrap(call.Callee) as BoundIt)?.Applied) is BoundDeclarationSymbol symbol
            && hir.Analysis.FunctionIn(symbol.Module, symbol.Name) is { } declared
            ? hir.Declaring(declared.Module).Declaration<BoundFunctionDecl>(declared.Name)
            : null;

    public static List<int>? ProtectedArguments(BoundCall call, BoundModule hir, IReadOnlyCollection<string> redactingTagNames)
    {
        var isMemberReceiver = call.Callee.WrittenMemberAccess is not null;
        var offset = isMemberReceiver ? 1 : 0;
        if (CalledFunction(call, hir) is { } function)
        {
            if (isMemberReceiver && function.Parameters.Length != call.Arguments.Length + 1)
                return null;
            return HiddenCallArguments(call, function.Parameters, offset, redactingTagNames);
        }
        if (call.Target is BoundIntrinsicSymbol or BoundVariantSymbol)
            return null;
        return FallbackCallParameters(call, isMemberReceiver, hir) is { } fallback
            ? HiddenCallArguments(call, fallback, offset, redactingTagNames)
            : null;
    }

    private static ImmutableArray<BoundParameter>? FallbackCallParameters(
        BoundCall call, bool isMemberReceiver, BoundModule hir)
    {
        string? key;
        if (isMemberReceiver)
        {
            if (call.Callee.WrittenMemberAccess is not { Member: var memberName }
                || IntrinsicMemberCalls.IsReserved(memberName))
                return null;
            key = memberName;
        }
        else if (call.Callee.WrittenName is { } bare)
        {
            key = bare;
        }
        else if (call.Callee.WrittenPath is { Count: >= 2 } parts)
        {
            key = string.Join(".", parts);
        }
        else
        {
            return null;
        }

        ImmutableArray<BoundParameter>? matched = null;
        var poisoned = false;
        void Offer(BoundFunctionDecl candidate)
        {
            if (poisoned)
                return;
            if (matched is { } seen)
            {
                if (!SameParameterTypes(seen, candidate.Parameters))
                    poisoned = true;
                return;
            }
            matched = candidate.Parameters;
        }

        foreach (var fn in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            if (string.Equals(fn.Name, key, StringComparison.Ordinal)
                || string.Equals(hir.Name + "." + fn.Name, key, StringComparison.Ordinal))
                Offer(fn);
        }

        foreach (var import in hir.Imports)
        {
            if (hir.Analysis.ModuleNamed(import.Module) is not { } sourceMod
                || ReferenceEquals(sourceMod, hir.Syntax))
                continue;
            var source = hir.Declaring(sourceMod);
            foreach (var fn in source.DeclarationsOf<BoundFunctionDecl>())
            {
                if (!fn.Visibility.IsImportable())
                    continue;
                if (import.Types.Length > 0 && !import.Types.Contains(fn.Name, StringComparer.Ordinal))
                    continue;
                if (string.Equals(fn.Name, key, StringComparison.Ordinal)
                    || import.Qualifiers.Any(q => string.Equals(q + "." + fn.Name, key, StringComparison.Ordinal)))
                    Offer(fn);
            }
        }

        if (poisoned || matched is not { } found)
            return null;
        return isMemberReceiver && found.Length != call.Arguments.Length + 1 ? null : found;
    }

    private static bool SameParameterTypes(ImmutableArray<BoundParameter> a, ImmutableArray<BoundParameter> b)
    {
        if (a.Length != b.Length)
            return false;
        for (var i = 0; i < a.Length; i++)
            if (!string.Equals(a[i].Type.Spelling, b[i].Type.Spelling, StringComparison.Ordinal))
                return false;
        return true;
    }

    internal static BoundParameter? ParameterAt(
        BoundCall call, int i, ImmutableArray<BoundParameter> parameters, int offset) =>
        HirBinder.Unwrap(call.Arguments[i]) is BoundFieldInit { IsMapEntry: false, Path.Length: 1 } named
            ? parameters.Skip(Math.Max(0, offset)).FirstOrDefault(slot => slot.Name == named.Path[0])
            : i + offset >= 0 && i + offset < parameters.Length ? parameters[i + offset] : null;

    internal static List<int> HiddenCallArguments(
        BoundCall call, ImmutableArray<BoundParameter> parameters, int offset, IReadOnlyCollection<string> redactingTagNames)
    {
        bool Hides(BoundParameter? parameter) => parameter is not null && DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames);
        var hidden = new List<int>();
        if (offset == 1 && parameters.Length > 0 && Hides(parameters[0]))
            hidden.Add(Receiver);
        for (var i = 0; i < call.Arguments.Length; i++)
        {
            var parameter = ParameterAt(call, i, parameters, offset);
            if (Hides(parameter))
                hidden.Add(i);
        }
        return hidden;
    }

    public const int Receiver = -1;

    public static bool ReadsHiddenAt(BoundNode node, ISet<string> names, TaintAnalyzer.ProtectedResults results, BoundModule module, DocTaggedFields fields) =>
        node switch
        {
            BoundFieldReference field => names.Contains(field.Name)
                || (field.WrittenWithSelf && (names.Contains("self") || fields.Protects(module, field))),
            BoundConstReference { Symbol: BoundDeclarationSymbol constant } => results.Contains(constant),
            BoundReference reference => names.Contains(reference.Name)
                || reference is BoundExampleReference or BoundParameterReference && results.Contains(module, reference),
            BoundPath path => path.Parts.Length > 0
                && (names.Contains(path.Parts[0]) || fields.Protects(module, path) || results.Contains(module, path)),
            BoundMemberAccess member => fields.Protects(module, member.Object.Type, member.Member),
            BoundCall call => results.Contains(CalledFunction(call, module)),
            _ => false,
        };

    public static HashSet<SyntaxNode>? AddShownRedactions(
        BoundVerifyRow row, HashSet<SyntaxNode>? existing, IReadOnlyCollection<int>? inputs, bool result)
    {
        if ((inputs is null || inputs.Count == 0) && !result)
            return existing;
        var combined = existing is null
            ? new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance)
            : new HashSet<SyntaxNode>(existing, RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        if (inputs is not null)
        {
            for (var i = 0; i < row.Inputs.Length; i++)
            {
                if (!inputs.Contains(i)) continue;
                var value = HirBinder.Unwrap(row.Inputs[i].Value);
                combined.Add(value is BoundFieldInit named ? named.Value.Syntax : value.Syntax);
            }
        }
        if (result)
        {
            var expected = row.Expectation;
            if (expected.Equality is { } value)
                combined.Add(value.Syntax);
            if (expected.Law is { } law)
                combined.Add(law.Syntax);
            if (expected.PatternItems is { } items)
            {
                foreach (var item in items)
                {
                    if (item.Field is { } field)
                    {
                        combined.Add(field.Value.Syntax);
                    }
                    else if (item.Predicate is { } predicate)
                    {
                        combined.Add(predicate.Syntax);
                        if (!item.Synthesized && !ReferenceEquals(item.Syntax, Synthesis.NoSyntax))
                            combined.Add(item.Syntax);
                    }
                }
            }
        }
        return combined;
    }
}
