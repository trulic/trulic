using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// What a subject DENOTES, reduced to the four facts a destructuring position
/// needs. A consumer's own richer domain model — scalar classes, Boolean
/// closers, effective error variants — is its business; this is the part the
/// four conditions read.
/// </summary>
internal readonly record struct PatternSubjectIdentity(
    bool HasVariants,
    string? UnionName,
    string? UnionDeclaringModule,
    string? TerminalTypeName);

/// <summary>
/// Answers "what does this DECLARED TYPE NAME denote", so
/// <see cref="PatternSlots{TSubject}"/> can descend one destructuring level.
/// <para>
/// A named type rather than a delegate, on purpose. An implementation ADAPTS AN
/// EXISTING OWNER — <c>VariantDomains.DomainThroughAliases</c>, or a consumer's
/// own already-shared resolver — it does not derive type resolution of its own.
/// A lambda at a call site would make re-deriving it the path of least
/// resistance, and re-derived resolution is the defect class this file exists
/// to close.
/// </para>
/// </summary>
internal interface IPatternSubjectResolver<TSubject>
    where TSubject : class
{
    /// <summary>The subject a declared type name denotes, or null to decline.</summary>
    TSubject? Resolve(string declaredTypeName);

    /// <summary>The subject a destructuring position's declared type denotes,
    /// or null to decline. The type keeps its type arguments, so a resolver
    /// that models an <c>Option</c> can type a <c>Some(…)</c> in a payload.</summary>
    TSubject? ResolvePosition(TypeRef declaredType);

    /// <summary>The four facts the conditions read off a subject.</summary>
    PatternSubjectIdentity IdentityOf(TSubject subject);

    /// <summary>The subject a <c>Some(…)</c> payload holds when
    /// <paramref name="subject"/> is an <c>Option</c>, or null to decline.</summary>
    TSubject? OptionPayload(TSubject subject);
}

/// <summary>
/// The module context the head and scope conditions consult. Both members may
/// be null — off the module path there is no second scope to disagree with —
/// but an UNDER-SUPPLIED context is not spellable: the import bindings are
/// DERIVED here, memoised, rather than accepted from a caller.
/// <para>
/// That is not a convenience. <c>ImportBindings.For</c> is a pure function of
/// the two fields this type already carries, so a caller could never hold
/// information the type lacks — it could only fail to compute it. Accepting it
/// as a parameter made a starved context a legal value that silently degrades
/// <see cref="PatternSlots{TSubject}"/>'s head condition to "accept", which is
/// a wrong answer wearing a decline's clothes. One consumer
/// passed <see langword="null"/>, and the other was held up only by a private
/// memoised helper whose accidental deletion was caught by the compiler rather
/// than by any test.
/// </para>
/// <para>
/// ADR-0011 states the house rule the language enforces on its own users —
/// capabilities are required, non-nullable inputs, never ambient. A compiler
/// that permits what its language forbids is the inconsistency this closes.
/// </para>
/// </summary>
internal sealed class PatternScope(
    IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
    string? consumingModule)
{
    private ImportBindings? _bindings;
    private bool _derived;

    public IReadOnlyDictionary<string, ModuleDecl>? ModuleLookup => moduleLookup;

    public string? ConsumingModule => consumingModule;

    /// <summary>Null only where there is genuinely no module path — no import
    /// can contradict a prefix there, so every prefix is accepted.</summary>
    public ImportBindings? Bindings
    {
        get
        {
            if (_derived)
                return _bindings;
            _derived = true;
            if (moduleLookup is not null && consumingModule is not null
                && moduleLookup.TryGetValue(consumingModule, out var consumer))
            {
                _bindings = ImportBindings.For(consumer, moduleLookup);
            }
            return _bindings;
        }
    }

    /// <summary>
    /// Whether a member's declared type NAME — a variant payload's or a
    /// shape/entity field's — means the same declaration in the consuming
    /// module as it did where the owner was written.
    /// <para>
    /// That type is a name the LIBRARY author wrote in the library's scope;
    /// resolving it in the consumer's asks a different module what it means. A
    /// library <c>type Count: Decimal</c>, imported selectively so the alias
    /// itself never enters the consumer's scope, under a consumer declaring its
    /// own <c>type Count: Integer</c>, makes the legal
    /// <c>Signal.Ready(n / 2)</c> report a non-overridable error.
    /// </para>
    /// <para>
    /// It lives on the SCOPE rather than inside any one door because the
    /// question is about the two scopes, not about patterns: the pattern door,
    /// the variant-construction value door and the record-construction door all
    /// bind into a slot the declaration names by a bare type name, so all three
    /// must ask it. Both sides come from one body, so the two scopes cannot
    /// disagree about what "declares" means. A built-in binds in neither and
    /// agrees trivially.
    /// </para>
    /// <para>
    /// The OWNER arrives as a SPELLING, and a module-qualified one names the
    /// same declaration as its bare form (<c>Lib.Box</c> / <c>Box</c>), so the
    /// qualifier is resolved through the import bindings rather than fed to a
    /// bare-name matcher. Answering "the same" for an owner this cannot place
    /// would be a decline wearing an acceptance's clothes: measured, it made
    /// <c>Lib.Box { Size: a / 2 }</c> a non-overridable <c>TRULIC2076</c> on the
    /// program the bare spelling is accepted for. A qualified spelling that
    /// resolves to nothing therefore DECLINES — <c>false</c> here is "not
    /// established as the same", which is what every caller acts on.
    /// </para>
    /// </summary>
    public bool MemberTypeMeansTheSame(string ownerTypeName, string typeName)
    {
        if (moduleLookup is null || consumingModule is null
            || !moduleLookup.TryGetValue(consumingModule, out var consumer))
        {
            // No module set: there is no second scope to disagree with.
            return true;
        }

        // Where the owner is declared is where its fields' type names were
        // written.
        var dot = ownerTypeName?.LastIndexOf('.') ?? -1;
        if (dot > 0)
        {
            var prefix = ownerTypeName!.Substring(0, dot);
            var member = ownerTypeName.Substring(dot + 1);
            return Bindings?.Bind(prefix, member) is { } qualifiedOwner
                   && moduleLookup.TryGetValue(qualifiedOwner, out var owningModule)
                   && Agree(owningModule, consumer, typeName);
        }

        var declaringOwner = VariantDomains.TypeDeclaringModule(
            consumer, ownerTypeName!, moduleLookup);
        return declaringOwner is null || Agree(declaringOwner, consumer, typeName);
    }

    private bool Agree(ModuleDecl declaringOwner, ModuleDecl consumer, string typeName) =>
        ReferenceEquals(
            VariantDomains.TypeDeclaringModule(declaringOwner, typeName, moduleLookup!),
            VariantDomains.TypeDeclaringModule(consumer, typeName, moduleLookup!));
}

