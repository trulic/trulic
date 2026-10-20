using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>Closes value-member access to members declared by Trulic.</summary>
internal static class MemberSurfaceAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module,
        SymbolTable symbols,
        IReadOnlyList<ModuleDecl> allModules,
        ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var emitContext = EmitContext.Build(allModules);
        var temporalMembers = TemporalMembers.Collect(module, analysis);
        var moduleLookup = UfcsRewriter.BuildModuleLookup(allModules);
        var builtInNamesOwnedInCSharp =
            VariantDomains.BuiltInNamesOwnedInCSharp(module, moduleLookup);
        var importedTypesByQualifier =
            CodeGen.ExpressionEmitter.BuildImportedTypesByQualifier(module, moduleLookup);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
            {
                var refusal = RefusalOf(
                    site, module, symbols, analysis, emitContext, temporalMembers,
                    builtInNamesOwnedInCSharp, importedTypesByQualifier);
                if (refusal is null) continue;
                // A whole map entry carries only its two fields; the message
                // describes it as the receiver rule does (#1143).
                if (EntryReceiver(site, refusal.Value.Member, analysis) is { } entry)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IntrinsicMemberReceiver,
                        $"'{refusal.Value.Member}' is not a member of {entry}. An entry carries only "
                        + "'Key' and 'Value', and every value carries 'text'.",
                        DiagnosticSeverity.Error,
                        refusal.Value.Location));
                    continue;
                }
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UndeclaredMember,
                    $"Member '{refusal.Value.Member}' is not declared for this value",
                    DiagnosticSeverity.Error,
                    refusal.Value.Location));
            }
        }
        return diagnostics;
    }

    /// <summary>The words for the receiver of the refused
    /// <paramref name="member"/> when it is a whole map entry, or null.</summary>
    private static string? EntryReceiver(BoundSite site, string member, ModuleAnalysis analysis)
    {
        var target = site.Node is CallExpr call ? call.Target : site.Node;
        AstNode? receiver = target switch
        {
            MemberAccessExpr access when access.MemberName == member => access.Object,
            QualifiedIdentifierExpr path when path.Parts.Skip(1).ToList().IndexOf(member) is var at and >= 0 =>
                at == 0
                    ? new IdentifierExpr(path.Parts[0], path.Location)
                    : new QualifiedIdentifierExpr([.. path.Parts.Take(at + 1)], path.Location),
            _ => null,
        };
        return receiver is not null
            && ExpressionTypes.ResolveBoundType(
                receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } bound
            && analysis.ResolveBaseType(bound)?.Base is { } resolved
            && MapEntry.Is(resolved)
                ? MapEntry.Describe(resolved, '\'')
                : null;
    }

    private static bool IsCandidate(AstNode node) => node is
        MemberAccessExpr
        or QualifiedIdentifierExpr { Parts.Count: >= 2 }
        or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    private static (string Member, SourceLocation Location)? RefusalOf(
        BoundSite site,
        ModuleDecl module,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        EmitContext emitContext,
        IReadOnlyDictionary<TemporalMembers.Site, TemporalMembers.Member> temporalMembers,
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> importedTypesByQualifier)
    {
        var (target, arguments, called) = site.Node switch
        {
            CallExpr call => (call.Target, call.Arguments, true),
            _ => (site.Node, (IReadOnlyList<AstNode>)Array.Empty<AstNode>(), false),
        };

        if (target is QualifiedIdentifierExpr qualified)
            return QualifiedRefusal(
                qualified, called, arguments, site, module, symbols, analysis, emitContext,
                temporalMembers, builtInNamesOwnedInCSharp, importedTypesByQualifier);

        if (target is not MemberAccessExpr member) return null;
        if (IntrinsicMemberCalls.IsReserved(member.MemberName)) return null;

        var receiver = ExpressionTypes.ResolveBoundType(
            member.Object, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (called)
        {
            // The undefined-reference rule owns names that resolve to no function.
            var function = symbols.ResolveFunction(member.MemberName)?.Declaration as FunctionDecl;
            if (function is null) return null;
            if (receiver is not null
                && ResolvesFunction(function, arguments.Count, receiver, analysis, emitContext))
                return null;
            return (member.MemberName, MemberLocation(member));
        }

        if (temporalMembers.ContainsKey(new TemporalMembers.Site(
                member.Location, member.End, 0)))
            return null;
        if (member.MemberName == "Value"
            && receiver is not null
            && analysis.ResolveBaseType(receiver) is { AliasHops: > 0 })
            return null;
        if (member.Object is IdentifierExpr id
            && StateMemberBelongsToAnotherOwner(id.Name, member.MemberName, site, module))
            return null;
        if (receiver is not null
            && analysis.ResolveBaseType(receiver) is { Base: var receiverBase }
            && MapEntry.FieldOf(receiverBase, member.MemberName) is not null)
            return null;
        if (EmitterUsesMappedBuiltInOwner(receiver, analysis, builtInNamesOwnedInCSharp))
            return (member.MemberName, MemberLocation(member));
        if (ExpressionTypes.ResolveDeclaredTypeRef(member, site.Scope, site.Types, analysis) is not null)
            return null;
        // The inner member is also a selected site. Report the first bad hop once.
        if (receiver is null
            && ExpressionTypes.ResolveMemberPath(member.Object, site.Scope, site.Types, analysis) is not null)
            return null;
        return (member.MemberName, MemberLocation(member));
    }

    private static (string Member, SourceLocation Location)? QualifiedRefusal(
        QualifiedIdentifierExpr path,
        bool called,
        IReadOnlyList<AstNode> arguments,
        BoundSite site,
        ModuleDecl module,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        EmitContext emitContext,
        IReadOnlyDictionary<TemporalMembers.Site, TemporalMembers.Member> temporalMembers,
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> importedTypesByQualifier)
    {
        var valueHead = site.Scope.ContainsKey(path.Parts[0]) || site.Binders.Contains(path.Parts[0]);
        // A Color Color variant, and the two readings of a wrapper's member,
        // which TRULIC2130 refuses.
        if (valueHead
            && (ColorColorCalls.VariantAndWrapperMember(
                    path.Parts, ValueHeadedQualifiedNames.HeadType(site, path.Parts[0]), analysis)
                || ValueHeadedQualifiedNames.IsColorColorVariant(
                    path.Parts, ValueHeadedQualifiedNames.HeadType(site, path.Parts[0]), analysis)))
            return null;
        var firstValueCount = 1;
        if (!valueHead)
        {
            if (analysis.HasTwoExampleRoots(path.Parts)) return null;
            var emittedParts = CodeGen.ExpressionEmitter.EmittedPathParts(
                path.Parts, analysis, importedTypesByQualifier);
            var emittedHead = emittedParts[0];
            var declaredStaticValue =
                DeclaredStaticValue(symbols, emittedHead, emittedParts.ElementAtOrDefault(1));
            // A declaration owns this path only when the emitter leaves its head on that
            // declaration. A mapped head with the same host member still targets the host.
            var emitterOwnsHead = declaredStaticValue
                && (CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(emittedHead) == emittedHead
                    || (builtInNamesOwnedInCSharp.Contains(emittedHead)
                        && CommonEmitter.NamesThisTierMapped.Contains(emittedHead)));
            if (SymbolTable.IsBuiltInTypeName(emittedHead)
                && !emitterOwnsHead)
            {
                var offset = path.Parts.Count - emittedParts.Count;
                if (RenderedSuffixRefusal(path, emittedParts, offset, site, analysis) is { } rendered)
                    return rendered;
                return StaticRefusal(
                    path, emittedParts, path.Parts.Count - emittedParts.Count,
                    called, declaredStaticValue, analysis);
            }
            firstValueCount = FirstValuePrefix(path, site, analysis);
            if (firstValueCount == 0) return null;
        }

        if (MappedReceiverRefusal(
                path, site, analysis, temporalMembers, builtInNamesOwnedInCSharp) is { } refusal)
            return refusal;
        if (ExpressionTypes.ResolveBoundType(
                path, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is not null)
            return null;
        if (valueHead
            && ValueHeadHasDeclarationType(path, site, analysis)
            && ExpressionTypes.ResolveDeclaredTypeRef(
                path,
                site.Scope.Where(pair => pair.Key != path.Parts[0]).ToDictionary(
                    pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                site.Types.Where(pair => pair.Key != path.Parts[0]).ToDictionary(
                    pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                analysis) is not null)
        {
            return null;
        }
        if (IntrinsicMemberCalls.IsReserved(path.Parts[^1])) return null;
        for (var count = firstValueCount + 1; count <= path.Parts.Count; count++)
        {
            if (temporalMembers.ContainsKey(new TemporalMembers.Site(
                    path.Location, path.End, count - 1)))
                continue;
            if (count == 2
                && StateMemberBelongsToAnotherOwner(path.Parts[0], path.Parts[1], site, module))
                continue;
            var prefix = new QualifiedIdentifierExpr([.. path.Parts.Take(count)], path.Location);
            if (count == path.Parts.Count && called)
            {
                var member = path.Parts[^1];
                if (IntrinsicMemberCalls.IsReserved(member)) return null;
                // A Color Color value keeps the static reading; a function that
                // answers the call too is TRULIC2130's.
                if (count == 2
                    && ColorColorCalls.StaticReading(
                        path.Parts[0], member, ValueHeadedQualifiedNames.HeadType(site, path.Parts[0]),
                        analysis) != ColorColorCalls.StaticMember.None)
                    return null;
                var function = symbols.ResolveFunction(member)?.Declaration as FunctionDecl;
                if (function is null) return null;
                var receiverPath = count == 2
                    ? (AstNode)new IdentifierExpr(path.Parts[0], path.Location)
                    : new QualifiedIdentifierExpr([.. path.Parts.Take(count - 1)], path.Location);
                var receiver = ExpressionTypes.ResolveBoundType(
                    receiverPath, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
                return receiver is not null
                       && ResolvesFunction(function, arguments.Count, receiver, analysis, emitContext)
                    ? null
                    : (member, SegmentLocation(path, count - 1));
            }
            // An intrinsic segment is the intrinsic rules' (TRULIC2122, 2118,
            // 2120). A member after one is judged over the type the binder
            // gives the path before it, as on a value (#1085). A segment whose
            // prefix has no such type is not judged; a later prefix the binder
            // types again (`.text`) is.
            if (IntrinsicMemberCalls.IsReserved(path.Parts[count - 1]))
                continue;
            if (path.Parts.Take(count - 1).Skip(firstValueCount).Any(IntrinsicMemberCalls.IsReserved))
            {
                var before = new QualifiedIdentifierExpr([.. path.Parts.Take(count - 1)], path.Location);
                if (ExpressionTypes.ResolveBoundType(
                        before, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is null)
                    continue;
                if (ExpressionTypes.ResolveBoundType(
                        prefix, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is null)
                    return (path.Parts[count - 1], SegmentLocation(path, count - 1));
                continue;
            }
            if (ExpressionTypes.ResolveDeclaredTypeRef(prefix, site.Scope, site.Types, analysis) is null)
                return (path.Parts[count - 1], SegmentLocation(path, count - 1));
        }
        return null;
    }

    private static bool ValueHeadHasDeclarationType(
        QualifiedIdentifierExpr path,
        BoundSite site,
        ModuleAnalysis analysis)
    {
        var head = new IdentifierExpr(path.Parts[0], path.Location);
        var valueType = ExpressionTypes.ResolveBoundType(
            head, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        var declarationType = analysis.BindType(TypeRef.Simple(path.Parts[0], path.Location));
        return valueType is not null
            && declarationType is not null
            && ModuleAnalysis.SameType(valueType, declarationType);
    }

    private static int FirstValuePrefix(
        QualifiedIdentifierExpr path,
        BoundSite site,
        ModuleAnalysis analysis)
    {
        for (var count = 2; count <= path.Parts.Count; count++)
        {
            var prefix = new QualifiedIdentifierExpr([.. path.Parts.Take(count)], path.Location);
            if (ExpressionTypes.ResolveDeclaredTypeRef(
                    prefix, site.Scope, site.Types, analysis) is not null)
                return count;
        }
        return 0;
    }

    private static bool DeclaredStaticValue(
        SymbolTable symbols,
        string head,
        string? member)
    {
        if (member is null) return false;
        var entry = symbols.ResolveType(head, includeErrorTypes: true);
        return entry?.Declaration switch
        {
            ShapeDecl shape => shape.Examples.Any(example => example.Name == member),
            EntityDecl entity => entity.Examples.Any(example => example.Name == member),
            _ => VariantDomains.DomainOf(entry, symbols)?.Declares(member) == true
        };
    }

    private static (string Member, SourceLocation Location)? MappedReceiverRefusal(
        QualifiedIdentifierExpr path,
        BoundSite site,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<TemporalMembers.Site, TemporalMembers.Member> temporalMembers,
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp)
    {
        for (var index = 1; index < path.Parts.Count; index++)
        {
            if (IntrinsicMemberCalls.UniversalProjection(path.Parts[index]))
                continue;
            if (temporalMembers.ContainsKey(new TemporalMembers.Site(
                    path.Location, path.End, index)))
                continue;
            var receiver = index == 1
                ? (AstNode)new IdentifierExpr(path.Parts[0], path.Location)
                : new QualifiedIdentifierExpr([.. path.Parts.Take(index)], path.Location);
            var receiverType = ExpressionTypes.ResolveBoundType(
                receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
            if (path.Parts[index] == "Value"
                && receiverType is not null
                && analysis.ResolveBaseType(receiverType) is { AliasHops: > 0 })
            {
                continue;
            }
            if (receiverType is not null
                && analysis.ResolveBaseType(receiverType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var kind }
                && ((IntrinsicMemberCalls.IsReserved(path.Parts[index])
                     && (IntrinsicReceivers.JudgedKinds.Contains(kind) || kind == IntrinsicReceivers.Bytes))
                    || TemporalMembers.Of(kind, path.Parts[index]) is not null))
            {
                continue;
            }
            if (EmitterUsesMappedBuiltInOwner(
                    receiverType, analysis, builtInNamesOwnedInCSharp))
            {
                return (path.Parts[index], SegmentLocation(path, index));
            }
        }
        return null;
    }

    private static bool EmitterUsesMappedBuiltInOwner(
        BoundType? receiver,
        ModuleAnalysis analysis,
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp)
    {
        var resolved = receiver is null ? null : analysis.ResolveBaseType(receiver);
        // The emitter reads a field through an alias over a shape or an
        // entity on the base it wraps (#1209), so the base is judged.
        if (resolved is { AliasHops: > 0 })
        {
            if (analysis.DeclarationOf(resolved.Base)?.Declaration is not (ShapeDecl or EntityDecl))
                return true;
            receiver = resolved.Base;
        }

        if (receiver?.Identity is not BoundTypeIdentity.Declared declared
            || !SymbolTable.IsBuiltInTypeName(declared.Name, includeErrorTypes: true)
            || CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(declared.Name)
                == declared.Name)
        {
            return false;
        }

        if (analysis.DeclarationOf(receiver)?.Declaration is TraitDecl)
            return false;

        return !builtInNamesOwnedInCSharp.Contains(declared.Name)
            || !CommonEmitter.NamesThisTierMapped.Contains(declared.Name);
    }

    private static (string Member, SourceLocation Location)? StaticRefusal(
        QualifiedIdentifierExpr path,
        IReadOnlyList<string> parts,
        int sourceOffset,
        bool called,
        bool declaredStaticValue,
        ModuleAnalysis analysis)
    {
        var head = parts[0];

        // These owners validate their complete static surface and provide the
        // more specific constructor diagnostics.
        if (!declaredStaticValue
            && (BuiltInConstructors.Of(head) is not null || head == "Bytes"))
            return null;

        if (parts.Count < 2) return null;
        var member = parts[1];
        if (called)
        {
            if (parts.Count == 2
                && (CodeGen.ExpressionEmitter.IntrinsicConstructorNames.Contains((head, member))
                    || analysis.CallReturnTypeRef(path) is not null))
                return null;
            return (parts[^1], SegmentLocation(path, sourceOffset + parts.Count - 1));
        }

        var legalValue = CodeGen.ExpressionEmitter.IntrinsicValueDenotes(head, member) is not null
            || BuiltInVariant(head, member);
        if (!legalValue)
            return (member, SegmentLocation(path, sourceOffset + 1));

        for (var index = 2; index < parts.Count; index++)
            if (!IntrinsicMemberCalls.IsReserved(parts[index]))
                return (parts[index], SegmentLocation(path, sourceOffset + index));
        return null;
    }

    /// <summary>
    /// A name after the RENDERING of a built-in constructor value —
    /// <c>Zone.Utc.text.Unknown</c> — that the <c>String</c> path does not
    /// declare. Every segment after <c>.text</c> is a member of that string
    /// (#809), so it is judged as on a value (#1036). An intrinsic segment is
    /// the intrinsic rules'. Any other segment must type over the path before
    /// it, which is what <c>s.text.Unknown</c> asks of a value. A receiver the
    /// binder does not type is not judged.
    /// <see cref="BuiltInConstructorAnalyzer"/> no longer refuses this suffix,
    /// so without this reading it reached the host.
    /// </summary>
    private static (string Member, SourceLocation Location)? RenderedSuffixRefusal(
        QualifiedIdentifierExpr path,
        IReadOnlyList<string> parts,
        int sourceOffset,
        BoundSite site,
        ModuleAnalysis analysis)
    {
        if (parts.Count < 4
            || BuiltInConstructors.Named(parts[0], parts[1]) is not { IsValue: true }
            || !IntrinsicMemberCalls.UniversalProjection(parts[2]))
        {
            return null;
        }
        for (var index = 3; index < parts.Count; index++)
        {
            // Determined, or absent: a receiver the binder cannot type is not
            // judged, so a false refusal cannot come from a gap in the binder.
            if (Typed(index) is null) return null;
            if (IntrinsicMemberCalls.IsReserved(parts[index])) continue;
            if (Typed(index + 1) is null)
                return (parts[index], SegmentLocation(path, sourceOffset + index));
        }
        return null;

        BoundType? Typed(int count) => ExpressionTypes.ResolveBoundType(
            new QualifiedIdentifierExpr([.. path.Parts.Take(sourceOffset + count)], path.Location),
            site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
    }

    private static bool BuiltInVariant(string head, string member) =>
        VariantDomains.BuiltInUnionDomains
            .Concat(VariantDomains.BuiltInErrorDomains)
            .Any(domain => domain.Name == head && domain.Declares(member));

    private static SourceLocation MemberLocation(MemberAccessExpr member) =>
        member.Object.End is { } end && end.Line == member.Location.Line
            ? new SourceLocation(end.Line, end.Column + 1)
            : member.Location;

    private static SourceLocation SegmentLocation(QualifiedIdentifierExpr path, int index) =>
        new(path.Location.Line,
            path.Location.Column + path.Parts.Take(index).Sum(part => part.Length + 1));

    /// <summary>
    /// Whether a member of <c>state</c> answers to an owner other than this
    /// one. Two cases, and they are opposite.
    /// <para>
    /// Inside a <c>when</c> handler the accumulator IS a value, and its fields
    /// are the ones the projection's <c>init</c> block assigns — a state shape
    /// the module need not declare — so a member that block assigns is declared
    /// by Trulic after all.
    /// </para>
    /// <para>
    /// Inside the <c>init</c> block the IMPLICIT accumulator is not a value at
    /// all (see <see cref="Binding.CodeRootKind.ProjectionInit"/>), so
    /// <see cref="UndefinedReferenceAnalyzer"/> refuses the name and owns the
    /// whole construct. A member refusal beside it would name a field the state
    /// shape does declare, which is why this decline is not left to the type
    /// resolution above. The two owners align exactly: that analyzer refuses the
    /// name only while it is UNBOUND, which is when this one stands aside.
    /// </para>
    /// <para>
    /// So the position alone does not decide. An author may bind <c>state</c>
    /// inside <c>init</c> — a <c>match</c> arm payload, a lambda parameter — and
    /// then it is an ordinary value whose members this analyzer owns.
    /// <see cref="BoundSite.Binders"/> is the instrument its own remarks
    /// prescribe for a declining branch, because it answers "is this name bound
    /// HERE" at the site rather than for the root.
    /// An unbound receiver in a lowered <c>verify</c> row stays refused
    /// here on purpose, which <c>VerifyRowStateScopeTests</c> holds in both
    /// directions.
    /// </para>
    /// <para>
    /// The <c>init</c> block is matched by LOCATION, because
    /// <see cref="BoundSite.Root"/> can be a reconstructed tree.
    /// </para>
    /// </summary>
    private static bool StateMemberBelongsToAnotherOwner(
        string receiver,
        string member,
        BoundSite site,
        ModuleDecl module)
    {
        if (receiver != "state")
            return false;
        var projections = module.Declarations.OfType<ProjectionDecl>().ToList();
        if (!site.Binders.Contains(receiver)
            && projections.Any(candidate => candidate.InitBlock.Location == site.Root.Location))
            return true;
        if (!site.Scope.TryGetValue(receiver, out var stateType))
            return false;
        var projection = projections.SingleOrDefault(candidate => candidate.Name == stateType);
        return projection?.InitBlock.TrailingExpr is ConstructExpr init
            && init.Assignments.Any(assignment =>
                assignment.Path.Count > 0 && assignment.Path[0] == member);
    }

    private static bool ResolvesFunction(
        FunctionDecl function,
        int explicitArgumentCount,
        BoundType receiver,
        ModuleAnalysis analysis,
        EmitContext emitContext)
    {
        if (function.Params.Count != explicitArgumentCount + 1
            || analysis.BindType(function.Params[0].Type) is not { } slot)
            return false;

        var traits = analysis.ResolvedDeclarationOf(receiver)?.Declaration switch
        {
            ShapeDecl shape => shape.TraitImpls,
            EntityDecl entity => entity.TraitImpls,
            _ => (IReadOnlyList<TypeRef>)Array.Empty<TypeRef>(),
        };
        var ownedMatch = ModuleAnalysis.SameType(receiver, slot)
            || traits.Select(analysis.BindType).Any(trait => trait is not null && ModuleAnalysis.SameType(trait, slot));
        return ownedMatch
            && UfcsRewriter.ResolvesOnReceiver(function, receiver.Type, traits, emitContext);
    }
}
