using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

internal sealed class DocTaggedFields
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _positions = new(StringComparer.Ordinal);

    private DocTaggedFields() { }

    public static DocTaggedFields Of(IReadOnlyList<ModuleDecl> modules, IReadOnlyCollection<string> redacting)
    {
        var fields = new DocTaggedFields();
        foreach (var module in modules)
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case ShapeDecl shape:
                        fields.Add(null, shape.Fields, redacting);
                        break;
                    case EntityDecl entity:
                        fields.Add(null, entity.Fields, redacting);
                        break;
                    case UnionDecl union:
                        foreach (var variant in union.Variants)
                            fields.Add(variant.Name, variant.Fields, redacting);
                        break;
                    case ErrorDecl error:
                        foreach (var variant in error.Variants)
                            fields.Add(variant.Name, variant.Fields, redacting);
                        break;
                    case TraitDecl trait:
                        fields.Add(null, trait.Fields, redacting);
                        break;
                    case TagDecl tag:
                        fields.Add(null, tag.Fields, redacting);
                        break;
                }
            }
        return fields;
    }

    /// <summary>The fields of <paramref name="modules"/> whose tags redact them: by name, and for a case of a union or
    /// an error, by position.</summary>
    public static DocTaggedFields Of(IEnumerable<BoundModule> modules, IReadOnlyCollection<string> redacting)
    {
        var fields = new DocTaggedFields();
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                switch (declaration)
                {
                    case BoundRecordDecl record:
                        fields.Add(null, record.Fields, redacting);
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

    private void Add(string? variant, IReadOnlyList<FieldDecl> fields, IReadOnlyCollection<string> redacting)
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

    public bool IsEmpty => _names.Count == 0;

    public HashSet<AstNode>? CollectRedacted(BoundVerifyRow row, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return null;
        HashSet<AstNode>? redacted = null;
        Collect(row, protectedArguments, ref redacted);
        return redacted;
    }

    public HashSet<AstNode>? CollectRedacted(BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return null;
        HashSet<AstNode>? redacted = null;
        Collect(node, protectedArguments, ref redacted);
        return redacted;
    }

    public bool Redacts(BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null) =>
        CollectRedacted(node, protectedArguments) is { Count: > 0 };

    public HashSet<AstNode>? CollectRedacted(VerifyAssertion assertion, Func<CallExpr, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return null;
        HashSet<AstNode>? redacted = null;
        foreach (var input in assertion.Inputs)
            Collect(input, protectedArguments, ref redacted);
        var expected = assertion.Expected;
        if (expected.EqualityValue is { } equal)
            Collect(equal, protectedArguments, ref redacted);
        if (expected.RejectsValue is { } rejects)
            Collect(rejects, protectedArguments, ref redacted);
        if (expected.EmitsValues is { } emits)
            foreach (var value in emits)
                Collect(value, protectedArguments, ref redacted);
        if (expected.TaggedWith is { } tags)
            foreach (var tag in tags)
                Collect(tag, ref redacted);
        if (expected.PatternItems is { } items)
            foreach (var item in items)
            {
                if (item.Field is { } field)
                    Collect(field, protectedArguments, ref redacted);
                else if (item.Predicate is { } predicate)
                    Collect(predicate, protectedArguments, ref redacted);
            }
        return redacted;
    }

    public HashSet<AstNode>? CollectRedacted(AstNode node, Func<CallExpr, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return null;
        HashSet<AstNode>? redacted = null;
        Collect(node, protectedArguments, ref redacted);
        return redacted;
    }

    public bool Redacts(AstNode node, Func<CallExpr, IReadOnlyCollection<int>?>? protectedArguments = null) =>
        CollectRedacted(node, protectedArguments) is { Count: > 0 };

    private void Collect(TagApplication tag, ref HashSet<AstNode>? redacted)
    {
        if (IsEmpty) return;
        foreach (var arg in tag.Args)
            Collect(arg, protectedArguments: null, ref redacted);
    }

    private void Collect(AstNode node, Func<CallExpr, IReadOnlyCollection<int>?>? protectedArguments, ref HashSet<AstNode>? redacted)
    {
        switch (node)
        {
            case FieldAssignment field:
                if (field.Key is not null)
                    Collect(field.Key, protectedArguments, ref redacted);
                if (!field.IsMapEntry && field.Path.Count > 0 && _names.Contains(field.Path[^1]))
                    AddRedacted(ref redacted, field.Value);
                else
                    Collect(field.Value, protectedArguments, ref redacted);
                return;
            case CallExpr call:
            {
                var at = Hidden(call, protectedArguments);
                if (at is { Count: > 0 } && at.Contains(DocRowDisclosure.Receiver) && call.Target is MemberAccessExpr receiver)
                    AddRedacted(ref redacted, receiver.Object);
                else
                    Collect(call.Target, protectedArguments, ref redacted);
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var argument = call.Arguments[i];
                    if (at is { Count: > 0 } && at.Contains(i))
                    {
                        if (argument is FieldAssignment named)
                        {
                            if (named.Key is not null)
                                Collect(named.Key, protectedArguments, ref redacted);
                            AddRedacted(ref redacted, named.Value);
                        }
                        else
                        {
                            AddRedacted(ref redacted, argument);
                        }
                    }
                    else
                    {
                        Collect(argument, protectedArguments, ref redacted);
                    }
                }
                return;
            }
            case ConstructExpr ctor:
                foreach (var assignment in ctor.WrittenAssignments ?? ctor.Assignments)
                    Collect(assignment, protectedArguments, ref redacted);
                return;
            default:
                foreach (var child in AstWalk.Children(node))
                    Collect(child, protectedArguments, ref redacted);
                return;
        }
    }

    private void Collect(BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments, ref HashSet<AstNode>? redacted)
    {
        switch (node)
        {
            case BoundTag tag:
                if (IsEmpty) return;
                foreach (var arg in tag.Arguments)
                    Collect(arg, protectedArguments: null, ref redacted);
                return;
            case BoundFieldInit field:
                if (field.Key is not null)
                    Collect(field.Key, protectedArguments, ref redacted);
                if (!field.IsMapEntry && field.Path.Length > 0 && _names.Contains(field.Path[field.Path.Length - 1]))
                    AddRedacted(ref redacted, field.Value.Syntax);
                else
                    Collect(field.Value, protectedArguments, ref redacted);
                return;
            case BoundRecordPattern record when record.Syntax is ConstructExpr { WrittenAssignments: { } written }:
                foreach (var assignment in written)
                    Collect(assignment, protectedArguments: null, ref redacted);
                return;
            case BoundRecordPatternField field:
                if (field.Path.Length > 0 && _names.Contains(field.Path[field.Path.Length - 1]))
                    AddRedacted(ref redacted, field.Pattern.Syntax);
                else
                    Collect(field.Pattern, protectedArguments, ref redacted);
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

    private static void AddRedacted(ref HashSet<AstNode>? redacted, AstNode node) =>
        (redacted ??= new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance)).Add(node);

    /// <summary><paramref name="value"/> as the formatter spells it with each value a page hides replaced, or null when
    /// the page hides the whole value.</summary>
    public string? Disclosed(BoundExpr value, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        var redacted = CollectRedacted((BoundNode)value, protectedArguments);
        return redacted is not null && redacted.Contains(value.Syntax)
            ? null
            : TrulicExpressionFormatter.Format(value.Syntax, redacted);
    }

    /// <summary><paramref name="tag"/> as the formatter spells it, with each argument a page hides replaced.</summary>
    public string Spelled(BoundTag tag)
    {
        var redacted = CollectRedacted((BoundNode)tag);
        return TrulicExpressionFormatter.FormatTag(tag.Written, redacted);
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

    private HashSet<int>? Hidden(CallExpr call, Func<CallExpr, IReadOnlyCollection<int>?>? protectedArguments)
    {
        HashSet<int>? hidden = null;
        if (VariantOf(call.Target) is { } variant && _positions.TryGetValue(variant, out var at))
            for (var i = 0; i < call.Arguments.Count; i++)
                if (call.Arguments[i] is not FieldAssignment && at.Contains(i))
                    (hidden ??= []).Add(i);
        if (protectedArguments?.Invoke(call) is { } slots)
            (hidden ??= []).UnionWith(slots);
        return hidden;
    }

    private static string? VariantOf(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q when q.Parts.Count > 0 => q.Parts[^1],
        MemberAccessExpr member => member.MemberName,
        _ => null,
    };
}
