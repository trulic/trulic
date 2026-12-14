using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal readonly record struct RejectionForm(
    string Variant,
    string? Owner,
    IReadOnlyList<AstNode>? PositionalPayload,
    IReadOnlyList<FieldAssignment>? NamedPayload)
{
    public bool HasPayload => PositionalPayload is not null || NamedPayload is not null;

    public string? OwnerType => Owner is null ? null : RejectionForms.LastSegment(Owner);

    public string? OwnerPrefix
    {
        get
        {
            if (Owner is null)
                return null;
            var dot = Owner.LastIndexOf('.');
            return dot < 0 ? null : Owner.Substring(0, dot);
        }
    }

    public string Spelling => Owner is null ? Variant : $"{Owner}.{Variant}";
}

internal enum RejectionTargetKind
{
    NoForm,

    UnknownChannel,

    UnknownOwner,

    UnknownMember,

    ForeignOwner,

    Resolved,

    Ambiguous,
}

internal readonly record struct RejectionTarget(
    RejectionTargetKind Kind,
    RejectionForm Form,
    VariantDomain? Domain,
    UnionVariant? Member)
{
    public bool IsResolved => Kind == RejectionTargetKind.Resolved;
}

internal readonly record struct RejectionScope(
    VariantDomainIndex Domains, ImportBindings Bindings)
{
    public static RejectionScope For(
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var scope = new List<ModuleDecl>(importedModules.Count + 1) { module };
        scope.AddRange(importedModules);
        var lookup = ModuleVisibility.BuildModuleLookup(scope);
        return new RejectionScope(
            VariantDomains.BuildIndex(module, scope, lookup),
            ImportBindings.For(module, lookup));
    }
}

internal static class RejectionForms
{
    /// <summary>The rejection <paramref name="check"/> of <paramref name="owner"/> names, as a diagnostic writes it
    /// (<c>Owner.Kind</c>), or null when the check names none.</summary>
    public static string? Spelling(CheckClause check, string owner) =>
        Spelling(Resolve(check.RejectsExpr), owner);

    /// <summary>The rejection <paramref name="check"/> of <paramref name="owner"/> names, as a diagnostic writes it
    /// (<c>Owner.Kind</c>), or null when the check names none.</summary>
    public static string? Spelling(BoundCheck check, string owner) =>
        Spelling(Resolve(check.Rejects), owner);

    private static string? Spelling(RejectionForm? resolved, string owner) =>
        resolved is not { } form
            ? null
            : form.Owner is null
                ? $"{owner}.{form.Variant}"
                : $"{LastSegment(form.Owner)}.{form.Variant}";

    public static RejectionForm? Resolve(AstNode node)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return new RejectionForm(id.Name, null, null, null);

            case QualifiedIdentifierExpr qualified:
                return new RejectionForm(
                    qualified.Parts[qualified.Parts.Count - 1],
                    OwnerOf(qualified.Parts),
                    null,
                    null);

            case CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call
                when Resolve(call.Target) is { } target:
                return target with { PositionalPayload = call.Arguments };

            case ConstructExpr construct:
                {
                    var parts = construct.Type.Name.Split('.');
                    return new RejectionForm(
                        parts[parts.Length - 1],
                        OwnerOf(parts),
                        null,
                        construct.Assignments);
                }

