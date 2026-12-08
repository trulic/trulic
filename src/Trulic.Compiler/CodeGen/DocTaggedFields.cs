using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Compiler.CodeGen;

internal sealed class DocTaggedFields
{
    [ThreadStatic] private static DocTaggedFields? _current;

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

    public static DocTaggedFields? Current => _current;

    public static IDisposable Use(DocTaggedFields fields)
    {
        var previous = _current;
        _current = fields;
        return new Scope(previous);
    }

    private sealed class Scope(DocTaggedFields? previous) : IDisposable
    {
        public void Dispose() => _current = previous;
    }

    public VerifyAssertion Redact(VerifyAssertion assertion, Func<CallExpr, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return assertion;
        var expected = assertion.Expected;
        return assertion with
        {
            Inputs = [.. assertion.Inputs.Select(input => Redact(input, protectedArguments))],
            Expected = expected with
            {
                EqualityValue = expected.EqualityValue is { } equal ? Redact(equal, protectedArguments) : null,
                RejectsValue = expected.RejectsValue is { } rejects ? Redact(rejects, protectedArguments) : null,
                EmitsValues = expected.EmitsValues is { } emits ? [.. emits.Select(value => Redact(value, protectedArguments))] : null,
                TaggedWith = expected.TaggedWith is { } tags ? [.. tags.Select(Redact)] : null,
                PatternItems = expected.PatternItems is { } items
                    ? [.. items.Select(item => item.Field is { } field ? item with { Field = (FieldAssignment)Redact(field, protectedArguments) }
                        : item.Predicate is { } predicate ? item with { Predicate = Redact(predicate, protectedArguments) } : item)]
                    : null,
            },
        };
    }

    public AstNode Redact(AstNode node, Func<CallExpr, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return node;
        node = node switch
        {
            FieldAssignment field when !field.IsMapEntry && field.Path.Count > 0 && _names.Contains(field.Path[^1]) =>
                field with { Value = Placeholder(field.Value) },
            CallExpr call when Hidden(call, protectedArguments) is { Count: > 0 } at =>
                call with
                {
                    Target = at.Contains(DocRowDisclosure.Receiver) && call.Target is MemberAccessExpr receiver
                        ? receiver with { Object = Placeholder(receiver.Object) }
                        : call.Target,
                    Arguments = [.. call.Arguments.Select((argument, i) => !at.Contains(i) ? argument
                        : argument is FieldAssignment named ? named with { Value = Placeholder(named.Value) } : Placeholder(argument))],
                },
            _ => node,
        };
        foreach (var child in AstWalk.Children(node).ToArray())
        {
            var redacted = Redact(child, protectedArguments);
            if (ReferenceEquals(child, redacted)) continue;
            var updated = MutationRewriter.Replace(node, child, redacted);
            // An unsupported replacement edge must redact the composite it cannot safely rebuild.
            if (ReferenceEquals(updated, node))
                return node is FieldAssignment field
                    ? field with { Key = field.Key is null ? null : Placeholder(field.Key), Value = Placeholder(field.Value) }
                    : Placeholder(node);
            // A changed semantic field cannot retain its parse-time spelling snapshot.
            node = updated is ConstructExpr { WrittenAssignments: not null } construct
                ? construct with { WrittenAssignments = null }
                : updated;
        }
        return node;
    }

    public TagApplication Redact(TagApplication tag) =>
        IsEmpty ? tag : tag with { Args = [.. tag.Args.Select(RedactField)] };

    private FieldAssignment RedactField(FieldAssignment field) => (FieldAssignment)Redact(field);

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

    private static IdentifierExpr Placeholder(AstNode at) => new(DocRedaction.Placeholder, at.Location);

    private static string? VariantOf(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q when q.Parts.Count > 0 => q.Parts[^1],
        MemberAccessExpr member => member.MemberName,
        _ => null,
    };
}
