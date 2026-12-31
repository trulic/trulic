using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>The typed high-level IR of one module: its imports and declarations, bound over the modules it was
/// analysed with.</summary>
internal sealed partial class BoundModule
{
    private readonly Dictionary<SyntaxNode, BoundNode> _bySyntax;
    private readonly Dictionary<SyntaxNode, BoundExpr> _slotted;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ParsedModule, BoundModule> _foreign =
        new(ModuleIdentity.Instance);
    private readonly IReadOnlyDictionary<SourceLocation, BoundExpr> _rootValues;
    private readonly Lazy<IReadOnlyList<RedundantLetAnnotation>> _redundantAnnotations;
    private readonly Lazy<BoundScopes> _scopes;
    private readonly Lazy<ImmutableArray<Diagnostic>> _diagnostics;
    private readonly Lazy<IReadOnlyDictionary<SourceLocation, BareVariantValue>> _bareVariants;

    internal BoundModule(
        ParsedModule syntax,
        ImmutableArray<BoundImport> imports,
        ImmutableArray<BoundDecl> declarations,
        Func<ImmutableArray<Diagnostic>> diagnostics,
        ImmutableArray<BoundType> referencedTypes,
        ModuleAnalysis analysis,
        Dictionary<SyntaxNode, BoundNode> bySyntax,
        Dictionary<SyntaxNode, BoundExpr> slotted,
        IReadOnlyDictionary<SourceLocation, BoundExpr> rootValues)
    {
        Syntax = syntax;
        Imports = imports;
        Declarations = declarations;
        _diagnostics = new(diagnostics);
        ReferencedTypes = referencedTypes;
        Analysis = analysis;
        Facts = analysis.Facts;
        _bySyntax = bySyntax;
        _slotted = slotted;
        _rootValues = rootValues;
        _declarationTags = new(() => [.. WrittenTags()]);
        _redundantAnnotations = new(() => [.. HirInferredTypes.RedundantAnnotations(this)]);
        _scopes = new(() => BoundScopes.Of(Facts, analysis));
        _bareVariants = new(() => BareVariants.Read(syntax, analysis));
        Protected = new(this);
    }

    /// <summary>The values that an error must not repeat.</summary>
    public ProtectedValues Protected { get; }

    private readonly Lazy<ImmutableArray<(BoundTag Tag, bool Attribute)>> _declarationTags;

    public ImmutableArray<(BoundTag Tag, bool Attribute)> DeclarationTags => _declarationTags.Value;

    internal IEnumerable<(BoundTag Tag, bool Attribute)> TagApplications()
    {
        foreach (var application in DeclarationTags)
            yield return application;
    }

    internal IEnumerable<BoundExpr> DeclarationTagArguments(bool emittedOnly = false)
    {
        foreach (var (tag, attribute) in DeclarationTags)
            if (!emittedOnly || attribute)
                foreach (var argument in tag.Arguments)
                    yield return argument.Value;
    }

