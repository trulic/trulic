using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The index audit carries a SCOPE column and a FILTER column per index, and a
/// hand-written list of indexes cannot catch one that never joins it — such as
/// <c>directEmits</c>, the callee map <c>IntentInferrer</c> builds, which can
/// carry a defect of each column's kind: a scope that ignores the import type
/// list, and a key resolution that ignores qualifier depth.
/// <para>
/// So this gate DISCOVERS the indexes instead.
/// </para>
/// <para><b>What the gate can see.</b> Every field on the two passes whose type
/// is a name-keyed collection — a dictionary, set or lookup. Field names come
/// out of metadata, so a new field is named in the failure and must be
/// registered with both columns filled.</para>
/// <para><b>What the gate cannot see.</b> Indexes that live only in LOCALS.
/// Local variable NAMES are not in metadata (only their types are), so a local
/// index cannot be discovered by name and the gate can only report that a NUMBER
/// changed, never which index changed it. That is strictly weaker than the
/// derived gates elsewhere in this assembly, which name their subject.</para>
/// <para><b>And the number is not the local count.</b> Counting name-keyed
/// collection LOCALS measures 7 in Debug and 6 in Release — the optimizer
/// elides local slots, so an exact count of them is a property of the build
/// configuration rather than of the code. The instrument is
/// ACQUISITION SITES: every `newobj` of a name-keyed collection plus every call
/// returning one, which is what "this pass builds or fetches an index" actually
/// means and which measures identically in both configurations (verified in
/// both). Counting storage measures the compiler; counting acquisition
/// measures the method.</para>
/// </summary>
public class IndexRegistryConvergenceTests
{
    /// <param name="Scope">Which declarations the index is built from.</param>
    /// <param name="Filter">The predicate applied when it is built.</param>
    /// <param name="Questions">Every question the index is read to answer.</param>
    /// <param name="FilterBelongsToAll">
    /// False means one consumer's eligibility rule is imposed on another that
    /// does not share it — one index, two questions, different correct answers.
    /// </param>
    private sealed record IndexEntry(
        string Scope, string Filter, string Questions, bool FilterBelongsToAll, string Note);

