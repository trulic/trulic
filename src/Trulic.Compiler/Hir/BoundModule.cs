using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Hir;

/// <summary>The typed high-level IR of one module: its imports and declarations, bound over the modules it was
/// analysed with.</summary>
internal sealed class BoundModule
{
    private readonly Dictionary<AstNode, BoundNode> _bySyntax;
    private readonly Dictionary<AstNode, BoundExpr> _slotted;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MatchExpr, MatchExpr> _decidedMatches = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ModuleDecl, BoundModule> _foreign =
        new(ModuleIdentity.Instance);
    private readonly IReadOnlyDictionary<SourceLocation, BoundExpr> _rootValues;
    private readonly Lazy<IReadOnlyList<LetStatement>> _redundantAnnotations;
    private readonly Lazy<BoundScopes> _scopes;
    private readonly Lazy<ImmutableArray<Diagnostic>> _diagnostics;
    private readonly Lazy<IReadOnlyDictionary<SourceLocation, BareVariantValue>> _bareVariants;

    internal BoundModule(
        ModuleDecl syntax,
        ImmutableArray<BoundImport> imports,
        ImmutableArray<BoundDecl> declarations,
        Func<ImmutableArray<Diagnostic>> diagnostics,
        ImmutableArray<BoundType> referencedTypes,
        ModuleAnalysis analysis,
        Dictionary<AstNode, BoundNode> bySyntax,
        Dictionary<AstNode, BoundExpr> slotted,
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
        _redundantAnnotations = new(() => [.. InferredTypes.RedundantAnnotations(syntax, analysis)]);
        _scopes = new(() => BoundScopes.Of(Facts, analysis));
        _bareVariants = new(() => BareVariants.Read(syntax, analysis));
    }

    public ModuleDecl Syntax { get; }

    /// <summary>What the binder's typing pass decided at each node of this module.</summary>
    internal BoundFacts Facts { get; }

    public string Name => Syntax.Name;

    public bool IsExtern => Syntax.IsExtern;

    public string? Rationale => Syntax.Rationale?.Text;

    public IReadOnlyList<string> ImplPaths => Syntax.ImplPaths;

    public ImmutableArray<BoundImport> Imports { get; }

    public ImmutableArray<BoundDecl> Declarations { get; }

    /// <summary>The diagnostics the analysis reported for this module.</summary>
    public ImmutableArray<Diagnostic> Diagnostics => _diagnostics.Value;

    /// <summary>Every type the module's values and declarations name.</summary>
    public ImmutableArray<BoundType> ReferencedTypes { get; }

    /// <summary>The analysis the module was typed with, over the module with its decorating blocks folded in.
    /// Analysis-owned decisions that take a module and its analysis, such as rejection channels or outcome owners, read
    /// it; a fact about a node is read from the node.</summary>
    public ModuleAnalysis Analysis { get; }

    /// <summary>The spelled error type of a value rejection payload, such as a field holding an error value.</summary>
    public string? ValueErrorSpelling(AstNode payload) => TransitionRejections.ValueErrorSpelling(payload, Analysis);

    public IEnumerable<T> DeclarationsOf<T>() where T : BoundDecl => Declarations.OfType<T>();

    /// <summary>The node bound for <paramref name="syntax"/>, before any conversion to its slot. A copy
    /// <see cref="SelfFieldNormalizer"/> built reads as the written node it stands for.</summary>
    public BoundNode? Node(AstNode syntax) =>
        _bySyntax.TryGetValue(syntax, out var node) || _bySyntax.TryGetValue(SelfFieldNormalizer.Written(syntax), out node)
            ? node
            : null;

    public BoundExpr? Expression(AstNode syntax) => Node(syntax) as BoundExpr;

    /// <summary>The value bound for <paramref name="syntax"/> as it fills its slot: under the read of an option a
    /// presence test narrows, the conversion and the landings the slot gives it.</summary>
    public BoundExpr? Slotted(AstNode syntax) =>
        _slotted.TryGetValue(syntax, out var wrapped) || _slotted.TryGetValue(SelfFieldNormalizer.Written(syntax), out wrapped)
            ? wrapped
            : Expression(syntax);

    /// <summary>Whether <paramref name="syntax"/> reads the value an option holds, because a presence test narrows the
    /// option there (a <see cref="BoundPresentRead"/>).</summary>
    public bool ReadsPresentValue(AstNode syntax)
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

    /// <summary>The implicit conversion <paramref name="syntax"/> takes to fill its slot, or null when it takes none.</summary>
    public BoundConversionKind? ConversionAt(AstNode syntax)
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