    private IEnumerable<(BoundTag Tag, bool Attribute)> WrittenTags()
    {
        if (SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } module) yield break;
        if (SingleDeclarationIndex is { } index && (uint)index < (uint)module.Declarations.Count)
        {
            var single = module.Declarations[index];
            foreach (var (syntax, attribute) in SyntaxWalk.DeclarationTags(
                single, Analysis.TransitionFold.Of(single) is { Refused: true }))
                if (Node(syntax) is BoundTag tag)
                    yield return (tag, attribute);
            yield break;
        }
        foreach (var definition in module.Node.ChildNodes(SyntaxKind.DecisionDefinition))
            if (new DecisionDefinitionSyntax(definition).Tag is { Name: { } name } marker)
                yield return (new BoundTag(marker.Node, name, []), false);
        foreach (var declaration in module.Declarations)
            foreach (var (syntax, attribute) in SyntaxWalk.DeclarationTags(
                declaration, Analysis.TransitionFold.Of(declaration) is { Refused: true }))
                if (Node(syntax) is BoundTag tag)
                    yield return (tag, attribute);
    }

    // A decorating block takes over the union's parameters, including tags written in the union's module.
    internal (BoundModule Scope, BoundTag Tag) TagAsWritten(BoundTag tag)
    {
        if (tag.Syntax.Tree == SyntaxTree || ModuleSyntax.Of(tag.Syntax.Tree)?.Name is not { } name
            || Analysis.ModuleNamed(name) is not { } source)
            return (this, tag);
        var scope = Declaring(source);
        return (scope, scope.NodeExactly(tag.Syntax) as BoundTag ?? tag);
    }

    internal (BoundModule Module, BoundTagDecl Declaration)? ResolveTag(string tagName)
    {
        foreach (var declaration in Declarations)
            if (declaration is BoundTagDecl local && local.Name == tagName)
                return (this, local);
        if (Imports.IsEmpty || SyntaxTree is null || ModuleSyntax.Of(SyntaxTree) is not { } scope ||
            TagBindings.Resolve(scope, tagName, name => Analysis.ModuleNamed(name) is { } parsed
                ? VariantDomains.TryModuleSyntax(parsed) : null) is not { } found)
            return null;
        var owner = Declaring(Analysis.ModuleNamed(found.Module)!);
        return owner.Declaration<BoundTagDecl>(found.Tag.Name!) is { } imported ? (owner, imported) : null;
    }

    public ParsedModule Syntax { get; }

    public SyntaxTree? SyntaxTree => Syntax.SyntaxTree;

    /// <summary>What the binder's typing pass decided at each node of this module.</summary>
    internal BoundFacts Facts { get; }

    public string Name => Syntax.Name;

    internal BoundUnionDecl? GovernedUnion(BoundRecordDecl record) =>
        record.Transitions is { TargetField: { } field } &&
        record.Fields.FirstOrDefault(f => f.Name == field)?.Type.Type is { } type &&
        Analysis.ResolvedDeclarationOf(type) is { Declaration: UnionDeclarationSyntax union } declared
            ? Declaring(declared.Module).Declaration<BoundUnionDecl>(union.Name!)
            : null;

    internal IEnumerable<(BoundVerifyRow Row, BoundFunctionDecl Query)> Observations()
    {
        foreach (var declaration in TargetDeclarations)
        {
            if (declaration is not (BoundRecordDecl or BoundUnionDecl)) continue;
            foreach (var row in declaration.VerificationRows())
                if (row.ObservationIn(this) is { } query)
                    yield return (row, query);
        }
    }

    public bool IsExtern => Syntax.IsExtern;

    public string? Rationale => Syntax.Rationale?.Text;

    public IReadOnlyList<string> ImplPaths => Syntax.ImplPaths;

    public ImmutableArray<BoundImport> Imports { get; }

    public ImmutableArray<BoundDecl> Declarations { get; }

    /// <summary>When set by an incremental single-function bind, only this declaration changed and needs checking.</summary>
    internal int? SingleDeclarationIndex { get; init; }

    /// <summary>The module before that change, whose typed IR holds what is written in each other declaration.</summary>
    internal BoundModule? BeforeChange { get; init; }

    private IEnumerable<BoundDecl> WrittenTargets =>
        SingleDeclarationIndex is { } index && (uint)index < (uint)Declarations.Length
            ? [Declarations[index]]
            : Declarations;

    private ImmutableArray<BoundDecl> _targetDeclarations;

    /// <summary>The declarations to check. The rules of a function body apply to a constant's value, so each constant
    /// comes with the function that returns it.</summary>
    internal IEnumerable<BoundDecl> TargetDeclarations =>
        _targetDeclarations.IsDefault
            ? _targetDeclarations = [.. WrittenTargets.SelectMany(declaration =>
                declaration is BoundConstDecl constant ? [constant, constant.AsFunction()] : new[] { declaration })]
            : _targetDeclarations;

    internal IEnumerable<T> TargetDeclarationsOf<T>() where T : BoundDecl => TargetDeclarations.OfType<T>();

    /// <summary>Returns a module keeping all sibling declarations from this module while replacing the declaration
    /// at <paramref name="declarationIndex"/> with <paramref name="function"/> and using <paramref name="analysis"/>.</summary>
    internal BoundModule WithReplacedFunction(
        int declarationIndex, BoundFunctionDecl function, ModuleAnalysis analysis, ParsedModule syntax) =>
        new(syntax, Imports, Declarations.SetItem(declarationIndex, function), () => Diagnostics,
            ReferencedTypes, analysis, _bySyntax, _slotted, _rootValues);

    private BoundNode? Bound(SyntaxNode syntax) =>
        _bySyntax.TryGetValue(syntax, out var node) ? node
        : BeforeChange is { } before && SyntaxBeforeChange(syntax) is { } kept ? before.Bound(kept)
        : null;

    private BoundExpr? Wrapped(SyntaxNode syntax) =>
        _slotted.TryGetValue(syntax, out var wrapped) ? wrapped
        : _bySyntax.TryGetValue(syntax, out var node) ? node as BoundExpr
        : BeforeChange is { } before && SyntaxBeforeChange(syntax) is { } kept ? before.Wrapped(kept)
        : null;

    /// <summary>The node of the module before the change that <paramref name="syntax"/> is, in a declaration that the
    /// change keeps; null in the changed one.</summary>
    private SyntaxNode? SyntaxBeforeChange(SyntaxNode syntax)
    {
        if (!ReferenceEquals(syntax.Tree, SyntaxTree) || BeforeChange?.SyntaxTree is not { } written)
            return null;
        var declaration = syntax;
        var depth = 0;
        for (; declaration.Parent is { Kind: not SyntaxKind.Module } parent; depth++)
            declaration = parent;
        var index = ModuleSyntax.Of(syntax.Tree)?.Declarations.ToList().FindIndex(d => ReferenceEquals(d.Node, declaration)) ?? -1;
        if (index < 0 || index == SingleDeclarationIndex || ModuleSyntax.Of(written)?.Declarations is not { } before || index >= before.Count)
            return null;
        // The change can move a declaration, and an incremental analysis blanks what it does not read of one, so a node
        // is found by its place from the start of its declaration.
        SyntaxNode? at = before[index].Node;
        var shift = at.Span.Start - declaration.Span.Start;
        for (; at is not null && depth > 0; depth--)
            at = at.ChildNodes().FirstOrDefault(child =>
                child.Span.Start <= syntax.Span.Start + shift && syntax.Span.End + shift <= child.Span.End);
        return at?.Kind == syntax.Kind ? at : null;
    }

    /// <summary>The diagnostics the analysis reported for this module.</summary>
    public ImmutableArray<Diagnostic> Diagnostics => _diagnostics.Value;

    /// <summary>Every type the module's values and declarations name.</summary>
    public ImmutableArray<BoundType> ReferencedTypes { get; }

    /// <summary>The analysis the module was typed with, over the module with its decorating blocks folded in.
    /// Analysis-owned decisions that take a module and its analysis, such as rejection channels or outcome owners, read
    /// it; a fact about a node is read from the node.</summary>
    public ModuleAnalysis Analysis { get; }

    /// <summary>The spelled error type of a value rejection payload, such as a field holding an error value.</summary>
    public string? ValueErrorSpelling(SyntaxNode payload) =>
        Expression(payload) is { } bound ? ValueErrorSpelling(bound) : null;

    /// <summary>As <see cref="ValueErrorSpelling(SyntaxNode)"/>, for a syntax view.</summary>
    public string? ValueErrorSpelling(SyntaxView payload) => ValueErrorSpelling(payload.Node);

    /// <summary>As <see cref="ValueErrorSpelling(SyntaxNode)"/>, for a bound payload.</summary>
    public string? ValueErrorSpelling(BoundExpr payload) => TransitionRejections.ValueErrorSpelling(payload, Analysis);

    public IEnumerable<T> DeclarationsOf<T>() where T : BoundDecl => Declarations.OfType<T>();

    private HashSet<(string Module, string Name)>? _injectedErrors;

    /// <summary>The cases <paramref name="error"/> carries: the ones it declares, then <c>Unexpected</c> when an extern
    /// answers the error, or it is <c>ExternFault</c>, and it declares no <c>Unexpected</c> of its own.</summary>
    public ImmutableArray<BoundVariant> EffectiveVariantsOf(BoundErrorDecl error)
    {
        _injectedErrors ??= ExternContracts.InjectedErrors(Analysis.BuiltOver);
        if (!ExternContracts.HasUnexpectedVariant(Name, error.Name, _injectedErrors)
            || error.Variants.Any(variant => string.Equals(variant.Name, "Unexpected", StringComparison.Ordinal)))
            return error.Variants;
        var zero = new SourceLocation(0, 0);
        var stringType = Analysis.BindTypeNamed("String")
            ?? BoundType.Made("String", new BoundTypeIdentity.BuiltIn("String"), [], zero);
        BoundField Field(string fieldName) => new(
            Synthesis.NoSyntax,
            fieldName,
            new BoundTypeRef(Synthesis.NoSyntax, stringType) { Synthesized = true, SynthesizedAt = zero },
            [],
            null,
            null)
        {
            Synthesized = true,
            SynthesizedAt = zero,
        };
        return
        [
            .. error.Variants,
            new BoundVariant(
                Synthesis.NoSyntax,
                "Unexpected",
                [Field("Extern"), Field("ExceptionType"), Field("Detail")],
                null)
            {
                Synthesized = true,
                SynthesizedAt = zero,
            },
        ];
    }

    /// <summary>The declaration of this module named <paramref name="name"/> of the kind <typeparamref name="T"/>.</summary>
    public T? Declaration<T>(string name) where T : BoundDecl =>
        Declarations.OfType<T>().FirstOrDefault(declaration => string.Equals(declaration.Name, name, StringComparison.Ordinal));

    /// <summary>The type declaration <paramref name="declaration"/> of this module, as the analysis summarizes it.</summary>
    public BoundTypeDeclaration TypeDeclarationOf(BoundUnionDecl declaration) =>
        new(Syntax, (DeclarationSyntax)SyntaxView.Of(declaration.Syntax)!, declaration.TypeParameters.Length);

    /// <summary>What a row of <paramref name="function"/> checks: what it answers on success, so an extern that answers
    /// <c>Result&lt;T, E&gt;</c> is checked as a <c>T</c>.</summary>
    public BoundType? SuccessTypeOf(BoundFunctionDecl function) =>
        function.WritesResult
            ? function.SuccessType.BindIn(Analysis, Name)
            : function.ReturnType.Type;

    /// <summary>The union and the case a construction whose type is written as <c>Union.Case { … }</c> names, also
    /// through an import qualifier such as <c>L.Union.Case</c>, or null when the written name names no case.</summary>
    /// <remarks>A name the analysis types as no declaration of its own, such as a bare case name a transition targets
    /// or a case of an owner its import qualifies, names a case of <paramref name="slot"/>, the union the value
    /// fills.</remarks>
    public (BoundType Owner, string Case)? WrittenCase(BoundTypeRef type, BoundType? slot)
    {
        if (type.WrittenSyntax is not { Name: { } writtenName } written)
            return null;
        var dot = writtenName.LastIndexOf('.');
        var caseName = dot < 0 ? writtenName : writtenName.Substring(dot + 1);
        BoundType? union = null;
        if (dot > 0)
        {
            var owner = writtenName.Substring(0, dot);
            if (owner.EndsWith(".Variants", StringComparison.Ordinal))
                owner = owner.Substring(0, owner.Length - ".Variants".Length);
            union = Analysis.BindType(owner, written.TypeArgs, written.Location)
                ?? (written.TypeArgs.Count == 0 ? Analysis.BindPatternQualifier(writtenName, written.Location) : null);
        }
        if (union is null && slot is not null && Analysis.BindType(written) is null)
            union = slot;
        if (union is null
            || Analysis.ResolveBaseType(union)?.Base is not { } resolved
            || Analysis.VariantDomainOf(resolved, Analysis.VariantInjectionScope()) is not { } domain
            || !domain.Declares(caseName))
            return null;
        return (resolved, domain.CaseName(caseName));
    }

    /// <summary>The arms of <paramref name="match"/> a value can reach, by their written index; null for a match the
    /// binder made up.</summary>
    public ISet<int>? LiveArmIndices(BoundMatch match) =>
        !match.Synthesized && SyntaxView.Of(match.Syntax) is MatchExpressionSyntax written
            ? new HashSet<int>(LiveArms(written).Select(arm => arm.Index))
            : null;

    /// <summary>The rows of <paramref name="table"/> a value can reach, by their written index; null for a table the
    /// binder made up.</summary>
    public ISet<int>? LiveRowIndices(BoundTable table) =>
        !table.Synthesized && SyntaxView.Of(table.Syntax) is TableExpressionSyntax written
            ? new HashSet<int>(MatchArmSubsumption.LiveRows(written, Analysis).Select(row => row.Index))
            : null;

    /// <summary>The node bound for <paramref name="syntax"/>, before any conversion to its slot.</summary>
    public BoundNode? Node(SyntaxNode syntax) => Bound(syntax);

    public BoundNode? Node(SyntaxView syntax) => Node(syntax.Node);

    public BoundExpr? Expression(SyntaxNode syntax) => Node(syntax) as BoundExpr;

    public BoundExpr? Expression(SyntaxView syntax) => Expression(syntax.Node);

    /// <summary>The value bound for <paramref name="syntax"/> as it fills its slot: under the read of an option a
    /// presence test narrows, the conversion and the landings the slot gives it.</summary>
    public BoundExpr? Slotted(SyntaxNode syntax) => Wrapped(syntax);

    public BoundExpr? Slotted(SyntaxView syntax) => Slotted(syntax.Node);

    public BoundExpr? SlottedExpr(SyntaxNode syntax) => Slotted(syntax);

    public BoundExpr? SlottedExpr(SyntaxView syntax) => Slotted(syntax.Node);

    /// <summary>Whether <paramref name="syntax"/> reads the value an option holds, because a presence test narrows the
    /// option there (a <see cref="BoundPresentRead"/>).</summary>
    public bool ReadsPresentValue(SyntaxNode syntax)
    {
        for (var at = Slotted(syntax); at is not null;)
        {
            switch (at)
            {
                case BoundPresentRead:
                    return true;
                case BoundLanding landing:
                    at = landing.Operand;
                    break;
                case BoundConversion conversion:
                    at = conversion.Operand;
                    break;
                default:
                    return false;
            }
        }
        return false;
    }

    public bool ReadsPresentValue(SyntaxView syntax) => ReadsPresentValue(syntax.Node);

    /// <summary>The implicit conversion <paramref name="syntax"/> takes to fill its slot, or null when it takes none.</summary>
    public BoundConversionKind? ConversionAt(SyntaxNode syntax)
    {
        for (var at = Slotted(syntax); at is not null;)
        {
            switch (at)
            {
                case BoundConversion conversion:
                    return conversion.Conversion;
                case BoundLanding landing:
                    at = landing.Operand;
                    break;
                default:
                    return null;
            }
        }
        return null;
    }

    public BoundConversionKind? ConversionAt(SyntaxView syntax) => ConversionAt(syntax.Node);

    /// <summary>The name of the function the row's subject <c>it</c> calls at <paramref name="subject"/> when the typing
    /// reads that call by the function's name (see <see cref="ModuleAnalysis.ReadsShadowedSubjectsByName"/>) and a
    /// member, binder or parameter in scope shadows the name; null otherwise.</summary>
    public string? SubjectReadByName(ItExpressionSyntax subject) => Analysis.Facts.SubjectReadByName(subject)?.Name;

    /// <summary>The rejection handling of a <c>match</c> over a call that rejects, or null when its arms take values.</summary>
    public RejectionHandling? HandlingOf(MatchExpressionSyntax match) => (Node(match) as BoundMatch)?.Handled;

    /// <summary>The function a receiver call such as <c>n.Double()</c> names, with the arguments it passes in the
    /// function's parameter order, the receiver first; null when <paramref name="call"/> is not a receiver call of a
    /// declared function.</summary>
    public (BoundDeclarationSymbol Function, IReadOnlyList<SyntaxNode> Arguments)? ReceiverFunctionCall(CallExpressionSyntax call) =>
        Node(call) is BoundCall { Receiver: { } receiver, Target: BoundDeclarationSymbol function } bound
            ? (function, [receiver.Syntax, .. bound.Arguments.Select(argument => argument.Syntax)])
            : null;

    /// <summary>The arms of <paramref name="match"/> a value can reach, each with its written index.</summary>
    public IReadOnlyList<(MatchArmSyntax Arm, int Index)> LiveArms(MatchExpressionSyntax match) =>
        MatchArmSubsumption.LiveArms(match, Analysis);

    /// <summary>Whether the unguarded arms of <paramref name="match"/> take every value of its subject, given the cases
    /// of the union it meets.</summary>
    public bool ClosedByUnguardedArms(
        MatchExpressionSyntax match, IReadOnlyCollection<string>? subjectVariants, CoverageDomain? subjectDomain = null) =>
        MatchArmSubsumption.ClosedByUnguardedArms(
            match, subjectVariants, subjectIsBoolean: false,
            subjectDomain: subjectDomain ?? MatchArmSubsumption.DecisionOf(match, Analysis).Coverage, analysis: Analysis);

    /// <summary>Whether the guards of <paramref name="match"/> decide which arm its subject takes.</summary>
    public bool GuardCoverOwns(MatchExpressionSyntax match, GuardCoverSubject subject) =>
        MatchArmSubsumption.GuardCoverOwns(match, subject, Analysis);

    /// <summary>The names other than the subject the guards of <paramref name="match"/> read at <paramref name="site"/>.</summary>
    public IReadOnlyList<string> GuardCoverOtherNames(
        MatchExpressionSyntax match, GuardCoverSubject subject, BoundSite site) =>
        MatchArmSubsumption.GuardCoverOtherNames(match, subject, site, Analysis);

    /// <summary>The typed IR of the module that declares <paramref name="syntax"/>: this module, or the module of
    /// another type whose check a value of this module enters.</summary>
    public BoundModule Owning(SyntaxNode syntax) =>
        Analysis.ForeignCheckOwner(syntax) is { } owner ? Declaring(owner) : this;

    public BoundModule Owning(SyntaxView syntax) => Owning(syntax.Node);

    /// <summary>This module and each module that it imports, directly or through another one.</summary>
    public IReadOnlyList<BoundModule> WithImports()
    {
        var modules = new List<BoundModule> { this };
        var seen = new HashSet<string>(StringComparer.Ordinal) { Name };
        for (var i = 0; i < modules.Count; i++)
            foreach (var import in modules[i].Imports)
                if (seen.Add(import.Module) && Analysis.ModuleNamed(import.Module) is { } imported)
                    modules.Add(Declaring(imported));
        return modules;
    }

    /// <summary>The typed IR of <paramref name="module"/>, one of the modules this one was analysed with, read as
    /// <paramref name="module"/> stands.</summary>
    public BoundModule Declaring(ParsedModule module) =>
        ReferenceEquals(module, Syntax)
            ? this
            : Analysis.HeadReadWhole is null && Analysis.OwnerSet is { } ownerSet
                ? (Analysis.ReadsShadowedSubjectsByName
                    ? ownerSet.GetOrAddPropertyClaimBound(module, declaring => HirBinder.BindOver(declaring, ownerSet.GetOrAddPropertyClaimAnalysis(declaring)))
                    : ownerSet.TryFor(module) is not null
                        ? ownerSet.GetOrAddBound(module, declaring => HirBinder.BindOver(declaring, ownerSet.For(declaring)))
                        : _foreign.GetOrAdd(module, declaring => HirBinder.BindOver(declaring, Analysis.InModule(declaring))))
                : _foreign.GetOrAdd(module, declaring => HirBinder.BindOver(declaring, Analysis.InModule(declaring)));

    /// <summary>The nodes of <paramref name="root"/> that <paramref name="select"/> picks, each with what the walk to
    /// it establishes: the names in scope with their types, the conditions that hold on the path, and the values of
    /// the <c>let</c>s and binders above it.</summary>
    public IReadOnlyList<BoundSite> SitesIn(CodeRoot root, Func<SyntaxView, bool> select) =>
        HirReader.After.Collect(root, Analysis, select);

    /// <summary>A decision-table column <paramref name="input"/> read at a site with <paramref name="scope"/>: the type
    /// name it is declared with, and the column as written for a label. A <c>self.</c> field read names the field.</summary>
    public (string? TypeName, string Label) TableColumn(SyntaxView input, IReadOnlyDictionary<string, string> scope)
    {
        var node = HirReader.After.PeelValueAccess(input, scope, Analysis);
        return (HirReader.After.TypeNameOf(node, scope, Analysis), HirReader.DescribeInput(node));
    }

    public (string? TypeName, string Label) TableColumn(SyntaxNode input, IReadOnlyDictionary<string, string> scope) =>
        SyntaxView.Of(input) is { } view ? TableColumn(view, scope) : (null, "");

    public BoundPattern? Pattern(SyntaxNode syntax) => Node(syntax) as BoundPattern;

    public BoundPattern? Pattern(SyntaxView syntax) => Pattern(syntax.Node);

    public BoundVerifyRow? Row(VerifyRowSyntax syntax) => Node(syntax) as BoundVerifyRow;

    public BoundType? TypeOf(SyntaxNode syntax) => TypeOf(Node(syntax));

    public BoundType? TypeOf(SyntaxView syntax) => TypeOf(syntax.Node);

    /// <summary>The type of the value the first <paramref name="parts"/> parts of the dotted name
    /// <paramref name="path"/> name, such as the record <c>order</c> names in <c>order.Total</c>. The head is the name
    /// in scope at the path, so two names at one place keep their own types.</summary>
    public BoundType? PathPrefixTypeOf(QualifiedNameExpressionSyntax path, int parts) =>
        (parts == 1 && ScopeAt(path) is { } scope ? NamedType(scope, path.Parts[0]) : null)
        ?? Facts.PathPrefixTypeOf(path.Location, parts);

    /// <summary>The type of the value the first <paramref name="parts"/> parts of <paramref name="path"/> name, as
    /// <see cref="PathPrefixTypeOf(QualifiedNameExpressionSyntax, int)"/> reads its dotted name.</summary>
    public BoundType? PathPrefixTypeOf(BoundPath path, int parts) =>
        !path.Synthesized && SyntaxView.Of(path.Syntax) is QualifiedNameExpressionSyntax written
            ? PathPrefixTypeOf(written, parts)
            : null;

    /// <summary>The value the first parts of <paramref name="path"/> name when its head names no value, as
    /// <see cref="PathValueRootOf(QualifiedNameExpressionSyntax)"/> reads its dotted name.</summary>
    public (int Parts, BoundSymbol Symbol, BoundType Type)? PathValueRootOf(BoundPath path) =>
        HirBinder.ValueRootOf(path.Parts, path.Location, Facts, Analysis);

    /// <summary>The value the first parts of <paramref name="path"/> name when its head names no value, such as the
    /// case <c>Code.Low</c> in <c>Code.Low.Message</c> or the built-in value <c>Zone.Utc</c> in
    /// <c>Zone.Utc.Text.Length</c>; null when no prefix names one.</summary>
    public (int Parts, BoundSymbol Symbol, BoundType Type)? PathValueRootOf(QualifiedNameExpressionSyntax path) =>
        HirBinder.ValueRootOf(path, Facts, Analysis);

    private BoundType? NamedType(BoundScope scope, string name) =>
        scope.BoundTypes.TryGetValue(name, out var bound) ? bound
        : scope.Types.TryGetValue(name, out var written) ? Analysis.BindType(written)
        : null;

    public static BoundType? TypeOf(BoundNode? node) => node switch
    {
        BoundExpr expression => expression.Type,
        BoundPattern pattern => pattern.Type,
        BoundLet let => let.Type,
        BoundTypeRef type => type.Type,
        BoundForallBinding binding => binding.Type,
        _ => null,
    };

    public BoundSymbol? SymbolOf(SyntaxNode syntax) => SymbolOf(Node(syntax));

    public BoundSymbol? SymbolOf(SyntaxView syntax) => SymbolOf(syntax.Node);

    /// <summary>The type a <c>forall</c> binder ranges over: the type written for it, or the one its uses give it.</summary>
    public ScopeType? RangeOf(ForallBindingSyntax binding) =>
        binding.Type is { } written ? ScopeType.Of(written)
        : TypeOf(binding) is { } used ? ScopeType.Of(used)
        : null;

    public static BoundSymbol? SymbolOf(BoundNode? node) => node switch
    {
        BoundReference reference => reference.Symbol,
        BoundPath path => path.Symbol,
        BoundMemberAccess member => member.Symbol,
        BoundCall call => call.Target,
        BoundIt it => it.Applied,
        BoundBinderPattern binder => binder.Symbol,
        BoundVariantPattern variant => variant.Symbol,
        BoundEnumPattern member => member.Symbol,
        _ => null,
    };

    /// <summary>What the head of a dotted name resolves to.</summary>
    public BoundSymbol? PathHeadOf(QualifiedNameExpressionSyntax syntax) => PathHeadOf(Node(syntax));

    private static BoundSymbol? PathHeadOf(BoundNode? node) => node switch
    {
        BoundPath path => path.Head,
        BoundFieldReference field => field.PathHead,
        BoundMemberAccess { Object: var receiver } when HirBinder.Unwrap(receiver) is var unwrapped =>
            PathHeadOf(unwrapped) ?? SymbolOf(unwrapped),
        _ => null,
    };

    /// <summary>The case a bare name such as <c>Active</c>, <c>Rejected(reason)</c> or <c>Rect { … }</c> spells at
    /// <paramref name="value"/>, with the union that declares it, or null when the name spells no case there.</summary>
    public BareVariantValue? BareVariantOf(SyntaxNode value) =>
        _bareVariants.Value.TryGetValue(
            SyntaxView.Of(value) is CallExpressionSyntax { Target: { } target }
                ? target.Location
                : SyntaxView.Of(value)?.Location ?? value.Location,
            out var bare)
            ? bare
            : null;

    public BareVariantValue? BareVariantOf(SyntaxView value) => BareVariantOf(value.Node);

    /// <summary>The value a top-level root of the module holds at <paramref name="location"/>: a verify row input, an
    /// example value, a tag argument, or another root that <see cref="Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator"/> enumerates.</summary>
    public BoundExpr? RootValueAt(SourceLocation location) =>
        _rootValues.TryGetValue(location, out var value) ? value : null;

    /// <summary>The type of <paramref name="member"/> on a value of <paramref name="owner"/>, including the
    /// <c>Value</c> of an alias.</summary>
    public BoundType? MemberTypeOf(BoundType owner, string member) =>
        Analysis.MemberTypeOf(owner, member) ?? HirReader.AliasValue(owner, member, Analysis);

    /// <summary>Every <c>let</c> written without a type, with the type it has, in source order.</summary>
    public IEnumerable<BoundLet> UnannotatedLets() =>
        AllNodes().OfType<BoundLet>()
            .Where(let => let.Annotation is null && let.Type is not null)
            .OrderBy(let => let.Location.Line).ThenBy(let => let.Location.Column);

    /// <summary>Each <c>let</c> whose written type is the type the value has without it.</summary>
    public IReadOnlyList<RedundantLetAnnotation> RedundantAnnotations() => _redundantAnnotations.Value;

    /// <summary>The names in scope at <paramref name="syntax"/>, with their written and bound types, or null when the
    /// node is in no code root.</summary>
    public BoundScope? ScopeAt(SyntaxNode syntax) => _scopes.Value.At(syntax);

    public BoundScope? ScopeAt(SyntaxView syntax) => _scopes.Value.At(syntax);

    /// <summary>The temporal member call named <paramref name="name"/> whose name ends at <paramref name="end"/>, with
    /// what its rejection rule says about it; null when there is none.</summary>
    public (TemporalMembers.Member Member, string Explanation)? TemporalCallEndingAt(string name, SourceLocation end)
    {
        foreach (var pair in TemporalRejectionSites.Collect(Syntax, Analysis).Decisions)
        {
            var member = pair.Value.Member;
            if (member.Name == name && pair.Key.Target?.End is { } at && at.Line == end.Line && at.Column == end.Column)
                return (member, TemporalRejectionSites.Explain(pair.Key, member, Analysis));
        }
        return null;
    }

    /// <summary>The type <see cref="BoundTypeRef.Bind(ModuleAnalysis)"/> binds the written type <paramref name="type"/> to.</summary>
    public BoundType? BindWritten(BoundTypeRef type) => type.Bind(Analysis);

    /// <summary>The scope at <paramref name="node"/>, as the typing walk last saw it.</summary>
    public BoundScope? ScopeAt(BoundNode node) => ScopeAt(node.Syntax);

    private BoundNode[]? _allNodes;
    private BoundNode[]? _targetNodes;

    /// <summary>Every node of the module's declarations, outermost first.</summary>
    public IEnumerable<BoundNode> AllNodes() => _allNodes ??= CollectAllNodes(Declarations);

    /// <summary>Every node of the declarations that need checking (just the single changed declaration during
    /// incremental analysis, or all declarations otherwise).</summary>
    internal IEnumerable<BoundNode> TargetNodes() =>
        SingleDeclarationIndex is null
            ? AllNodes()
            : _targetNodes ??= CollectAllNodes(WrittenTargets);

    private static BoundNode[] CollectAllNodes(IEnumerable<BoundDecl> roots)
    {
        var all = new List<BoundNode>(64);
        var pending = new Stack<BoundNode>(32);
        var scratch = new List<BoundNode>(16);
        foreach (var root in roots)
        {
            pending.Push(root);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                all.Add(current);
                scratch.Clear();
                HirWalk.AppendChildren(current, scratch);
                for (var i = scratch.Count - 1; i >= 0; i--)
                    pending.Push(scratch[i]);
            }
        }
        return all.ToArray();
    }

    private sealed class ModuleIdentity : IEqualityComparer<ParsedModule>
    {
        public static readonly ModuleIdentity Instance = new();

        public bool Equals(ParsedModule? x, ParsedModule? y) => ReferenceEquals(x, y);

        public int GetHashCode(ParsedModule obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}

/// <summary>The names in scope at a node: <see cref="Types"/> as written, <see cref="BoundTypes"/> as bound, and the
/// <see cref="Binders"/> a parameter, <c>let</c>, lambda or pattern introduces.</summary>
internal sealed record BoundScope(
    IReadOnlyDictionary<string, WrittenType> Types,
    IReadOnlyDictionary<string, BoundType> BoundTypes,
    ISet<string> Binders)
{
    /// <summary>Each name of <see cref="Types"/> with its type as the canonical printer spells it, in the same order.</summary>
    public IEnumerable<KeyValuePair<string, string>> TypeSpellings =>
        Types.Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value.Format()));
}

/// <summary>A <c>let</c> at <paramref name="Location"/> whose written type <paramref name="Annotation"/> is the type
/// its value has without it.</summary>
public sealed record RedundantLetAnnotation(SourceLocation Location, string Annotation);
