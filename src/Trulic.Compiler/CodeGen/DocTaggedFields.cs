using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The fields that carry a redacting tag across the visible modules (ADR-0017,
/// review N20): a value written at such a field in a verify row's literal
/// never reaches a doc page. A row's input or expected value is redacted
/// field by field, by the field's name: <c>User { Pin: 987654, N: 20 }</c>
/// reads <c>User { Pin: [redacted], N: 20 }</c> when <c>Pin</c> carries
/// <c>@Secret</c>, and a variant built by position (<c>Card(4111)</c>) reads
/// <c>Card([redacted])</c> at its tagged field. A name is read whatever type
/// declares it, which can only redact more.
/// <para>A page writes rows from several sections, so the emitters set the
/// fields for the module they render (<see cref="Use"/>) rather than thread
/// them through every section; outside such a scope nothing is redacted by
/// field.</para>
/// </summary>
internal sealed class DocTaggedFields
{
    [ThreadStatic] private static DocTaggedFields? _current;

    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _positions = new(StringComparer.Ordinal);

    private DocTaggedFields() { }

    /// <summary>The fields of <paramref name="modules"/> that carry one of
    /// <paramref name="redacting"/>.</summary>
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

    /// <summary>Whether a field named <paramref name="name"/> carries a
    /// redacting tag on some type.</summary>
    public bool Contains(string name) => _names.Contains(name);

    /// <summary>The positions of <paramref name="variant"/>'s fields that
    /// carry a redacting tag, or null when none does.</summary>
    public HashSet<int>? PositionsOf(string variant) => _positions.TryGetValue(variant, out var at) ? at : null;

    /// <summary>Whether <paramref name="rendered"/>, a value as a run renders
    /// it, may show a tagged field: a shape's member as <c>Name = value</c>
    /// (<c>User { Pin = 987654, N = 20 }</c>), a variant's field by name as
    /// <c>Name: value</c> (<c>Both { Pin: 987654, N: 2 }</c>), or any variant
    /// with a tagged field written by position or by name (<c>Card(987654)</c>,
    /// <c>Credential.Card(…)</c>, §3.1.2). A string can hold any text, so a
    /// reader redacts such a rendering whole rather than look for where the
    /// field ends; a rendering that only looks like one is redacted too.</summary>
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

    /// <summary>Whether no field carries a redacting tag.</summary>
    public bool IsEmpty => _names.Count == 0;

    /// <summary>The fields the current emitter scope redacts, or null outside
    /// one.</summary>
    public static DocTaggedFields? Current => _current;

    /// <summary>Sets <paramref name="fields"/> for the emission the returned
    /// scope covers.</summary>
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

    /// <summary><paramref name="assertion"/> with every value written at a
    /// tagged field read as <see cref="DocRedaction.Placeholder"/>, and each
    /// argument <paramref name="protectedArguments"/> names
    /// (<see cref="Redact(AstNode, Func{CallExpr, IReadOnlyCollection{int}?}?)"/>).</summary>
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

    /// <summary><paramref name="node"/> with every value written at a tagged
    /// field read as <see cref="DocRedaction.Placeholder"/>, and, when
    /// <paramref name="protectedArguments"/> answers for a call, each argument
    /// it names, and the receiver for <see cref="DocRowDisclosure.Receiver"/>:
    /// those bound to a parameter that carries a redacting tag
    /// (<see cref="DocRowDisclosure.ProtectedArguments"/>, #1384).</summary>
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

    /// <summary><paramref name="tag"/> with every argument written at a
    /// tagged field of the tag read as <see cref="DocRedaction.Placeholder"/>.</summary>
    public TagApplication Redact(TagApplication tag) =>
        IsEmpty ? tag : tag with { Args = [.. tag.Args.Select(RedactField)] };

    private FieldAssignment RedactField(FieldAssignment field) => (FieldAssignment)Redact(field);

    /// <summary>The arguments of <paramref name="call"/> the docs hide: those
    /// at a tagged field of the variant it builds, written by position, and
    /// those <paramref name="protectedArguments"/> names.</summary>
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
