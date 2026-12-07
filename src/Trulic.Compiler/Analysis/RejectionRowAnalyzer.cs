using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates what a <c>rejects</c> EXPECTATION names, against the error channel
/// its subject returns. A verify row is not a construction,
/// so <see cref="VariantConstructionAnalyzer"/> declines the position and this
/// rule answers it instead — with two differences that matter:
/// <list type="bullet">
///   <item>It reads the channel's EFFECTIVE variants, so an extern's injected
///   <c>Unexpected</c> and the built-in error unions resolve. A transitions
///   row's bare <c>NotAllowed</c> names the block's own refusal (#744).</item>
///   <item>It resolves a bare member in the DECLARED channel, so a second
///   visible error type sharing that member's name changes no answer.</item>
/// </list>
/// A braced expectation compares the fields it writes, so a field the member
/// does not declare is reported and an omitted field is not (§6.1.3, §7.5).
/// <para>
/// Every code here is one an existing rule already owns, and the two positional
/// rules share <see cref="VariantConstructionAnalyzer"/>'s own wording so one
/// code never speaks two ways: an owner naming no visible type is
/// <see cref="DiagnosticCodes.UndefinedType"/>, a member outside the channel is
/// <see cref="DiagnosticCodes.ClosedRejectionSetViolation"/> — the same
/// violation a <c>reject</c> statement draws one position over — a row on a
/// subject that rejects nothing is
/// <see cref="DiagnosticCodes.UndeclaredRejection"/>, a payload writes its
/// fields under the two codes ADR-0013 states, and a value the field's declared
/// type cannot hold is <see cref="DiagnosticCodes.ScalarSlotTypeMismatch"/>,
/// through <see cref="Binding.ConversionLattice"/>.
/// </para>
/// </summary>
public static class RejectionRowAnalyzer
{
    /// <summary>One rejection expectation: the value the row wrote, the error
    /// channel its subject returns (null when the subject rejects nothing), and
    /// the subject named in a message. <paramref name="Hidden"/> is a
    /// transition block's error its module does not import by name, with the
    /// import that brings it in (O5-S1).</summary>
    private readonly record struct Row(
        AstNode Value,
        string? Channel,
        string Subject,
        HashSet<string>? AliasRejections = null,
        bool TransitionRow = false,
        IReadOnlyList<(string Module, TypeAliasDecl Alias)>? AliasChain = null,
        ChannelSet? Channels = null,
        TransitionRejections.HiddenError? Hidden = null,
        bool IsFunction = false,
        bool ThrowingCheck = false);

