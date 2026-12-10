using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class TransitionRejections
{
    internal const string NotAllowed = "NotAllowed";

    internal static IReadOnlyList<VariantDomain> BlockErrors(
        TransitionsBlock block, ModuleAnalysis analysis, Binding.TypedModule? typed = null)
    {
        var errors = new List<VariantDomain>();
        void Add(VariantDomain? error)
        {
            if (error is not null && !errors.Any(known => known.SameAs(error)))
                errors.Add(error);
        }
        Add(LentError(block, analysis));
        foreach (var payload in RejectionPayloads(block))
            Add(ErrorOf(payload, analysis, typed));
        return errors;
    }

    internal static VariantDomain? LentError(TransitionsBlock block, ModuleAnalysis analysis) =>
        block.LentErrorUnion is not { Length: > 0 } name
            ? null
            : block.LentErrorModule is { } module && analysis.DomainsOfModule(module)?.DomainOf(name) is { } declared
                ? declared
                : RejectionForms.ErrorDomainFor(name, analysis.RejectionDomains);

    internal static VariantDomain? BlockError(TransitionsBlock block, ModuleAnalysis analysis) =>
        BlockErrors(block, analysis) is { Count: > 0 } errors ? errors[0] : null;

    internal static VariantDomain? ErrorOf(AstNode payload, ModuleAnalysis analysis, Binding.TypedModule? typed = null)
    {
        typed ??= analysis.Typed;
        if (ReadsAValue(payload, typed))
            return typed.TypeOf(payload) is { } value ? ValueError(value, analysis) : null;
        return RejectionForms.Resolve(payload) is { Owner: not null } form
            ? RejectionForms.WrittenOwner(form, analysis.RejectionScope)
              ?? RejectionForms.ErrorDomainFor(form.OwnerType!, analysis.RejectionDomains)
            : null;
    }

    internal static VariantDomain? FactError(HandlesGroup group, ModuleAnalysis analysis, Binding.TypedModule? typed = null)
    {
        typed ??= analysis.Typed;
        return FactChannelPayload(group, typed) is { } payload ? ErrorOf(payload, analysis, typed) : null;
    }

    /// <summary>The declared type a fact group's rejection channel names, or null when the group names no error.</summary>
    internal static BoundType? FactChannelType(HandlesGroup group, ModuleAnalysis analysis)
    {
        var typed = analysis.Typed;
        if (FactChannelPayload(group, typed) is not { } payload)
            return null;
        var bound = ReadsAValue(payload, typed) ? typed.TypeOf(payload)
            : RejectionForms.Resolve(payload) is { Owner: { } owner } form
                && RejectionForms.WrittenOwner(form, analysis.RejectionScope) is not null
                ? analysis.VisibleTypeHead(TypeRef.Simple(owner, payload.Location)) : null;
        return bound is not null && FactError(group, analysis) is not null ? analysis.ResolveBaseType(bound)?.Base ?? bound : null;
    }

    internal static AstNode? FactChannelPayload(HandlesGroup group, Binding.TypedModule typed) =>
        FactPayloads(group).FirstOrDefault(payload =>
            ReadsAValue(payload, typed) || RejectionForms.Resolve(payload) is { Owner: not null });

    internal static IEnumerable<AstNode> FactPayloads(HandlesGroup group) =>
        group.Facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks).Select(check => check.RejectsExpr);

    internal static bool Rejects(TransitionsBlock block) =>
        block.LentErrorUnion is not null || RejectionPayloads(block).Any();

    internal static VariantDomain? ValueError(BoundType type, ModuleAnalysis analysis) =>
        analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is { IsError: true, DeclaringModule: { } module } error
        && module != VariantDomains.BuiltInModule
            ? error
            : null;

    internal static string? ValueErrorSpelling(AstNode payload, ModuleAnalysis analysis) =>
        ReadsAValue(payload, analysis.Typed)
        && analysis.Typed.TypeOf(payload) is { } type
        && ValueError(type, analysis) is { } error
            ? Spelling(error, analysis)
            : null;

    internal static string Spelling(VariantDomain error, ModuleAnalysis analysis) =>
        error.DeclaringModule is { } module && module != VariantDomains.BuiltInModule
        && !(RejectionForms.DeclaredErrorDomainFor(error.Name, analysis.RejectionDomains) is { } seen && seen.SameAs(error))
            ? $"{module}.{error.Name}"
            : error.Name;

    internal sealed record HiddenError(VariantDomain Error, string Import, string? Holder)
    {
        public bool HeldHere(ModuleAnalysis analysis) => Holder == analysis.Module.Name;
    }

    internal static HiddenError? HiddenOf(VariantDomain error, ModuleAnalysis analysis)
    {
        if (error.DeclaringModule is not { } module || module == VariantDomains.BuiltInModule
            || Spelling(error, analysis) == error.Name)
            return null;
        var ownership = VariantDomains.ResolveTypeOwnership(analysis.Module, error.Name, analysis.ModuleLookup);
        if (ownership.HasVisibleContest)
            return null;
        var holder = ownership.IsAccessible ? ownership.Declaring : null;
        if (holder is null && analysis.BindType(TypeRef.Simple(error.Name)) is { Identity: not BoundTypeIdentity.Declared })
            return null;
        return new HiddenError(error, $"import {module} {{ {error.Name} }}", holder?.Name);
    }

    internal static string? FieldValueOf(TransitionsBlock block, VariantDomain error, ModuleAnalysis analysis) =>
        RejectionPayloads(block)
            .Where(payload => ReadsAValue(payload, analysis.Typed) && ErrorOf(payload, analysis) is { } of && of.SameAs(error))
            .Select(payload => FieldPath(payload, analysis.Typed))
            .FirstOrDefault(path => path is not null);

    private static string? FieldPath(AstNode value, Binding.TypedModule typed) => value switch
    {
        MemberAccessExpr { Object: IdentifierExpr { Name: "self" } self } access
            when typed.SymbolOf(self) is Binding.Symbol.Parameter => access.MemberName,
        MemberAccessExpr access => FieldPath(access.Object, typed) is { } path ? $"{path}.{access.MemberName}" : null,
        QualifiedIdentifierExpr path when typed.PathHeadSymbolOf(path) is Binding.Symbol.Field => string.Join(".", path.Parts),
        IdentifierExpr name when typed.SymbolOf(name) is Binding.Symbol.Field => name.Name,
        _ => null,
    };

    internal static VariantDomain? BuiltInError(BoundType type, ModuleAnalysis analysis) =>
        analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is { IsError: true } error
        && error.DeclaringModule is null or VariantDomains.BuiltInModule
            ? error
            : null;

    internal static bool ReadsAValue(AstNode payload, Binding.TypedModule typed) =>
        (payload is CallExpr call ? call.Target : payload) switch
        {
            MemberAccessExpr => true,
            QualifiedIdentifierExpr path => IsValue(typed.PathHeadSymbolOf(path), path.Parts[0]),
            IdentifierExpr name => IsValue(typed.SymbolOf(name), name.Name),
            _ => false,
        };

    internal static bool IsValue(Binding.Symbol? symbol, string name) => symbol switch
    {
        Binding.Symbol.Field => true,
        Binding.Symbol.Parameter or Binding.Symbol.Let or Binding.Symbol.LambdaParam
            or Binding.Symbol.ArmBinder or Binding.Symbol.ForallBinder => name.Length > 0 && char.IsLower(name[0]),
        _ => false,
    };

    internal static IReadOnlyList<string> WrittenOwnerNames(TransitionsBlock block, ModuleAnalysis analysis)
    {
        var names = block.LentErrorUnion is { Length: > 0 } lent && block.LentErrorModule is null
            ? new List<string> { lent }
            : new List<string>();
        foreach (var payload in RejectionPayloads(block))
            if (!ReadsAValue(payload, analysis.Typed) && ErrorUnionOf(payload) is { } name && !names.Contains(name))
                names.Add(name);
        return names;
    }

    internal static IEnumerable<AstNode> RejectionPayloads(TransitionsBlock block)
    {
        foreach (var entry in block.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                    yield return check.RejectsExpr;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
    }

    internal static bool NamesNotAllowed(AstNode rejectsValue) =>
        rejectsValue is IdentifierExpr { Name: NotAllowed };

    internal static bool NamesRetiredInvalidState(AstNode rejectsValue) => rejectsValue switch
    {
        IdentifierExpr id => id.Name == Syntax.RetiredTransitionSpellings.InjectedMember,
        QualifiedIdentifierExpr q => q.Parts.Count >= 2
            && q.Parts[^1] == Syntax.RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    internal static IEnumerable<TransitionsBlock> BlocksOf(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var block = declaration switch
            {
                ShapeDecl s => s.Transitions,
                EntityDecl e => e.Transitions,
                UnionDecl u => u.Transitions,
                _ => null,
            };
            if (block is not null)
                yield return block;
        }
    }

    /// <summary>The error union a fact group's rejection channel spells by a written case such as
    /// <c>Error.Missing(...)</c>, or null when the channel reads a value or names no union.</summary>
    internal static string? FactChannelWrittenUnion(HandlesGroup group, ModuleAnalysis analysis) =>
        FactChannelPayload(group, analysis.Typed) is { } decides && !ReadsAValue(decides, analysis.Typed)
            ? ErrorUnionOf(decides)
            : null;

    internal static string? ErrorUnionOf(AstNode rejectsExpr) => rejectsExpr switch
    {
        CallExpr { Target: QualifiedIdentifierExpr q } when q.Parts.Count >= 2 => q.Parts[^2],
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^2],
        ConstructExpr { Type: var t } when t.Name.Contains('.') => t.Name.Split('.')[^2],
        _ => null
    };
}
