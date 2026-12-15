using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal static class IntrinsicOperations
{
    internal readonly record struct Site(SourceLocation Location, SourceLocation? End);

    internal sealed record Attempt(
        MemberAccessExpressionSyntax Member,
        IReadOnlyList<SyntaxView> Arguments,
        bool Called,
        IReadOnlyList<IntrinsicCallSignature> Named,
        IntrinsicCallSignature? Signature,
        CollectionOperationContract? CollectionContract,
        BoundType? Receiver,
        ResolvedBoundIntrinsicReceiver? ResolvedReceiver,
        ResolvedBoundCollectionReceiver? ResolvedCollectionReceiver,
        IReadOnlyList<BoundType?> ArgumentSlots,
        IReadOnlyList<BoundType?> ArgumentTypes,
        IReadOnlyList<BoundTypeConversion?> Conversions)
    {
        public int AliasHops =>
            ResolvedReceiver?.AliasHops ?? ResolvedCollectionReceiver?.AliasHops ?? 0;

        public bool IsKnown =>
            (Signature is not null
             && (Called || Signature.AllowsProperty)
             && ResolvedReceiver is not null)
            || (CollectionContract is not null
                && IntrinsicCallSignatures.Accepts(CollectionContract, Arguments.Count)
                && (Called || CollectionContract.AllowsProperty)
                && ResolvedCollectionReceiver is not null);

        public bool IsAccepted =>
            (Signature is not null
             && (Called || Signature.AllowsProperty)
             && ResolvedReceiver is not null
             && ArgumentSlots.Count == ArgumentTypes.Count
             && ArgumentSlots.Zip(ArgumentTypes, (slot, value) => slot is not null && value is not null)
                 .All(known => known)
             && Conversions.All(conversion => conversion is not null))
            || (CollectionContract is not null
                && IntrinsicCallSignatures.Accepts(CollectionContract, Arguments.Count)
                && (Called || CollectionContract.AllowsProperty)
                && ResolvedCollectionReceiver is not null);
    }

    internal sealed record Found(
        IntrinsicCallSignature? Signature,
        CollectionOperationContract? CollectionContract,
        ResolvedBoundIntrinsicReceiver? Receiver,
        ResolvedBoundCollectionReceiver? CollectionReceiver,
        IReadOnlyList<BoundType?> ArgumentSlots,
        IReadOnlyList<BoundTypeConversion?> Conversions,
        bool HasCompletePlan)
    {
        public string Name => Signature?.Name ?? CollectionContract!.Name;
        public int AliasHops => Receiver?.AliasHops ?? CollectionReceiver!.AliasHops;
        public int ElementAliasHops => Receiver?.ElementAliasHops ?? 0;
    }

    public static IReadOnlyDictionary<Site, Found> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var found = new Dictionary<Site, Found>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            Record(root, analysis, found);
        return found;
    }

    public static IReadOnlyDictionary<Site, Found> Collect(ExpressionRoot root, ModuleAnalysis analysis)
    {
        var found = new Dictionary<Site, Found>();
        Record(root, analysis, found);
        return found;
    }

    private static void Record(ExpressionRoot root, ModuleAnalysis analysis, Dictionary<Site, Found> found)
    {
        foreach (var site in HirReader.After.CollectMemberOperations(root, analysis, IsCandidate))
        {
            var attempt = Resolve(site, analysis);
            if (attempt is not { IsKnown: true }) continue;
            found[new Site(site.Node.Location, site.Node.End)] = new Found(
                attempt.Signature,
                attempt.CollectionContract,
                attempt.ResolvedReceiver,
                attempt.ResolvedCollectionReceiver,
                attempt.ArgumentSlots,
                attempt.Conversions,
                attempt.IsAccepted);
        }
    }

    public static IReadOnlyDictionary<Site, Found> ForEmission(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Collect(module, ModuleAnalysis.Build(module, allModules));

    private static bool IsCandidate(SyntaxView node) => node is
        MemberAccessExpressionSyntax
        or QualifiedNameExpressionSyntax { Parts.Count: >= 2 }
        or CallExpressionSyntax { Target: MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax { Parts.Count: >= 2 } };

    public static Attempt? Resolve(BoundSite site, ModuleAnalysis analysis)
    {
        var (target, arguments, called) = site.Node switch
        {
            CallExpressionSyntax { Target: { } callTarget } call => (callTarget, call.Arguments, true),
            _ => (site.Node, (IReadOnlyList<SyntaxView>)Array.Empty<SyntaxView>(), false),
        };
        var member = HirReader.After.ResolveMemberPath(target, site.Scope, site.Types, site.BoundTypes, analysis);
        if (member is null || member.MemberName is not { } memberName || member.Object is not { } obj) return null;
        var named = IntrinsicCallSignatures.Named(memberName);
        var collection = IntrinsicCallSignatures.CollectionOperation(memberName);
        if (named.Count == 0 && collection is null) return null;
        var receiver = IntrinsicReceivers.DottedReceiverOf(target, analysis) ?? HirReader.After.Read(
            obj, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (receiver is not null && analysis.DeclaresMember(receiver, memberName)) return null;
        var signature = named.FirstOrDefault(candidate => candidate.Arity == arguments.Count);
        var resolvedReceiver = receiver is null || signature is null
            ? null
            : IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis);
        var resolvedCollection = receiver is null || collection is null
            ? null
            : IntrinsicCallSignatures.ResolveCollectionReceiver(collection, receiver, analysis);
        var slots = signature is null
            ? Array.Empty<BoundType?>()
            : IntrinsicCallSignatures.ArgumentSlots(signature, resolvedReceiver, analysis);
        var argumentTypes = arguments.Select(argument => HirReader.After.Read(
            argument, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders)).ToList();
        var conversions = slots.Select((slot, i) =>
            slot is null || i >= argumentTypes.Count || argumentTypes[i] is not { } value ? null
            : ConversionLattice.Spelling(
                  analysis.Facts.ConversionChecked(arguments[i], value, slot)
                  ?? ConversionLattice.Between(value, slot, analysis), value, slot, analysis)
              ?? (IntrinsicCallSignatures.ConstantSpellsSlot(arguments[i], slot, analysis)
                  ? ConversionLattice.Spelling(Conversion.None.Instance, slot, slot, analysis)
                  : null)).ToList();
        return new Attempt(
            member, arguments, called, named, signature, collection,
            receiver, resolvedReceiver, resolvedCollection,
            slots, argumentTypes, conversions);
    }
}