    /// <summary>The rejection handling of a <c>match</c> over a call that rejects, or null when its arms take values.</summary>
    public RejectionHandling? HandlingOf(MatchExpr match) => (Node(match) as BoundMatch)?.Handling;

    /// <summary>The function a receiver call such as <c>n.Double()</c> names, with the arguments it passes in the
    /// function's parameter order, the receiver first; null when <paramref name="call"/> is not a receiver call of a
    /// declared function. A call <see cref="SelfFieldNormalizer"/> rebuilt passes its arguments as that normalizer
    /// reads them, so a <c>self.Field</c> receiver arrives as the field.</summary>
    public (BoundDeclarationSymbol Function, IReadOnlyList<AstNode> Arguments)? ReceiverFunctionCall(CallExpr call)
    {
        if (Node(call) is not BoundCall { Receiver: { } receiver, Target: BoundDeclarationSymbol function } bound)
            return null;
        var normalized = !ReferenceEquals(SelfFieldNormalizer.Written(call), call);
        AstNode Read(AstNode argument) => normalized ? SelfFieldNormalizer.Normalize(argument) : argument;
        return (function, [Read(receiver.Syntax), .. bound.Arguments.Select(argument => Read(argument.Syntax))]);
    }

    /// <summary>The arms of <paramref name="match"/> a value can reach, each with its written index.</summary>
    public IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        MatchArmSubsumption.LiveArms(Decided(match), Analysis);

    /// <summary>Whether the unguarded arms of <paramref name="match"/> take every value of its subject, given the cases
    /// of the union it meets.</summary>
    public bool ClosedByUnguardedArms(
        MatchExpr match, IReadOnlyCollection<string>? subjectVariants, MatchArmSubsumption.CoverageDomain? subjectDomain = null)
    {
        var decided = Decided(match);
        return MatchArmSubsumption.ClosedByUnguardedArms(
            decided, subjectVariants, decided.SubjectIsBoolean,
            subjectDomain: subjectDomain ?? decided.CoverageDomain as MatchArmSubsumption.CoverageDomain, analysis: Analysis);
    }

    /// <summary>Whether the guards of <paramref name="match"/> decide which arm its subject takes.</summary>
    public bool GuardCoverOwns(MatchExpr match, GuardCoverSubject subject) =>
        MatchArmSubsumption.GuardCoverOwns(Decided(match), subject, Analysis);

    /// <summary>The names other than the subject the guards of <paramref name="match"/> read at <paramref name="site"/>.</summary>
    public IReadOnlyList<string> GuardCoverOtherNames(
        MatchExpr match, GuardCoverSubject subject, BoundSite site) =>
        MatchArmSubsumption.GuardCoverOtherNames(Decided(match), subject, site, Analysis);

    /// <summary><paramref name="match"/> with what the typing decides about its arms, the form
    /// <see cref="MatchArmSubsumption"/> reads: its rejection handling, whether its subject is a <c>Boolean</c> or a
    /// scalar whose members its arms read, and the domain its subject's base type covers.</summary>
    private MatchExpr Decided(MatchExpr match) =>
        _decidedMatches.GetValue(match, written =>
        {
            var handling = HandlingOf(written);
            var subject = Expression(written.Subject)?.Type;
            var subjectBase = subject is null ? null : Analysis.ResolveBaseType(subject)?.Base;
            return written with
            {
                Handling = handling,
                SubjectIsBoolean = subjectBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Boolean" }, TypeArguments.Count: 0 },
                SubjectIsScalar = handling is null && subjectBase is not null
                    && ScalarMemberPatterns.ScalarOf(subjectBase, Analysis) is not null,
                CoverageDomain = handling is null && subjectBase is not null
                    ? TransitionAnalyzer.CoverageDomainOf(subjectBase, Analysis)
                    : null,
            };
        });

    /// <summary>The typed IR of the module that declares <paramref name="syntax"/>: this module, or the module of
    /// another type whose check a value of this module enters.</summary>
    public BoundModule Owning(AstNode syntax) =>
        Analysis.ForeignCheckOwner(SelfFieldNormalizer.Written(syntax)) is { } owner ? Declaring(owner) : this;

    /// <summary>The typed IR of <paramref name="module"/>, one of the modules this one was analysed with, read as
    /// <paramref name="module"/> stands.</summary>
    public BoundModule Declaring(ModuleDecl module) =>
        ReferenceEquals(module, Syntax)
            ? this
            : _foreign.GetOrAdd(module, declaring => HirBinder.BindOver(declaring, Analysis.InModule(declaring)));

