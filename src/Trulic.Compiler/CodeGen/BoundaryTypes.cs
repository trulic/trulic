using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

internal static class BoundaryTypes
{
    // TRULIC2177 rules out named private types in public signatures. Events, traits and
    // keyed delivery can still carry a private value through an interface or object.
    internal static HashSet<string>? PrivatePayloads(BoundModule module, HashSet<string> events)
    {
        Dictionary<string, BoundDecl>? types = null;
        foreach (var declaration in module.Declarations)
            if (declaration.Visibility == Visibility.Private
                && declaration is BoundTypeAliasDecl or BoundRecordDecl or BoundTraitDecl or BoundUnionDecl or BoundEnumDecl or BoundErrorDecl)
                (types ??= new(StringComparer.Ordinal))[declaration.Name] = declaration;
        if (types is null) return null;

        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<BoundDecl>();
        void Include(BoundDecl declaration)
        {
            if (declaration.Visibility == Visibility.Private && reached.Add(declaration.Name))
                pending.Enqueue(declaration);
        }
        void Visit(BoundType? type)
        {
            if (type is null) return;
            var local = type.Identity switch
            {
                BoundTypeIdentity.Declared d when d.ModuleName == module.Name => d.Name,
                BoundTypeIdentity.Case c when c.ModuleName == module.Name => c.UnionName,
                _ => null,
            };
            if (local is not null && types.TryGetValue(local, out var declaration))
                Include(declaration);
            foreach (var argument in type.TypeArguments)
                Visit(argument);
        }

        // A trait hides the concrete record, including arguments supplied in the caller's module.
        var applications = module.ReferencedTypes
            .Where(t => t.TypeArguments.Count > 0 && t.Identity is BoundTypeIdentity.Declared)
            .ToLookup(t => t.Identity);
        void IncludeImplementation(BoundRecordDecl record)
        {
            Include(record);
            if (!record.TypeParameters.IsEmpty)
                foreach (var type in applications[new BoundTypeIdentity.Declared(module.Name, record.Name)])
                    Visit(type);
        }
        foreach (var group in applications)
        {
            if (group.Key is not BoundTypeIdentity.Declared head || head.ModuleName == module.Name
                || module.Analysis.ModuleNamed(head.ModuleName) is not { } imported) continue;
            var owner = module.Declaring(imported);
            if (owner.Declaration<BoundRecordDecl>(head.Name) is { } record
                && record.TraitsIn(owner).Any(t => t.Trait.Visibility.EmitsPublic()))
                foreach (var type in group)
                    Visit(type);
        }

        var implementations = new List<(string Trait, BoundRecordDecl Record)>();
        foreach (var declaration in module.Declarations)
        {
            if (declaration is BoundUnionDecl union && events.Contains(TransitionOwnership.Key(module, union)))
                Include(union);
            if (declaration is BoundRecordDecl record)
                foreach (var (_, trait) in record.TraitsIn(module))
                    if (trait.Visibility.EmitsPublic())
                        IncludeImplementation(record);
                    else
                        implementations.Add((trait.Name, record));
            if (declaration is BoundEntityDecl { Transitions: { } block } entity)
                foreach (var group in block.Handles.Where(g => !g.Key.IsEmpty))
                {
                    Include(entity);
                    if (group.ErrorIn(module.Analysis) is { } error && error.DeclaringModule == module.Name
                        && module.Declaration<BoundErrorDecl>(error.Name) is { } rejection)
                        Include(rejection);
                }
        }
        if (IntentInferrer.HasAnyEmit(module.Analysis.Module))
            foreach (var emit in IntentInferrer.EmitStatementsOf(module.Analysis.Module))
                if (emit.Event is { } value)
                    Visit(module.Analysis.Facts.TypeOf(value.Node));
        while (pending.Count > 0)
        {
            var next = pending.Dequeue();
            if (next is BoundTraitDecl trait)
                foreach (var (name, record) in implementations)
                    if (name == trait.Name)
                        IncludeImplementation(record);
            foreach (var field in Inputs(module, next))
                Visit(field.Type);
        }
        return reached;
    }

    internal static IEnumerable<BoundTypeRef> Inputs(BoundModule module, BoundDecl declaration)
    {
        switch (declaration)
        {
            case BoundTypeAliasDecl alias:
                yield return alias.Base;
                break;
            case BoundTraitDecl trait:
                foreach (var field in trait.Fields)
                    yield return field.Type;
                break;
            case BoundRecordDecl record:
                foreach (var field in record.Fields)
                    yield return field.Type;
                break;
            case BoundUnionDecl union:
                foreach (var type in union.TypeCases)
                    yield return type;
                foreach (var variant in union.Variants)
                    foreach (var field in variant.Fields)
                        yield return field.Type;
                break;
            case BoundErrorDecl error:
                foreach (var variant in module.EffectiveVariantsOf(error))
                    foreach (var field in variant.Fields)
                        yield return field.Type;
                break;
        }
        if (TransitionOwnership.BlockOf(declaration) is { } block)
        {
            var parameters = block.Decorating ? block.Lent.SelectMany(lent => lent.BoundParameters)
                : block.Entries.SelectMany(entry => entry.Parameters);
            foreach (var parameter in parameters)
                yield return parameter.Type;
        }
    }
}