    private static readonly Dictionary<string, IndexEntry> Registry = new(StringComparer.Ordinal)
    {
        // ---- UfcsRewriter fields ------------------------------------------
        ["_aliasBaseByName"] = new(
            "module + imports; chains unfold in the DECLARING module",
            "aliases visible to this module, poisoned on conflict",
            "is this name an alias; what does it unfold to", true,
            "both questions are about a name the CONSUMER can spell, which is what visibility means here"),
        ["_aliasByTypeRef"] = new(
            "keyed by declared TypeRef occurrence", "none",
            "what does this occurrence unfold to", true,
            "occurrence keying exists precisely so no visibility filter applies (round 13)"),
        ["_notAliasByTypeRef"] = new(
            "keyed by declared TypeRef occurrence", "occurrences that name no alias in the module that wrote them",
            "is this occurrence no alias, whatever alias of its name the consumer declares", true,
            "the complement of _aliasByTypeRef over the same seeded occurrences, filled at the same site, so "
            + "a consumer alias never answers for another module's union"),
        ["_fieldsByTypeRef"] = new(
            "keyed by declared TypeRef occurrence", "none",
            "what fields does this occurrence's type have", true,
            "as _aliasByTypeRef: occurrence keying is what lets a hidden aggregate be indexed safely (round 15)"),
        ["_caseBinderDomains"] = new(
            "keyed by the case binder's TypeRef occurrence CaseBinderType mints", "none",
            "which union does a match over this case binder's name match over", true,
            "as _fieldsByTypeRef, filled at the same site: the occurrence names one case of the "
            + "domain its pattern was qualified against, so no visibility filter applies (#744)"),
        ["_exampleTypes"] = new(
            "Owner.Example over visible aggregates", "aggregates carrying at least one example",
            "what type does Owner.Example denote", true,
            "the filter IS the question: an aggregate with no examples has no Owner.Example to name"),
        ["_variantDomains"] = new(
            "the module plus its direct imports, on BOTH paths (#622)",
            "domains visible to this module",
            "may a bare pattern name this variant; what is the selected domain's payload type", true,
            "both questions start from a visible subject domain; its owned payload occurrence can "
            + "name a type hidden from the consumer"),
        ["_visibleModuleQualifiers"] = new(
            "this module's name, its import paths, explicit aliases, and each import's IMPLICIT "
            + "last-segment alias", "as scope",
            "may a pattern carry this qualifier; may a construction carry it", true,
            "round 24 made the construction position read this same set through "
            + "UfcsRewriter.ModuleQualifiers, and added the implicit alias both were missing"),
        ["_localFunctionNames"] = new(
            "this module's own functions", "none — any kind",
            "which functions emit into MY class", true,
            "no kind filter, correctly: emission target does not depend on purity"),
        ["_calleeEmits"] = new(
            "built once per project (round 21); resolved in the module's own visible scope (rounds 23-24); "
            + "keyed by DECLARING MODULE and function name (round 26)",
            "none",
            "does this callee's emitted signature wrap its result", true,
            "round 23 fixed the scope, round 24 the import-filter half, round 26 the KEY: a simple "
            + "name ORed across the project marked every same-named function as emitting"),
        ["_calleeOwners"] = new(
            "as functionsByName, whose insertions build it — the module that DECLARED each callable "
            + "this module can resolve",
            "none — every visible function, any kind",
            "which module declared the callee this call resolved to", true,
            "the other half of _calleeEmits's key, built at the resolution site so the two cannot "
            + "answer from different scopes; keyed by declaration IDENTITY because a record's own "
            + "equality would collapse two same-shaped declarations from different modules"),
        ["_importedFunctionClasses"] = new(
            "imported functions the emitter must qualify", "none",
            "which C# class hosts this imported function", true,
            "an emission-target map, not a resolution scope: it answers where a name LIVES, and "
            + "every consumer wants the same answer"),
        ["_aliasQualifiedFunctionClasses"] = new(
            "(alias, function) pairs from this module's imports", "none",
            "which C# class hosts this alias-qualified function", true,
            "as _importedFunctionClasses, keyed by the alias the consumer wrote"),
        ["_declaringNamespaces"] = new(
            "every module in the compilation, keyed by declared module identity", "none",
            "which emitted C# namespace owns a resolved imported union pattern", true,
            "the map is derived once by CSharpEmitter through EmitNamespaceResolver and shared with "
            + "ExpressionEmitter; semantic rewrites do not receive it"),
        ["_patternValueNames"] = new(
            "the rewrite scope of the match or table whose patterns are being qualified",
            "none — every value name in that scope",
            "does a value of this union's name hide the union from a C# name lookup", true,
            "set and restored around one pattern's qualification only, so a nested match reads "
            + "its own scope; a hit only widens the emitted union name to its global form (#1127)"),
        ["_unionVariants"] = new(
            "unions visible to the emitter", "none",
            "which variants does this union name", true,
            "a raw emission-side map; VariantOwnershipRatchetTests freezes that the EFFECTIVE-variant "
            + "question goes to VariantDomains instead"),
        ["_domainsByModule"] = new(
            "one variant-domain index per FOREIGN module, built on demand by DomainsVisibleIn",
            "as VariantDomains.BuildIndex for that module — ITS own declarations and direct imports",
            "what does this name denote in the module that declared the last link of an alias chain",
            true,
            "a per-scope cache, not a scope of its own: the consuming module is deliberately NOT "
            + "in it and answers from _variantDomains instead, so one module cannot have two "
            + "differently-built indexes"),
        ["_moduleLookup"] = new(
            "every module in the compilation, by name — the same map the caller passes or one "
            + "built from allModules",
            "none, deliberately",
            "which ModuleDecl does this module NAME refer to", true,
            "a name resolver, not a visibility scope: filtering it would silently end a chain at a "
            + "module the consumer cannot import, which is the whole class of defect #643 was"),
        ["_transitionFieldRefs"] = new(
            "field names referenced by the transitions block being lowered", "none",
            "is this bare name a transition subject field", true,
            "a per-lowering scratch set, not a declaration index; one question only"),
        ["_bareVariantValues"] = new(
            "the bare variant values of the module being rewritten, keyed by the location of the "
            + "variant name", "only the values a slot resolved to one union",
            "which union does this bare variant value name", true,
            "BareVariants.Resolve reads it from the typing pass over a first rewrite; the "
            + "rewrite only reads it, so the analysis and the code-gen path qualify the same names"),
        ["_bareConstructions"] = new(
            "the bare constructions of the module being rewritten, keyed by the location of the "
            + "brace", "only the constructions a slot typed as a shape or an entity",
            "which shape or entity does this `{ … }` build", true,
            "BareConstructions.Resolve reads it from the typing pass over a first rewrite; the "
            + "rewrite only reads it, so the analysis and the code-gen path write the same name "
            + "(#1241, D14)"),

        ["_guardedPaths"] = new(
            "the guarded Option paths of the module being rewritten, keyed by the location of "
            + "the path", "only the paths whose prefix a guard proves holds a value and whose "
            + "payload answers the next segment",
            "where does this path read through an Option's Value", true,
            "GuardedPaths.Resolve reads it from a typing pass over a first rewrite; the rewrite "
            + "only reads it, so the analysis and the code-gen path expand the same paths (#1360)"),

        ["_handlingScope"] = new(
            "as _moduleLookup, set on BOTH paths from the same local", "none, deliberately",
            "which ModuleDecl declares a handling-form callee, so its error union resolves there",
            true,
            "the analysis path has no _moduleLookup, and the handling form must read the same "
            + "error union on both paths (#860)"),

        // ---- RewriteModuleCore locals --------------------------------------
        ["functionsByName"] = new(
            "module + direct imports, type list honoured", "none — every visible function, any kind",
            "UFCS eligibility; call return type", true,
            "ROUND 19 FIXED THIS. The filter was Kind == Pure, which belongs to eligibility only; "
            + "it now lives in TryRewriteUfcsCall, the consumer whose question it is."),
        ["typeFieldsByName"] = new(
            "module + direct imports, type list honoured", "shape / entity / trait declarations",
            "what fields does this type have", true,
            "the filter IS the question — a declaration kind with no fields cannot answer it"),
        ["scopeLookup"] = new(
            "as _moduleLookup, which it is assigned to", "as _moduleLookup",
            "as _moduleLookup — plus the ImportBindings the pattern position reads", true,
            "materialised once so _importBindings and _moduleLookup cannot derive the same "
            + "fallback differently"),
        ["everyModule"] = new(
            "scopeLookup, or this module alone when the caller passed no module set",
            "as _moduleLookup",
            "as _moduleLookup and _handlingScope, which it seeds", true,
            "one local seeds both fields, so the two paths cannot derive the fallback differently"),
        ["variantDomains"] = new(
            "as _variantDomains, which it is assigned to", "as _variantDomains",
            "as _variantDomains", true,
            "the local that seeds the field and therefore carries the same scope and filter contract"),

        // ---- InferEmits locals ---------------------------------------------
        ["directEmits"] = new(
            "module + direct imports, type list honoured (rounds 23-24) via "
            + "UfcsRewriter.VisibleDeclarations",
            "functions carrying an emit statement, and imported functions whose own module's "
            + "answer marks them (#1374)",
            "does this callee emit, directly or transitively", true,
            "ROUND 24 REGISTERED THIS. Added in round 23 without joining the audit, it then "
            + "produced one defect of each column's kind: the scope ignored the import TYPE LIST, "
            + "and the dotted-name resolution feeding its keys ignored QUALIFIER DEPTH."),
        // `unionNames` is RETIRED, which is why the InferEmits acquisition count
        // below dropped by one. "Is this emitted name a union the module can
        // see" is `VariantDomains`' question, and asking it here from
        // `VisibleDeclarations` could not answer it: that walk filters imported
        // declarations through `DeclaredName`, which returns null for every
        // variant-carrying kind by design, so a selectively-imported union was
        // invisible. It is now asked of the `VariantDomainIndex` the pass
        // already holds — not a name-keyed collection, so it adds no
        // acquisition site of its own.
        ["_answered"] = new(
            "every module InferEmits answered within one outermost call on this thread",
            "none",
            "has this module's answer been computed, or is it being computed (an import cycle)", true,
            "keyed by module reference and cleared when the outermost call returns, so the fixed "
            + "point spans modules without one module's answer being computed twice (#1374)"),
        ["_partial"] = new(
            "the modules of one outermost InferEmits call on this thread", "answers that read a partial answer",
            "is this module's answer partial, so a reader's answer is partial too and is not kept", true,
            "cleared with _answered when the outermost call returns (#1374)"),
        ["allFunctions"] = new(
            "as directEmits — the same visibility walk", "function declarations",
            "which functions are in scope to be emit-classified", true,
            "the filter IS the question: a non-function declaration has no body to classify, and "
            + "visibility is what makes the answer the same for every consumer"),
        ["moduleQualifiers"] = new(
            "UfcsRewriter.ModuleQualifiers(module) — the SAME set the pattern position reads", "none",
            "may a construction carry this qualifier", true,
            "shared with _visibleModuleQualifiers in round 24 rather than recomputed"),
        ["result"] = new(
            "the module's OWN functions only — the map InferEmits returns", "none",
            "which of this module's functions emit, directly or transitively", true,
            "deliberately narrower than directEmits: the answer is about functions the CALLER "
            + "is emitting, while directEmits is the lookup used to compute it"),
        ["emitTypes"] = new(
            "the emit statements in one function body", "none",
            "which union does this function emit", true,
            "a per-function scratch set rather than a declaration index; one question only"),
        ["boundNames"] = new(
            "one FUNCTION's binders — BoundSites.BindersUnder plus its parameters", "none",
            "is this dotted head a value rather than a qualifier", true,
            "NOT BoundNames.OfModule: the decline branch here reports a CALL EDGE, a positive "
            + "claim, so the module-wide over-approximation turns every collision into a wrong "
            + "answer. Memoised per function, since the answer cannot change as the fixed point "
            + "iterates."),
    };

