using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class MemberSurfaceAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(
        BoundModule hir,
        SymbolTable symbols,
        ISet<SourceLocation>? refusedHeads = null,
        Func<BoundExpr, bool>? receiverFollowsRefusedPattern = null,
        ISet<SourceLocation>? reportedMembers = null,
        EmitContext? precomputedEmitContext = null)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var module = analysis.Module;
        IReadOnlyList<ModuleDecl> allModules = analysis.BuiltOver.Count > 0 ? analysis.BuiltOver : [module];
        var emitContext = precomputedEmitContext ?? EmitContext.Build(allModules);
        var temporalMembers = TemporalMembers.Collect(module, analysis);
        var moduleLookup = ModuleVisibility.BuildModuleLookup(allModules);
        var builtInNamesOwnedInCSharp =
            VariantDomains.BuiltInNamesOwnedInCSharp(module, moduleLookup);
        var importedTypesByQualifier =
            ImportQualifiers.BuildImportedTypesByQualifier(module, moduleLookup);

        foreach (var node in MemberCallAnalyzer.MemberOperations(hir))
        {
            if (refusedHeads?.Contains(node.Location) == true) continue;
            var receiver = ReceiverRoot(node);
            if (receiverFollowsRefusedPattern is not null && receiverFollowsRefusedPattern(receiver)) continue;
            var scope = hir.ScopeAt(node);
            var refusal = RefusalOf(
                node, scope, hir, symbols, emitContext, temporalMembers,
                builtInNamesOwnedInCSharp, importedTypesByQualifier);
            if (refusal is null) continue;
            var typelessLet = BoundModule.SymbolOf(receiver) is BoundLocalSymbol { Declaration: var let }
                && receiver.Type is null && analysis.Facts.FollowsARefusedPattern(let)
                ? let : null;
            var undeclared = typelessLet is not null && UndeclaredOffTheName(
                node, scope, receiver, typelessLet, refusal.Value.Member, refusal.Value.Location, analysis);
            if (typelessLet is not null && !undeclared) continue;
            if (ReadsAnUnimportedType(receiver, refusal.Value, node, scope, hir, symbols, allModules)) continue;
            var binding = LetReadBy(receiver);
            var checkedType = binding is not null
                ? (hir.Node(binding) as BoundLet)?.Type ?? analysis.Facts.TypeOf(binding)
                : receiver.Type;
            if (checkedType is null
                && !(undeclared && NamesItsHolder(typelessLet!.Value))
                && analysis.Facts.HasSiblingRefusalBelow(receiver.Syntax, analysis))
                continue;
            if (MemberSpellings.ReadsAfterASpellingReport(
                    node.Syntax, called => IntrinsicCallAnalyzer.QualifiedCallReadsAValue(called, scope, analysis)))
                continue;
            if (MemberSpellings.CurrentOf(refusal.Value.Member) is not null)
            {
                if (node.End is not null)
                    diagnostics.Add(MemberSpellings.OldSpelling(refusal.Value.Member, refusal.Value.Location));
                continue;
            }
            if (EntryReceiver(node, scope, refusal.Value.Member, refusal.Value.Location, hir) is { } entry)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.IntrinsicMemberReceiver,
                    $"'{refusal.Value.Member}' is not a member of {entry}. An entry carries only "
                    + "'Key' and 'Value', and every value carries 'Text'.",
                    DiagnosticSeverity.Error,
                    refusal.Value.Location));
                continue;
            }
            if (refusal.Value.Member == "Value"
                && ReceiverOf(node, scope, "Value", refusal.Value.Location, hir)?.Base.Identity is
                    BoundTypeIdentity.BuiltIn { Name: "Option" or "Result" })
                continue;
            if (reportedMembers is not null && StandsOn(reportedMembers, node, refusal.Value.Location))
                continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndeclaredMember,
                $"Member '{refusal.Value.Member}' is not declared for this value",
                DiagnosticSeverity.Error,
                refusal.Value.Location));
        }
        return diagnostics;
    }

    private static bool UndeclaredOffTheName(
        BoundExpr node,
        BoundScope? scope,
        BoundExpr name,
        LetStatement let,
        string member,
        SourceLocation location,
        ModuleAnalysis analysis)
    {
        var target = node is BoundCall call ? HirBinder.Unwrap(call.Callee) : node;
        var direct = target.WrittenMemberAccess is (var obj, var accessName)
            ? accessName == member && ReferenceEquals(HirBinder.Unwrap(obj), name)
            : target.WrittenPath is { Count: >= 2 } parts && SegmentOf(target, parts, member, location) == 1;
        var fields = let.Value is ConstructExpr construct
            ? analysis.ConstructFields(construct.Type)?.Select(field => field.Name)
            : scope is null
                ? null
                : Binding.ScopeType.In(let.Name, scope.Types, scope.BoundTypes) switch
                {
                    Binding.ScopeType.Written { Type: var written } => analysis.ConstructFields(written)?.Select(field => field.Name),
                    Binding.ScopeType.Bound { Type: var bound } => analysis.ConstructFieldNames(bound),
                    _ => null,
                };
        return direct && !(fields?.Contains(member, StringComparer.Ordinal) == true);
    }

    private static bool NamesItsHolder(AstNode value) => value is ListExpr or SomeExpr or ConstructExpr
        || ResultFlow.Branches(value) && HirTyping.BranchResults(value).All(NamesItsHolder);

    private static bool StandsOn(ISet<SourceLocation> reported, BoundExpr node, SourceLocation at)
    {
        if (reported.Contains(at)) return true;
        var target = node is BoundCall call ? HirBinder.Unwrap(call.Callee) : node;
        return target.WrittenPath is not null
            && target.End is { } end
            && reported.Any(place =>
                (place.Line, place.Column).CompareTo((target.Location.Line, target.Location.Column)) >= 0
                && (place.Line, place.Column).CompareTo((end.Line, end.Column)) < 0);
    }

    private static string? EntryReceiver(
        BoundExpr node, BoundScope? scope, string member, SourceLocation location, BoundModule hir) =>
        ReceiverOf(node, scope, member, location, hir)?.Base is { } resolved && MapEntry.Is(resolved)
            ? MapEntry.Describe(resolved, '\'')
            : null;

    private static ResolvedBoundType? ReceiverOf(
        BoundExpr node, BoundScope? scope, string member, SourceLocation location, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var target = node is BoundCall call ? HirBinder.Unwrap(call.Callee) : node;
        BoundType? bound = null;
        if (target.WrittenMemberAccess is (var obj, var accessName) && accessName == member)
        {
            bound = (node is BoundCall c ? c.ReceiverType : null)
                ?? MemberCallAnalyzer.ReadType(obj, scope, analysis);
        }
        else if (target.WrittenPath is { Count: >= 2 } parts
                 && target.Syntax is QualifiedIdentifierExpr dotted
                 && SegmentOf(target, parts, member, location) is var at and >= 1)
        {
            bound = (node is BoundCall c && at == parts.Count - 1 ? c.ReceiverType : null)
                ?? PrefixType(target, dotted, at, scope, hir);
        }
        return bound is not null ? analysis.ResolveBaseType(bound) : null;
    }

    private static int SegmentOf(BoundExpr target, IReadOnlyList<string> parts, string member, SourceLocation location)
    {
        var first = -1;
        for (var index = 1; index < parts.Count; index++)
        {
            if (parts[index] != member) continue;
            if (SegmentLocation(target, index) == location) return index;
            if (first < 0) first = index;
        }
        return first;
    }

    private static bool ReadsAnUnimportedType(
        BoundExpr receiver,
        (string Member, SourceLocation Location) refusal,
        BoundExpr node,
        BoundScope? scope,
        BoundModule hir,
        SymbolTable symbols,
        IReadOnlyList<ModuleDecl> allModules)
    {
        var module = hir.Analysis.Module;
        bool Unimported(TypeRef? type) =>
            type is not null
            && (ImportSuggestions.IsUnimported(type.Name, module, symbols, allModules) || type.TypeArgs.Any(Unimported));
        var refused = refusal.Member;
        var direct = FirstMemberLocation(node) is { } first && first.Equals(refusal.Location);
        bool Written(TypeRef? type) =>
            direct
                ? type is not null && ImportSuggestions.IsUnimported(type.Name, module, symbols, allModules)
                : Unimported(type);
        bool UnimportedName(TypeName name) =>
            ImportSuggestions.IsUnimported(name.Head, module, symbols, allModules) || name.Arguments.Any(UnimportedName);
        bool Spelled(TypeName name) =>
            direct ? ImportSuggestions.IsUnimported(name.Head, module, symbols, allModules) : UnimportedName(name);
        bool MadeExpr(BoundExpr value) => value switch
        {
            BoundRecord built => Unimported(built.Written.Written),
            BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundReference { WrittenName: { } calleeName } =>
                ImportSuggestions.IsUnimported(calleeName, module, symbols, allModules, ImportSuggestions.NameKind.Function),
            _ => false,
        };
        bool MadeAst(AstNode? value) => value switch
        {
            ConstructExpr built => Unimported(built.Type),
            CallExpr { Target: IdentifierExpr callee } => ImportSuggestions.IsUnimported(
                callee.Name, module, symbols, allModules, ImportSuggestions.NameKind.Function),
            _ => false,
        };
        if (MadeExpr(receiver))
            return true;
        if (LetReadBy(receiver) is { } let)
            return Written(let.TypeAnnotation) || MadeAst(let.Value);
        if (receiver.Type?.Identity is BoundTypeIdentity.Declared { } owner
            && string.Equals(owner.ModuleName, hir.Name, StringComparison.Ordinal)
            && hir.Declarations.Any(declaration => declaration is BoundRecordDecl record
                && record.Name == owner.Name
                && record.Fields.Any(f => f.Name == refused && Unimported(f.Type.Written))))
            return true;
        var head = receiver.WrittenHead;
        return head is not null && scope is not null && Binding.ScopeType.In(head, scope.Types, scope.BoundTypes) switch
        {
            Binding.ScopeType.Written { Type: var declared } => Written(declared),
            Binding.ScopeType.Bound { Type: var bound } => Spelled(bound.Name),
            _ => false,
        };
    }

    private static LetStatement? LetReadBy(BoundExpr receiver)
    {
        if (BoundModule.SymbolOf(receiver) is BoundLocalSymbol direct)
            return direct.Declaration;
        if (receiver is BoundPath { Head: BoundLocalSymbol pathHead })
            return pathHead.Declaration;
        if (receiver is BoundMemberAccess { Object: var obj } && receiver.WrittenPath is not null)
        {
            var inner = HirBinder.Unwrap(obj);
            if (BoundModule.SymbolOf(inner) is BoundLocalSymbol innerLocal)
                return innerLocal.Declaration;
            if (inner is BoundPath { Head: BoundLocalSymbol innerHead })
                return innerHead.Declaration;
        }
        return null;
    }

    private static SourceLocation? FirstMemberLocation(BoundExpr node)
    {
        var current = node is BoundCall call ? HirBinder.Unwrap(call.Callee) : node;
        BoundExpr? first = null;
        while (current.WrittenMemberAccess is (var obj, _))
        {
            first = current;
            current = HirBinder.Unwrap(obj);
        }
        if (current.WrittenPath is { Count: >= 2 })
            return SegmentLocation(current, 1);
        return first is null ? null : MemberLocation(first);
    }

    private static BoundExpr ReceiverRoot(BoundExpr node)
    {
        var receiver = HirBinder.Unwrap(node);
        if (receiver is BoundCall call)
            receiver = HirBinder.Unwrap(call.Callee);
        while (receiver.WrittenMemberAccess is (var obj, _))
            receiver = HirBinder.Unwrap(obj);
        return receiver;
    }

    private static (string Member, SourceLocation Location)? RefusalOf(
        BoundExpr node,
        BoundScope? scope,
        BoundModule hir,
        SymbolTable symbols,
        EmitContext emitContext,
        IReadOnlyDictionary<TemporalMembers.Site, TemporalMembers.Member> temporalMembers,
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> importedTypesByQualifier)
    {
        var analysis = hir.Analysis;
        var call = node as BoundCall;
        var (target, arguments, called) = call is not null
            ? (HirBinder.Unwrap(call.Callee), call.Arguments, true)
            : (node, ImmutableArray<BoundExpr>.Empty, false);

        if (target.WrittenPath is { Count: >= 2 } parts && target.Syntax is QualifiedIdentifierExpr qualified)
            return QualifiedRefusal(
                target, qualified, parts, called, arguments, call, scope, hir, symbols, emitContext,
                temporalMembers, builtInNamesOwnedInCSharp, importedTypesByQualifier);

        if (target.WrittenMemberAccess is not (var obj, var memberName)) return null;
        if (IntrinsicMemberCalls.IsReserved(memberName)) return null;

        var receiverExpr = HirBinder.Unwrap(obj);
        var receiver = call?.ReceiverType ?? MemberCallAnalyzer.ReadType(receiverExpr, scope, analysis);
        if (called)
        {
            // The undefined-reference rule owns names that resolve to no function.
            var function = symbols.ResolveFunction(memberName)?.Declaration as FunctionDecl;
            if (function is null) return null;
            if (receiver is not null
                && ResolvesFunction(function, arguments.Length, receiver, analysis, emitContext))
                return null;
            return (memberName, MemberLocation(target));
        }

        if (temporalMembers.ContainsKey(new TemporalMembers.Site(target.Location, target.End, 0)))
            return null;
        if (memberName == "Value"
            && receiver is not null
            && analysis.ResolveBaseType(receiver) is { AliasHops: > 0 })
            return null;
        if (receiver is not null
            && analysis.ResolveBaseType(receiver) is { Base: var receiverBase }
            && MapEntry.FieldOf(receiverBase, memberName) is not null)
            return null;
        if (EmitterUsesMappedBuiltInOwner(receiver, analysis, builtInNamesOwnedInCSharp))
            return (memberName, MemberLocation(target));
        if (ReadWithoutBoundTypes(target, scope, analysis) is not null)
            return null;
        // The inner member is also a selected site. Report the first bad hop once.
        if (receiver is null && IsResolvableMemberPath(receiverExpr, scope, hir))
            return null;
        return (memberName, MemberLocation(target));
    }

    private static (string Member, SourceLocation Location)? QualifiedRefusal(
        BoundExpr target,
        QualifiedIdentifierExpr path,
        IReadOnlyList<string> parts,
        bool called,
        ImmutableArray<BoundExpr> arguments,
        BoundCall? call,
        BoundScope? scope,
        BoundModule hir,
        SymbolTable symbols,
        EmitContext emitContext,
        IReadOnlyDictionary<TemporalMembers.Site, TemporalMembers.Member> temporalMembers,
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> importedTypesByQualifier)
    {
        var analysis = hir.Analysis;
        var valueHead = scope is not null && MemberCallAnalyzer.HasInScope(scope, parts[0]);
        var headType = valueHead && scope is not null ? HeadType(scope, parts[0]) : null;
        if (valueHead
            && (ColorColorCalls.VariantAndWrapperMember(parts, headType, analysis)
                || ValueHeadedQualifiedNames.IsColorColorVariant(parts, headType, analysis)))
            return null;
        var firstValueCount = 1;
        if (!valueHead)
        {
            if (analysis.HasTwoExampleRoots(parts)) return null;
            var emittedParts = ImportQualifiers.EmittedPathParts(
                parts, analysis, importedTypesByQualifier);
            var emittedHead = emittedParts[0];
            var declaredStaticValue =
                DeclaredStaticValue(symbols, emittedHead, emittedParts.ElementAtOrDefault(1));
            var emitterOwnsHead = declaredStaticValue
                && (Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(emittedHead) == emittedHead
                    || (builtInNamesOwnedInCSharp.Contains(emittedHead)
                        && HostTypeMapping.NamesThisTierMapped.Contains(emittedHead)));
            if (SymbolTable.IsBuiltInTypeName(emittedHead)
                && !emitterOwnsHead)
            {
                var offset = parts.Count - emittedParts.Count;
                if (RenderedSuffixRefusal(target, path, emittedParts, offset, scope, hir) is { } rendered)
                    return rendered;
                return StaticRefusal(
                    target, path, emittedParts, offset,
                    called, declaredStaticValue, analysis);
            }
            firstValueCount = FirstValuePrefix(target, path, parts, scope, hir);
            if (firstValueCount == 0) return null;
        }

        var mappedMemberCount = parts.Count
            - (called && symbols.ResolveFunction(parts[parts.Count - 1])?.Declaration is not FunctionDecl ? 1 : 0);
        if (MappedReceiverRefusal(
                target, path, parts, scope, hir, temporalMembers, builtInNamesOwnedInCSharp, mappedMemberCount) is { } refusal)
            return refusal;
        if (MemberCallAnalyzer.ReadType(target, scope, analysis) is not null)
            return null;
        if (IntrinsicMemberCalls.IsReserved(parts[parts.Count - 1])) return null;
        for (var count = firstValueCount + 1; count <= parts.Count; count++)
        {
            if (temporalMembers.ContainsKey(new TemporalMembers.Site(
                    target.Location, target.End, count - 1)))
                continue;
            if (count == parts.Count && called)
            {
                var member = parts[parts.Count - 1];
                if (IntrinsicMemberCalls.IsReserved(member)) return null;
                if (count == 2
                    && ColorColorCalls.StaticReading(
                        parts[0], member, scope is null ? null : HeadType(scope, parts[0]),
                        analysis) != ColorColorCalls.StaticMember.None)
                    return null;
                var function = symbols.ResolveFunction(member)?.Declaration as FunctionDecl;
                if (function is null) return null;
                var receiver = PrefixType(target, path, count - 1, scope, hir) ?? call?.ReceiverType;
                return receiver is not null
                       && ResolvesFunction(function, arguments.Length, receiver, analysis, emitContext)
                    ? null
                    : (member, SegmentLocation(target, count - 1));
            }
            if (IntrinsicMemberCalls.IsReserved(parts[count - 1]))
                continue;
            if (parts.Take(count - 1).Skip(firstValueCount).Any(IntrinsicMemberCalls.IsReserved))
            {
                if (PrefixType(target, path, count - 1, scope, hir) is null)
                    continue;
                if (PrefixType(target, path, count, scope, hir) is null)
                    return (parts[count - 1], SegmentLocation(target, count - 1));
                continue;
            }
            if (PrefixTypeWithoutBoundTypes(target, path, count, scope, hir) is null)
                return (parts[count - 1], SegmentLocation(target, count - 1));
        }
        return null;
    }

    private static int FirstValuePrefix(
        BoundExpr target,
        QualifiedIdentifierExpr path,
        IReadOnlyList<string> parts,
        BoundScope? scope,
        BoundModule hir)
    {
        for (var count = 2; count <= parts.Count; count++)
        {
            if (PrefixType(target, path, count, scope, hir) is not null)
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
        BoundExpr target,
        QualifiedIdentifierExpr path,
        IReadOnlyList<string> parts,
        BoundScope? scope,
        BoundModule hir,
        IReadOnlyDictionary<TemporalMembers.Site, TemporalMembers.Member> temporalMembers,
        IReadOnlyCollection<string> builtInNamesOwnedInCSharp,
        int memberCount)
    {
        var analysis = hir.Analysis;
        for (var index = 1; index < memberCount; index++)
        {
            if (IntrinsicMemberCalls.UniversalProjection(parts[index]))
                continue;
            if (temporalMembers.ContainsKey(new TemporalMembers.Site(
                    target.Location, target.End, index)))
                continue;
            var receiverType = PrefixType(target, path, index, scope, hir);
            if (parts[index] == "Value"
                && receiverType is not null
                && analysis.ResolveBaseType(receiverType) is { AliasHops: > 0 })
            {
                continue;
            }
            if (receiverType is not null
                && analysis.ResolveBaseType(receiverType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var kind }
                && ((IntrinsicMemberCalls.IsReserved(parts[index])
                     && (IntrinsicReceivers.JudgedKinds.Contains(kind) || kind == IntrinsicReceivers.Bytes))
                    || TemporalMembers.Of(kind, parts[index]) is not null))
            {
                continue;
            }
            if (EmitterUsesMappedBuiltInOwner(
                    receiverType, analysis, builtInNamesOwnedInCSharp))
            {
                return (parts[index], SegmentLocation(target, index));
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
        if (resolved is { AliasHops: > 0 })
        {
            if (analysis.DeclarationOf(resolved.Base)?.Declaration is not (ShapeDecl or EntityDecl))
                return true;
            receiver = resolved.Base;
        }

        if (receiver?.Identity is not BoundTypeIdentity.Declared declared
            || !SymbolTable.IsBuiltInTypeName(declared.Name, includeErrorTypes: true)
            || Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(declared.Name)
                == declared.Name)
        {
            return false;
        }

        if (analysis.DeclarationOf(receiver)?.Declaration is TraitDecl)
            return false;

        return !builtInNamesOwnedInCSharp.Contains(declared.Name)
            || !HostTypeMapping.NamesThisTierMapped.Contains(declared.Name);
    }

    private static (string Member, SourceLocation Location)? StaticRefusal(
        BoundExpr target,
        QualifiedIdentifierExpr path,
        IReadOnlyList<string> parts,
        int sourceOffset,
        bool called,
        bool declaredStaticValue,
        ModuleAnalysis analysis)
    {
        var head = parts[0];

        if (!declaredStaticValue
            && (BuiltInConstructors.Of(head) is not null || head == "Bytes"))
            return null;

        if (parts.Count < 2) return null;
        var member = parts[1];
        if (called)
        {
            if (parts.Count == 2
                && (IntrinsicConstructorTable.IntrinsicConstructorNames.Contains((head, member))
                    || analysis.CallReturnTypeRef(path) is not null))
                return null;
            return (parts[parts.Count - 1], SegmentLocation(target, sourceOffset + parts.Count - 1));
        }

        var legalValue = IntrinsicConstructorTable.IntrinsicValueDenotes(head, member) is not null
            || BuiltInVariant(head, member);
        if (!legalValue)
            return (member, SegmentLocation(target, sourceOffset + 1));

        for (var index = 2; index < parts.Count; index++)
            if (!IntrinsicMemberCalls.IsReserved(parts[index]))
                return (parts[index], SegmentLocation(target, sourceOffset + index));
        return null;
    }

    private static (string Member, SourceLocation Location)? RenderedSuffixRefusal(
        BoundExpr target,
        QualifiedIdentifierExpr path,
        IReadOnlyList<string> parts,
        int sourceOffset,
        BoundScope? scope,
        BoundModule hir)
    {
        if (parts.Count < 4
            || BuiltInConstructors.Named(parts[0], parts[1]) is not { IsValue: true }
            || !IntrinsicMemberCalls.UniversalProjection(parts[2]))
        {
            return null;
        }
        for (var index = 3; index < parts.Count; index++)
        {
            if (PrefixType(target, path, sourceOffset + index, scope, hir) is null) return null;
            if (IntrinsicMemberCalls.IsReserved(parts[index])) continue;
            if (PrefixType(target, path, sourceOffset + index + 1, scope, hir) is null)
                return (parts[index], SegmentLocation(target, sourceOffset + index));
        }
        return null;
    }

    private static Binding.ScopeType? HeadType(BoundScope scope, string head) =>
        Binding.ScopeType.In(head, scope.Types, scope.BoundTypes);

    private static BoundType? PrefixType(
        BoundExpr target, QualifiedIdentifierExpr path, int count, BoundScope? scope, BoundModule hir)
    {
        if (hir.PathPrefixTypeAt(target, count) is { } known)
            return known;
        var prefix = MemberCallAnalyzer.PrefixSyntax(path, count);
        return MemberCallAnalyzer.FallbackRead(prefix, scope, hir.Analysis);
    }

    private static BoundType? PrefixTypeWithoutBoundTypes(
        BoundExpr target, QualifiedIdentifierExpr path, int count, BoundScope? scope, BoundModule hir)
    {
        if (hir.PathPrefixTypeAt(target, count) is { } known)
            return known;
        var prefix = new QualifiedIdentifierExpr([.. path.Parts.Take(count)], path.Location);
        return scope is null
            ? HirReader.After.Read(prefix, MemberCallAnalyzer.EmptyScopeNames, MemberCallAnalyzer.EmptyTypes, null, hir.Analysis)
            : HirReader.After.Read(prefix, MemberCallAnalyzer.ScopeNames(scope), scope.Types, null, hir.Analysis);
    }

    private static BoundType? ReadWithoutBoundTypes(BoundExpr target, BoundScope? scope, ModuleAnalysis analysis)
    {
        var unwrapped = HirBinder.Unwrap(target);
        if (unwrapped.Type is { } known) return known;
        if (analysis.Facts.TryGetType(unwrapped.Syntax, out var recorded)) return recorded;
        return scope is null
            ? HirReader.After.Read(unwrapped.Syntax, MemberCallAnalyzer.EmptyScopeNames, MemberCallAnalyzer.EmptyTypes, null, analysis)
            : HirReader.After.Read(unwrapped.Syntax, MemberCallAnalyzer.ScopeNames(scope), scope.Types, null, analysis);
    }

    private static bool IsResolvableMemberPath(BoundExpr expr, BoundScope? scope, BoundModule hir)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (unwrapped.WrittenMemberAccess is not null)
            return true;
        if (unwrapped.WrittenPath is { Count: >= 2 } parts && unwrapped.Syntax is QualifiedIdentifierExpr dotted)
        {
            var prefixCount = parts.Count - 1;
            return PrefixType(unwrapped, dotted, prefixCount, scope, hir) is not null;
        }
        return false;
    }

    private static bool BuiltInVariant(string head, string member) =>
        VariantDomains.BuiltInUnionDomains
            .Concat(VariantDomains.BuiltInErrorDomains)
            .Any(domain => domain.Name == head && domain.Declares(member));

    private static SourceLocation MemberLocation(BoundExpr member) =>
        member.Syntax is MemberAccessExpr access
            ? MemberSpellings.NameLocation(access)
            : member.Location;

    private static SourceLocation SegmentLocation(BoundExpr path, int index) =>
        path.WrittenPartSpan(index) is { } span
            ? span.Start
            : path.Syntax is QualifiedIdentifierExpr dotted
                ? MemberSpellings.NameLocation(dotted, index)
                : path.Location;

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
            && ReceiverResolution.ResolvesOnReceiver(function, receiver.Name, traits, emitContext);
    }
}
