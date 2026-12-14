using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Hir;

/// <summary>An input of a <see cref="BoundCheckOwner"/>, as <see cref="CheckOwnerInput"/> names it: a function's
/// parameter, the <c>value</c> of a checked type alias, or a field of a checked shape or entity.</summary>
internal sealed record BoundCheckOwnerInput(string Name, BoundTypeRef Type, SourceLocation Location);

/// <summary>A <see cref="CheckOwner"/> read from the typed IR: a function, or a checked type alias, shape or entity,
/// with its checks, verify blocks and inputs as bound nodes. <see cref="Of(BoundModule)"/> lists a module's owners in
/// the order <see cref="CheckOwners.Of"/> lists them.</summary>
internal sealed record BoundCheckOwner(
    string Module,
    BoundDecl Declaration,
    string Name,
    Visibility Visibility,
    ImmutableArray<BoundCheck> Checks,
    ImmutableArray<BoundVerify> VerifyBlocks,
    ImmutableArray<BoundCheckOwnerInput> Inputs)
{
    /// <summary>The outcome owner key: <c>Module.Function</c> or <c>check:Module.Type</c>.</summary>
    public string Target => Declaration is BoundFunctionDecl ? Module + "." + Name : CheckOwners.CheckTarget(Module, Name);

    /// <summary>The function, or null for a checked type.</summary>
    public BoundFunctionDecl? Function => Declaration as BoundFunctionDecl;

    public bool IsCheckedType => Declaration is not BoundFunctionDecl;

    /// <summary>The function's body; null for a checked type and for a function without one.</summary>
    public BoundBlock? Body => Function?.Body;

    /// <summary>True when the owner runs logic a row can reach: a checked type, or a function with a body.</summary>
    public bool Evaluates => Function is not { Body: null };

    public SourceLocation Location => Declaration.Location;

    /// <summary>The bound function the SMT encoder reads for this owner: its own function, or a synthesized
    /// predicate over its inputs and checks with an empty body.</summary>
    public BoundFunctionDecl AsBoundFunction() => Function
        ?? new BoundFunctionDecl(
            Declaration.Syntax,
            Name,
            Visibility,
            null,
            FunctionKind.Pure,
            [.. Inputs.Select(input => new BoundParameter(Synthesis.NoSyntax, input.Name, input.Type, [])
            {
                Synthesized = true,
                SynthesizedAt = input.Location,
            })],
            new BoundTypeRef(
                Synthesis.NoSyntax,
                BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], Location))
            {
                Synthesized = true,
                SynthesizedAt = Location,
            },
            [],
            [],
            [],
            Checks,
            VerifyBlocks,
            [],
            new BoundBlock(Synthesis.NoSyntax, null, [], null)
            {
                Synthesized = true,
                SynthesizedAt = Location,
            },
            [],
            null)
        {
            Synthesized = true,
            SynthesizedAt = Location,
        };

    /// <summary>The owner of <paramref name="function"/>, declared in the module named <paramref name="module"/>.</summary>
    public static BoundCheckOwner OfFunction(string module, BoundFunctionDecl function) =>
        new(module, function, function.Name, function.Visibility, function.Checks, function.Verify,
            [.. function.Parameters.Select(parameter => new BoundCheckOwnerInput(parameter.Name, parameter.Type, parameter.Location))]);

    /// <summary>The owner a checked type alias, shape or entity is, or null for any other declaration or one without
    /// checks.</summary>
    public static BoundCheckOwner? OfType(string module, BoundDecl declaration) => declaration switch
    {
        BoundTypeAliasDecl { Checks.Length: > 0 } alias => new(module, alias, alias.Name, alias.Visibility, alias.Checks,
            alias.Verify, [new BoundCheckOwnerInput("value", alias.Base, alias.Location)]),
        BoundRecordDecl { Checks.Length: > 0 } record => new(module, record, record.Name, record.Visibility, record.Checks, [],
            [.. record.Fields.Select(field => new BoundCheckOwnerInput(field.Name, field.Type, field.Location))]),
        _ => null,
    };

    /// <summary>The typed form of <paramref name="owner"/> as <paramref name="hir"/> binds it: its function as
    /// <see cref="BoundModule.BindFunction"/> reads it, or the checked type its declaring module binds.</summary>
    public static BoundCheckOwner Of(BoundModule hir, CheckOwner owner) =>
        owner.Declaration is FunctionDecl function
            ? OfFunction(owner.Module, hir.BindFunction(function))
            : OfType(owner.Module, hir.Owning(owner.Declaration).NodeExactly(owner.Declaration) as BoundDecl
                ?? throw new System.InvalidOperationException($"no binding reached the checked type `{owner.Name}`"))
              ?? throw new System.InvalidOperationException($"`{owner.Name}` has no checks");

    /// <summary>Each function of <paramref name="hir"/>, and each type alias, shape and entity with checks, in
    /// declaration order.</summary>
    public static IEnumerable<BoundCheckOwner> Of(BoundModule hir)
    {
        foreach (var declaration in hir.Declarations)
        {
            if (declaration is BoundFunctionDecl function) yield return OfFunction(hir.Syntax.Name, function);
            else if (OfType(hir.Syntax.Name, declaration) is { } owner) yield return owner;
        }
    }
}