    /// <summary>
    /// The passes whose indexes this audit covers, with the entry point whose
    /// locals are counted.
    /// </summary>
    private static readonly (Type Owner, string Method)[] Passes =
    [
        (TypeIn("Trulic.Compiler.Analysis.UfcsRewriter"), "RewriteModuleCore"),
        (typeof(Compiler.Analysis.IntentInferrer), "InferEmitsCore"),
    ];

    private static Type TypeIn(string fullName) =>
        typeof(Compiler.Analysis.IntentInferrer).Assembly.GetType(fullName)
        ?? throw new InvalidOperationException($"{fullName} not found");

    /// <summary>
    /// Every name-keyed collection FIELD on the audited passes must be
    /// registered. Discovered from metadata, so a new one is named here.
    /// </summary>
    [Fact]
    public void EveryIndexField_IsRegistered()
    {
        var discovered = Passes
            .SelectMany(p => p.Owner.GetFields(
                BindingFlags.NonPublic | BindingFlags.Public
                | BindingFlags.Static | BindingFlags.Instance))
            .Where(f => IsNameKeyedCollection(f.FieldType))
            .Select(f => f.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(discovered);

        var unregistered = discovered.Where(n => !Registry.ContainsKey(n)).ToList();
        Assert.True(unregistered.Count == 0,
            "These indexes exist on an audited pass but are not registered with a scope and a "
            + "filter. Round 23 added one without registering it and round 24 found two defects "
            + "in it, one of each column's kind:\n  "
            + string.Join("\n  ", unregistered));
    }

    /// <summary>
    /// The indexes the gate cannot NAME, counted instead. An acquisition site is
    /// a `newobj` of a name-keyed collection or a call returning one, so this
    /// number moves when an index is added to an audited pass AND when one is
    /// removed — verified in both directions rather than assumed, because a
    /// count that only bites one way would let the direction it exists for
    /// (an index added without registration) pass silently.
    /// <para>
    /// Exact, and stable across Debug and Release. It is the count of SITES, not
    /// of distinct indexes: a helper call that returns an index counts where it
    /// is called, which is the point — an index fetched from an owner is still
    /// an index this pass relies on.
    /// </para>
    /// </summary>
    [Theory]
    // 13: #1134 added the bare payload variant map and, for a caller with no
    // module set, the module lookup its symbol table imports from (15). D16
    // (#1241) retired both: a PascalCase name in a payload is a case, read
    // from the typed slot, so no map of bare payload names is built.
    [InlineData("RewriteModuleCore", 13)]
    // The empty return and populated result are separate acquisition sites.
    // 6: #1374 reads each function's emits as a list, not a set of union names.
    // The pass is InferEmitsCore since #1374 put the cross-module answer cache
    // in front of it; 7, because it reads an imported module's answer.
    [InlineData("InferEmitsCore", 7)]
    public void TheIndexAcquisitionCount_MatchesTheRegistry(string method, int registered)
    {
        var pass = Passes.Single(p => string.Equals(p.Method, method, StringComparison.Ordinal));
        var target = pass.Owner
            .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Public
                               | BindingFlags.Static | BindingFlags.Instance)!;

        Assert.Equal(registered, AcquisitionSites(target, pass.Owner));
    }