            default:
                return null;
        }
    }

    public static RejectionForm? Resolve(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (!unwrapped.Synthesized)
            return Resolve(unwrapped.Syntax);

        switch (unwrapped)
        {
            case BoundFieldReference { WrittenWithSelf: true, SelfObject: null } selfField:
                return new RejectionForm(selfField.Name, "self", null, null);

            case BoundReference { SelfObject: null } id:
                return new RejectionForm(id.Name, null, null, null);

            case BoundPath { Parts.Length: > 0 } path:
                return new RejectionForm(
                    path.Parts[path.Parts.Length - 1],
                    OwnerOf(path.Parts),
                    null,
                    null);

            case BoundCall call
                when HirBinder.Unwrap(call.Callee) is BoundReference { SelfObject: null } or BoundPath
                && Resolve(call.Callee) is { } target:
                return target with { PositionalPayload = call.Arguments.Select(argument => argument.Syntax).ToArray() };

            case BoundRecord { Written.Head.Length: > 0 } record:
                {
                    var parts = record.Written.Head.Split('.');
                    return new RejectionForm(
                        parts[parts.Length - 1],
                        OwnerOf(parts),
                        null,
                        record.Fields.Select(field => field.Syntax).OfType<FieldAssignment>().ToArray());
                }

            default:
                return null;
        }
    }

    public static string? VariantOf(AstNode node) => Resolve(node)?.Variant;

    public static string? VariantOf(BoundExpr expr) => Resolve(expr)?.Variant;

    /// <summary>The kind and the owner that <see cref="Resolve"/> reads from the written rejection
    /// <paramref name="node"/>; null when it reads none.</summary>
    public static (string Variant, string? Owner)? ResolveWritten(Syntax.Views.SyntaxView? node) => node switch
    {
        Syntax.Views.NameExpressionSyntax { Name: { } name } => (name, null),
        Syntax.Views.QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => (parts[parts.Count - 1], OwnerOf(parts)),
        Syntax.Views.CallExpressionSyntax { Target: Syntax.Views.NameExpressionSyntax or Syntax.Views.QualifiedNameExpressionSyntax } call
            => ResolveWritten(call.Target),
        Syntax.Views.ConstructExpressionSyntax { Type.Name: { } type } => (type.Split('.')[^1], OwnerOf(type.Split('.'))),
        _ => null,
    };

    public static IReadOnlyList<AstNode>? PayloadOf(RejectionForm form, RejectionKind kind)
    {
        if (kind.Variant.Fields.Count == 0) return [];
        if (form.PositionalPayload is { } positional)
            return positional.Count == kind.Variant.Fields.Count ? positional : null;
        if (form.NamedPayload is not { } named) return null;
        var payload = new List<AstNode>();
        foreach (var field in kind.Variant.Fields)
        {
            var values = named.Where(value => value.Path.Count == 1 && value.Path[0] == field.Name).ToArray();
            if (values.Length != 1) return null;
            payload.Add(values[0].Value);
        }
        return payload;
    }

    public static string? IdentityOf(AstNode node, RejectionScope scope) =>
        IdentityOfForm(Resolve(node), scope);

    public static string? IdentityOf(BoundExpr expr, RejectionScope scope) =>
        IdentityOfForm(Resolve(expr), scope);

    private static string? IdentityOfForm(RejectionForm? resolved, RejectionScope scope)
    {
        if (resolved is not { } form)
            return null;
        if (form.Owner is null)
            return form.Variant;
        var owner = WrittenOwner(form, scope);
        return owner is null
            ? form.Spelling
            : $"{owner.DeclaringModule}.{owner.Name}.{form.Variant}";
    }

    public static RejectionForm? ResolveNamed(AstNode node) =>
        Resolve(node) ?? (node is CallExpr call ? ResolveNamed(call.Target) : null);

    public static RejectionForm? ResolveNamed(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        return Resolve(unwrapped) ?? (unwrapped is BoundCall call ? ResolveNamed(call.Callee) : null);
    }

    public static bool IsMalformedApplication(AstNode node) =>
        node is CallExpr call && Resolve(call) is null && NamesAMember(call.Target);

    public static bool IsMalformedApplication(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        return unwrapped is BoundCall call && Resolve(call) is null && NamesAMember(call.Callee);
    }

    private static bool NamesAMember(AstNode node) => node switch
    {
        IdentifierExpr or QualifiedIdentifierExpr => true,
        CallExpr call => NamesAMember(call.Target),
        _ => false,
    };

    private static bool NamesAMember(BoundExpr expr) => HirBinder.Unwrap(expr) switch
    {
        BoundReference { SelfObject: null } or BoundPath => true,
        BoundMemberAccess { WrittenPath.Count: > 0 } => true,
        BoundCall call => NamesAMember(call.Callee),
        _ => false,
    };

    public static RejectionTarget ResolveTarget(
        AstNode node, string? declaredChannel, RejectionScope scope) =>
        ResolveTargetForm(Resolve(node), declaredChannel, scope);

    public static RejectionTarget ResolveTarget(
        BoundExpr expr, string? declaredChannel, RejectionScope scope) =>
        ResolveTargetForm(Resolve(expr), declaredChannel, scope);

    public static RejectionTarget ResolveTarget(AstNode node, ChannelSet channels, RejectionScope scope) =>
        ResolveTargetForm(Resolve(node), channels, scope);

    public static RejectionTarget ResolveTarget(BoundExpr expr, ChannelSet channels, RejectionScope scope) =>
        ResolveTargetForm(Resolve(expr), channels, scope);

    private static RejectionTarget ResolveTargetForm(
        RejectionForm? resolved, string? declaredChannel, RejectionScope scope)
    {
        if (resolved is not { } form)
            return new RejectionTarget(RejectionTargetKind.NoForm, default, null, null);
        var channels = declaredChannel is null ? null : RejectionHeads.SingleChannel(declaredChannel, scope.Domains);
        if (channels is null)
            return new RejectionTarget(RejectionTargetKind.UnknownChannel, form, null, null);
        return TargetOf(RejectionHeads.Judge(form, channels, scope), channels);
    }

    private static RejectionTarget ResolveTargetForm(
        RejectionForm? resolved, ChannelSet channels, RejectionScope scope)
    {
        if (resolved is not { } form)
            return new RejectionTarget(RejectionTargetKind.NoForm, default, null, null);
        if (channels.Groups.Count == 0)
            return new RejectionTarget(RejectionTargetKind.UnknownChannel, form, null, null);
        return TargetOf(RejectionHeads.Judge(form, channels, scope), channels);
    }

    private static RejectionTarget TargetOf(HeadJudgment judged, ChannelSet channels) => judged.Verdict switch
    {
        HeadVerdict.Resolved => new RejectionTarget(
            RejectionTargetKind.Resolved, judged.Form, judged.Kind!.Group, judged.Kind.Variant),
        HeadVerdict.Ambiguous => new RejectionTarget(RejectionTargetKind.Ambiguous, judged.Form, null, null),
        HeadVerdict.UnknownOwner => new RejectionTarget(RejectionTargetKind.UnknownOwner, judged.Form, null, null),
        HeadVerdict.UnknownMember => new RejectionTarget(
            RejectionTargetKind.UnknownMember, judged.Form, judged.WrittenOwner, null),
        HeadVerdict.Outside when judged.Kind is { } foreign => new RejectionTarget(
            RejectionTargetKind.ForeignOwner, judged.Form, foreign.Group, foreign.Variant),
        _ => new RejectionTarget(RejectionTargetKind.UnknownMember, judged.Form, channels.Groups[0], null),
    };

    internal static VariantDomain? WrittenOwner(RejectionForm form, RejectionScope scope)
    {
        if (form.OwnerPrefix is not { } prefix)
            return ErrorDomainFor(form.OwnerType!, scope.Domains);

        if (scope.Bindings.Bind(prefix, form.OwnerType!) is not { } declaringModule
            || scope.Bindings.Hides(prefix, form.OwnerType!))
            return null;

        foreach (var domain in scope.Domains.Domains.Concat(scope.Domains.AliasRejections))
        {
            if (string.Equals(domain.Name, form.OwnerType, StringComparison.Ordinal)
                && string.Equals(domain.DeclaringModule, declaringModule, StringComparison.Ordinal))
            {
                return domain;
            }
        }

        return null;
    }

    internal static (RejectionForm Form, string Owner)? DeclaredOwner(CheckClause check, ModuleAnalysis analysis) =>
        TransitionRejections.ReadsAValue(check.RejectsExpr, analysis.Facts)
            ? null
            : DeclaredOwnerOfForm(Resolve(check.RejectsExpr), analysis);

    internal static (RejectionForm Form, string Owner)? DeclaredOwner(BoundCheck check, ModuleAnalysis analysis) =>
        (check.Rejects.Synthesized
            ? ReadsSynthesizedValue(check.Rejects)
            : TransitionRejections.ReadsAValue(check.Rejects.Syntax, analysis.Facts))
            ? null
            : DeclaredOwnerOfForm(Resolve(check.Rejects), analysis);

    private static (RejectionForm Form, string Owner)? DeclaredOwnerOfForm(RejectionForm? resolved, ModuleAnalysis analysis) =>
        resolved switch
        {
            { Owner: null } inline => (inline, string.Empty),
            { } form when WrittenOwner(form, analysis.RejectionScope) is { } owner
                => (form, OwnerKey(owner.DeclaringModule, owner.Name)),
            _ => null,
        };

    internal static bool ReadsSynthesizedValue(BoundExpr expr) => HirBinder.Unwrap(expr) switch
    {
        BoundCall call => ReadsSynthesizedValue(call.Callee),
        BoundMemberAccess => true,
        BoundFieldReference => true,
        BoundPath { Head: { } head, Parts.Length: > 0 } path => IsValueSymbol(head, path.Parts[0]),
        BoundReference { Symbol: { } symbol, Name: var name } => IsValueSymbol(symbol, name),
        _ => false,
    };

    private static bool IsValueSymbol(BoundSymbol symbol, string name) => symbol switch
    {
        BoundFieldSymbol => true,
        BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol
            or BoundPatternBinderSymbol or BoundForallBinderSymbol => name.Length > 0 && char.IsLower(name[0]),
        _ => false,
    };

    internal static string OwnerKey(string? module, string name) => $"{module}.{name}";

    internal static VariantDomain? ErrorDomainFor(string name, VariantDomainIndex index) =>
        DeclaredErrorDomainFor(name, index) ?? index.AliasRejectionsOf(name);

    internal static bool FieldHeaded(
        AstNode form, Func<string, bool> isField, Func<string, Binding.ScopeType?> fieldType, ModuleAnalysis analysis) =>
        (form is CallExpr call ? call.Target : form) is QualifiedIdentifierExpr { Parts.Count: >= 2 } path
        && isField(path.Parts[0])
        && Resolve(form) is { Owner: not null }
        && !Binding.ValueHeadedQualifiedNames.KeepsTheStaticReading(path.Parts, fieldType(path.Parts[0]), analysis);

    internal static VariantDomain? DeclaredErrorDomainFor(string name, VariantDomainIndex index)
    {
        if (index.DomainOf(name) is { } declared)
            return declared;
        foreach (var builtIn in VariantDomains.BuiltInErrorDomains)
            if (string.Equals(builtIn.Name, name, StringComparison.Ordinal))
                return builtIn;
        return null;
    }

    public static string LastSegment(string dotted)
    {
        var index = dotted.LastIndexOf('.');
        return index < 0 ? dotted : dotted.Substring(index + 1);
    }

    private static string? OwnerOf(IReadOnlyList<string> parts) =>
        parts.Count < 2 ? null : string.Join(".", parts.Take(parts.Count - 1));
}