/// <summary>A <see cref="TransitionOwners.Owner"/> read from the typed IR: a transition of a <c>transitions</c> block,
/// or a <c>handles</c> group, with the block and the entry or group as bound nodes. <see cref="Of(BoundModule)"/> lists
/// a module's owners in the order <see cref="TransitionOwners.Of"/> lists them.</summary>
internal sealed record BoundTransitionOwner(
    string Target, string Host, BoundTransitions Block, BoundTransitionEntry? Command, BoundHandlesGroup? Facts)
{
    /// <summary>The lent transition of a decorating block, when this owner comes from a written decorating block.</summary>
    public BoundLentTransition? Lent { get; init; }

    /// <summary>The arrows the owner decides between. A transition a decorating block takes over is one arrow, which
    /// enters no case and states no guard of its own, at the site <see cref="SiteOf"/> gives.</summary>
    public IEnumerable<BoundTransitionArrow> Arrows
    {
        get
        {
            if (Lent is { } lent)
            {
                if (!lent.Moves)
                    return [];
                var arrow = lent.Clauses is { } clauses
                    ? clauses with { Target = null, Guard = null, Inherited = true }
                    : new BoundTransitionArrow(
                        Synthesis.NoSyntax, [], [], null, null, [], [], [], null, FromInit: false, FromAny: false)
                    {
                        Synthesized = true,
                        SynthesizedAt = lent.ArrowSiteLocation,
                        SynthesizedEnd = lent.ArrowSiteEnd,
                        Inherited = true,
                    };
                return [arrow];
            }
            return Command is { } command
                ? command.Arrows.Any(arrow => arrow.Inherited)
                    ? command.Arrows.Take(1).Select(arrow => arrow with { Target = null, Guard = null })
                    : command.Arrows
                : Facts!.Facts.SelectMany(fact => fact.Arrows);
        }
    }

    /// <summary>Where <paramref name="arrow"/>, one of <see cref="Arrows"/>, stands, as the projected arrow of
    /// <see cref="TransitionOwners.Owner.Arrows"/> stands.</summary>
    public (SourceLocation Location, SourceLocation? End) SiteOf(BoundTransitionArrow arrow) =>
        Lent is { } lent ? (lent.ArrowSiteLocation, lent.ArrowSiteEnd)
        : Command is { } command ? Block.ArrowSite(command, arrow)
        : (arrow.Location, arrow.End);

    /// <summary>As <see cref="TransitionOwners.IsPlain"/>: <paramref name="arrow"/>, one of <see cref="Arrows"/>, only
    /// moves the state. An arrow a decorating block takes over is plain when it states no check or update.</summary>
    public static bool IsPlain(BoundTransitionArrow arrow, TransitionTargets.EnteredCases cases) => arrow.Inherited
        ? arrow.Checks.Length == 0 && arrow.Updates.Length == 0
        : arrow.IsPlain(cases);

    /// <summary>The cyclomatic complexity of this transition owner.</summary>
    public int Complexity(ModuleAnalysis analysis)
    {
        var arrows = Arrows.ToList();
        var chainExtra = 0;
        if (Lent is not null)
        {
            chainExtra = 0;
        }
        else if (Command is { } command)
        {
            if (!command.Arrows.Any(arrow => arrow.Inherited))
                foreach (var source in TransitionChains.Sources(command))
                    chainExtra += Math.Max(0, TransitionChains.Chain(command, source).Count - 1);
        }
        else
        {
            foreach (var variant in TransitionFacts.VariantsNamed(Facts!))
            {
                var factArrows = TransitionFacts.ArrowsOf(Facts!, variant).Select(p => p.Arrow).ToList();
                foreach (var source in factArrows.SelectMany(TransitionChains.SourcesOf).Distinct())
                    chainExtra += Math.Max(0, factArrows.Count(a => a.FromAny || TransitionChains.SourcesOf(a).Contains(source)) - 1);
            }
        }
        var total = 1 + chainExtra;
        foreach (var arrow in arrows)
        {
            if (!arrow.Inherited && arrow.Guard is { } guard)
                total += CyclomaticComplexity.OfCondition(guard.Syntax, analysis);
            foreach (var check in arrow.Checks)
                total += CyclomaticComplexity.OfCheck((CheckClause)check.Syntax, analysis);
            if (arrow.Target is { } target)
                total += CyclomaticComplexity.ComputeNodeComplexity(target.Syntax, analysis);
            foreach (var update in arrow.Updates)
                total += CyclomaticComplexity.ComputeNodeComplexity(update.Value.Syntax, analysis);
        }
        if (Lent is null)
        {
            if (Command is { OtherwiseRejects: { } otherwise })
                total += CyclomaticComplexity.ComputeNodeComplexity(otherwise.Syntax, analysis);
            else if (Facts is not null)
                foreach (var fact in Facts.Facts)
                    if (fact.OtherwiseRejects is { } factOtherwise)
                        total += CyclomaticComplexity.ComputeNodeComplexity(factOtherwise.Syntax, analysis);
        }
        return total;
    }

    /// <summary>The owners of each <c>transitions</c> block of <paramref name="hir"/>, in declaration order.</summary>
    public static IEnumerable<BoundTransitionOwner> Of(BoundModule hir)
    {
        foreach (var declaration in hir.Declarations)
        {
            var block = declaration switch
            {
                BoundRecordDecl record => record.Transitions,
                BoundUnionDecl union => union.Transitions,
                _ => null,
            };
            if (block is null || block.RefusedDecoration) continue;
            var host = hir.Syntax.Name + "." + declaration.Name;
            if (block.Decorating)
            {
                foreach (var lent in block.Lent)
                    yield return new BoundTransitionOwner($"{host}.{lent.OverloadName}", host, block, null, null) { Lent = lent };
            }
            else
            {
                foreach (var entry in block.Entries)
                    yield return new BoundTransitionOwner(block.CommandTarget(host, entry), host, block, entry, null);
            }
            foreach (var group in block.Handles)
                yield return new BoundTransitionOwner(BoundTransitions.FactTarget(host, group), host, block, null, group);
        }
    }
}