/// <summary>
/// The single owner of "which declared slot does each position of a
/// destructuring pattern bind into" (#680).
///
/// <para>
/// A pattern is syntactically an expression and semantically a binder, so a
/// consumer reasoning about EVALUATED code rides
/// <c>AstWalk.EvaluatedChildren</c> and skips patterns entirely. Skipping is
/// conservative for an EDGE consumer — a call graph, the emits inference — and
/// is NOT conservative for a SLOT consumer: a pattern position is a real typed
/// slot, so skipping it silently drops the check. Such a consumer asks HERE
/// instead, and gets a subject-typed answer rather than a context-free guess at
/// a name.
/// </para>
///
/// <para>
/// <b>The four conditions</b>, asked in one place so no caller can satisfy
/// three: <b>owner</b> (the subject's identity names its TYPE, not merely its
/// variant set), <b>head</b> (the head agrees with that identity, module prefix
/// included), <b>key</b> (the lookup is owner-qualified, so a poisoned bare key
/// is never consulted), <b>scope</b>
/// (<see cref="PatternScope.MemberTypeMeansTheSame"/>). Anything short of all
/// four
/// declines, because a decline costs a true positive while a wrong positive is
/// a non-overridable error on legal code.
/// </para>
///
/// <para>
/// Consumers: <c>TransitionAnalyzer</c> (TRULIC2101, literal-pattern typing)
/// and <c>NumericNarrowingAnalyzer</c> (TRULIC2076, numeric narrowing). If
/// <b>#696</b> moves <c>PositionOwner</c>, this file is its landing site — the
/// conditions already live here, beside the rest of the binder's single-owner
/// scope and typing components.
/// </para>
///
/// <para>
/// This is the pattern half of what <b>#763</b> prescribes — one owner
/// answering "what type does this position declare?" that every position
/// consults, rather than each consumer re-deriving it. The call half is
/// <c>ModuleAnalysis.CallParameterSlots</c>. Anyone continuing that work
/// extends these two rather than building a third.
/// </para>
/// </summary>
internal static class PatternSlots<TSubject>
    where TSubject : class
{
    /// <summary>One position a destructuring pattern binds into: the node
    /// written there, the subject that position holds (null when the four
    /// conditions declined), and a phrase naming the slot.</summary>
    internal readonly record struct Slot(AstNode Node, TSubject? Subject, string? Describes);

    /// <summary>
    /// Walks <paramref name="pattern"/> and records every position where the
    /// walk can descend no further, with the subject that position holds.
    /// <paramref name="isLeaf"/> is the consumer's stopping rule, asked before
    /// any descent, so this walk never descends past a position the consumer
    /// calls a leaf.
    /// </summary>
    public static void Collect(
        AstNode pattern,
        TSubject? subject,
        string? describes,
        ModuleAnalysis? analysis,
        IPatternSubjectResolver<TSubject> resolver,
        PatternScope scope,
        Func<AstNode, bool> isLeaf,
        List<Slot> slots)
    {
        if (isLeaf(pattern))
        {
            slots.Add(new Slot(pattern, subject, describes));
            return;
        }

        switch (pattern)
        {
            case UnaryExpr { Operator: "-" or "+" } unary:
                Collect(unary.Operand, subject, describes, analysis, resolver, scope, isLeaf, slots);
                return;

            case BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } cmp:
                Collect(cmp.Right, subject, describes, analysis, resolver, scope, isLeaf, slots);
                return;

            case CallExpr call:
            {
                var (_, head) = QualifiedVariant(call.Target);
                var owner = PositionOwner(subject, call, head, analysis, resolver, scope);
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var declared = owner is { } o && analysis is not null
                        ? PositionalPayloadType(o, head, i, analysis)
                        : null;
                    Collect(
                        call.Arguments[i],
                        PositionSubject(owner, declared, resolver, scope),
                        declared is null ? null : $"{head}({i + 1})",
                        analysis, resolver, scope, isLeaf, slots);
                }
                return;
            }

            // `ExpressionEmitter.EmitPattern` lowers `Some(p)` to
            // `{ IsSome: true, Value: p }` (#729), so its payload is a real
            // typed position. The payload's subject is the Option's type
            // argument, which only the resolver's subject model carries. The
            // slot is named `Some(…)`, not `Some(1)`, which reads as a pattern.
            case SomeExpr some:
            {
                var payload = subject is null ? null : resolver.OptionPayload(subject);
                Collect(
                    some.Value,
                    payload,
                    payload is null ? null : "Some(…)",
                    analysis, resolver, scope, isLeaf, slots);
                return;
            }

            case ConstructExpr ctor:
            {
                var (_, head) = QualifiedVariant(ctor.Type.Name);
                var owner = PositionOwner(subject, ctor, head, analysis, resolver, scope);
                foreach (var assignment in ctor.Assignments)
                {
                    // A destructuring field is a single-segment path; a longer
                    // one is not a payload position this rule can read.
                    if (assignment is not FieldAssignment field || field.Path.Count != 1)
                        continue;

                    var declared = owner is { } o && analysis is not null
                        ? NamedPositionType(o, head, field.Path[0], analysis)
                        : null;
                    Collect(
                        field.Value,
                        PositionSubject(owner, declared, resolver, scope),
                        declared is null ? null : $"{head}.{field.Path[0]}",
                        analysis, resolver, scope, isLeaf, slots);
                }
                return;
            }
        }
    }

    private static TSubject? PositionSubject(
        (string Owner, bool IsUnion)? owner,
        TypeRef? declared,
        IPatternSubjectResolver<TSubject> resolver,
        PatternScope scope) =>
        owner is not { } o || declared is null
        || !scope.MemberTypeMeansTheSame(o.Owner, declared.Name)
            ? null
            : resolver.ResolvePosition(declared);

    /// <summary>
    /// The type owner a destructuring position belongs to, or null to decline.
    /// The ONE place the four preconditions are asked, so no caller can satisfy
    /// three of them.
    /// </summary>
    private static (string Owner, bool IsUnion)? PositionOwner(
        TSubject? matched,
        AstNode pattern,
        string? head,
        ModuleAnalysis? analysis,
        IPatternSubjectResolver<TSubject> resolver,
        PatternScope scope)
    {
        if (analysis is null || head is null)
            return null;

        var identity = matched is null ? default : resolver.IdentityOf(matched);

        if (matched is not null && identity.HasVariants)
        {
            // An alias over a union reports the UNION's name, so the index is
            // keyed by the declaration rather than the spelling.
            if (identity.UnionName is not { } union)
                return null;

            // A qualified head must name the subject's union DECLARATION in
            // this module, prefix included: `Gamma.Other.Ev.Started` and a local
            // `Ev.Started` agree on every segment but the prefix while naming
            // different declarations with different payload types. The binder
            // answers it (`ModuleAnalysis.PatternQualifierNames`), so this rule,
            // the foreign-variant rule and the rewriter cannot disagree about a
            // spelling.
            //
            // Membership is not asked separately: the owner-qualified lookups
            // read the SAME (union, variant) index, so a head this union does
            // not declare already has no answer there.
            return ExpressionTypes.PatternUnionOwner(pattern) is null
                   || analysis.PatternQualifierNames(pattern, union, identity.UnionDeclaringModule)
                ? (union, true)
                : null;
        }

        // An aggregate value: the head names the aggregate itself, and the
        // identity is the RESOLVED terminal so an alias-typed subject reads its
        // base's members.
        //
        // A QUALIFIED aggregate head declines outright. `PatternOwnerPrefix`
        // decomposes the union shape `Prefix.Owner.Variant`, so `Gamma.Other.S`
        // splits in the wrong place, and splitting it here instead is the
        // hand-rolled comparison the shared reader exists to prevent. A
        // qualified aggregate head is a Roslyn error about the HEAD (CS8121,
        // CS0246), never about the literal, so declining costs nothing.
        return identity.TerminalTypeName is { } aggregate
               && HeadIsBare(pattern)
               && string.Equals(head, aggregate, StringComparison.Ordinal)
            ? (aggregate, false)
            : null;
    }

    private static bool HeadIsBare(AstNode pattern) => pattern switch
    {
        CallExpr { Target: { } target } => HeadIsBare(target),
        ConstructExpr ctor => !ctor.Type.Name.Contains('.'),
        QualifiedIdentifierExpr q => q.Parts.Count <= 1,
        _ => true,
    };

    private static TypeRef? NamedPositionType(
        (string Owner, bool IsUnion) owner, string? head, string field, ModuleAnalysis analysis) =>
        owner.IsUnion
            ? analysis.VariantNamedFieldTypeRef(owner.Owner, head!, field)
            : analysis.MemberDeclaredTypeRef(owner.Owner, field);

    private static TypeRef? PositionalPayloadType(
        (string Owner, bool IsUnion) owner, string? head, int index, ModuleAnalysis analysis) =>
        owner.IsUnion
            ? analysis.VariantPayloadTypeRef(owner.Owner, head!, index)
            : null;

    /// <summary>
    /// The qualifier and variant a destructuring head names.
    /// <para>
    /// TWO SPELLINGS reach here and both must be read: the rewriter writes
    /// <c>Union.Variants.Variant</c>, but a consumer may run BEFORE the
    /// rewriter, where the ordinary spelling is the author's
    /// <c>Union.Variant</c>. The qualifier is used only to ask whether the head
    /// AGREES with the subject, never to key a lookup, so misreading a module
    /// prefix costs a decline rather than a wrong answer.
    /// </para>
    /// </summary>
    private static (string? Owner, string? Variant) QualifiedVariant(AstNode target) =>
        target switch
        {
            IdentifierExpr id when id.Name != "_" => (null, id.Name),
            QualifiedIdentifierExpr q when q.Parts.Count >= 1 => QualifiedVariant(q.Parts),
            CallExpr call => QualifiedVariant(call.Target),
            _ => (null, null),
        };

    private static (string? Owner, string? Variant) QualifiedVariant(string dotted) =>
        QualifiedVariant(dotted.Split('.'));

    private static (string? Owner, string? Variant) QualifiedVariant(IReadOnlyList<string> parts)
    {
        if (parts.Count == 0)
            return (null, null);

        var variant = parts[parts.Count - 1];
        if (parts.Count == 1)
            return (null, (string?)variant);

        // The rewriter's `Union.Variants.Variant` puts the owner one further
        // back; every other spelling has it immediately before the variant.
        var previous = parts[parts.Count - 2];
        return string.Equals(previous, "Variants", StringComparison.Ordinal)
            ? (parts.Count >= 3 ? (string?)parts[parts.Count - 3] : null, (string?)variant)
            : ((string?)previous, (string?)variant);
    }
}
