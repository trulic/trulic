using System.Collections.Immutable;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

/// <summary>A trait field and the field that a shape or an entity gives for it hold one value, so a tag that protects one
/// of them protects both.</summary>
internal sealed class TraitProtection
{
    private readonly HashSet<(string Module, string Trait, string Field)> _traits = [];

    private readonly Dictionary<(string Module, string Record, string Field), ImmutableArray<BoundTag>> _given = [];

    private readonly IReadOnlyCollection<string> _protectedTags;

    public TraitProtection(IReadOnlyList<BoundModule> modules, IReadOnlyCollection<string> protectedTags)
    {
        _protectedTags = protectedTags;
        var sources = modules.SelectMany(module => module.DeclarationsOf<BoundRecordDecl>().SelectMany(record => record.TraitsIn(module)
            .SelectMany(listed => listed.Trait.Fields.Select(field =>
                (Trait: (listed.Module.Name, listed.Trait.Name, field.Name), field.Tags, Path: Along(module, record, record.SourceOf(listed.Trait, field.Name)).ToArray())))))
            .ToArray();
        foreach (var (_, tags, path) in sources)
            if (Protects(tags) && path.Length > 0 && path[path.Length - 1] is var (module, record, field))
                _given[(module.Name, record.Name, field)] = _given.TryGetValue((module.Name, record.Name, field), out var known) ? known.AddRange(tags) : tags;
        foreach (var (trait, tags, path) in sources)
            if (Protects(tags) || path.Any(step => FieldsOf(step.Module, step.Record).Any(field => field.Name == step.Field && Protects(field.Tags))))
                _traits.Add(trait);
        foreach (var module in modules)
            foreach (var trait in module.DeclarationsOf<BoundTraitDecl>())
                foreach (var field in trait.Fields.Where(field => Protects(field.Tags)))
                    _traits.Add((module.Name, trait.Name, field.Name));
    }

    public bool Protects(string module, string trait, string field) => _traits.Contains((module, trait, field));

    /// <summary>The names of the protected fields of <paramref name="trait"/>.</summary>
    public IEnumerable<string> FieldsOf(string module, BoundTraitDecl trait) =>
        trait.Fields.Select(field => field.Name).Where(name => Protects(module, trait.Name, name));

    /// <summary><see cref="BoundRecordDecl.ProtectedFields"/>, where a field also carries the tags of each trait field that
    /// it gives the value of.</summary>
    public ImmutableArray<BoundField> FieldsOf(BoundModule declaring, BoundRecordDecl record) =>
        [.. record.ProtectedFields().Select(field => _given.TryGetValue((declaring.Name, record.Name, field.Name), out var tags)
            ? field with { Tags = field.Tags.AddRange(tags) } : field)];

    private bool Protects(ImmutableArray<BoundTag> tags) => tags.Any(tag => _protectedTags.Contains(tag.Site));

    /// <summary>The fields that <paramref name="source"/> reads, each with the record that holds it.</summary>
    private static IEnumerable<(BoundModule Module, BoundRecordDecl Record, string Field)> Along(
        BoundModule module, BoundRecordDecl record, ImmutableArray<string> source)
    {
        BoundType? held = null;
        var (declaring, owner) = (module, record);
        foreach (var step in source)
        {
            if (held is not null)
            {
                if (module.Analysis.ResolvedDeclarationOf(held) is not { } found)
                    yield break;
                declaring = module.Declaring(found.Module);
                if (declaring.Declaration<BoundRecordDecl>(found.Name) is not { } holder)
                    yield break;
                owner = holder;
            }
            if (owner.Fields.FirstOrDefault(field => field.Name == step) is not { } read)
                yield break;
            yield return (declaring, owner, step);
            held = held is null ? read.Type.Type : module.Analysis.MemberTypeOf(module.Analysis.ResolveBaseType(held)?.Base ?? held, step);
            if (held is null)
                yield break;
        }
    }
}
