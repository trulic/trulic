using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class TransitionRejections
{
    internal const string NotAllowed = "NotAllowed";

    internal static IReadOnlyList<VariantDomain> BlockErrors(
        TransitionsBlockSyntax block, ModuleAnalysis analysis, BoundFacts? typed = null)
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

    internal static VariantDomain? LentError(TransitionsBlockSyntax block, ModuleAnalysis analysis)
    {
        var decoration = analysis.TransitionFold.OfBlock(block);
        return decoration is { Refused: false }
            ? ResolveLentError(decoration.LentErrorUnion, decoration.LentErrorModule, analysis)
            : null;
    }

    internal static VariantDomain? LentError(BoundTransitions block, ModuleAnalysis analysis) =>
        ResolveLentError(block.LentErrorUnion, block.LentErrorModule, analysis);

    private static VariantDomain? ResolveLentError(string? name, string? module, ModuleAnalysis analysis) =>
        name is not { Length: > 0 }
            ? null
            : module is not null && analysis.DomainsOfModule(module)?.DomainOf(name) is { } declared
                ? declared
                : RejectionForms.ErrorDomainFor(name, analysis.RejectionDomains);

    internal static VariantDomain? BlockError(TransitionsBlockSyntax block, ModuleAnalysis analysis) =>
        BlockErrors(block, analysis) is { Count: > 0 } errors ? errors[0] : null;

    internal static VariantDomain? BlockError(BoundTransitions block, ModuleAnalysis analysis) =>
        BlockErrors(block, analysis) is { Count: > 0 } errors ? errors[0] : null;

    internal static VariantDomain? ErrorOf(SyntaxView payload, ModuleAnalysis analysis, BoundFacts? typed = null)
    {
        typed ??= analysis.Facts;
        if (IsValuePayload(payload, typed))
            return typed.TypeOf(payload) is { } value ? ValueError(value, analysis) : null;
        return RejectionForms.Resolve(payload) is { Owner: not null } form
            ? RejectionForms.WrittenOwner(form, analysis.RejectionScope)
              ?? RejectionForms.ErrorDomainFor(form.OwnerType!, analysis.RejectionDomains)
            : null;
    }

    internal static VariantDomain? ErrorOf(BoundExpr payload, ModuleAnalysis analysis)
    {
        if (IsValuePayload(payload))
            return (HirBinder.Unwrap(payload).Type ?? payload.Type) is { } value ? ValueError(value, analysis) : null;
        return RejectionForms.Resolve(payload) is { Owner: not null } form
            ? RejectionForms.WrittenOwner(form, analysis.RejectionScope)
              ?? RejectionForms.ErrorDomainFor(form.OwnerType!, analysis.RejectionDomains)
            : null;
    }

    internal static VariantDomain? FactError(FactGroupSyntax group, ModuleAnalysis analysis, BoundFacts? typed = null)
    {
        typed ??= analysis.Facts;
        return FactChannelPayload(group, typed) is { } payload ? ErrorOf(payload, analysis, typed) : null;
    }

    internal static VariantDomain? FactError(BoundHandlesGroup group, ModuleAnalysis analysis) =>
        FactChannelPayload(group) is { } payload ? ErrorOf(payload, analysis) : null;

    /// <summary>The declared type a fact group's rejection channel names, or null when the group names no error.</summary>
    internal static BoundType? FactChannelType(FactGroupSyntax group, ModuleAnalysis analysis)
    {
        var typed = analysis.Facts;
        if (FactChannelPayload(group, typed) is not { } payload)
            return null;
        var bound = IsValuePayload(payload, typed) ? typed.TypeOf(payload)
            : RejectionForms.Resolve(payload) is { Owner: { } owner } form
                && RejectionForms.WrittenOwner(form, analysis.RejectionScope) is not null
                ? analysis.VisibleTypeHead(WrittenType.Simple(owner, payload.Location)) : null;
        return bound is not null && FactError(group, analysis) is not null ? analysis.ResolveBaseType(bound)?.Base ?? bound : null;
    }

    internal static SyntaxView? FactChannelPayload(FactGroupSyntax group, BoundFacts typed) =>
        FactPayloads(group).FirstOrDefault(payload =>
            IsValuePayload(payload, typed) || RejectionForms.Resolve(payload) is { Owner: not null });

    internal static BoundExpr? FactChannelPayload(BoundHandlesGroup group) =>
        FactPayloads(group).FirstOrDefault(payload =>
            IsValuePayload(payload) || RejectionForms.Resolve(payload) is { Owner: not null });

    internal static IEnumerable<SyntaxView> FactPayloads(FactGroupSyntax group) =>
        group.Facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks)
            .Select(check => check.RejectsExpr).OfType<SyntaxView>();

    internal static IEnumerable<BoundExpr> FactPayloads(BoundHandlesGroup group) =>
        group.Facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks).Select(check => check.Rejects);

    internal static bool Rejects(BoundTransitions block) =>
        block.HasLentError || RejectionPayloads(block).Any();

    internal static bool Rejects(TransitionsBlockSyntax block) =>
        RejectionPayloads(block).Any();

    internal static VariantDomain? ValueError(BoundType type, ModuleAnalysis analysis) =>
        analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is { IsError: true, DeclaringModule: { } module } error
        && module != VariantDomains.BuiltInModule
            ? error
            : null;

    internal static string? ValueErrorSpelling(SyntaxView payload, ModuleAnalysis analysis) =>
        IsValuePayload(payload, analysis.Facts)
        && analysis.Facts.TypeOf(payload) is { } type
        && ValueError(type, analysis) is { } error
            ? Spelling(error, analysis)
            : null;

    internal static string? ValueErrorSpelling(BoundExpr payload, ModuleAnalysis analysis) =>
        IsValuePayload(payload)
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
        if (holder is null && analysis.BindType(WrittenType.Simple(error.Name)) is { Identity: not BoundTypeIdentity.Declared })
            return null;
        return new HiddenError(error, $"import {module} {{ {error.Name} }}", holder?.Name);
    }

    internal static string? FieldValueOf(TransitionsBlockSyntax block, VariantDomain error, ModuleAnalysis analysis) =>
        RejectionPayloads(block)
            .Where(payload => ReadsAValue(payload, analysis.Facts) && ErrorOf(payload, analysis) is { } of && of.SameAs(error))
            .Select(payload => FieldPath(payload, analysis.Facts))
            .FirstOrDefault(path => path is not null);

    internal static string? FieldValueOf(BoundTransitions block, VariantDomain error, ModuleAnalysis analysis) =>
        RejectionPayloads(block)
            .Where(payload => ReadsAValue(payload) && ErrorOf(payload, analysis) is { } of && of.SameAs(error))
            .Select(FieldPath)
            .FirstOrDefault(path => path is not null);

    private static string? FieldPath(SyntaxView? value, BoundFacts typed) => value switch
    {
        MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: "self" } self, MemberName: { } member }
            when typed.SymbolOf(self) is Binding.Symbol.Parameter => member,
        MemberAccessExpressionSyntax { MemberName: { } member } access =>
            FieldPath(access.Object, typed) is { } path ? $"{path}.{member}" : null,
        QualifiedNameExpressionSyntax path when typed.PathHeadSymbolOf(path) is Binding.Symbol.Field =>
            string.Join(".", path.Parts),
        NameExpressionSyntax { Name: { } name } id when typed.SymbolOf(id) is Binding.Symbol.Field => name,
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

    private static bool IsValuePayload(SyntaxView payload, BoundFacts typed) =>
        Binding.ResultFlow.Branches(payload) || ReadsAValue(payload, typed);

    internal static bool IsValuePayload(BoundExpr payload) =>
        HirBinder.Unwrap(payload) is BoundConditional or BoundMatch or BoundTable || ReadsAValue(payload);

    internal static bool ReadsAValue(SyntaxNode? payload, BoundFacts typed) =>
        ReadsAValue(SyntaxView.Of(payload), typed);

    internal static bool ReadsAValue(SyntaxView? payload, BoundFacts typed) =>
        payload is CallExpressionSyntax { Target: { } called }
            && typed.SymbolOf(called) is Binding.Symbol.Declaration && typed.TypeOf(payload) is not null
        || (payload is CallExpressionSyntax call ? call.Target : payload) switch
        {
            MemberAccessExpressionSyntax => true,
            QualifiedNameExpressionSyntax { Parts.Count: > 0 } path => IsValue(typed.PathHeadSymbolOf(path), path.Parts[0]),
            NameExpressionSyntax { Name: { } name } id => IsValue(typed.SymbolOf(id), name),
            _ => false,
        };

    internal static bool ReadsAValue(BoundExpr payload)
    {
        var unwrapped = HirBinder.Unwrap(payload);
        if (unwrapped is BoundCall { Callee: var callee, Type: not null }
            && BoundModule.SymbolOf(HirBinder.Unwrap(callee)) is BoundDeclarationSymbol)
            return true;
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

    internal static IReadOnlyList<string> WrittenOwnerNames(TransitionsBlockSyntax block, ModuleAnalysis analysis)
    {
        var decoration = analysis.TransitionFold.OfBlock(block);
        var names = decoration is { Refused: false, LentErrorUnion: { Length: > 0 } lent, LentErrorModule: null }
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

    internal static IEnumerable<SyntaxView> RejectionPayloads(TransitionsBlockSyntax block)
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

    internal static bool NamesNotAllowed(SyntaxNode? rejectsValue) =>
        NamesNotAllowed(SyntaxView.Of(rejectsValue));

    internal static bool NamesNotAllowed(BoundExpr rejectsValue) =>
        HirBinder.Unwrap(rejectsValue).WrittenName == NotAllowed;

    internal static bool NamesNotAllowed(SyntaxView? rejectsValue) =>
        rejectsValue is NameExpressionSyntax { Name: NotAllowed };

    internal static bool NamesRetiredInvalidState(SyntaxNode? rejectsValue) =>
        NamesRetiredInvalidState(SyntaxView.Of(rejectsValue));

    internal static bool NamesRetiredInvalidState(BoundExpr rejectsValue) => HirBinder.Unwrap(rejectsValue) switch
    {
        BoundReference { SelfObject: null, Name: var name } and not BoundFieldReference { WrittenWithSelf: true } =>
            name == RetiredTransitionSpellings.InjectedMember,
        BoundPath { Parts.Length: >= 2 } q =>
            q.Parts[q.Parts.Length - 1] == RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    internal static bool NamesRetiredInvalidState(SyntaxView? rejectsValue) => rejectsValue switch
    {
        NameExpressionSyntax id => id.Name == RetiredTransitionSpellings.InjectedMember,
        QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q =>
            q.Parts[q.Parts.Count - 1] == RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    internal static string? ErrorUnionOf(SyntaxNode? rejectsExpr) =>
        ErrorUnionOf(SyntaxView.Of(rejectsExpr));

    internal static string? ErrorUnionOf(BoundExpr rejectsExpr) => HirBinder.Unwrap(rejectsExpr) switch
    {
        BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundPath { Parts.Length: >= 2 } q =>
            q.Parts[q.Parts.Length - 2],
        BoundPath { Parts.Length: >= 2 } q => q.Parts[q.Parts.Length - 2],
        BoundRecord { Written.Head: var name } when name.IndexOf('.') >= 0 => SecondToLast(name),
        _ => null,
    };

    internal static string? ErrorUnionOf(SyntaxView? rejectsExpr) => rejectsExpr switch
    {
        CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q } =>
            q.Parts[q.Parts.Count - 2],
        QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q => q.Parts[q.Parts.Count - 2],
        ConstructExpressionSyntax { Type.Name: { } name } when name.IndexOf('.') >= 0 => SecondToLast(name),
        _ => null,
    };

    private static string SecondToLast(string dotted)
    {
        var parts = dotted.Split('.');
        return parts[parts.Length - 2];
    }
}
