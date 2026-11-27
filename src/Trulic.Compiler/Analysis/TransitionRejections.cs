using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Resolves the author's half of a transition block's rejection channel (#415,
/// #744). A transition can fail two ways: an arrow's
/// <c>check … rejects U.Variant(…)</c> (a member of the author's error union
/// <c>U</c>), or being invoked from a state it lists no arrow for. The block
/// owns its channel, <c>TransitionRejection&lt;State, U&gt;</c>: the second way
/// is its built-in <c>NotAllowed(State, Command)</c>, and nothing is added to
/// <c>U</c>. A block that rejects nothing uses <c>NoRejection</c> for <c>U</c>.
/// A block whose arrows reject more than one distinct union has no single
/// typed channel and is rejected at analysis time (TRULIC2056).
/// </summary>
internal static class TransitionRejections
{
    /// <summary>The member a row names to say the transition lists no arrow
    /// from the state (<c>rejects NotAllowed</c>).</summary>
    internal const string NotAllowed = "NotAllowed";

    /// <summary>
    /// The distinct errors a block's channel carries, in declaration order:
    /// the union's a decorating block passes on (<see cref="LentError"/>),
    /// then the error of each payload (<see cref="ErrorOf"/>). Empty when the
    /// block rejects nothing. <paramref name="analysis"/> types the tree
    /// <paramref name="block"/> belongs to, so a rewrite reads its own table.
    /// <paramref name="typed"/> is the table a value payload is read on,
    /// <paramref name="analysis"/>'s own when null; the typing pass passes
    /// the table it is building, where a row's rejection reads the block's
    /// channel before that table is shared.
    /// </summary>
    internal static IReadOnlyList<VariantDomain> BlockErrors(
        TransitionsBlock block, ModuleAnalysis analysis, Binding.TypedModule? typed = null)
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

    /// <summary>
    /// The error a decorating block takes from its union's block (#744, Q5):
    /// the declaration <c>TransitionDecoration.Expand</c> judged with the
    /// union module's analysis (<see cref="TransitionsBlock.LentErrorModule"/>),
    /// read in that module whatever this module names it. Null where the
    /// union lends no error.
    /// </summary>
    internal static VariantDomain? LentError(TransitionsBlock block, ModuleAnalysis analysis) =>
        block.LentErrorUnion is not { Length: > 0 } name
            ? null
            : block.LentErrorModule is { } module && analysis.DomainsOfModule(module)?.DomainOf(name) is { } declared
                ? declared
                : RejectionForms.ErrorDomainFor(name, analysis.RejectionDomains);

    /// <summary>
    /// The error a block's arrows reject, or null when it rejects nothing.
    /// When the block rejects more than one (a TRULIC2056 error) the first is
    /// chosen defensively: analysis has already failed the build.
    /// </summary>
    internal static VariantDomain? BlockError(TransitionsBlock block, ModuleAnalysis analysis) =>
        BlockErrors(block, analysis) is { Count: > 0 } errors ? errors[0] : null;

    /// <summary>
    /// The error one rejection payload adds to its block's channel, judged on
    /// the binder's typed table. A payload the binder reads as a value
    /// (<see cref="ReadsAValue"/>, language reference "Qualified names") adds
    /// the declared error its type is, through any alias chain and in the
    /// module that declares it (<see cref="ValueError"/>); a value of any
    /// other type adds none, and the type checker refuses it (TRULIC2103). A
    /// static form adds the owner it writes, judged in the module's scope
    /// (<see cref="RejectionForms.WrittenOwner"/>). An owner the qualifier
    /// does not bring in is refused at the head (TRULIC2001) and keeps the
    /// domain of its name, so a row that writes it is refused alike. Null
    /// where none answers; the owner or member rule then reports the payload.
    /// </summary>
    internal static VariantDomain? ErrorOf(AstNode payload, ModuleAnalysis analysis, Binding.TypedModule? typed = null)
    {
        typed ??= analysis.Typed;
        if (ReadsAValue(payload, typed))
            return typed.TypeOf(payload) is { } value ? ValueError(value, analysis) : null;
        return RejectionForms.Resolve(payload) is { Owner: not null } form
            ? RejectionForms.WrittenOwner(form, analysis.RejectionScope)
              ?? RejectionForms.ErrorDomainFor(form.OwnerType!, analysis.RejectionDomains)
            : null;
    }

    /// <summary>
    /// The error a group of facts rejects into, its channel (§3.6.1, Facts,
    /// rule 3): the error of its first check that names one, as
    /// <see cref="ErrorOf"/> answers it, so a value's error comes from its
    /// type, with its declaring module. Null where the group rejects nothing,
    /// or where that check names no declared error; the rules refuse it there.
    /// </summary>
    internal static VariantDomain? FactError(HandlesGroup group, ModuleAnalysis analysis, Binding.TypedModule? typed = null)
    {
        typed ??= analysis.Typed;
        return FactChannelPayload(group, typed) is { } payload ? ErrorOf(payload, analysis, typed) : null;
    }

    /// <summary>The check of <paramref name="group"/> that decides its
    /// channel: the first that reads a value or names an owner. A bare
    /// member names neither (TRULIC2095). Null where no check does.</summary>
    internal static AstNode? FactChannelPayload(HandlesGroup group, Binding.TypedModule typed) =>
        FactPayloads(group).FirstOrDefault(payload =>
            ReadsAValue(payload, typed) || RejectionForms.Resolve(payload) is { Owner: not null });

    /// <summary>Every rejection a group's facts declare, in source order:
    /// each arrow's <c>check … rejects</c> payload.</summary>
    internal static IEnumerable<AstNode> FactPayloads(HandlesGroup group) =>
        group.Facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks).Select(check => check.RejectsExpr);

    /// <summary>Whether the block rejects at all: a payload or a channel its
    /// union lends, whether or not it resolves to a declared error.</summary>
    internal static bool Rejects(TransitionsBlock block) =>
        block.LentErrorUnion is not null || RejectionPayloads(block).Any();

    /// <summary>The declared error a value of <paramref name="type"/> is,
    /// through its alias chain, or null for any other type: a built-in error
    /// (<see cref="BuiltInError"/>) has no declaration a transition can
    /// reject with.</summary>
    internal static VariantDomain? ValueError(BoundType type, ModuleAnalysis analysis) =>
        analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is { IsError: true, DeclaringModule: { } module } error
        && module != VariantDomains.BuiltInModule
            ? error
            : null;

    /// <summary>How <paramref name="analysis"/>'s module writes the declared
    /// error a payload the binder reads as a value rejects with, or null for
    /// a static form or a value that names no declared error. The docs and
    /// the hover show it beside the spelling.</summary>
    internal static string? ValueErrorSpelling(AstNode payload, ModuleAnalysis analysis) =>
        ReadsAValue(payload, analysis.Typed)
        && analysis.Typed.TypeOf(payload) is { } type
        && ValueError(type, analysis) is { } error
            ? Spelling(error, analysis)
            : null;

    /// <summary>How the module <paramref name="analysis"/> types writes
    /// <paramref name="error"/>: its name where that name reaches this
    /// declaration there, else qualified by the module that declares it, so
    /// two errors of one name read apart.</summary>
    internal static string Spelling(VariantDomain error, ModuleAnalysis analysis) =>
        error.DeclaringModule is { } module && module != VariantDomains.BuiltInModule
        && !(RejectionForms.DeclaredErrorDomainFor(error.Name, analysis.RejectionDomains) is { } seen && seen.SameAs(error))
            ? $"{module}.{error.Name}"
            : error.Name;

    /// <summary>
    /// A block's error that the module a row or a check is written in does
    /// not reach by its own name (O5-S1). The generated code spells it from
    /// its module and needs no import, but a row or a check that names a
    /// member of it writes its name. <paramref name="Import"/> brings the name
    /// in (<c>import P.L { Fault }</c>). <paramref name="Holder"/> is the
    /// module whose type holds that name there, where one does (O5-S3): the
    /// module itself, or one it imports the name from. The import is then
    /// TRULIC2003 until the module gives the name up.
    /// </summary>
    internal sealed record HiddenError(VariantDomain Error, string Import, string? Holder)
    {
        /// <summary>Whether the module itself declares the type that holds
        /// the name, rather than importing it.</summary>
        public bool HeldHere(ModuleAnalysis analysis) => Holder == analysis.Module.Name;
    }

    /// <summary>
    /// <paramref name="error"/> as a <see cref="HiddenError"/> of the module
    /// <paramref name="analysis"/> types, or null where its own name reaches
    /// it there, where accessible imports contest the name, or where something no module declares answers it.
    /// </summary>
    internal static HiddenError? HiddenOf(VariantDomain error, ModuleAnalysis analysis)
    {
        if (error.DeclaringModule is not { } module || module == VariantDomains.BuiltInModule
            || Spelling(error, analysis) == error.Name)
            return null;
        // A declared type answers by the visibility rule the holder reads; the
        // binder may also answer with a private namesake no import brings in
        // (plan item AZ), which holds no name here.
        var ownership = VariantDomains.ResolveTypeOwnership(analysis.Module, error.Name, analysis.ModuleLookup);
        if (ownership.HasVisibleContest)
            return null;
        var holder = ownership.IsAccessible ? ownership.Declaring : null;
        if (holder is null && analysis.BindType(TypeRef.Simple(error.Name)) is { Identity: not BoundTypeIdentity.Declared })
            return null;
        return new HiddenError(error, $"import {module} {{ {error.Name} }}", holder?.Name);
    }


    /// <summary>
    /// The first rejection of <paramref name="block"/> that reads a field's
    /// value of <paramref name="error"/> (<c>Kind.Bad</c>), spelled as
    /// written, or null. An arrow of the block may reject with it, and it
    /// names no type, so a module that cannot write the error's name can
    /// still write it (O5-S3).
    /// </summary>
    internal static string? FieldValueOf(TransitionsBlock block, VariantDomain error, ModuleAnalysis analysis) =>
        RejectionPayloads(block)
            .Where(payload => ReadsAValue(payload, analysis.Typed) && ErrorOf(payload, analysis) is { } of && of.SameAs(error))
            .Select(payload => FieldPath(payload, analysis.Typed))
            .FirstOrDefault(path => path is not null);

    /// <summary>The field path <paramref name="value"/> reads, as its author
    /// writes it (<c>Kind.Bad</c>), or null for a value that starts at a
    /// parameter of one transition, which another arrow does not see. An
    /// emitting rewrite roots a field path on <c>self</c>
    /// (<c>self.Kind.Bad</c>), which the author does not write.</summary>
    private static string? FieldPath(AstNode value, Binding.TypedModule typed) => value switch
    {
        MemberAccessExpr { Object: IdentifierExpr { Name: "self" } self } access
            when typed.SymbolOf(self) is Binding.Symbol.Parameter => access.MemberName,
        MemberAccessExpr access => FieldPath(access.Object, typed) is { } path ? $"{path}.{access.MemberName}" : null,
        QualifiedIdentifierExpr path when typed.PathHeadSymbolOf(path) is Binding.Symbol.Field => string.Join(".", path.Parts),
        IdentifierExpr name when typed.SymbolOf(name) is Binding.Symbol.Field => name.Name,
        _ => null,
    };

    /// <summary>The built-in error a value of <paramref name="type"/> is, such
    /// as <c>ExternFault</c>, or null: a transition refuses it as it refuses
    /// a built-in owner (TRULIC2059).</summary>
    internal static VariantDomain? BuiltInError(BoundType type, ModuleAnalysis analysis) =>
        analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is { IsError: true } error
        && error.DeclaringModule is null or VariantDomains.BuiltInModule
            ? error
            : null;

    /// <summary>
    /// The one classifier of a rejection head (D38): whether the binder reads
    /// <paramref name="payload"/> as a value, or a call on one, rather than an
    /// owner and its member. A dotted name is a member path exactly when its
    /// head is a value (language reference, "Qualified names"), whatever else
    /// shares its name. The head is a value when the typed table binds it to
    /// a field of the record, or to a value name: a parameter, a binding, or
    /// the <c>self</c> an emitting rewrite roots a field path on. A bare name
    /// bound to a value is that value. A value name written in PascalCase is
    /// refused on its own (TRULIC2165), so its spelling keeps the owner
    /// reading and draws one report.
    /// </summary>
    internal static bool ReadsAValue(AstNode payload, Binding.TypedModule typed) =>
        (payload is CallExpr call ? call.Target : payload) switch
        {
            MemberAccessExpr => true,
            QualifiedIdentifierExpr path => IsValue(typed.PathHeadSymbolOf(path), path.Parts[0]),
            IdentifierExpr name => IsValue(typed.SymbolOf(name), name.Name),
            _ => false,
        };

    internal static bool IsValue(Binding.Symbol? symbol, string name) => symbol switch
    {
        Binding.Symbol.Field => true,
        Binding.Symbol.Parameter or Binding.Symbol.Let or Binding.Symbol.LambdaParam
            or Binding.Symbol.ArmBinder or Binding.Symbol.ForallBinder => name.Length > 0 && char.IsLower(name[0]),
        _ => false,
    };

    /// <summary>The names the static payloads of a block write as their
    /// owner: what the transition rules check names a declared error in
    /// scope. A channel its union lends is a declaration the union's module
    /// judged (<see cref="LentError"/>), so its name is checked only where no
    /// declaration answered it.</summary>
    internal static IReadOnlyList<string> WrittenOwnerNames(TransitionsBlock block, ModuleAnalysis analysis)
    {
        var names = block.LentErrorUnion is { Length: > 0 } lent && block.LentErrorModule is null
            ? new List<string> { lent }
            : new List<string>();
        foreach (var payload in RejectionPayloads(block))
            if (!ReadsAValue(payload, analysis.Typed) && ErrorUnionOf(payload) is { } name && !names.Contains(name))
                names.Add(name);
        return names;
    }

    /// <summary>Every author rejection a block declares, in source order: each
    /// arrow's <c>check … rejects</c> payload, then the transition's
    /// <c>otherwise rejects</c> (#744 guarded arrows). Both feed the block's
    /// error channel.</summary>
    internal static IEnumerable<AstNode> RejectionPayloads(TransitionsBlock block)
    {
        foreach (var entry in block.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                    yield return check.RejectsExpr;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
    }

    /// <summary>Whether a <c>rejects</c> row names the block's own
    /// <c>NotAllowed</c>: the bare name, with no owner and no payload.</summary>
    internal static bool NamesNotAllowed(AstNode rejectsValue) =>
        rejectsValue is IdentifierExpr { Name: NotAllowed };

    /// <summary>
    /// Whether a transition row's <c>rejects</c> names the retired injected
    /// member (#744): bare, or qualified by the author's union. The block's
    /// <c>NotAllowed</c> replaces it, and <c>compile fix</c> rewrites it.
    /// </summary>
    internal static bool NamesRetiredInvalidState(AstNode rejectsValue) => rejectsValue switch
    {
        IdentifierExpr id => id.Name == Syntax.RetiredTransitionSpellings.InjectedMember,
        QualifiedIdentifierExpr q => q.Parts.Count >= 2
            && q.Parts[^1] == Syntax.RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    /// <summary>Every transitions block a module declares, on a shape, an
    /// entity or a union.</summary>
    internal static IEnumerable<TransitionsBlock> BlocksOf(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var block = declaration switch
            {
                ShapeDecl s => s.Transitions,
                EntityDecl e => e.Transitions,
                UnionDecl u => u.Transitions,
                _ => null,
            };
            if (block is not null)
                yield return block;
        }
    }

    /// <summary>The <c>rejects</c> values of every transition row in
    /// <paramref name="module"/> that names the retired member.</summary>
    internal static IEnumerable<AstNode> RetiredInvalidStateRows(ModuleDecl module) =>
        BlocksOf(module)
            .SelectMany(block => block.VerifyBlocks)
            .SelectMany(verify => verify.Assertions)
            .Select(assertion => assertion.Expected.RejectsValue)
            .OfType<AstNode>()
            .Where(NamesRetiredInvalidState);

    // A rejection target is `<…>.<Union>.<Variant>`: the union's *simple* name is
    // the second-to-last segment — `OrderError` in both `OrderError.Bad` and a
    // module-qualified `Shared.OrderError.Bad`. That simple name is what an error
    // declaration is keyed by (CollectUnions membership vs `decl.Name`) and what
    // the emitter references for `Result<Shape, U>`, so a qualified target resolves
    // identically to an unqualified one. (Taking `Parts[0]` mis-read a qualified
    // target's module segment as the union; taking the full qualified path would
    // emit an unresolvable C# type.)
    /// <summary>The error union a <c>rejects</c> payload names (<c>E</c> in
    /// <c>E.Member</c>), or null.</summary>
    internal static string? ErrorUnionOf(AstNode rejectsExpr) => rejectsExpr switch
    {
        CallExpr { Target: QualifiedIdentifierExpr q } when q.Parts.Count >= 2 => q.Parts[^2],
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^2],
        // Named-record variant rejection `E.Variant { … }` (ADR-0013): the union
        // is the segment before the variant in the construct type.
        ConstructExpr { Type: var t } when t.Name.Contains('.') => t.Name.Split('.')[^2],
        _ => null
    };
}
