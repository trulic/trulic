using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

internal sealed class DocTaggedFields
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    // A printed value names the fields of its own type, never a field of a trait.
    private readonly HashSet<string> _printed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _positions = new(StringComparer.Ordinal);

    private readonly HashSet<SyntaxNode> _hiddenValues = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    private readonly Dictionary<SyntaxNode, HashSet<SyntaxNode>> _rowResults = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    private readonly IReadOnlyCollection<string> _redacting;

    private readonly TraitProtection _traits;

    private DocTaggedFields(IReadOnlyCollection<string> redacting, TraitProtection traits) => (_redacting, _traits) = (redacting, traits);

    /// <summary>Whether a tag redacts the field <paramref name="name"/> of <paramref name="owner"/>. An owner that this
    /// cannot resolve protects each field that shares its name with a redacted one.</summary>
    public bool Protects(BoundModule module, BoundType? owner, string name)
    {
        if (!_names.Contains(name)) return false;
        if (owner?.Identity is BoundTypeIdentity.Case { CaseName: var caseName } && module.Analysis.UnionOfCase(owner) is { } union)
            return PayloadOf(module, union, caseName)?.FirstOrDefault(field => field.Name == name) is not { } held || IsRedacted(held);
        owner = owner is null ? null : module.Analysis.ResolveBaseType(owner)?.Base ?? owner;
        return (owner is null ? null : module.Analysis.ResolvedDeclarationOf(owner)) switch
        {
            { Declaration: RecordDeclarationSyntax record } declared => Protects(module.Declaring(declared.Module), record, name),
            { Declaration: TraitDeclarationSyntax } trait => _traits.Protects(trait.ModuleName, trait.Name, name),
            _ => true,
        };
    }

    private bool Protects(BoundModule declaring, RecordDeclarationSyntax record, string name) =>
        declaring.Declaration<BoundRecordDecl>(record.Name ?? "") is not { } declared
        || _traits.FieldsOf(declaring, declared).FirstOrDefault(field => field.Name == name) is not { } held
        || DocRedaction.ShouldRedact(held.Tags, _redacting);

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

    /// <summary>Whether a tag redacts <paramref name="field"/>, a field that a declaration reads of itself.</summary>
    public bool Protects(BoundModule module, BoundFieldReference field)
    {
        if (!_names.Contains(field.Name)) return false;
        if (field.SelfObject?.Type is { } self) return Protects(module, self, field.Name);
        for (var at = field.Synthesized ? null : field.Syntax; at is not null; at = at.Parent)
            switch (SyntaxView.Of(at))
            {
                case FieldExpectationSyntax:
                    return !module.Facts.TryGetFieldOwner(at, out var expected) || Protects(module, expected, field.Name);
                case RecordDeclarationSyntax record:
                    return Protects(module, record, field.Name);
            }
        return true;
    }

    /// <summary>Whether a tag redacts a field that <paramref name="path"/> crosses from <paramref name="owner"/>: a write
    /// through a redacted field, such as <c>Card.Number</c>, gives a part of its value.</summary>
    private bool ProtectsAlong(BoundModule module, BoundType? owner, IReadOnlyList<(string Field, bool Item)> path)
    {
        if (!path.Any(step => _names.Contains(step.Field))) return false;
        foreach (var (field, item) in path)
        {
            if (Protects(module, owner, field)) return true;
            var held = owner is null ? null
                : module.Analysis.MemberTypeOf(module.Analysis.ResolveBaseType(owner)?.Base ?? owner, field);
            owner = item && held is not null ? LandingSites.ElementOf(held, module.Analysis) : held;
        }
        return false;
    }

    /// <summary>Whether a page hides the value that <paramref name="field"/> writes to a field of
    /// <paramref name="owner"/>.</summary>
    public bool ProtectsWrite(BoundModule module, BoundFieldInit field, BoundType? owner = null) =>
        ProtectsAlong(module, owner ?? OwnerOf(module, field), Steps(field.Path));

    private static (string Field, bool Item)[] Steps(ImmutableArray<string> path) => [.. path.Select(name => (name, false))];

    private static BoundType? OwnerOf(BoundModule module, BoundNode assignment) =>
        !assignment.Synthesized && module.Facts.TryGetFieldOwner(assignment.Syntax, out var owner) ? owner : null;

    private static IReadOnlyList<VariantField>? PayloadOf(BoundModule module, BoundType union, string caseName) =>
        module.Analysis.VariantDomainOf(union, module.Analysis.VariantInjectionScope())?.PayloadOf(caseName);

    private bool IsRedacted(VariantField field) => field.Tags.Any(tag => tag.Name is null || _redacting.Contains(TagBindings.Site(tag.Node, tag.Name)));

    /// <summary>The positions that a page hides in the payload of the case <paramref name="variant"/>. A case that did not
    /// bind takes the positions of each case with its name.</summary>
    private HashSet<int>? PositionsOf(BoundModule module, BoundSymbol? symbol, string variant)
    {
        if (!_positions.TryGetValue(variant, out var named) || symbol is not BoundVariantSymbol bound
            || PayloadOf(module, bound.Owner, bound.Name) is not { } payload)
            return named;
        return [.. named.Where(i => i >= payload.Count || IsRedacted(payload[i]))];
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
    public static DocTaggedFields Of(IReadOnlyList<BoundModule> modules, IReadOnlyCollection<string> redacting) =>
        new DocTaggedFields(redacting, new TraitProtection(modules, redacting)).Collect(modules, includePublic: false);

    internal string[] AllPrintedPatterns(IReadOnlyList<BoundModule> modules) =>
        new DocTaggedFields(_redacting, _traits).Collect(modules, includePublic: true).PrintedPatterns;

    private DocTaggedFields Collect(IReadOnlyList<BoundModule> modules, bool includePublic)
    {
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                switch (declaration)
                {
                    case BoundRecordDecl record:
                        Add(null, _traits.FieldsOf(module, record), includePublic);
                        break;
                    case BoundUnionDecl union:
                        foreach (var variant in union.Variants)
                            Add(variant.Name, variant.Fields, includePublic);
                        break;
                    case BoundErrorDecl error:
                        foreach (var variant in error.Variants)
                            Add(variant.Name, variant.Fields, includePublic);
                        break;
                    case BoundTraitDecl trait:
                        _names.UnionWith(_traits.FieldsOf(module.Name, trait));
                        break;
                    case BoundTagDecl tag:
                        Add(null, tag.Fields, includePublic);
                        break;
                }
            }
        return this;
    }

    private void Add(string? variant, IReadOnlyList<BoundField> fields, bool includePublic)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (!includePublic && !DocRedaction.ShouldRedact(fields[i].Tags, _redacting)) continue;
            _names.Add(fields[i].Name);
            _printed.Add(fields[i].Name);
            if (variant is null) continue;
            if (!_positions.TryGetValue(variant, out var at)) _positions[variant] = at = [];
            at.Add(i);
        }
    }

    public bool Contains(string name) => _names.Contains(name);

    /// <summary>Whether a printed value can show a redacted field <paramref name="name"/>.</summary>
    public bool Prints(string name) => _printed.Contains(name);

    /// <summary>Whether a page hides the value that <paramref name="field"/> of <paramref name="pattern"/> reads.</summary>
    public bool ProtectsRead(BoundModule module, BoundRecordPattern pattern, BoundRecordPatternField field) =>
        ProtectsAlong(module, OwnerOf(pattern), Steps(field.Path));

    private static BoundType? OwnerOf(BoundRecordPattern pattern) => pattern.Head?.Type ?? pattern.Type ?? pattern.Slot;

    public HashSet<int>? PositionsOf(string variant) => _positions.TryGetValue(variant, out var at) ? at : null;

    private string[]? _patterns;

    internal string[] PrintedPatterns => _patterns ??= [.. Patterns()];

    private IEnumerable<string> Patterns()
    {
        foreach (var name in _printed)
        {
            yield return "{ " + name + " = ";
            yield return ", " + name + " = ";
            yield return "{ " + name + ": ";
            yield return ", " + name + ": ";
        }
        foreach (var variant in _positions.Keys)
        {
            yield return variant + "(";
            yield return variant + " {";
        }
    }

    public bool Renders(string rendered)
    {
        foreach (var pattern in PrintedPatterns)
            if (rendered.Contains(pattern, StringComparison.Ordinal))
                return true;
        return false;
    }

    public bool IsEmpty => _names.Count == 0 && _hiddenValues.Count == 0 && _rowResults.Count == 0;

    public HashSet<SyntaxNode>? CollectRedacted(
        BoundModule module, BoundVerifyRow row, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        var redacted = CollectRedacted(module, (BoundNode)row, protectedArguments);
        if (_rowResults.TryGetValue(row.Syntax, out var results))
            (redacted ??= new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance)).UnionWith(results);
        return redacted;
    }

    public HashSet<SyntaxNode>? CollectRedacted(
        BoundModule module, BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null)
    {
        if (IsEmpty && protectedArguments is null) return null;
        var collector = new Collector(this, module, protectedArguments);
        collector.Visit(node);
        return collector.Redacted;
    }

    public bool Redacts(BoundModule module, BoundNode node, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null) =>
        CollectRedacted(module, node, protectedArguments) is { Count: > 0 };

    private sealed class Collector(DocTaggedFields fields, BoundModule module, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments)
    {
        public HashSet<SyntaxNode>? Redacted { get; private set; }

        private void Hide(BoundNode node)
        {
            // A dotted pattern such as `Card.Pin: 1` writes only the leaf of the record patterns that it stands for.
            if (node is BoundRecordPattern { Synthesized: true } dotted)
                foreach (var field in dotted.Fields)
                    Hide(field.Pattern);
            else
                Hide(node.Syntax);
        }

        private void Hide(SyntaxNode node) => (Redacted ??= new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance)).Add(node);

        private void HideOrVisit(bool hide, BoundNode node)
        {
            if (hide) Hide(node);
            else Visit(node);
        }

        /// <summary>Hides the protected values below <paramref name="node"/>. <paramref name="owner"/> is the value whose
        /// field an assignment or a field pattern names, when its parent knows it.</summary>
        public void Visit(BoundNode node, BoundType? owner = null)
        {
            if (node is BoundExpr && fields._hiddenValues.Contains(node.Syntax))
            {
                Hide(node);
                return;
            }
            switch (node)
            {
                case BoundRecord record:
                    VisitChildren(record, !record.Fields.Any(field => field.Path.Any(fields._names.Contains)) ? null
                        : FieldNameAnalyzer.PayloadCaseOf(record, module.Analysis) ?? record.Type);
                    return;
                case BoundWith with:
                    VisitChildren(with, HirBinder.Unwrap(with.Base).Type ?? with.Type);
                    return;
                case BoundRecordPattern pattern:
                    VisitChildren(pattern, OwnerOf(pattern));
                    return;
                case BoundFieldInit field:
                    if (field.Key is not null)
                        Visit(field.Key);
                    HideOrVisit(!field.IsMapEntry && fields.ProtectsWrite(module, field, owner), field.Value);
                    return;
                case BoundIndexedFieldUpdate update:
                    foreach (var segment in update.Segments)
                        Visit(segment);
                    HideOrVisit(fields.ProtectsAlong(module, owner ?? OwnerOf(module, update),
                        [.. update.Segments.Select(segment => (segment.Field, segment.Index is not null))]), update.Value);
                    return;
                case BoundRecordPatternField field:
                    HideOrVisit(fields.ProtectsAlong(module, owner, Steps(field.Path)), field.Pattern);
                    return;
                // A predicate item compares a protected field with the value it states, as a check condition does.
                case BoundExpectationItem { Field: null, Predicate: { } predicate } item when ReadsTaggedField(item, predicate):
                    Hide(predicate);
                    return;
                case BoundVariantPattern variant:
                    var positions = fields.PositionsOf(module, variant.Symbol, variant.Variant);
                    for (var i = 0; i < variant.Payload.Length; i++)
                        HideOrVisit(positions?.Contains(i) == true, variant.Payload[i]);
                    return;
                case BoundCall call:
                    VisitCall(call);
                    return;
                default:
                    VisitChildren(node, null);
                    return;
            }
        }

        private void VisitChildren(BoundNode node, BoundType? owner)
        {
            foreach (var child in HirWalk.Children(node))
                Visit(child, owner);
        }

        private void VisitCall(BoundCall call)
        {
            var hidden = Hidden(call);
            if (hidden?.Contains(DocRowDisclosure.Receiver) == true && call.Callee.WrittenMemberAccess is { Object: var receiver })
                Hide(receiver.Syntax);
            else
                Visit(call.Callee);
            for (var i = 0; i < call.Arguments.Length; i++)
            {
                var argument = call.Arguments[i];
                if (hidden?.Contains(i) != true)
                    Visit(argument);
                else if (HirBinder.Unwrap(argument) is BoundFieldInit named)
                {
                    if (named.Key is not null)
                        Visit(named.Key);
                    Hide(named.Value);
                }
                else
                    Hide(argument);
            }
        }

        private HashSet<int>? Hidden(BoundCall call)
        {
            HashSet<int>? hidden = null;
            if (VariantOf(call) is { } variant && fields.PositionsOf(module, call.Target, variant) is { } at)
                for (var i = 0; i < call.Arguments.Length; i++)
                    if (HirBinder.Unwrap(call.Arguments[i]) is not BoundFieldInit && at.Contains(i))
                        (hidden ??= []).Add(i);
            if (protectedArguments?.Invoke(call) is { } slots)
                (hidden ??= []).UnionWith(slots);
            return hidden;
        }

        private bool ReadsTaggedField(BoundExpectationItem item, BoundExpr predicate)
        {
            var subject = OwnerOf(module, item);
            return HirWalk.DescendantsAndSelf(predicate).Any(node => node switch
            {
                // The binder reads the path that the item names from the value the row expects.
                BoundFieldReference { Synthesized: true } field => fields.Protects(module, subject, field.Name),
                BoundPath { Synthesized: true } path => fields.ProtectsAlong(module, subject, Steps(path.Parts)),
                BoundFieldReference field => fields.Protects(module, field),
                BoundPath path => path.Parts.Any(fields._names.Contains),
                _ => false,
            });
        }
    }

    /// <summary><paramref name="value"/> as the formatter spells it with each value a page hides and each of
    /// <paramref name="beside"/> replaced, or null when the page hides the whole value.</summary>
    public string? Disclosed(
        BoundModule module, BoundExpr value, Func<BoundCall, IReadOnlyCollection<int>?>? protectedArguments = null,
        IEnumerable<BoundExpr>? beside = null)
    {
        var redacted = CollectRedacted(module, value, protectedArguments);
        foreach (var part in beside ?? [])
            (redacted ??= new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance)).Add(part.Syntax);
        return redacted is not null && (redacted.Contains(value.Syntax) || redacted.Contains(HirBinder.Unwrap(value).Syntax))
            ? null
            : DocBoundSpelling.Format(value, redacted);
    }

    /// <summary><paramref name="tag"/> as the formatter spells it, with each argument a page hides replaced.</summary>
    public string Spelled(BoundModule module, BoundTag tag, Func<BoundCall, IReadOnlyCollection<int>?> protectedArguments) =>
        DocBoundSpelling.FormatTag(tag, CollectRedacted(module, tag, protectedArguments));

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
