using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Whether a member's declared type NAME means in a consuming module what it
/// meant where its owner was declared (<see cref="MemberTypeMeansTheSame"/>).
/// It was the scope condition of the pattern walk the typing pass replaced
/// (#1241, <see cref="PatternPositions"/>); the construction doors that read a slot's
/// type off a declaration by its name still ask it. Both members may be null —
/// off the module path there is no second scope to disagree with — but an
/// UNDER-SUPPLIED context is not spellable: the import bindings are DERIVED
/// here, memoised, rather than accepted from a caller.
/// <para>
/// That is not a convenience. <c>ImportBindings.For</c> is a pure function of
/// the two fields this type already carries, so a caller could never hold
/// information the type lacks — it could only fail to compute it. Accepting it
/// as a parameter made a starved context a legal value that silently degrades
/// the head condition to "accept", which is a wrong answer wearing a decline's
/// clothes. One consumer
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
internal sealed class MemberTypeScope(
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
