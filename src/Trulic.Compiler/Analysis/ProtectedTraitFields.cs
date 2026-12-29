using System.Collections.Immutable;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

/// <summary>The trait fields that can give a protected value: a tag protects the field of the trait, or a field that a
/// shape or an entity gives for it.</summary>
internal sealed class ProtectedTraitFields
{
    private readonly HashSet<(string Module, string Trait, string Field)> _fields = [];

    private readonly IReadOnlyCollection<string> _protectedTags;

    public ProtectedTraitFields(IEnumerable<BoundModule> modules, IReadOnlyCollection<string> protectedTags)
    {
        _protectedTags = protectedTags;
        foreach (var module in modules)
        {
            foreach (var trait in module.DeclarationsOf<BoundTraitDecl>())
                foreach (var field in trait.Fields.Where(IsProtected))
                    _fields.Add((module.Name, trait.Name, field.Name));
            foreach (var record in module.DeclarationsOf<BoundRecordDecl>())
                foreach (var (declaring, trait) in record.TraitsIn(module))
                    foreach (var field in trait.Fields.Where(field => Crosses(module, record, record.SourceOf(trait, field.Name))))
                        _fields.Add((declaring.Name, trait.Name, field.Name));
        }
    }

    public bool Contains(string module, string trait, string field) => _fields.Contains((module, trait, field));

    /// <summary>The fields of <paramref name="trait"/> that can give a protected value.</summary>
    public IEnumerable<string> Of(string module, BoundTraitDecl trait) =>
        trait.Fields.Select(field => field.Name).Where(name => Contains(module, trait.Name, name));

    private bool IsProtected(BoundField field) => field.Tags.Any(tag => _protectedTags.Contains(tag.Name));

    private bool Crosses(BoundModule module, BoundRecordDecl record, ImmutableArray<string> source)
    {
        if (Read(module, record, source[0]) is not { } first)
            return false;
        if (IsProtected(first))
            return true;
        var held = first.Type.Type;
        foreach (var step in source.Skip(1))
        {
            if (held is null || module.Analysis.ResolvedDeclarationOf(held) is not { } declared)
                return false;
            var declaring = module.Declaring(declared.Module);
            if (Read(declaring, declaring.Declaration<BoundRecordDecl>(declared.Name), step) is { } field && IsProtected(field))
                return true;
            held = module.Analysis.MemberTypeOf(module.Analysis.ResolveBaseType(held)?.Base ?? held, step);
        }
        return false;
    }

    private static BoundField? Read(BoundModule declaring, BoundRecordDecl? record, string name) =>
        record?.ProtectedFields(declaring).FirstOrDefault(field => field.Name == name);
}
