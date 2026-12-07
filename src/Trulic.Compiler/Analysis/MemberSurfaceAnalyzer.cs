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
        ModuleAnalysis analysis,
        ISet<SourceLocation>? refusedHeads = null,
        Func<AstNode, bool>? followsARefusedPattern = null,
        ISet<SourceLocation>? reportedMembers = null)
    {
        var diagnostics = new List<Diagnostic>();
        var emitContext = EmitContext.Build(allModules);
        var temporalMembers = TemporalMembers.Collect(module, analysis);
        var moduleLookup = UfcsRewriter.BuildModuleLookup(allModules);
        var builtInNamesOwnedInCSharp =
            VariantDomains.BuiltInNamesOwnedInCSharp(module, moduleLookup);
        var importedTypesByQualifier =
            CodeGen.ExpressionEmitter.BuildImportedTypesByQualifier(module, moduleLookup);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
            {
                if (refusedHeads?.Contains(site.Node.Location) == true) continue;
                // A name a refused pattern leaves unread has no type to read a
                // member of; the refusal is the one mistake (§3.5.3).
                if (followsARefusedPattern is not null && followsARefusedPattern(ReceiverRoot(site.Node))) continue;
                var refusal = RefusalOf(
                    site, module, symbols, analysis, emitContext, temporalMembers,
                    builtInNamesOwnedInCSharp, importedTypesByQualifier);
                if (refusal is null) continue;
                var receiver = ReceiverRoot(site.Node);
                // A `let` its open type argument leaves without a type (§3.15.3)
                // keeps a partial one: a member that type declares follows from
                // the hole, and so does a read past it; a member it does not
                // declare (`q.Zz`) is a mistake of its own. So is one that the
                // holder of a list, option or branch of lists over a sibling
                // refusal does not declare (`m.Nope`), as on a map.
                var typelessLet = analysis.Typed.SymbolOf(receiver) is Symbol.Let { Statement: var let }
                    && analysis.Typed.TypeOf(receiver) is null && analysis.Typed.FollowsARefusedPattern(let)
                    ? let : null;
                var undeclared = typelessLet is not null && UndeclaredOffTheName(
                    site, receiver, typelessLet, refusal.Value.Member, refusal.Value.Location, analysis);
                if (typelessLet is not null && !undeclared) continue;
                // A value whose type names a declaration of a module this one
                // does not import has no members here; the undefined type is
                // the one mistake (#1365).
                if (ReadsAnUnimportedType(receiver, refusal.Value, site, module, symbols, allModules, analysis)) continue;
                var binding = analysis.Typed.LetReadBy(receiver);
                if (analysis.Typed.TypeOf(binding ?? receiver) is null
                    && !(undeclared && NamesItsHolder(typelessLet!.Value))
                    && analysis.Typed.HasSiblingRefusalBelow(receiver, analysis))
                    continue;
                // A member read off a value member written as a call, or off
                // an old spelling (`xs.head().Value`), follows the spelling
                // rule's report, which is the one mistake (#1249).
                if (MemberSpellings.ReadsAfterASpellingReport(
                        site.Node, called => IntrinsicCallAnalyzer.QualifiedCallReadsAValue(called, site, analysis)))
                    continue;
                // A member renamed by #1249 names its new spelling, and the fix.
                // A path the parser built for an expectation (`Items.length: > 2`
                // reads `Items.length > 2`) stands where its comparison does,
                // not where its names are written: the expectation rule reports
                // those, at the name.
                if (MemberSpellings.CurrentOf(refusal.Value.Member) is not null)
                {
                    if (site.Node.End is not null)
                        diagnostics.Add(MemberSpellings.OldSpelling(refusal.Value.Member, refusal.Value.Location));
                    continue;
                }
                // A whole map entry carries only its two fields; the message
                // describes it as the receiver rule does (#1143).
                if (EntryReceiver(site, refusal.Value.Member, refusal.Value.Location, analysis) is { } entry)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IntrinsicMemberReceiver,
                        $"'{refusal.Value.Member}' is not a member of {entry}. An entry carries only "
                        + "'Key' and 'Value', and every value carries 'Text'.",
                        DiagnosticSeverity.Error,
                        refusal.Value.Location));
                    continue;
                }
                // `.Value` on an `Option` or a `Result` is OptionPresence's
                // refusal (#1360).
                if (refusal.Value.Member == "Value"
                    && ReceiverOf(site, "Value", refusal.Value.Location, analysis)?.Base.Identity is
                        BoundTypeIdentity.BuiltIn { Name: "Option" or "Result" })
                    continue;
                // A member another rule already refused on this path is the
                // one mistake (UndefinedReferenceAnalyzer, a case's member).
                if (reportedMembers is not null && StandsOn(reportedMembers, site.Node, refusal.Value.Location))
                    continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UndeclaredMember,
                    $"Member '{refusal.Value.Member}' is not declared for this value",
                    DiagnosticSeverity.Error,
                    refusal.Value.Location));
            }
        }
        return diagnostics;
    }

    /// <summary>Whether the refused <paramref name="member"/> is read directly off
    /// <paramref name="name"/>, the read of <paramref name="let"/>, and the partial
    /// type the name keeps declares no such field: the shape or entity its value
    /// builds (<c>W</c> for <c>W { X: [Opt2.Nil] }</c>), or the type its scope
    /// holds.</summary>
    private static bool UndeclaredOffTheName(
        BoundSite site, AstNode name, LetStatement let, string member, SourceLocation location, ModuleAnalysis analysis)
    {
        var target = site.Node is CallExpr call ? call.Target : site.Node;
        var direct = target switch
        {
            MemberAccessExpr access => access.MemberName == member && ReferenceEquals(access.Object, name),
            QualifiedIdentifierExpr path => SegmentOf(path, member, location) == 1,
            _ => false,
        };
        var partial = let.Value is ConstructExpr construct ? construct.Type
            : site.Types.TryGetValue(let.Name, out var scoped) ? scoped
            : null;
        return direct && !(partial is not null && analysis.ConstructFields(partial)?.Any(field => field.Name == member) == true);
    }

    // A list, a `Some`, a construction, or a branch of them, names its holder;
    // an item read off another name (`q[0]`) does not.
    private static bool NamesItsHolder(AstNode value) => value is ListExpr or SomeExpr or ConstructExpr
        || ResultFlow.Branches(value) && Typer.BranchResults(value).All(NamesItsHolder);

    /// <summary>Whether a refusal in <paramref name="reported"/> stands at
    /// <paramref name="at"/> or on another segment of the dotted path the
    /// site refuses (the site itself, or a call's target): never in a receiver
    /// or an argument, whose refusal is another mistake.</summary>
    private static bool StandsOn(ISet<SourceLocation> reported, AstNode node, SourceLocation at) =>
        reported.Contains(at)
        || node switch
        {
            QualifiedIdentifierExpr path => path,
            CallExpr { Target: QualifiedIdentifierExpr target } => target,
            _ => null,
        } is { End: { } end } refused
        && reported.Any(place =>
            (place.Line, place.Column).CompareTo((refused.Location.Line, refused.Location.Column)) >= 0
            && (place.Line, place.Column).CompareTo((end.Line, end.Column)) < 0);

    /// <summary>The words for the receiver of the refused
    /// <paramref name="member"/> when it is a whole map entry, or null.</summary>
    private static string? EntryReceiver(
        BoundSite site, string member, SourceLocation location, ModuleAnalysis analysis) =>
        ReceiverOf(site, member, location, analysis)?.Base is { } resolved && MapEntry.Is(resolved)
            ? MapEntry.Describe(resolved, '\'')
            : null;

    /// <summary>The resolved type of the receiver of the refused
    /// <paramref name="member"/>, or null where the binder types none.</summary>
    private static ResolvedBoundType? ReceiverOf(
        BoundSite site, string member, SourceLocation location, ModuleAnalysis analysis)
    {
        var target = site.Node is CallExpr call ? call.Target : site.Node;
        AstNode? receiver = target switch
        {
            MemberAccessExpr access when access.MemberName == member => access.Object,
            QualifiedIdentifierExpr path when SegmentOf(path, member, location) is var at and >= 1 =>
                at == 1
                    ? new IdentifierExpr(path.Parts[0], path.Location)
                    : new QualifiedIdentifierExpr([.. path.Parts.Take(at)], path.Location),
            _ => null,
        };
        return receiver is not null
            && ExpressionTypes.Read(
                receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } bound
                ? analysis.ResolveBaseType(bound)
                : null;
    }

    /// <summary>The index of the refused segment of a path: the one written
    /// at <paramref name="location"/>, or else the first that spells
    /// <paramref name="member"/>; -1 where none does.</summary>
    private static int SegmentOf(QualifiedIdentifierExpr path, string member, SourceLocation location)
    {
        var first = -1;
        for (var index = 1; index < path.Parts.Count; index++)
        {
            if (path.Parts[index] != member) continue;
            if (SegmentLocation(path, index) == location) return index;
            if (first < 0) first = index;
        }
        return first;
    }

    /// <summary>Whether the member read <paramref name="refusal"/> at
    /// <paramref name="receiver"/> follows only from a name another module
    /// declares and this one does not import
    /// (<see cref="ImportSuggestions.IsUnimported(string, ModuleDecl, SymbolTable, IEnumerable{ModuleDecl}, ImportSuggestions.NameKind)"/>):
    /// the receiver is a construction or a call of such a name, a parameter
    /// or <c>let</c> whose written type or value is one, or a record of this
    /// module whose refused field is written with such a type. A member read
    /// directly off the value (<c>xs.Lenght</c>) follows only from its type's
    /// own name: the members of <c>List&lt;Line&gt;</c> do not depend on
    /// <c>Line</c>, so a misspelt one is still reported. A read further down
    /// (<c>b.V.Price</c> over <c>Box&lt;Line&gt;</c>) follows from a type
    /// argument too.</summary>
    private static bool ReadsAnUnimportedType(
        AstNode receiver, (string Member, SourceLocation Location) refusal, BoundSite site, ModuleDecl module, SymbolTable symbols,
        IReadOnlyList<ModuleDecl> allModules, ModuleAnalysis analysis)
    {
        bool Unimported(TypeRef? type) =>
            type is not null
            && (ImportSuggestions.IsUnimported(type.Name, module, symbols, allModules) || type.TypeArgs.Any(Unimported));
        var refused = refusal.Member;
        var direct = FirstMemberLocation(site.Node) is { } first && first.Equals(refusal.Location);
        bool Written(TypeRef? type) =>
            direct
                ? type is not null && ImportSuggestions.IsUnimported(type.Name, module, symbols, allModules)
                : Unimported(type);
        bool Made(AstNode? value) => value switch
        {
            ConstructExpr built => Unimported(built.Type),
            CallExpr { Target: IdentifierExpr callee } => ImportSuggestions.IsUnimported(
                callee.Name, module, symbols, allModules, ImportSuggestions.NameKind.Function),
            _ => false,
        };
        if (Made(receiver))
            return true;
        if (analysis.Typed.LetReadBy(receiver) is { } let)
            return Written(let.TypeAnnotation) || Made(let.Value);
        if (analysis.Typed.TypeOf(receiver)?.Identity is BoundTypeIdentity.Declared { } owner
            && string.Equals(owner.ModuleName, module.Name, StringComparison.Ordinal)
            && module.Declarations.Any(declaration => declaration switch
            {
                ShapeDecl shape => shape.Name == owner.Name && shape.Fields.Any(f => f.Name == refused && Unimported(f.Type)),
                EntityDecl entity => entity.Name == owner.Name && entity.Fields.Any(f => f.Name == refused && Unimported(f.Type)),
                _ => false,
            }))
            return true;
        var head = receiver switch
        {
            IdentifierExpr identifier => identifier.Name,
            QualifiedIdentifierExpr path => path.Parts[0],
            _ => null,
        };
        return head is not null && site.Types.TryGetValue(head, out var declared) && Written(declared);
    }

    /// <summary>Where a site reads its first member off its root value: the
    /// first <c>V</c> in <c>b.V.V</c>, whether written as one dotted name or as
    /// a chain of member reads. The refusal is direct only at that place.</summary>
    private static SourceLocation? FirstMemberLocation(AstNode node)
    {
        var receiver = node is CallExpr call ? call.Target : node;
        MemberAccessExpr? first = null;
        while (receiver is MemberAccessExpr access)
        {
            first = access;
            receiver = access.Object;
        }
        if (receiver is QualifiedIdentifierExpr { Parts.Count: >= 2 } path)
            return SegmentLocation(path, 1);
        return first is null ? null : MemberLocation(first);
    }

    /// <summary>The value at the root of a member site's receiver chain:
    /// <c>i</c> in <c>i.In.A</c>. Whether it follows from a refused pattern
    /// is the typed table's answer, which the caller supplies
    /// (<see cref="TypedModule.FollowsARefusedPattern"/>).</summary>
    private static AstNode ReceiverRoot(AstNode node)
    {
        var receiver = node is CallExpr call ? call.Target : node;
        while (receiver is MemberAccessExpr access)
            receiver = access.Object;
        return receiver;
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

        var receiver = ExpressionTypes.Read(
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
        if (receiver is not null
            && analysis.ResolveBaseType(receiver) is { Base: var receiverBase }
            && MapEntry.FieldOf(receiverBase, member.MemberName) is not null)
            return null;
        if (EmitterUsesMappedBuiltInOwner(receiver, analysis, builtInNamesOwnedInCSharp))
            return (member.MemberName, MemberLocation(member));
        if (ExpressionTypes.Read(member, site.Scope, site.Types, null, analysis) is not null)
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

        // An unanswered call's final segment is the call rule's; the mapped
        // receiver still judges the value prefixes that call reads.
        var mappedMemberCount = path.Parts.Count
            - (called && symbols.ResolveFunction(path.Parts[^1])?.Declaration is not FunctionDecl ? 1 : 0);
        if (MappedReceiverRefusal(
                path, site, analysis, temporalMembers, builtInNamesOwnedInCSharp, mappedMemberCount) is { } refusal)
            return refusal;
        if (ExpressionTypes.Read(
                path, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is not null)
            return null;
        if (IntrinsicMemberCalls.IsReserved(path.Parts[^1])) return null;
        for (var count = firstValueCount + 1; count <= path.Parts.Count; count++)
        {
            if (temporalMembers.ContainsKey(new TemporalMembers.Site(
                    path.Location, path.End, count - 1)))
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
                var receiver = ExpressionTypes.Read(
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
            // types again (`.Text`) is.
            if (IntrinsicMemberCalls.IsReserved(path.Parts[count - 1]))
                continue;
            if (path.Parts.Take(count - 1).Skip(firstValueCount).Any(IntrinsicMemberCalls.IsReserved))
            {
                var before = new QualifiedIdentifierExpr([.. path.Parts.Take(count - 1)], path.Location);
                if (ExpressionTypes.Read(
                        before, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is null)
                    continue;
                if (ExpressionTypes.Read(
                        prefix, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is null)
                    return (path.Parts[count - 1], SegmentLocation(path, count - 1));
                continue;
            }
            if (ExpressionTypes.Read(prefix, site.Scope, site.Types, null, analysis) is null)
                return (path.Parts[count - 1], SegmentLocation(path, count - 1));
        }
        return null;
    }

    private static int FirstValuePrefix(
        QualifiedIdentifierExpr path,
        BoundSite site,
        ModuleAnalysis analysis)
    {
        for (var count = 2; count <= path.Parts.Count; count++)
        {
            var prefix = new QualifiedIdentifierExpr([.. path.Parts.Take(count)], path.Location);
            if (ExpressionTypes.Read(
                    prefix, site.Scope, site.Types, null, analysis) is not null)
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
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp,
        int memberCount)
    {
        for (var index = 1; index < memberCount; index++)
        {
            if (IntrinsicMemberCalls.UniversalProjection(path.Parts[index]))
                continue;
            if (temporalMembers.ContainsKey(new TemporalMembers.Site(
                    path.Location, path.End, index)))
                continue;
            var receiver = index == 1
                ? (AstNode)new IdentifierExpr(path.Parts[0], path.Location)
                : new QualifiedIdentifierExpr([.. path.Parts.Take(index)], path.Location);
            var receiverType = ExpressionTypes.Read(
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
    /// <c>Zone.Utc.Text.Unknown</c> — that the <c>String</c> path does not
    /// declare. Every segment after <c>.Text</c> is a member of that string
    /// (#809), so it is judged as on a value (#1036). An intrinsic segment is
    /// the intrinsic rules'. Any other segment must type over the path before
    /// it, which is what <c>s.Text.Unknown</c> asks of a value. A receiver the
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

        BoundType? Typed(int count) => ExpressionTypes.Read(
            new QualifiedIdentifierExpr([.. path.Parts.Take(sourceOffset + count)], path.Location),
            site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
    }

    private static bool BuiltInVariant(string head, string member) =>
        VariantDomains.BuiltInUnionDomains
            .Concat(VariantDomains.BuiltInErrorDomains)
            .Any(domain => domain.Name == head && domain.Declares(member));

    private static SourceLocation MemberLocation(MemberAccessExpr member) => MemberSpellings.NameLocation(member);

    private static SourceLocation SegmentLocation(QualifiedIdentifierExpr path, int index) =>
        MemberSpellings.NameLocation(path, index);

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
