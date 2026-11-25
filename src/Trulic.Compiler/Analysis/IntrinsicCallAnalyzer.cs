using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class IntrinsicCallAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var qualifiers = UfcsRewriter.ModuleQualifiers(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
            {
                if (CalledValueMember(site, analysis) is var (value, at)
                    && !IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, site.Types, analysis))
                    diagnostics.Add(MemberSpellings.CallSpelling(
                        value, at, analysis.NamesAFunction(new QualifiedIdentifierExpr([value], at)),
                        ((CallExpr)site.Node).Arguments.Count > 0));
                else if (ParenlessMember(site.Node, qualifiers) is { } parenless)
                    CheckParenless(site, parenless, analysis, diagnostics);
                else
                    Check(site, analysis, diagnostics);
            }
        }
        return diagnostics;
    }

    /// <summary>
    /// The first member of a parenless spelling that names an intrinsic which
    /// needs parentheses, or null. A qualified name is read segment by
    /// segment after its head, and after any import qualifier it starts with,
    /// because every such segment is a member access.
    /// </summary>
    private static string? ParenlessMember(AstNode node, HashSet<string> qualifiers)
    {
        switch (node)
        {
            case MemberAccessExpr member:
                return NeedsParentheses(member.MemberName) ? member.MemberName : null;
            case QualifiedIdentifierExpr { Parts.Count: >= 2 } path:
                return path.Parts.Skip(FirstMember(path, qualifiers)).FirstOrDefault(NeedsParentheses);
            // The segments of a called path before the called one are member
            // accesses too (#1036). The called member has its parentheses.
            case CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: > 2 } called }:
                return called.Parts.Take(called.Parts.Count - 1)
                    .Skip(FirstMember(called, qualifiers))
                    .FirstOrDefault(NeedsParentheses);
            default:
                return null;
        }
    }

    private static int FirstMember(QualifiedIdentifierExpr path, HashSet<string> qualifiers)
    {
        var first = 1;
        for (var i = 1; i <= path.Parts.Count; i++)
        {
            if (qualifiers.Contains(string.Join(".", path.Parts.Take(i)))) first = i;
        }
        return first;
    }

    /// <summary>
    /// A built-in member that takes no argument, written as a call:
    /// <c>xs.Head()</c> (#1249). It is a value, so
    /// <see cref="DiagnosticCodes.MemberSpelling"/> refuses the parentheses,
    /// whatever they hold. A member the receiver declares and a case of a
    /// type (<c>Kind.Text("a")</c>) are not built-in members, and are left
    /// alone. A time member written as a call names no intrinsic, so the
    /// undefined-reference rule reports it, and a receiver that does not
    /// carry the member stays TRULIC2122's. One mistake earns one report.
    /// </summary>
    private static (string Member, SourceLocation At)? CalledValueMember(BoundSite site, ModuleAnalysis analysis)
    {
        var (receiver, member, at) = site.Node switch
        {
            CallExpr { Target: MemberAccessExpr access } => (access.Object, access.MemberName, MemberSpellings.NameLocation(access)),
            CallExpr { Target: QualifiedIdentifierExpr path } =>
                (path.Parts.Count == 2
                        ? new IdentifierExpr(path.Parts[0], path.Location)
                        : (AstNode)new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location),
                    path.Parts[^1],
                    MemberSpellings.NameLocation(path, path.Parts.Count - 1)),
            _ => (null, null, default!),
        };
        if (receiver is null || member is null) return null;
        if (!IntrinsicMemberCalls.ZeroArgument(member)) return null;
        var type = ExpressionTypes.Read(receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (site.Node is CallExpr { Target: QualifiedIdentifierExpr called }
            && !QualifiedCallReadsAValue(called, site, analysis))
        {
            return null;
        }
        // A member a byte string does not carry is TRULIC2118's to refuse.
        if (type is not null
            && analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Bytes" }
            && BytesMembers.Of(member) is null && !IntrinsicMemberCalls.UniversalProjection(member))
        {
            return null;
        }
        return type is not null && analysis.DeclaresMember(type, member) ? null : (member, at);
    }

    /// <summary>
    /// Whether the dotted call <paramref name="called"/> reads a member of a
    /// value. A path that starts at a value reads a member of it. One that
    /// starts at a type reads a member only past a value it names
    /// (<c>Holder.Sample.Value.Length()</c>): <c>Kind.Text("a")</c> builds a
    /// case, and <c>L.Head(xs)</c> calls an imported function.
    /// </summary>
    internal static bool QualifiedCallReadsAValue(QualifiedIdentifierExpr called, BoundSite site, ModuleAnalysis analysis)
    {
        if (site.Scope.ContainsKey(called.Parts[0]) || site.Binders.Contains(called.Parts[0]))
            return true;
        if (called.Parts.Count < 3)
            return false;
        var receiver = new QualifiedIdentifierExpr([.. called.Parts.Take(called.Parts.Count - 1)], called.Location);
        return ExpressionTypes.Read(receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is not null;
    }

    private static bool NeedsParentheses(string name) =>
        IntrinsicMemberCalls.IsReserved(name) && !IntrinsicMemberCalls.ZeroArgument(name);

    /// <summary>
    /// Refuses a parenless intrinsic that needs parentheses (#834, #830). The
    /// call form is syntactic, so every receiver shape is judged. A typed
    /// receiver that does not carry the member stays TRULIC2122's, a byte
    /// string stays TRULIC2118's, and a path from a built-in constructor stays
    /// TRULIC2110's. One mistake earns one report.
    /// </summary>
    private static void CheckParenless(
        BoundSite site, string member, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (IntrinsicReceivers.WouldRefuse(
                ParenlessSpelling(site.Node, member), site.Scope, site.Types, analysis))
            return;
        if (BytesMembers.AsMemberPath(site.Node, site.Scope) is { } path
            && BytesMembers.ReceiverIsAByteString(path.Object, site.Scope, analysis))
        {
            return;
        }
        if ((site.Node as QualifiedIdentifierExpr
                ?? (site.Node as CallExpr)?.Target as QualifiedIdentifierExpr) is { } longer
            && BytesMembers.PathSegments(longer, site.Scope).Any(segment =>
                segment.Member.MemberName == member
                && BytesMembers.ReceiverIsAByteString(segment.Member.Object, site.Scope, analysis)))
        {
            return;
        }
        if (ConstructorPathRoot(site.Node) is ({ } root, var segments)
            && BuiltInConstructors.Of(root) is not null
            && !site.Binders.Contains(root)
            && !segments.TakeWhile(segment => segment != member)
                .Any(IntrinsicMemberCalls.UniversalProjection))
        {
            return;
        }

        var end = site.Node.End;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntrinsicCallTypeMismatch,
            ParenlessMessage(member),
            DiagnosticSeverity.Error,
            site.Node.Location)
        {
            Length = end is not null && site.Node.Location.Line == end.Line
                ? Math.Max(1, end.Column - site.Node.Location.Column)
                : 1,
        });
    }

    /// <summary>
    /// The spelling the parenless member ends. On a called path it is the path
    /// up to that member, as a value spelling writes it apart from the call:
    /// <c>r.plus.Head()</c> is the site <c>r.plus</c> and the call. So a
    /// refusal of a later segment does not stand in for this one.
    /// </summary>
    private static AstNode ParenlessSpelling(AstNode node, string member)
    {
        if (node is not CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: > 2 } called })
            return node;
        for (var i = 1; i < called.Parts.Count - 1; i++)
        {
            if (called.Parts[i] == member)
                return new QualifiedIdentifierExpr([.. called.Parts.Take(i + 1)], called.Location);
        }
        return node;
    }

    /// <summary>
    /// The head of a path that starts at a built-in type name, such as
    /// <c>Zone</c> in <c>Zone.Utc.in</c>, and the member names after it in
    /// source order. <see cref="BuiltInConstructorAnalyzer"/> refuses every
    /// member read off such a path (TRULIC2110), so this rule does not report
    /// it a second time. A member past the RENDERING (<c>Zone.Utc.Text.take</c>)
    /// is a <c>String</c> member. TRULIC2110 does not refuse it, so this rule
    /// does (#1036). The caller tests the rendering with the same
    /// <see cref="IntrinsicMemberCalls.UniversalProjection"/> that
    /// <see cref="IntrinsicReceivers"/> reads a path with.
    /// </summary>
    private static (string? Root, List<string> Segments) ConstructorPathRoot(AstNode node)
    {
        switch (node)
        {
            case QualifiedIdentifierExpr path:
                return (path.Parts[0], path.Parts.Skip(1).ToList());
            case MemberAccessExpr member:
                var (root, segments) = ConstructorPathRoot(member.Object);
                segments.Add(member.MemberName);
                return (root, segments);
            case CallExpr call:
                return ConstructorPathRoot(call.Target);
            default:
                return (null, []);
        }
    }

    /// <summary>
    /// Names the member and what it takes: the argument type a time member
    /// declares, or the argument count and a call that completes it.
    /// </summary>
    private static string ParenlessMessage(string member)
    {
        var takes = TemporalMembers.ArgumentOf(member) is { } argument
            ? $": it takes a `{argument}`"
            : IntrinsicReceivers.CompletionsFor(member) is [var way, ..] && way.Arity > 0
                ? $": it takes {way.Arity} {Arguments(way.Arity)}, such as `{member}{way.Arguments}`"
                : "";
        return $"`{member}` must be called with parentheses{takes}.";
    }

    private static bool IsCandidate(AstNode node) => node is
        MemberAccessExpr
        or QualifiedIdentifierExpr { Parts.Count: >= 2 }
        or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    private static void Check(
        BoundSite site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        CheckArgumentTypes(site, analysis, diagnostics);
        var attempt = IntrinsicOperations.Resolve(site, analysis);
        if (attempt is null) return;
        var member = attempt.Member;
        var named = attempt.Named;
        var arguments = attempt.Arguments;

        if (IntrinsicCallSignatures.IsCollatedSort(member.MemberName, arguments.Count))
        {
            if (!IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, site.Types, analysis))
                CheckCollatedSort(site, analysis, attempt, diagnostics);
            return;
        }
        // A byte string's members are TRULIC2118's to refuse (BytesMembers),
        // so nothing here reports a second time at the same site.
        var receiver = attempt.Receiver;
        if (receiver is not null
            && analysis.ResolveBaseType(receiver)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Bytes" })
        {
            return;
        }

        if (named.Count == 0)
        {
            // A collection operation has no named signature, so its arity and
            // its callback's result are judged here (#750). The host would
            // refuse both too, as a missing overload naming a delegate type;
            // this names the member and what it takes. Only a receiver the
            // policy models is judged: a wrong receiver is not an arity
            // mistake, and this rule does not send the author after one.
            if (attempt.Called && attempt.CollectionContract is { } contract
                && attempt.ResolvedCollectionReceiver is not null
                && !IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, site.Types, analysis))
            {
                if (!IntrinsicCallSignatures.Accepts(contract, arguments.Count))
                {
                    // A keyed row owns the count of its member (CheckArgumentTypes).
                    if (KeyedRow(site, analysis) is null)
                        Add($"`{member.MemberName}` takes {contract.Arity} {Arguments(contract.Arity)}, and this call passes {arguments.Count}.");
                }
                else
                    CheckCallbackResult(site, analysis, attempt, diagnostics);
            }
            return;
        }

        // Subtract the whole site when TRULIC2122 will report it. Arity and
        // parentheses are this rule's only on a kind that carries the member.
        if (IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, site.Types, analysis))
            return;

        var signature = attempt.Signature;
        if (signature is null)
        {
            // A keyed row owns the count of its member (CheckArgumentTypes).
            if (KeyedRow(site, analysis) is not null) return;
            var expected = string.Join(" or ", named.Select(candidate => candidate.Arity));
            Add($"`{member.MemberName}` takes {expected} {Arguments(named[0].Arity)}, and this call passes {arguments.Count}.");
            return;
        }
        var resolvedReceiver = attempt.ResolvedReceiver;
        if (receiver is not null && resolvedReceiver is null)
        {
            Add($"`{signature.Name}` requires a `{signature.ReceiverType}` receiver, and "
                + $"`{ExpressionTypes.DescribeInput(member.Object)}` {MapEntry.TypeClause(receiver)}."
                + (signature.ReceiverKind == IntrinsicReceiverKind.StringList
                    ? " Render each element as text first, such as with `map(e => e.Text)`."
                    : ""));
            return;
        }

        if (resolvedReceiver is not null && signature.RequiresDeclaredEquality
            && resolvedReceiver.Element is { } element
            && !analysis.HasDeclaredEquality(element))
        {
            Add($"`{signature.Name}` requires an element type with declared equality, and {MapEntry.Spell(element)} has none.");
            return;
        }

        void Add(string message)
        {
            var end = site.Node.End;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicCallTypeMismatch,
                message,
                DiagnosticSeverity.Error,
                site.Node.Location)
            {
                Length = end is not null && site.Node.Location.Line == end.Line
                    ? Math.Max(1, end.Column - site.Node.Location.Column)
                    : 1,
            });
        }
    }

    /// <summary>
    /// The policy row keyed by the receiver's kind and the member of a call,
    /// or null when the call has none: a receiver the binder cannot type, a
    /// kind with no row for the member, or a kind that TRULIC2122 refuses.
    /// </summary>
    private static (CallExpr Call, MemberAccessExpr Member, BoundType Base, string Kind, IReadOnlyList<IntrinsicArgument> Expected)?
        KeyedRow(BoundSite site, ModuleAnalysis analysis)
    {
        if (site.Node is not CallExpr call) return null;
        var member = ExpressionTypes.ResolveMemberPath(call.Target, site.Scope, site.Types, analysis);
        if (member is null || !IntrinsicMemberCalls.IsReserved(member.MemberName)) return null;
        var receiver = ExpressionTypes.Read(
            member.Object, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (receiver is null
            || analysis.ResolveBaseType(receiver)?.Base is not { Identity: BoundTypeIdentity.BuiltIn kind } baseType
            || IntrinsicCallSignatures.ArgumentsOf(kind.Name, member.MemberName) is not { } expected
            || IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, site.Types, analysis))
        {
            return null;
        }
        return (call, member, baseType, kind.Name, expected);
    }

    /// <summary>
    /// The argument slots of an intrinsic call, from the policy row keyed by the
    /// receiver's kind and the member: each argument with the type its slot
    /// takes. Empty when the call has no row, the argument count differs, or the
    /// receiver does not give a slot its type.
    /// </summary>
    internal static IReadOnlyList<(AstNode Argument, BoundType Slot, string Member)> ArgumentSlots(
        BoundSite site, ModuleAnalysis analysis)
    {
        if (KeyedRow(site, analysis) is not var (call, member, baseType, kind, expected)
            || expected.Count != call.Arguments.Count)
        {
            return [];
        }
        var element = kind == "List" && baseType.TypeArguments.Count == 1 ? baseType.TypeArguments[0] : null;
        var (mapKey, mapValue) = kind == "Map" && baseType.TypeArguments.Count == 2
            ? (baseType.TypeArguments[0], baseType.TypeArguments[1])
            : ((BoundType?)null, (BoundType?)null);
        var slots = new List<(AstNode, BoundType, string)>();
        for (var i = 0; i < expected.Count; i++)
        {
            if (IntrinsicCallSignatures.ArgumentSlot(
                    expected[i], element, mapKey, mapValue, analysis, call.Location) is { } slot)
            {
                slots.Add((call.Arguments[i], slot, member.MemberName));
            }
        }
        return slots;
    }

    /// <summary>
    /// The string literals an intrinsic argument slot target-types, with the
    /// scalar each lowers to (#1115). The emitter parses each one, as it does
    /// at a <c>let</c>.
    /// </summary>
    internal static IEnumerable<(LiteralExpr Literal, string TypeName)> TargetTypedArgumentLiterals(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
        foreach (var (argument, slot, _) in ArgumentSlots(site, analysis))
        {
            if (argument is LiteralExpr literal
                && IntrinsicCallSignatures.StringLiteralScalarAt(argument, slot, analysis) is { } scalar)
            {
                yield return (literal, scalar);
            }
        }
    }

    /// <summary>
    /// Yields each branching result of <paramref name="argument"/> that does not
    /// fit <paramref name="slot"/>, sharing the exact branch-judging rule between
    /// <c>TRULIC2132</c> reporting and <see cref="DivisionGuardAnalyzer"/>.
    /// </summary>
    internal static IEnumerable<(AstNode Node, BoundType Type, BoundType Slot, BoundType OuterSlot)>
        BranchArgumentMismatches(AstNode argument, BoundType slot, ModuleAnalysis analysis)
    {
        if (!ResultFlow.Branches(argument)) yield break;
        foreach (var result in analysis.Typed.ResultsAt(argument, slot, analysis))
        {
            // A constant fits only a slot it spells, as a whole
            // argument does (an integer literal at a `Decimal`).
            var resultNode = result.Node;
            var resultSlot = result.Slot;
            // A `Some` of a constant types as nothing on its own, so
            // its payload is judged at the slot's payload.
            while (resultNode is SomeExpr { Value: var payload }
                   && analysis.ResolveBaseType(resultSlot)?.Base is
                       { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payloadSlot] }
                   && NumericNarrowingAnalyzer.IsConstant(payload))
            {
                (resultNode, resultSlot) = (payload, payloadSlot);
            }
            var judged = ReferenceEquals(resultSlot, result.Slot) ? result.Type : analysis.Typed.TypeOf(resultNode);
            if (judged is not { } resultType
                || analysis.ValueFitsSlot(resultType, resultSlot)
                || IntrinsicCallSignatures.ConstantSpellsSlot(resultNode, resultSlot, analysis))
            {
                continue;
            }
            yield return (resultNode, resultType, resultSlot, result.Slot);
        }
    }

    /// <summary>
    /// Judges the arguments of a call against the policy row keyed by the
    /// receiver's kind and the member (<see cref="IntrinsicCallSignatures.ArgumentsOf"/>).
    /// Another argument count is TRULIC2120. An argument that does not fit its
    /// slot is TRULIC2132 (#1082); a constant fits a slot that it spells
    /// (<see cref="IntrinsicCallSignatures.ConstantSpellsSlot"/>), so
    /// <c>at.add("PT1H")</c> is legal (#1115). A string literal whose text
    /// names no value of the slot stays TRULIC2132, and the message adds why.
    /// An argument the binder cannot type is not judged.
    /// </summary>
    private static void CheckArgumentTypes(
        BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (KeyedRow(site, analysis) is not var (call, member, baseType, kind, expected)) return;

        if (expected.Count != call.Arguments.Count)
        {
            var end = call.End;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicCallTypeMismatch,
                $"`{member.MemberName}` on {TypeProse.Describe(kind)} takes {expected.Count} "
                    + $"{Arguments(expected.Count)}, and this call passes {call.Arguments.Count}.",
                DiagnosticSeverity.Error,
                call.Location)
            {
                Length = end is not null && call.Location.Line == end.Line
                    ? Math.Max(1, end.Column - call.Location.Column)
                    : 1,
            });
            return;
        }

        // A receiver holding a sibling refusal has no element to judge an item
        // at: the refusal is the pair's one diagnostic, and a child refusal
        // blocks the enclosing call without another (§3.3.1).
        if (call.Target is MemberAccessExpr { Object: var receiver } && analysis.Typed.HasSiblingRefusalBelow(receiver, analysis))
            return;

        var element = kind == "List" && baseType.TypeArguments.Count == 1 ? baseType.TypeArguments[0] : null;
        var (mapKey, mapValue) = kind == "Map" && baseType.TypeArguments.Count == 2
            ? (baseType.TypeArguments[0], baseType.TypeArguments[1])
            : ((BoundType?)null, (BoundType?)null);
        for (var i = 0; i < expected.Count; i++)
        {
            // The slot owner judges an item a fold's step adds at its slot.
            if (analysis.IsFoldStepItem(call.Arguments[i])) continue;
            var slot = IntrinsicCallSignatures.ArgumentSlot(
                expected[i], element, mapKey, mapValue, analysis, call.Location);
            if (analysis.Typed.HasSiblingRefusalBelow(call.Arguments[i], analysis)) continue;
            var argument = ExpressionTypes.Read(
                call.Arguments[i], site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
            if (slot is not null && (argument is null || analysis.ValueFitsSlot(argument, slot))
                && ResultFlow.Branches(call.Arguments[i]))
            {
                // A branch is each of its results at the slot, read in its
                // own scope (#1216): the host lands the branch at the
                // parameter, so a result that does not fit it is refused
                // where it stands. The table types a branch at its slot
                // (#1241), so the results are judged even when it does.
                foreach (var (resultNode, resultType, resultSlot, outerSlot) in BranchArgumentMismatches(call.Arguments[i], slot, analysis))
                {
                    var resultEnd = resultNode.End;
                    var (resultName, resultSlotName) = TypeProse.Spellings(resultType, resultSlot);
                    var outerSlotName = ReferenceEquals(resultSlot, outerSlot) ? resultSlotName : outerSlot.Type.Format();
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IntrinsicArgumentType,
                        $"`{member.MemberName}` on {TypeProse.Describe(kind)} takes "
                            + (expected[i].Kind == IntrinsicArgumentKind.Element
                                ? $"an element of type `{outerSlotName}`"
                                : $"a `{outerSlotName}` argument")
                            + (ReferenceEquals(resultSlot, outerSlot) ? "" : $" (a `{resultSlotName}` inside its `Some`)")
                            + $", and the result `{TrulicExpressionFormatter.Format(resultNode)}` of its argument "
                            + $"{MapEntry.TypeClause(resultType, resultName)}.",
                        DiagnosticSeverity.Error,
                        resultNode.Location)
                    {
                        Length = resultEnd is not null && resultNode.Location.Line == resultEnd.Line
                            ? Math.Max(1, resultEnd.Column - resultNode.Location.Column)
                            : 1,
                    });
                }
                continue;
            }
            if (slot is null || argument is null || analysis.ValueFitsSlot(argument, slot)) continue;
            if (IntrinsicCallSignatures.ConstantSpellsSlot(call.Arguments[i], slot, analysis)) continue;

            var position = expected.Count > 1 ? $" at position {i + 1}" : string.Empty;
            // Two declarations that spell alike are named by module.
            var (argumentName, slotName) = TypeProse.Spellings(argument, slot);
            var requirement = expected[i].Kind switch
            {
                IntrinsicArgumentKind.MapKey => $"a key {MapEntry.SlotClause(slot, slotName)}{position}",
                IntrinsicArgumentKind.MapValue => $"a value {MapEntry.SlotClause(slot, slotName)}{position}",
                IntrinsicArgumentKind.Element => MapEntry.Describe(slot) is { } entry
                    ? entry + position
                    : $"an element of type `{slotName}`{position}",
                _ => $"{TypeProse.Describe(slot.Type.Name)} argument{position}",
            };
            var written = call.Arguments[i] is IfExpr or MatchExpr or TableExpr
                ? ExpressionTypes.DescribeInput(call.Arguments[i])
                : TrulicExpressionFormatter.Format(call.Arguments[i]);
            var end = call.Arguments[i].End;
            var start = call.Arguments[i].Location;
            var refusal = IntrinsicCallSignatures.LiteralTextRefusal(
                call.Arguments[i], slot, analysis, $"the argument of `{member.MemberName}`");
            // A literal that spells the slot is legal there, so its text is the
            // reason and its type is not.
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicArgumentType,
                $"`{member.MemberName}` on {TypeProse.Describe(kind)} takes {requirement}"
                    + (refusal is null
                        ? $", and `{written}` {MapEntry.TypeClause(argument, argumentName)}."
                        : ". " + refusal.Message),
                DiagnosticSeverity.Error,
                start)
            {
                Length = end is not null && start.Line == end.Line
                    ? Math.Max(1, end.Column - start.Column)
                    : 1,
            });
        }
    }

    private static void CheckCollatedSort(
        BoundSite site,
        ModuleAnalysis analysis,
        IntrinsicOperations.Attempt attempt,
        List<Diagnostic> diagnostics)
    {
        var receiver = attempt.ResolvedCollectionReceiver;
        string? message = null;
        if (receiver?.Element is not { } element)
        {
            message = "`sort` with a collation requires a `List` or a `Map` receiver.";
        }
        else if (attempt.Arguments[0] is not LambdaExpr selector
                 || ExpressionTypes.CollectionLambdaResult(selector, element, site, analysis) is not { } result
                 || analysis.ResolveBaseType(result)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "String" })
        {
            message = "`sort` with a collation requires a selector that returns `String`.";
        }
        else if (attempt.Arguments[1] is not IdentifierExpr { Name: "Collation" }
                 || attempt.ArgumentTypes[1] is not { } capability
                 || analysis.ResolveBaseType(capability)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Collation" })
        {
            message = "`sort` with a collation requires the declared `Collation` capability.";
        }

        if (message is null) return;
        var end = site.Node.End;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntrinsicCallTypeMismatch,
            message,
            DiagnosticSeverity.Error,
            site.Node.Location)
        {
            Length = end is not null && site.Node.Location.Line == end.Line
                ? Math.Max(1, end.Column - site.Node.Location.Column)
                : 1,
        });
    }

    /// <summary>
    /// The members whose one callback is a predicate: the host binds it to a
    /// <c>Func&lt;T, bool&gt;</c>, so a result that is no <c>Boolean</c> fails
    /// there. <c>count</c> joins the predicates it already shares the contract with (#750).
    /// </summary>
    private static readonly HashSet<string> PredicateMembers =
        new(StringComparer.Ordinal) { "filter", "any", "exists", "some", "all", "forall", "every", "count" };

    /// <summary>
    /// Refuses a <c>sum</c> whose selector returns no number, and a predicate
    /// member whose callback returns no <c>Boolean</c> (#750). The host would
    /// refuse both too, as a missing overload naming a delegate type; this
    /// names the callback and what it returns. A callback the binder cannot
    /// type is left alone, because the decline is not a finding.
    /// </summary>
    private static void CheckCallbackResult(
        BoundSite site,
        ModuleAnalysis analysis,
        IntrinsicOperations.Attempt attempt,
        List<Diagnostic> diagnostics)
    {
        var name = attempt.Member.MemberName;
        var predicate = PredicateMembers.Contains(name);
        if (!predicate && name != "sum") return;
        if (attempt.ResolvedCollectionReceiver?.Element is not { } element
            || attempt.Arguments[0] is not LambdaExpr callback
            || ExpressionTypes.CollectionLambdaResult(callback, element, site, analysis) is not { } returned)
        {
            return;
        }
        var fits = predicate
            ? analysis.ResolveBaseType(returned)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Boolean" }
            : ExpressionTypes.SumWidth(returned, analysis) is not null;
        if (fits) return;
        var requirement = predicate ? "a predicate that returns `Boolean`" : "a selector that returns a number";
        var end = site.Node.End;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntrinsicCallTypeMismatch,
            $"`{name}` requires {requirement}, and "
            + $"`{callback.Parameter} => {TrulicExpressionFormatter.Format(callback.Body)}` returns {MapEntry.Spell(returned)}.",
            DiagnosticSeverity.Error,
            site.Node.Location)
        {
            Length = end is not null && site.Node.Location.Line == end.Line
                ? Math.Max(1, end.Column - site.Node.Location.Column)
                : 1,
        });
    }

    private static string Arguments(int count) => count == 1 ? "argument" : "arguments";
}
