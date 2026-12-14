using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class TransitionRejections
{
    internal const string NotAllowed = "NotAllowed";

    internal static IReadOnlyList<VariantDomain> BlockErrors(
        TransitionsBlock block, ModuleAnalysis analysis, BoundFacts? typed = null)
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

    internal static IReadOnlyList<VariantDomain> BlockErrors(
        BoundTransitions block, ModuleAnalysis analysis)
    {
        var errors = new List<VariantDomain>();
        void Add(VariantDomain? error)
        {
            if (error is not null && !errors.Any(known => known.SameAs(error)))
                errors.Add(error);
        }
        Add(LentError(block, analysis));
        foreach (var payload in RejectionPayloads(block))
            Add(ErrorOf(payload, analysis));
        return errors;
    }

    internal static VariantDomain? LentError(TransitionsBlock block, ModuleAnalysis analysis)
    {
        var decoration = analysis.TransitionFold.OfBlock(block);
        var name = decoration is { Refused: false } ? decoration.LentErrorUnion : block.LentErrorUnion;
        var module = decoration is { Refused: false } ? decoration.LentErrorModule : block.LentErrorModule;
        return ResolveLentError(name, module, analysis);
    }

    internal static VariantDomain? LentError(BoundTransitions block, ModuleAnalysis analysis) =>
        ResolveLentError(block.LentErrorUnion, block.LentErrorModule, analysis);

    private static VariantDomain? ResolveLentError(string? name, string? module, ModuleAnalysis analysis) =>
        name is not { Length: > 0 }
            ? null
            : module is not null && analysis.DomainsOfModule(module)?.DomainOf(name) is { } declared
                ? declared
                : RejectionForms.ErrorDomainFor(name, analysis.RejectionDomains);

    internal static VariantDomain? BlockError(TransitionsBlock block, ModuleAnalysis analysis) =>
        BlockErrors(block, analysis) is { Count: > 0 } errors ? errors[0] : null;

    internal static VariantDomain? BlockError(BoundTransitions block, ModuleAnalysis analysis) =>
        BlockErrors(block, analysis) is { Count: > 0 } errors ? errors[0] : null;

    internal static VariantDomain? ErrorOf(AstNode payload, ModuleAnalysis analysis, BoundFacts? typed = null)
    {
        typed ??= analysis.Facts;
        if (ReadsAValue(payload, typed))
            return typed.TypeOf(payload) is { } value ? ValueError(value, analysis) : null;
        return RejectionForms.Resolve(payload) is { Owner: not null } form
            ? RejectionForms.WrittenOwner(form, analysis.RejectionScope)
              ?? RejectionForms.ErrorDomainFor(form.OwnerType!, analysis.RejectionDomains)
            : null;
    }

    internal static VariantDomain? ErrorOf(BoundExpr payload, ModuleAnalysis analysis)
    {
        if (ReadsAValue(payload))
            return (HirBinder.Unwrap(payload).Type ?? payload.Type) is { } value ? ValueError(value, analysis) : null;
        return RejectionForms.Resolve(payload.Syntax) is { Owner: not null } form
            ? RejectionForms.WrittenOwner(form, analysis.RejectionScope)
              ?? RejectionForms.ErrorDomainFor(form.OwnerType!, analysis.RejectionDomains)
            : null;
    }

    internal static VariantDomain? FactError(HandlesGroup group, ModuleAnalysis analysis, BoundFacts? typed = null)
    {
        typed ??= analysis.Facts;
        return FactChannelPayload(group, typed) is { } payload ? ErrorOf(payload, analysis, typed) : null;
    }

    internal static VariantDomain? FactError(BoundHandlesGroup group, ModuleAnalysis analysis) =>
        FactChannelPayload(group) is { } payload ? ErrorOf(payload, analysis) : null;

    /// <summary>The declared type a fact group's rejection channel names, or null when the group names no error.</summary>
    internal static BoundType? FactChannelType(HandlesGroup group, ModuleAnalysis analysis)
    {
        var typed = analysis.Facts;
        if (FactChannelPayload(group, typed) is not { } payload)
            return null;
        var bound = ReadsAValue(payload, typed) ? typed.TypeOf(payload)
            : RejectionForms.Resolve(payload) is { Owner: { } owner } form
                && RejectionForms.WrittenOwner(form, analysis.RejectionScope) is not null
                ? analysis.VisibleTypeHead(TypeRef.Simple(owner, payload.Location)) : null;
        return bound is not null && FactError(group, analysis) is not null ? analysis.ResolveBaseType(bound)?.Base ?? bound : null;
    }

    internal static AstNode? FactChannelPayload(HandlesGroup group, BoundFacts typed) =>
        FactPayloads(group).FirstOrDefault(payload =>
            ReadsAValue(payload, typed) || RejectionForms.Resolve(payload) is { Owner: not null });

    internal static BoundExpr? FactChannelPayload(BoundHandlesGroup group) =>
        FactPayloads(group).FirstOrDefault(payload =>
            ReadsAValue(payload) || RejectionForms.Resolve(payload.Syntax) is { Owner: not null });

    internal static IEnumerable<AstNode> FactPayloads(HandlesGroup group) =>
        group.Facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks).Select(check => check.RejectsExpr);

    internal static IEnumerable<BoundExpr> FactPayloads(BoundHandlesGroup group) =>
        group.Facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks).Select(check => check.Rejects);

    internal static IEnumerable<Syntax.Views.SyntaxView> FactPayloads(Syntax.Views.FactGroupSyntax group) =>
        group.Facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks)
            .Select(check => check.RejectsExpr).OfType<Syntax.Views.SyntaxView>();

    internal static bool Rejects(TransitionsBlock block) =>
        block.LentErrorUnion is not null || RejectionPayloads(block).Any();

    internal static bool Rejects(BoundTransitions block) =>
        block.HasLentError || RejectionPayloads(block).Any();

    internal static bool Rejects(Syntax.Views.TransitionsBlockSyntax block) =>
        RejectionPayloads(block).Any();

    internal static VariantDomain? ValueError(BoundType type, ModuleAnalysis analysis) =>
        analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is { IsError: true, DeclaringModule: { } module } error
        && module != VariantDomains.BuiltInModule
            ? error
            : null;

    internal static string? ValueErrorSpelling(AstNode payload, ModuleAnalysis analysis) =>
        ReadsAValue(payload, analysis.Facts)
        && analysis.Facts.TypeOf(payload) is { } type
        && ValueError(type, analysis) is { } error
            ? Spelling(error, analysis)
            : null;

    internal static string? ValueErrorSpelling(BoundExpr payload, ModuleAnalysis analysis) =>
        ReadsAValue(payload)
        && (HirBinder.Unwrap(payload).Type ?? payload.Type) is { } type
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
            .Where(payload => ReadsAValue(payload, analysis.Facts) && ErrorOf(payload, analysis) is { } of && of.SameAs(error))
            .Select(payload => FieldPath(payload, analysis.Facts))
            .FirstOrDefault(path => path is not null);

    internal static string? FieldValueOf(BoundTransitions block, VariantDomain error, ModuleAnalysis analysis) =>
        RejectionPayloads(block)
            .Where(payload => ReadsAValue(payload) && ErrorOf(payload, analysis) is { } of && of.SameAs(error))
            .Select(FieldPath)
            .FirstOrDefault(path => path is not null);

    private static string? FieldPath(AstNode value, BoundFacts typed) => value switch
    {
        MemberAccessExpr { Object: IdentifierExpr { Name: "self" } self } access
            when typed.SymbolOf(self) is Binding.Symbol.Parameter => access.MemberName,
        MemberAccessExpr access => FieldPath(access.Object, typed) is { } path ? $"{path}.{access.MemberName}" : null,
        QualifiedIdentifierExpr path when typed.PathHeadSymbolOf(path) is Binding.Symbol.Field => string.Join(".", path.Parts),
        IdentifierExpr name when typed.SymbolOf(name) is Binding.Symbol.Field => name.Name,
        _ => null,
    };

    private static string? FieldPath(BoundExpr value) => HirBinder.Unwrap(value) switch
    {
        BoundFieldReference field => field.Name,
        BoundMemberAccess { Object: BoundParameterReference { Name: "self" } } access => access.Member,
        BoundMemberAccess access => FieldPath(access.Object) is { } path ? $"{path}.{access.Member}" : null,
        BoundPath { Head: BoundFieldSymbol, Parts.Length: > 0 } path => string.Join(".", path.Parts),
        _ => null,
    };

    internal static VariantDomain? BuiltInError(BoundType type, ModuleAnalysis analysis) =>
        analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is { IsError: true } error
        && error.DeclaringModule is null or VariantDomains.BuiltInModule
            ? error
            : null;

    internal static bool ReadsAValue(AstNode payload, BoundFacts typed) =>
        (payload is CallExpr call ? call.Target : payload) switch
        {
            MemberAccessExpr => true,
            QualifiedIdentifierExpr path => IsValue(typed.PathHeadSymbolOf(path), path.Parts[0]),
            IdentifierExpr name => IsValue(typed.SymbolOf(name), name.Name),
            _ => false,
        };

    internal static bool ReadsAValue(BoundExpr payload)
    {
        var unwrapped = HirBinder.Unwrap(payload);
        if (unwrapped is BoundCall call)
            unwrapped = call.DottedTarget is not null && HirBinder.Unwrap(call.Callee) is BoundMemberAccess dotted
                ? HirBinder.Unwrap(dotted.Object)
                : HirBinder.Unwrap(call.Callee);
        return unwrapped switch
        {
            BoundMemberAccess => true,
            BoundFieldReference => true,
            BoundPath { Parts.Length: > 0 } path => IsValue(path.Head, path.Parts[0]),
            BoundReference reference => IsValue(reference.Symbol, reference.Name),
            _ => false,
        };
    }

    internal static bool IsValue(Binding.Symbol? symbol, string name) => symbol switch
    {
        Binding.Symbol.Field => true,
        Binding.Symbol.Parameter or Binding.Symbol.Let or Binding.Symbol.LambdaParam
            or Binding.Symbol.ArmBinder or Binding.Symbol.ForallBinder => name.Length > 0 && char.IsLower(name[0]),
        _ => false,
    };

    internal static bool IsValue(BoundSymbol? symbol, string name) => symbol switch
    {
        BoundFieldSymbol => true,
        BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol
            or BoundPatternBinderSymbol or BoundForallBinderSymbol => name.Length > 0 && char.IsLower(name[0]),
        _ => false,
    };

    internal static IReadOnlyList<string> WrittenOwnerNames(TransitionsBlock block, ModuleAnalysis analysis)
    {
        var names = block.LentErrorUnion is { Length: > 0 } lent && block.LentErrorModule is null
            ? new List<string> { lent }
            : new List<string>();
        foreach (var payload in RejectionPayloads(block))
            if (!ReadsAValue(payload, analysis.Facts) && ErrorUnionOf(payload) is { } name && !names.Contains(name))
                names.Add(name);
        return names;
    }

    internal static IReadOnlyList<string> WrittenOwnerNames(BoundTransitions block, ModuleAnalysis analysis)
    {
        var names = block.LentErrorUnion is { Length: > 0 } lent && block.LentErrorModule is null
            ? new List<string> { lent }
            : new List<string>();
        foreach (var payload in RejectionPayloads(block))
            if (!ReadsAValue(payload) && ErrorUnionOf(payload) is { } name && !names.Contains(name))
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
            if (entry.Clauses is { } clauses)
                foreach (var check in clauses.Checks)
                    yield return check.RejectsExpr;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
    }

    internal static IEnumerable<BoundExpr> RejectionPayloads(BoundTransitions block)
    {
        foreach (var entry in block.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                    yield return check.Rejects;
            if (entry.Clauses is { } clauses)
                foreach (var check in clauses.Checks)
                    yield return check.Rejects;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
    }

    internal static IEnumerable<Syntax.Views.SyntaxView> RejectionPayloads(Syntax.Views.TransitionsBlockSyntax block)
    {
        foreach (var entry in block.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                    if (check.RejectsExpr is { } rejects)
                        yield return rejects;
            if (entry.Clauses is { } clauses)
                foreach (var check in clauses.Checks)
                    if (check.RejectsExpr is { } rejects)
                        yield return rejects;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
    }

    internal static bool NamesNotAllowed(AstNode rejectsValue) =>
        rejectsValue is IdentifierExpr { Name: NotAllowed };

    internal static bool NamesNotAllowed(BoundExpr rejectsValue) =>
        HirBinder.Unwrap(rejectsValue).WrittenName == NotAllowed;

    internal static bool NamesNotAllowed(Syntax.Views.SyntaxView? rejectsValue) =>
        rejectsValue is Syntax.Views.NameExpressionSyntax { Name: NotAllowed };

    internal static bool NamesRetiredInvalidState(AstNode rejectsValue) => rejectsValue switch
    {
        IdentifierExpr id => id.Name == Syntax.RetiredTransitionSpellings.InjectedMember,
        QualifiedIdentifierExpr q => q.Parts.Count >= 2
            && q.Parts[^1] == Syntax.RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    internal static bool NamesRetiredInvalidState(BoundExpr rejectsValue) => HirBinder.Unwrap(rejectsValue) switch
    {
        BoundReference { SelfObject: null, Name: var name } and not BoundFieldReference { WrittenWithSelf: true } =>
            name == Syntax.RetiredTransitionSpellings.InjectedMember,
        BoundPath { Parts.Length: >= 2 } q =>
            q.Parts[q.Parts.Length - 1] == Syntax.RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    internal static bool NamesRetiredInvalidState(Syntax.Views.SyntaxView? rejectsValue) => rejectsValue switch
    {
        Syntax.Views.NameExpressionSyntax id => id.Name == Syntax.RetiredTransitionSpellings.InjectedMember,
        Syntax.Views.QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q =>
            q.Parts[q.Parts.Count - 1] == Syntax.RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    internal static string? ErrorUnionOf(AstNode rejectsExpr) => rejectsExpr switch
    {
        CallExpr { Target: QualifiedIdentifierExpr q } when q.Parts.Count >= 2 => q.Parts[^2],
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^2],
        ConstructExpr { Type: var t } when t.Name.Contains('.') => t.Name.Split('.')[^2],
        _ => null
    };

    internal static string? ErrorUnionOf(BoundExpr rejectsExpr) => HirBinder.Unwrap(rejectsExpr) switch
    {
        BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundPath { Parts.Length: >= 2 } q =>
            q.Parts[q.Parts.Length - 2],
        BoundPath { Parts.Length: >= 2 } q => q.Parts[q.Parts.Length - 2],
        BoundRecord { Written.Head: var name } when name.IndexOf('.') >= 0 => name.Split('.')[^2],
        _ => null,
    };

    internal static string? ErrorUnionOf(Syntax.Views.SyntaxView? rejectsExpr) => rejectsExpr switch
    {
        Syntax.Views.CallExpressionSyntax { Target: Syntax.Views.QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q } =>
            q.Parts[q.Parts.Count - 2],
        Syntax.Views.QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q => q.Parts[q.Parts.Count - 2],
        Syntax.Views.ConstructExpressionSyntax { Type.Name: { } name } when name.IndexOf('.') >= 0 => name.Split('.')[^2],
        _ => null,
    };
}
