using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

internal sealed class DocTaggedFields
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _positions = new(StringComparer.Ordinal);

    private readonly HashSet<SyntaxNode> _hiddenValues = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    private readonly Dictionary<SyntaxNode, HashSet<SyntaxNode>> _rowResults = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    private readonly IReadOnlyCollection<string> _redacting;

    private DocTaggedFields(IReadOnlyCollection<string> redacting) => _redacting = redacting;

    public bool Protects(BoundModule module, BoundType? owner, string name)
    {
        if (!_names.Contains(name)) return false;
        if (owner is null || module.Analysis.ResolvedDeclarationOf(owner)?.Declaration is not RecordDeclarationSyntax record)
            return true;
        var field = record.Fields.FirstOrDefault(f => f.Name == name);
        return field is null || field.Tags.Concat(record.Tags).Any(t => t.Name is null || _redacting.Contains(t.Name));
    }

    public bool Protects(BoundModule module, BoundPath path)
    {
        for (var i = 1; i < path.Parts.Length; i++)
        {
            if (!_names.Contains(path.Parts[i])) continue;
            var owner = i == path.Parts.Length - 1 ? (path.Symbol as BoundMemberSymbol)?.Owner : null;
            if (Protects(module, owner ?? module.PathPrefixTypeOf(path, i), path.Parts[i])) return true;
        }
        return false;
    }

    public void HideResult(BoundVerifyRow row, BoundExpr value)
    {
        if (!_rowResults.TryGetValue(row.Syntax, out var hidden))
            _rowResults[row.Syntax] = hidden = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        hidden.Add(value.Syntax);
    }

    public bool HasHiddenResult(BoundVerifyRow row) => _rowResults.ContainsKey(row.Syntax);

    public void HideValue(BoundExpr value) => _hiddenValues.Add(value.Syntax);

    /// <summary>The fields of <paramref name="modules"/> whose tags redact them: by name, and for a case of a union or
    /// an error, by position.</summary>
    public static DocTaggedFields Of(IEnumerable<BoundModule> modules, IReadOnlyCollection<string> redacting)
    {
        var fields = new DocTaggedFields(redacting);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                switch (declaration)
                {
                    case BoundRecordDecl record:
                        fields.Add(null, record.ProtectedFields(), redacting);
                        break;
                    case BoundUnionDecl union:
                        foreach (var variant in union.Variants)
                            fields.Add(variant.Name, variant.Fields, redacting);
                        break;
                    case BoundErrorDecl error:
                        foreach (var variant in error.Variants)
                            fields.Add(variant.Name, variant.Fields, redacting);
                        break;
                    case BoundTraitDecl trait:
                        fields.Add(null, trait.Fields, redacting);
                        break;
                    case BoundTagDecl tag:
                        fields.Add(null, tag.Fields, redacting);
                        break;
                }
            }
        return fields;
    }

    private void Add(string? variant, IReadOnlyList<BoundField> fields, IReadOnlyCollection<string> redacting)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (!DocRedaction.ShouldRedact(fields[i].Tags, redacting)) continue;
            _names.Add(fields[i].Name);
            if (variant is null) continue;
            if (!_positions.TryGetValue(variant, out var at)) _positions[variant] = at = [];
            at.Add(i);
        }
    }

    public bool Contains(string name) => _names.Contains(name);

    public HashSet<int>? PositionsOf(string variant) => _positions.TryGetValue(variant, out var at) ? at : null;

    public bool Renders(string rendered)
    {
        foreach (var name in _names)
            if (rendered.Contains("{ " + name + " = ", StringComparison.Ordinal)
                || rendered.Contains(", " + name + " = ", StringComparison.Ordinal)
                || rendered.Contains("{ " + name + ": ", StringComparison.Ordinal)
                || rendered.Contains(", " + name + ": ", StringComparison.Ordinal))
                return true;
        foreach (var variant in _positions.Keys)
            if (rendered.Contains(variant + "(", StringComparison.Ordinal)
                || rendered.Contains(variant + " {", StringComparison.Ordinal))
                return true;
        return false;
    }

    public bool IsEmpty => _names.Count == 0 && _hiddenValues.Count == 0 && _rowResults.Count == 0;

    public HashSet<SyntaxNode>? CollectRedacted(BoundVerifyRow row, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return null;
        HashSet<SyntaxNode>? redacted = null;
        Collect(row, protectedArguments, ref redacted);
        if (_rowResults.TryGetValue(row.Syntax, out var results))
            foreach (var result in results)
                AddRedacted(ref redacted, result);
        return redacted;
    }

    public HashSet<SyntaxNode>? CollectRedacted(BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return null;
        HashSet<SyntaxNode>? redacted = null;
        Collect(node, protectedArguments, ref redacted);
        return redacted;
    }

    public bool Redacts(BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null) =>
        CollectRedacted(node, protectedArguments) is { Count: > 0 };

    private void Collect(BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments, ref HashSet<SyntaxNode>? redacted)
    {
        if (node is BoundExpr && _hiddenValues.Contains(node.Syntax))
        {
            AddRedacted(ref redacted, node.Syntax);
            return;
        }
        switch (node)
        {
            case BoundFieldInit field:
                if (field.Key is not null)
                    Collect(field.Key, protectedArguments, ref redacted);
                // A path through a protected field, such as `Card.Number`, reads a part of its value.
                if (!field.IsMapEntry && field.Path.Any(_names.Contains))
                    AddRedacted(ref redacted, field.Value.Syntax);
                else
                    Collect(field.Value, protectedArguments, ref redacted);
                return;
            case BoundIndexedFieldUpdate update:
                foreach (var segment in update.Segments)
                    Collect(segment, protectedArguments, ref redacted);
                if (update.Segments.Any(segment => _names.Contains(segment.Field)))
                    AddRedacted(ref redacted, update.Value.Syntax);
                else
                    Collect(update.Value, protectedArguments, ref redacted);
                return;
            case BoundRecordPatternField field:
                if (field.Path.Any(_names.Contains))
                    AddRedacted(ref redacted, field.Pattern.Syntax);
                else
                    Collect(field.Pattern, protectedArguments, ref redacted);
                return;
            // A predicate item compares a protected field with the value it states, as a check condition does.
            case BoundExpectationItem { Field: null, Predicate: { } predicate } when ReadsTaggedField(predicate):
                AddRedacted(ref redacted, predicate.Syntax);
                return;
            case BoundVariantPattern variant:
            {
                var positions = _positions.TryGetValue(variant.Variant, out var at) ? at : null;
                for (var i = 0; i < variant.Payload.Length; i++)
                {
                    if (positions is not null && positions.Contains(i))
                        AddRedacted(ref redacted, variant.Payload[i].Syntax);
                    else
                        Collect(variant.Payload[i], protectedArguments, ref redacted);
                }
                return;
            }
            case BoundCall call:
            {
                var at = Hidden(call, protectedArguments);
                if (at is { Count: > 0 } && at.Contains(DocRowDisclosure.Receiver)
                    && call.Callee.WrittenMemberAccess is { Object: var receiverObject })
                    AddRedacted(ref redacted, receiverObject.Syntax);
                else
                    Collect(call.Callee, protectedArguments, ref redacted);
                for (var i = 0; i < call.Arguments.Length; i++)
                {
                    var argument = call.Arguments[i];
                    if (at is { Count: > 0 } && at.Contains(i))
                    {
                        if (HirBinder.Unwrap(argument) is BoundFieldInit named)
                        {
                            if (named.Key is not null)
                                Collect(named.Key, protectedArguments, ref redacted);
                            AddRedacted(ref redacted, named.Value.Syntax);
                        }
                        else
                        {
                            AddRedacted(ref redacted, argument.Syntax);
                        }
                    }
                    else
                    {
                        Collect(argument, protectedArguments, ref redacted);
                    }
                }
                return;
            }
            default:
                foreach (var child in HirWalk.Children(node))
                    Collect(child, protectedArguments, ref redacted);
                return;
        }
    }

    private bool ReadsTaggedField(BoundExpr predicate) =>
        HirWalk.DescendantsAndSelf(predicate).Any(node =>
            node is BoundFieldReference field && _names.Contains(field.Name)
            || node is BoundPath path && path.Parts.Any(_names.Contains));

    private static void AddRedacted(ref HashSet<SyntaxNode>? redacted, SyntaxNode node) =>
        (redacted ??= new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance)).Add(node);

    /// <summary><paramref name="value"/> as the formatter spells it with each value a page hides replaced, or null when
    /// the page hides the whole value.</summary>
    public string? Disclosed(
        BoundExpr value, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        var redacted = CollectRedacted((BoundNode)value, protectedArguments);
        return redacted is not null && (redacted.Contains(value.Syntax) || redacted.Contains(HirBinder.Unwrap(value).Syntax))
            ? null
            : DocBoundSpelling.Format(value, redacted);
    }

    /// <summary><paramref name="tag"/> as the formatter spells it, with each argument a page hides replaced.</summary>
    public string Spelled(BoundTag tag, Func<BoundCall, IReadOnlyCollection<int>?> protectedArguments)
    {
        var redacted = CollectRedacted(tag, protectedArguments);
        return DocBoundSpelling.FormatTag(tag, redacted);
    }

    private HashSet<int>? Hidden(BoundCall call, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments)
    {
        HashSet<int>? hidden = null;
        if (VariantOf(call) is { } variant && _positions.TryGetValue(variant, out var at))
            for (var i = 0; i < call.Arguments.Length; i++)
                if (HirBinder.Unwrap(call.Arguments[i]) is not BoundFieldInit && at.Contains(i))
                    (hidden ??= []).Add(i);
        if (protectedArguments?.Invoke(call) is { } slots)
            (hidden ??= []).UnionWith(slots);
        return hidden;
    }

    private static string? VariantOf(BoundCall call) => call.Target is BoundVariantSymbol variant
        ? variant.Name
        : HirBinder.Unwrap(call.Callee) switch
        {
            BoundReference reference => reference.Name,
            BoundPath { Parts.Length: > 0 } path => path.Parts[path.Parts.Length - 1],
            BoundMemberAccess member => member.Member,
            _ => null,
        };
}