    /// <summary>The nodes of <paramref name="root"/> that <paramref name="select"/> picks, each with what the walk to
    /// it establishes: the names in scope with their types, the conditions that hold on the path, and the values of
    /// the <c>let</c>s and binders above it.</summary>
    public IReadOnlyList<BoundSite> SitesIn(CodeRoot root, Func<AstNode, bool> select) =>
        HirReader.After.Collect(root, Analysis, select);

    /// <summary>The names <paramref name="root"/> binds below itself: its <c>let</c>s, lambda parameters and pattern
    /// binders.</summary>
    public ISet<string> BindersUnder(AstNode root, IReadOnlyDictionary<string, string> scope) =>
        HirReader.After.BindersUnder(root, scope, Analysis);

    /// <summary>A decision-table column <paramref name="input"/> read at a site with <paramref name="scope"/>: the type
    /// name it is declared with, and the column as written for a label. A <c>self.</c> field read names the field.</summary>
    public (string? TypeName, string Label) TableColumn(AstNode input, IReadOnlyDictionary<string, string> scope)
    {
        var node = HirReader.After.PeelValueAccess(input, scope, Analysis);
        return (HirReader.After.TypeNameOf(node, scope, Analysis), HirReader.DescribeInput(node));
    }

    public BoundPattern? Pattern(AstNode syntax) => Node(syntax) as BoundPattern;

    public BoundVerifyRow? Row(VerifyAssertion syntax) => Node(syntax) as BoundVerifyRow;

    public BoundType? TypeOf(AstNode syntax) => TypeOf(Node(syntax));

    /// <summary>The type of the value the first <paramref name="parts"/> parts of the dotted name
    /// <paramref name="path"/> name, such as the record <c>order</c> names in <c>order.Total</c>. The head is the name
    /// in scope, so two names written at one place, as a rewrite writes them, keep their own types.</summary>
    public BoundType? PathPrefixTypeOf(QualifiedIdentifierExpr path, int parts) =>
        (parts == 1 && ScopeAt(path) is { } scope ? NamedType(scope, path.Parts[0]) : null)
        ?? Facts.PathPrefixTypeOf(path.Location, parts);

    /// <summary>The case the first parts of <paramref name="path"/> name, such as <c>Code.Low</c> in
    /// <c>Code.Low.Message</c>, with the error that declares it; null when no prefix names a case.</summary>
    public (int Parts, BoundVariantSymbol Case)? PathPrefixCaseOf(QualifiedIdentifierExpr path)
    {
        if (Facts.PathPrefixCaseOf(path.Location) is not { } prefix)
            return null;
        var @case = new BoundVariantSymbol(prefix.Case.Owner, prefix.Case.Name);
        var named = new QualifiedIdentifierExpr([.. path.Parts.Take(prefix.Parts)], path.Location);
        return (prefix.Parts, HirBinder.WrittenErrorOwner(@case, named, Analysis) is { } owner ? @case with { Owner = owner } : @case);
    }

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

    public BoundSymbol? SymbolOf(AstNode syntax) => SymbolOf(Node(syntax));

    /// <summary>The type a <c>forall</c> binder ranges over: the type written for it, or the one its uses give it.</summary>
    public TypeRef? RangeOf(ForallBinding binding) => binding.Type ?? TypeOf(binding)?.Type;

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
    public BoundSymbol? PathHeadOf(QualifiedIdentifierExpr syntax) => PathHeadOf(Node(syntax));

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
    public BareVariantValue? BareVariantOf(AstNode value) =>
        _bareVariants.Value.TryGetValue(TypeChecker.BareVariantNameLocation(value), out var bare) ? bare : null;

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
    public IReadOnlyList<LetStatement> RedundantAnnotations() => _redundantAnnotations.Value;

    /// <summary>The names in scope at <paramref name="syntax"/>, with their written and bound types, or null when the
    /// node is in no code root.</summary>
    public BoundScope? ScopeAt(AstNode syntax) => _scopes.Value.At(SelfFieldNormalizer.Written(syntax));

    /// <summary>Every node of the module's declarations, outermost first.</summary>
    public IEnumerable<BoundNode> AllNodes() => Declarations.SelectMany(HirWalk.DescendantsAndSelf);

    private sealed class ModuleIdentity : IEqualityComparer<ModuleDecl>
    {
        public static readonly ModuleIdentity Instance = new();

        public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);

        public int GetHashCode(ModuleDecl obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}

/// <summary>The names in scope at a node: <see cref="Types"/> as written, <see cref="BoundTypes"/> as bound, and the
/// <see cref="Binders"/> a parameter, <c>let</c>, lambda or pattern introduces.</summary>
internal sealed record BoundScope(
    IReadOnlyDictionary<string, TypeRef> Types,
    IReadOnlyDictionary<string, BoundType> BoundTypes,
    ISet<string> Binders);
