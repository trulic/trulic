using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal readonly record struct RejectionForm(
    string Variant,
    string? Owner,
    IReadOnlyList<SyntaxView>? PositionalPayload,
    IReadOnlyList<FieldAssignmentSyntax>? NamedPayload)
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
    VariantCase? Member)
{
    public bool IsResolved => Kind == RejectionTargetKind.Resolved;
}

internal readonly record struct RejectionScope(
    VariantDomainIndex Domains, ImportBindings Bindings)
{
    public static RejectionScope For(
        ParsedModule module, IReadOnlyList<ParsedModule> importedModules)
    {
        var scope = new List<ParsedModule>(importedModules.Count + 1) { module };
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
    public static string? Spelling(CheckClauseSyntax check, string owner) =>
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

    public static RejectionForm? Resolve(SyntaxNode? node) => Resolve(SyntaxView.Of(node));

    public static RejectionForm? Resolve(SyntaxView? node)
    {
        switch (node)
        {
            case ParenthesizedExpressionSyntax paren:
                return Resolve(paren.Expression);

            case NameExpressionSyntax { Name: { } name }:
                return new RejectionForm(name, null, null, null);

            case QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts }:
                return new RejectionForm(
                    parts[parts.Count - 1],
                    OwnerOf(parts),
                    null,
                    null);

            case CallExpressionSyntax { Target: NameExpressionSyntax or QualifiedNameExpressionSyntax } call
                when Resolve(call.Target) is { } target:
                return target with { PositionalPayload = call.Arguments };

            case ConstructExpressionSyntax { Type.Name: { } typeName } construct:
                {
                    var parts = typeName.Split('.');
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
                return target with { PositionalPayload = call.Arguments.Select(argument => argument.View).OfType<SyntaxView>().ToArray() };

            case BoundRecord { Written.Head.Length: > 0 } record:
                {
                    var parts = record.Written.Head.Split('.');
                    return new RejectionForm(
                        parts[parts.Length - 1],
                        OwnerOf(parts),
                        null,
                        record.Fields.Select(field => field.View).OfType<FieldAssignmentSyntax>().ToArray());
                }

            default:
                return null;
        }
    }

    public static string? VariantOf(SyntaxView? node) => Resolve(node)?.Variant;

    public static string? VariantOf(BoundExpr expr) => Resolve(expr)?.Variant;

    /// <summary>The kind and the owner that <see cref="Resolve(SyntaxView?)"/> reads from the written rejection
    /// <paramref name="node"/>; null when it reads none.</summary>
    public static (string Variant, string? Owner)? ResolveWritten(SyntaxView? node) => node switch
    {
        ParenthesizedExpressionSyntax paren => ResolveWritten(paren.Expression),
        NameExpressionSyntax { Name: { } name } => (name, null),
        QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => (parts[parts.Count - 1], OwnerOf(parts)),
        CallExpressionSyntax { Target: NameExpressionSyntax or QualifiedNameExpressionSyntax } call
            => ResolveWritten(call.Target),
        ConstructExpressionSyntax { Type.Name: { } type } => LastAndOwner(type.Split('.')),
        _ => null,
    };

    private static (string Variant, string? Owner) LastAndOwner(string[] parts) =>
        (parts[parts.Length - 1], OwnerOf(parts));

    public static IReadOnlyList<SyntaxView>? PayloadOf(RejectionForm form, RejectionKind kind)
    {
        if (kind.Variant.Fields.Count == 0) return [];
        if (form.PositionalPayload is { } positional)
            return positional.Count == kind.Variant.Fields.Count ? positional : null;
        if (form.NamedPayload is not { } named) return null;
        var payload = new List<SyntaxView>();
        foreach (var field in kind.Variant.Fields)
        {
            var values = named.Where(value => value.Path.Count == 1 && value.Path[0] == field.Name).ToArray();
            if (values.Length != 1 || values[0].Value is not { } val) return null;
            payload.Add(val);
        }
        return payload;
    }

    public static string? IdentityOf(SyntaxView? node, RejectionScope scope) =>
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

    public static RejectionForm? ResolveNamed(SyntaxView? node) =>
        Resolve(node) ?? (node is CallExpressionSyntax call ? ResolveNamed(call.Target) : null);

    public static RejectionForm? ResolveNamed(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        return Resolve(unwrapped) ?? (unwrapped is BoundCall call ? ResolveNamed(call.Callee) : null);
    }

    public static bool IsMalformedApplication(SyntaxView? node) =>
        node is CallExpressionSyntax call && Resolve(call) is null && NamesAMember(call.Target);

    public static bool IsMalformedApplication(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        return unwrapped is BoundCall call && Resolve(call) is null && NamesAMember(call.Callee);
    }

    private static bool NamesAMember(SyntaxView? node) => node switch
    {
        NameExpressionSyntax or QualifiedNameExpressionSyntax => true,
        CallExpressionSyntax call => NamesAMember(call.Target),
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
        SyntaxView? node, string? declaredChannel, RejectionScope scope) =>
        ResolveTargetForm(Resolve(node), declaredChannel, scope);

    public static RejectionTarget ResolveTarget(
        BoundExpr expr, string? declaredChannel, RejectionScope scope) =>
        ResolveTargetForm(Resolve(expr), declaredChannel, scope);

    public static RejectionTarget ResolveTarget(SyntaxView? node, ChannelSet channels, RejectionScope scope) =>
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

    internal static (RejectionForm Form, string Owner)? DeclaredOwner(CheckClauseSyntax check, ModuleAnalysis analysis) =>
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
        SyntaxView? form, Func<string, bool> isField, Func<string, Binding.ScopeType?> fieldType, ModuleAnalysis analysis) =>
        (form is CallExpressionSyntax call ? call.Target : form) is QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path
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