    /// <summary>
    /// Every place <paramref name="method"/> constructs or fetches a name-keyed
    /// index. Unlike a local-slot count this survives optimization, because a
    /// construction and a call are real instructions whatever the configuration.
    /// </summary>
    private static int AcquisitionSites(MethodBase method, Type owner)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        var typeArgs = owner.GetGenericArguments();
        var sites = 0;

        foreach (var (op, token) in WalkIl(il))
        {
            MethodBase? target;
            try { target = method.Module.ResolveMethod(token, typeArgs, null); }
            catch (ArgumentException) { continue; }
            if (target is null) continue;

            if (op == System.Reflection.Emit.OpCodes.Newobj)
            {
                if (target.DeclaringType is { } declaring && IsNameKeyedCollection(declaring))
                    sites++;
            }
            else if (op == System.Reflection.Emit.OpCodes.Call
                     || op == System.Reflection.Emit.OpCodes.Callvirt)
            {
                if (target is MethodInfo returning && IsNameKeyedCollection(returning.ReturnType))
                    sites++;
            }
        }
        return sites;
    }

    /// <summary>
    /// The audit's result. Asserted as an exact set so a newly-misfiltered index
    /// fails here and a fixed one must be retired rather than left excused.
    /// </summary>
    [Fact]
    public void EveryFilter_BelongsToEveryQuestionItsIndexAnswers()
    {
        var misfiltered = Registry
            .Where(e => !e.Value.FilterBelongsToAll)
            .Select(e => e.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(misfiltered);

        foreach (var (index, entry) in Registry)
        {
            Assert.True(entry.Scope.Length >= 10, $"'{index}' does not state its scope.");
            Assert.True(entry.Questions.Length >= 10, $"'{index}' does not state its questions.");
            Assert.True(entry.Note.Length >= 40, $"'{index}' has no substantive note.");
            if (!entry.FilterBelongsToAll)
                Assert.True(entry.Note.Contains('#', StringComparison.Ordinal),
                    $"'{index}' applies a filter only one of its questions needs and must name the issue.");
        }
    }

    private static IEnumerable<(System.Reflection.Emit.OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var first = il[pos++];
            System.Reflection.Emit.OpCode op;
            if (first == 0xFE && pos < il.Length) op = TwoByte[il[pos++]];
            else op = OneByte[first];

            var operandSize = op.OperandType switch
            {
                System.Reflection.Emit.OperandType.InlineNone => 0,
                System.Reflection.Emit.OperandType.ShortInlineBrTarget
                    or System.Reflection.Emit.OperandType.ShortInlineI
                    or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                System.Reflection.Emit.OperandType.InlineVar => 2,
                System.Reflection.Emit.OperandType.InlineI8
                    or System.Reflection.Emit.OperandType.InlineR => 8,
                System.Reflection.Emit.OperandType.InlineSwitch =>
                    4 + 4 * BitConverter.ToInt32(il, pos),
                _ => 4,
            };

            if (op.OperandType is System.Reflection.Emit.OperandType.InlineMethod
                or System.Reflection.Emit.OperandType.InlineTok
                && pos + 4 <= il.Length)
                yield return (op, BitConverter.ToInt32(il, pos));

            pos += operandSize;
        }
    }

    private static readonly System.Reflection.Emit.OpCode[] OneByte = BuildOpCodes(false);
    private static readonly System.Reflection.Emit.OpCode[] TwoByte = BuildOpCodes(true);

    private static System.Reflection.Emit.OpCode[] BuildOpCodes(bool twoByte)
    {
        var table = new System.Reflection.Emit.OpCode[256];
        foreach (var field in typeof(System.Reflection.Emit.OpCodes)
                     .GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var op = (System.Reflection.Emit.OpCode)field.GetValue(null)!;
            var isTwoByte = (op.Value & 0xFF00) == 0xFE00;
            if (isTwoByte == twoByte) table[op.Value & 0xFF] = op;
        }
        return table;
    }

    private static bool IsNameKeyedCollection(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;

        // A VariantDomainIndex is a name-keyed index that wraps its own storage
        // rather than being a collection itself, so it is matched by name.
        if (string.Equals(t.Name, "VariantDomainIndex", StringComparison.Ordinal)) return true;

        if (!typeof(IEnumerable).IsAssignableFrom(t) || t == typeof(string)) return false;
        if (t.IsArray || !t.IsGenericType) return false;

        var definition = t.GetGenericTypeDefinition();
        return definition == typeof(Dictionary<,>)
               || definition == typeof(IReadOnlyDictionary<,>)
               || definition == typeof(IDictionary<,>)
               || definition == typeof(HashSet<>)
               || definition == typeof(ISet<>);
    }
}