    /// <summary>
    /// <paramref name="scopeModules"/> is the module set the analysis runs
    /// over — the whole project where the caller has it. Every reader inside
    /// walks <c>module.Imports</c> to decide what this module may SPELL, so a
    /// wider set never widens visibility; it only completes the facts a domain's
    /// EFFECTIVE members depend on, which are project-wide (an extern in
    /// another module injects <c>Unexpected</c>).
    /// </summary>
    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> scopeModules) =>
        Analyze(module, scopeModules, analysis: null);

    /// <remarks><paramref name="analysis"/> types <paramref name="module"/>
    /// and answers a transitions block's error
    /// (<see cref="TransitionRejections.BlockError"/>); without it the module
    /// is typed over <paramref name="scopeModules"/>.</remarks>
    internal static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> scopeModules, ModuleAnalysis? analysis)
    {
        var names = RejectionScope.For(module, scopeModules);
        var slots = NumericNarrowingAnalyzer.VisibleAliases.For(module, scopeModules);
        var typed = new Lazy<ModuleAnalysis>(() => analysis
            ?? ModuleAnalysis.Build(module, scopeModules.Contains(module) ? scopeModules : [module, .. scopeModules]));
        var helps = new Lazy<IReadOnlyDictionary<AstNode, string>>(
            () => VariantConstructionAnalyzer.Helps(module, scopeModules));

        foreach (var row in Rows(module, scopeModules, names, typed))
        {
            if (row.Value is IdentifierExpr { Name: TrulicIdentifier.RowBlank } blank)
            {
                yield return UndefinedReferenceAnalyzer.SuggestedRowBlank(blank.Location);
                continue;
            }
            // A spelling that LOOKS like a member application and is neither
            // of the two the language defines states a payload nothing reads.
            // Refused wherever it is written, channel or no channel.
            if (RejectionForms.IsMalformedApplication(row.Value))
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    "A `rejects` expectation applies an error member to one argument "
                    + "list, written positionally or by name. "
                    + $"{TrulicExpressionFormatter.Format(row.Value)} is neither.",
                    DiagnosticSeverity.Error,
                    row.Value.Location);
                continue;
            }

            if (row.AliasRejections is { } aliasRejections)
            {
                // The owner is judged first, as every other row's is: one its
                // qualifier does not bring in names no error at all, which
                // is a different defect from a member the checks do not
                // declare.
                if (RejectionForms.Resolve(row.Value) is { Owner: not null } qualified
                    && RejectionHeads.Judge(qualified, ChannelSet.Empty, names)
                        is { Verdict: HeadVerdict.UnknownOwner })
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UndefinedType,
                        $"Verify row rejects '{qualified.Spelling}', but "
                        + $"'{qualified.Owner}' is not a declared error type; "
                        + $"{row.Subject} rejects only what its checks declare.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = qualified.OwnerPrefix is { } prefix
                            ? $"'{prefix}' does not bring '{qualified.OwnerType}' into scope. "
                              + "A qualifier reaches only the names its import brings in."
                            : null,
                    };
                    continue;
                }
                var identity = AliasRejectionKinds.RowIdentity(row.Value, row.AliasChain ?? [], names)
                    ?? CommonEmitter.ResolveVariantName(row.Value);
                if (!aliasRejections.Contains(identity))
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{identity}' is not declared by a check on {row.Subject}.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = aliasRejections.Count == 0
                            ? "The alias declares no rejected check outcomes."
                            : "Declared check outcomes: " + string.Join(", ", aliasRejections.OrderBy(x => x, StringComparer.Ordinal)) + ".",
                    };
                }
                continue;
            }

            if (row.Channel is null)
            {
                if (RejectionForms.Resolve(row.Value) is { } spelled)
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UndeclaredRejection,
                        row.TransitionRow
                            ? $"Verify row rejects '{spelled.Spelling}', but {row.Subject} declares no "
                              + "`check … rejects` clause, so it refuses only with `NotAllowed`."
                            : $"Verify row rejects '{spelled.Spelling}', but {row.Subject} declares no "
                              + "`rejects` clause, so it can only succeed.",
                        DiagnosticSeverity.Error,
                        row.Value.Location);
                }
                continue;
            }

            // A function's row resolves against every channel of its clause
            // (language reference §4.2); a block's or a group's has one.
            var target = row.Channels is { } channels
                ? RejectionForms.ResolveTarget(row.Value, channels, names)
                : RejectionForms.ResolveTarget(row.Value, row.Channel, names);
            switch (target.Kind)
            {
                // The owner is named as WRITTEN, qualifier included. A prefix
                // that binds nothing and a type nothing declares are one
                // defect from the author's side — the owner they wrote names
                // no visible error type — and naming only the type half of a
                // qualified spelling points at a name that may well exist.
                case RejectionTargetKind.UnknownOwner:
                    // The import collision already explains why this spelling has no owner.
                    if (row.TransitionRow && target.Form.OwnerPrefix is null && target.Form.OwnerType is { } owner
                        && VariantDomains.ResolveTypeOwnership(module, owner, typed.Value.ModuleLookup).HasVisibleContest)
                        break;
                    yield return new Diagnostic(
                        DiagnosticCodes.UndefinedType,
                        $"Verify row rejects '{target.Form.Spelling}', but "
                        + $"'{target.Form.Owner}' is not a declared error type; "
                        + $"{row.Subject} rejects '{row.Channel}'.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = JoinHelp(
                            target.Form.OwnerPrefix is { } prefix
                                ? $"'{prefix}' does not bring '{target.Form.OwnerType}' into scope. "
                                  + "A qualifier reaches only the names its import brings in."
                                : null,
                            row.Hidden is { } hidden && target.Form.OwnerType == hidden.Error.Name
                                ? HiddenErrorHelp(hidden, target.Form.Variant, typed.Value)
                                : null),
                    };
                    break;

                case RejectionTargetKind.UnknownMember:
                {
                    // A bare name outside a clause of several channels is
                    // outside all of them, and the help lists what they carry.
                    var several = target.Form.Owner is null && row.Channels is { ListsChannels: true };
                    yield return new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{target.Form.Variant}' is not a variant of "
                        + $"'{(several ? row.Channel : target.Domain?.Name ?? row.Channel)}' in {row.Subject}.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = several
                            ? $"'{row.Channel}' carries: " + string.Join(", ", row.Channels!.Kinds.Select(k => k.Spelling)) + "."
                            : DeclaredMembersHelp(target.Domain, row.Channel!),
                    };
                    break;
                }

                // Two channels carry a bare member: the contract rules report
                // it once (TRULIC2170).
                case RejectionTargetKind.Ambiguous:
                    if (row.ThrowingCheck)
                        yield return new Diagnostic(
                            DiagnosticCodes.AmbiguousRejection,
                            $"Rejection '{target.Form.Variant}' in a verify row of {row.Subject} names more than one throwing check's error.",
                            DiagnosticSeverity.Error, row.Value.Location)
                        {
                            Help = "Qualify the rejection with its declared owner.",
                        };
                    break;

                // A declared-error member may state a false claim. An alias
                // or record rejection must belong to a function's clause.
                case RejectionTargetKind.ForeignOwner when RejectionHeads.RefusesForeignOwnedRow(target, row.IsFunction):
                    yield return new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{target.Form.Spelling}' belongs to '{target.Domain!.Name}', not to '{row.Channel}', in {row.Subject}.",
                        DiagnosticSeverity.Error,
                        row.Value.Location);
                    break;
                case RejectionTargetKind.ForeignOwner:
                case RejectionTargetKind.Resolved:
                    foreach (var diagnostic in PayloadDiagnostics(target, row.Value.Location, slots))
                        yield return diagnostic.Code == DiagnosticCodes.PositionalVariantConstruction
                            && helps.Value.TryGetValue(row.Value, out var help)
                            ? diagnostic with { Help = help }
                            : diagnostic;
                    break;
            }
        }
    }

    private static string? JoinHelp(string? first, string? second) =>
        first is null ? second : second is null ? first : $"{first} {second}";

    /// <summary>The help for a row that names a block's error its module does
    /// not import by name (O5-S1): the generated code needs no import, but the
    /// row's spelling does, and a member written alone needs none. Where
    /// another type holds the name (O5-S3), the import is TRULIC2003 until
    /// the module gives the name up, so the help says that first.</summary>
    private static string HiddenErrorHelp(TransitionRejections.HiddenError hidden, string member, ModuleAnalysis analysis)
    {
        var name = hidden.Error.Name;
        var alone = $"A row that writes the member alone (`rejects {member}`) is read in the block's error and needs no import.";
        if (hidden.Holder is not { } holder)
            return $"'{name}' is declared in '{hidden.Error.DeclaringModule}', and this module does not import it by name. "
                + $"A row that names the block's error needs it in scope: `{hidden.Import}`. {alone}";
        var here = hidden.HeldHere(analysis);
        return $"'{name}' in this module is the type {(here ? "it declares" : $"module '{holder}' declares")}, so a row cannot "
            + $"name the block's error '{TransitionRejections.Spelling(hidden.Error, analysis)}'. {alone} To name the error, "
            + (here ? $"rename the '{name}' this module declares" : $"import only the names you use from '{holder}', leaving out '{name}'")
            + $", then import it: `{hidden.Import}`.";
    }

    /// <summary>The members the channel does carry, so the author can pick one.
    /// Null when the channel resolved to nothing, where there is no list to
    /// offer.</summary>
    private static string? DeclaredMembersHelp(VariantDomain? domain, string channel) =>
        domain is null
            ? null
            : $"'{channel}' declares: "
              + string.Join(", ", domain.EffectiveVariants.Select(v => v.Name)) + ".";

    private static IEnumerable<Diagnostic> PayloadDiagnostics(
        RejectionTarget target, SourceLocation rowLocation, NumericNarrowingAnalyzer.VisibleAliases slots)
    {
        var member = target.Member!;
        var owner = target.Domain!.Name;
        // TypeChecker reports braces on carried owned rejections as TRULIC2172.
        if (target.Kind == RejectionTargetKind.Resolved && target.Domain.IsAliasRejection
            && target.Form.NamedPayload is not null)
            yield break;

        foreach (var diagnostic in NamedPayloadDiagnostics(target, owner, member, slots))
            yield return diagnostic;

        if (target.Form.PositionalPayload is not { } positional)
            yield break;

        // ADR-0013: two or more payload fields are spelled by name, so a
        // positional expectation past arity 1 states what the construction rule
        // refuses. Both rules read one wording, so one code never says two
        // things.
        if (member.Fields.Count >= 2)
        {
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantConstruction,
                VariantConstructionAnalyzer.PositionalConstructionMessage(owner, member),
                DiagnosticSeverity.Error,
                rowLocation);
            yield break;
        }

        if (positional.Count == member.Fields.Count)
        {
            for (var i = 0; i < positional.Count; i++)
                foreach (var diagnostic in SlotDiagnostics(
                    positional[i], member.Fields[i], owner, member.Name, slots))
                {
                    yield return diagnostic;
                }
            yield break;
        }

        yield return new Diagnostic(
            DiagnosticCodes.PositionalVariantArity,
            VariantConstructionAnalyzer.PositionalArityMessage(owner, member, positional.Count),
            DiagnosticSeverity.Error,
            rowLocation);
    }

    /// <summary>
    /// A braced payload's fields: each must be one the member declares, and each
    /// value must fit the field's declared type. A field written twice is
    /// <see cref="FieldNameAnalyzer"/>'s. An omitted field is not reported: an expectation states
    /// which fields must match.
    /// </summary>
    private static IEnumerable<Diagnostic> NamedPayloadDiagnostics(
        RejectionTarget target, string owner, UnionVariant member, NumericNarrowingAnalyzer.VisibleAliases slots)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assignment in target.Form.NamedPayload ?? [])
        {
            // A nested path names a field OF a field, which no expectation
            // compares: the emitter pairs a payload item with one declared
            // field. Discarding it would drop a stated condition, so it is
            // refused rather than skipped.
            if (assignment.Path.Count != 1)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    VariantConstructionAnalyzer.PayloadPathMessage(
                        owner, member, assignment.Path),
                    DiagnosticSeverity.Error,
                    assignment.Location);
                continue;
            }
            var name = assignment.Path[0];

            var field = member.Fields.FirstOrDefault(f => f.Name == name);
            if (field is null)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    VariantConstructionAnalyzer.UnknownFieldMessage(owner, member, name),
                    DiagnosticSeverity.Error,
                    assignment.Location);
                continue;
            }

            // A field named twice is FieldNameAnalyzer's (#1353); its second
            // value is not checked again.
            if (!seen.Add(name))
                continue;

            foreach (var diagnostic in SlotDiagnostics(
                assignment.Value, field, owner, member.Name, slots))
            {
                yield return diagnostic;
            }
        }
    }

    /// <summary>
    /// Whether a written value fills the field it is compared against. The
    /// question, the table, the predicates and the wording are all
    /// <see cref="NumericNarrowingAnalyzer"/>'s — the rule that answers it for
    /// a shape construction at the same slot — so a payload field and a
    /// construction field cannot disagree about one value. The two messages
    /// differ only in the SITE they name, which is what each position is;
    /// <c>RejectionRowAnalyzerTests.TheSlotMessage_IsTheConstructionRulesOwn</c>
    /// asserts the rest against the construction rule's own output rather than
    /// against a copy of its wording.
    /// <para>
    /// It exists here because the owner cannot SEE this position. A verify row
    /// is not a code root, so nothing walks an expectation as a typed landing
    /// site (#600, #689). This rule hands the owner the pair the row wrote and
    /// takes its answer; it decides nothing of its own.
    /// </para>
    /// <para>
    /// WHAT IT REACHES, exactly: a CONSTANT at a governed built-in scalar slot.
    /// A constant target-types to its slot, so <c>"2026-01-20"</c> at a
    /// <c>Date</c> and <c>9</c> at a <c>Decimal</c> are the slot's own value
    /// rather than a <c>String</c> and an <c>Integer</c>. An ALIAS-typed slot
    /// declines here as it declines there: unfolding one reads the consuming
    /// module's names, and a chain whose intermediate link a same-named alias
    /// shadows resolves to the wrong primitive
    /// (probes/602-alias-chain-intermediate-collision).
    /// </para>
    /// <para>
    /// Everything WIDER — a non-constant value, a generic slot, an entity, an
    /// alias chain — is admissibility at an exotic slot, which no rule answers
    /// for a construction either (#842, #680, #696). Those pairs reach the
    /// emitter, where the payload is a target-typed position and the coercion
    /// owner decides, exactly as it decides for a body construction.
    /// </para>
    /// </summary>
    private static IEnumerable<Diagnostic> SlotDiagnostics(
        AstNode value, FieldDecl field, string owner, string member, NumericNarrowingAnalyzer.VisibleAliases aliases)
    {
        var slot = field.Type.Name;
        if (!NumericNarrowingAnalyzer.IsTheBuiltInItself(slot, aliases)
            || !NumericNarrowingAnalyzer.IsConstant(value)
            || NumericNarrowingAnalyzer.ConstantSpellsSlot(value, slot))
        {
            yield break;
        }

        // The value's own class, read off the AST rather than re-derived. A
        // constant that does not target-type to its slot is read as the scalar
        // its literal kind names, and only the MESSAGE depends on it — the
        // refusal was decided above, by the owner.
        if (WrittenClass(value) is not { } written
            || !ConversionLattice.Governs(written, slot)
            || ConversionLattice.Accepts(written, slot))
        {
            yield break;
        }

        yield return new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Describe(written)} cannot fill the `{slot}` slot required here by "
            + $"field '{field.Name}' of '{owner}.{member}': "
            + TypeProse.Remedy(written, slot) + ".",
            DiagnosticSeverity.Error,
            value.Location);
    }

    /// <summary>
    /// The scalar class a written CONSTANT reads as. ARITHMETIC is not one:
    /// the owner declines a <c>+</c>, <c>-</c> or <c>*</c> value at this rule
    /// because the class of a composed expression is a widening question its
    /// operands answer together, and reading one operand makes the answer
    /// depend on which side it was written. So arithmetic declines here too,
    /// which is what "the same rule" means.
    /// </summary>
    private static string? WrittenClass(AstNode value) => value switch
    {
        UnaryExpr { Operator: "-" } negated => WrittenClass(negated.Operand),
        LiteralExpr { Kind: LiteralKind.String } => "String",
        LiteralExpr { Kind: LiteralKind.Boolean } => "Boolean",
        LiteralExpr { Kind: LiteralKind.Integer } => "Integer",
        LiteralExpr { Kind: LiteralKind.Decimal } => "Decimal",
        _ => null,
    };

    /// <summary>
    /// Every rejection expectation a module writes, paired with the channel its
    /// subject returns: a function's <c>rejects</c> clause (its EFFECTIVE one,
    /// so an extern's <c>ExternFault</c> resolves), a transitions block's error
    /// type, and a <c>handles</c> group's <c>rejects</c>. A function that declares none yields
    /// its rows with a null channel, because a row there is refused rather than
    /// skipped.
    /// <para>
    /// A function's rows come from <see cref="VariantConstructionAnalyzer.AssertionsOf"/>,
    /// which reads its <c>forall</c> blocks too, but only a <c>verify</c> block
    /// without <c>forall</c> yields a rejection row: the parser refuses a
    /// <c>rejects</c> row inside <c>forall</c> (#922), because a universal claim
    /// states a value, not a rejection.
    /// </para>
    /// </summary>
    private static IEnumerable<Row> Rows(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> scopeModules,
        RejectionScope names,
        Lazy<ModuleAnalysis> analysis)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                {
                    var channels = RejectionChannels.Of(fn, names.Domains);
                    var throwingCheck = channels.IsEmpty && fn.Checks.Count > 0;
                    if (throwingCheck)
                        channels = RejectionHeads.ThrowingCheckKinds(fn, analysis.Value);
                    var channel = channels.IsEmpty ? null : channels.Spelling;
                    var subject = $"function '{fn.Name}'";
                    foreach (var assertion in VariantConstructionAnalyzer.AssertionsOf(fn))
                        if (assertion.Expected.RejectsValue is { } value)
                            yield return new Row(value, channel, subject, Channels: channels.IsEmpty ? null : channels,
                                IsFunction: true, ThrowingCheck: throwingCheck);
                    break;
                }

                case TypeAliasDecl alias:
                {
                    var kinds = AliasKinds(alias, module, scopeModules, names);
                    var chain = AliasRejectionKinds.ChainOf(alias, module, ModuleAnalysis.Build(module, scopeModules));
                    foreach (var block in alias.VerifyBlocks)
                        foreach (var assertion in block.Assertions)
                            if (assertion.Expected.RejectsValue is { } value)
                                yield return new Row(value, null, $"type alias '{alias.Name}'", kinds, AliasChain: chain);
                    break;
                }

                case ShapeDecl { Transitions: { } shapeTransitions } shape:
                    foreach (var row in TransitionRows(shapeTransitions, shape.Name, TransitionFacts.UnionsIn(module, scopeModules), analysis))
                        yield return row;
                    break;

                case EntityDecl { Transitions: { } entityTransitions } entity:
                    foreach (var row in TransitionRows(entityTransitions, entity.Name, TransitionFacts.UnionsIn(module, scopeModules), analysis))
                        yield return row;
                    break;

                case UnionDecl { Transitions: { } unionTransitions } union:
                    foreach (var row in TransitionRows(unionTransitions, union.Name, TransitionFacts.UnionsIn(module, scopeModules), analysis))
                        yield return row;
                    break;

            }
        }
    }

    private static HashSet<string> AliasKinds(
        TypeAliasDecl alias,
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> scopeModules,
        RejectionScope names)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        var analysis = ModuleAnalysis.Build(module, scopeModules);
        IEnumerable<BoundTypeDeclaration> aliases = new[]
        {
            new BoundTypeDeclaration(module, alias, 0),
        }.Concat(analysis.AliasDeclarationsOf(alias.BaseType));
        foreach (var declaration in aliases)
        {
            var current = (TypeAliasDecl)declaration.Declaration;
            var ownerScope = ReferenceEquals(declaration.Module, module)
                ? names
                : RejectionScope.For(declaration.Module, scopeModules);
            foreach (var check in current.Checks)
                kinds.Add(AliasRejectionKinds.CheckIdentity(
                        check.RejectsExpr, declaration.Module.Name, current.Name, ownerScope)
                    ?? CommonEmitter.ResolveVariantName(check.RejectsExpr));
        }
        return kinds;
    }

    /// <summary>
    /// A transitions block's rows. The block owns its channel (#744): a bare
    /// <c>NotAllowed</c> names the block's own refusal and needs no check, so
    /// it is not a row of the author's error union.
    /// </summary>
    private static IEnumerable<Row> TransitionRows(
        TransitionsBlock block, string ownerName, Func<string, UnionDecl?> unionNamed, Lazy<ModuleAnalysis> analysis)
    {
        foreach (var assertion in block.VerifyBlocks.SelectMany(b => b.Assertions))
        {
            if (assertion.Expected.RejectsValue is not { } value)
                continue;
            // A row of facts (#744) rejects into its group's channel.
            if (TransitionFacts.SequenceOf(assertion) is { } sequence)
            {
                // The group's error as the binder answers it, judged and
                // spelled as a command's block error is below.
                if (TransitionFacts.GroupOf(block, sequence, analysis.Value, unionNamed) is { } group)
                {
                    var factError = TransitionRejections.FactError(group, analysis.Value);
                    yield return new Row(
                        value,
                        factError is null
                            ? TransitionRejections.FactChannelPayload(group, analysis.Value.Typed) is null ? null : UnresolvedChannel
                            : TransitionRejections.Spelling(factError, analysis.Value),
                        $"the `{group.Union.Name}` facts in '{ownerName}'",
                        Channels: factError is null ? null : RejectionHeads.SingleChannel(factError),
                        Hidden: factError is null ? null : TransitionRejections.HiddenOf(factError, analysis.Value));
                }
                continue;
            }
            if (TransitionRejections.NamesNotAllowed(value) || TransitionRejections.NamesRetiredInvalidState(value))
                continue;
            // The block's error as the binder answers it, which a row's module
            // may not name: the judgment reads the declaration, not its name.
            // A block whose rejections resolve to no declared error is refused
            // where they are written, so its row meets a channel that names no
            // domain and is not judged a second time.
            // It is spelled as the row's module writes it (O5-S1), from its
            // module where that module does not import it by name.
            var error = TransitionRejections.BlockError(block, analysis.Value);
            yield return new Row(
                value,
                error is null
                    ? TransitionRejections.Rejects(block) ? UnresolvedChannel : null
                    : TransitionRejections.Spelling(error, analysis.Value),
                $"'{ownerName}' transitions",
                Channels: error is null ? null : RejectionHeads.SingleChannel(error),
                Hidden: error is null ? null : TransitionRejections.HiddenOf(error, analysis.Value)) { TransitionRow = true };
        }
    }

    /// <summary>The channel of a block that rejects with nothing a declared
    /// error answers: a name no domain carries
    /// (<see cref="RejectionTargetKind.UnknownChannel"/>).</summary>
    private const string UnresolvedChannel = "";

    private static IEnumerable<Row> RowsIn(
        IReadOnlyList<VerifyBlock> blocks, string? channel, string subject)
    {
        foreach (var block in blocks)
            foreach (var assertion in block.Assertions)
                if (assertion.Expected.RejectsValue is { } value)
                    yield return new Row(value, channel, subject);
    }
}
