using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>A value. <see cref="Type"/> is the type the binder gives the value itself, before any
/// <see cref="BoundConversion"/> to its slot; it is null when the binder cannot type it.</summary>
internal abstract record BoundExpr(SyntaxNode Syntax, BoundType? Type) : BoundNode(Syntax)
{
    /// <summary>The value as the canonical CST printer spells it.</summary>
    public string Spelling => Synthesized ? Docs.DocBoundSpelling.Format(this) : SyntaxSpelling.Spell(Syntax);

    /// <summary>The receiver and the member when the value is written as a member access such as <c>order.Total</c> or
    /// <c>self.Total</c>; null for any other form, a dotted name included.</summary>
    public (BoundExpr Object, string Member)? WrittenMemberAccess =>
        Synthesized || Syntax.Kind == SyntaxKind.MemberAccessExpression
            ? HirBinder.Unwrap(this) switch
            {
                BoundMemberAccess member => (member.Object, member.Member),
                BoundReference { SelfObject: { } self } read => ((BoundExpr Object, string Member)?)(self, read.Name),
                _ => null,
            }
            : null;
}

internal sealed record BoundLiteral(SyntaxNode Syntax, BoundType? Type, LiteralKind Kind, string Value) : BoundExpr(Syntax, Type);

/// <summary><c>it</c>: the subject of a verify row. <see cref="Applied"/> is the function a row applies it to.</summary>
internal sealed record BoundIt(SyntaxNode Syntax, BoundType? Type, BoundSymbol? Applied) : BoundExpr(Syntax, Type);

/// <summary>A bare name. The subclass says what the name resolved to.</summary>
internal abstract record BoundReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol) : BoundExpr(Syntax, Type)
{
    /// <summary>For a field read written as the member access <c>self.Field</c>: the <c>self</c> it reads the field
    /// off.</summary>
    public BoundExpr? SelfObject { get; init; }
}

internal sealed record BoundParameterReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundLocalReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

/// <summary>A lambda parameter, a pattern binder, or a <c>forall</c> binder.</summary>
internal sealed record BoundBinderReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

/// <summary>A read of a field of the declaration in scope. <see cref="WrittenWithSelf"/> holds for <c>self.Field</c>,
/// which the binder normalizes to the same node as the bare name.</summary>
internal sealed record BoundFieldReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol, bool WrittenWithSelf)
    : BoundReference(Syntax, Type, Name, Symbol)
{
    /// <summary>For <c>self.Field</c> written as a dotted name: what the binder resolves its head to.</summary>
    public BoundSymbol? PathHead { get; init; }
}

internal sealed record BoundCapabilityReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundFunctionReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

/// <summary>A read of a module constant, bare (<c>Limit</c>) or qualified (<c>Policy.Limit</c>). Its symbol is the
/// <see cref="BoundDeclarationSymbol"/> of the constant.</summary>
internal sealed record BoundConstReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

/// <summary>A name of a type declaration, such as the head of a construction.</summary>
internal sealed record BoundTypeNameReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundVariantReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundEnumMemberReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundExampleReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundMemberReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundTransitionReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

internal sealed record BoundIntrinsicReference(SyntaxNode Syntax, BoundType? Type, string Name, BoundSymbol? Symbol)
    : BoundReference(Syntax, Type, Name, Symbol);

/// <summary>A name the binder resolves to nothing.</summary>
internal sealed record BoundUnresolvedReference(SyntaxNode Syntax, BoundType? Type, string Name)
    : BoundReference(Syntax, Type, Name, null);

/// <summary>A dotted name such as <c>Status.Active</c> or <c>order.Total</c>. <see cref="Head"/> is what the first
/// part resolves to; <see cref="Symbol"/> is what the whole path resolves to.</summary>
internal sealed record BoundPath(
    SyntaxNode Syntax, BoundType? Type, ImmutableArray<string> Parts, BoundSymbol? Head, BoundSymbol? Symbol)
    : BoundExpr(Syntax, Type);

internal sealed record BoundMemberAccess(SyntaxNode Syntax, BoundType? Type, BoundExpr Object, string Member, BoundSymbol? Symbol)
    : BoundExpr(Syntax, Type);

internal sealed record BoundBinary(SyntaxNode Syntax, BoundType? Type, BoundExpr Left, string Operator, BoundExpr Right)
    : BoundExpr(Syntax, Type);

internal sealed record BoundUnary(SyntaxNode Syntax, BoundType? Type, string Operator, BoundExpr Operand) : BoundExpr(Syntax, Type);

internal readonly record struct CallInput(int Slot, string? Label, SourceLocation Location);

/// <summary>A call. For a receiver call (<c>x.F(y)</c> calling <c>F(x, y)</c>), <see cref="Receiver"/> is <c>x</c>,
/// <see cref="ReceiverType"/> its type, and <see cref="Arguments"/> holds only the written arguments. The receiver is a
/// part of <see cref="Callee"/>, so a walk that visits both visits each link of a chain of calls twice.</summary>
internal sealed record BoundCall(
    SyntaxNode Syntax,
    BoundType? Type,
    BoundExpr Callee,
    ImmutableArray<BoundExpr> Arguments,
    BoundSymbol? Target,
    bool IsReceiverCall,
    BoundType? ReceiverType) : BoundExpr(Syntax, Type)
{
    /// <summary>Arguments are in parameter order. For labelled calls this maps each written input to its parameter.</summary>
    public ImmutableArray<CallInput> Inputs { get; init; } = [];

    public int SlotAt(int position) => Inputs.IsEmpty ? position : Inputs[position].Slot;

    public ImmutableArray<BoundExpr> WrittenArguments => Inputs.IsEmpty ? Arguments :
        [.. Inputs.Select(input => input.Label is null ? Arguments[input.Slot] :
            new BoundFieldInit(Synthesis.NoSyntax, null, [input.Label], null, Arguments[input.Slot]) { Synthesized = true })];

    public BoundExpr? Receiver =>
        IsReceiverCall && HirBinder.Unwrap(Callee) is BoundMemberAccess member ? member.Object : null;

    public ImmutableArray<BoundExpr> AllArguments => Receiver is null ? Arguments : Arguments.Insert(0, Receiver);

    /// <summary>Where the call's target starts and how many parts it has, when it is written as one dotted name such as
    /// <c>order.Lines.count()</c>; null for any other target.</summary>
    public (SourceLocation Location, int Parts)? DottedTarget =>
        !Synthesized && SyntaxView.Of(Syntax) is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax dotted }
            ? (dotted.Location, dotted.Parts.Count)
            : null;
}

internal sealed record BoundIndex(SyntaxNode Syntax, BoundType? Type, BoundExpr Collection, BoundExpr Index) : BoundExpr(Syntax, Type);

/// <summary>A field initializer or update, <c>Path: Value</c>, or a map entry <c>Key: Value</c>.</summary>
internal sealed record BoundFieldInit(SyntaxNode Syntax, BoundType? Type, ImmutableArray<string> Path, BoundExpr? Key, BoundExpr Value)
    : BoundExpr(Syntax, Type)
{
    public bool IsMapEntry => Key is not null;
}

internal sealed record BoundPathSegment(SyntaxNode Syntax, string Field, BoundExpr? Index) : BoundNode(Syntax);

/// <summary>An update of a nested position, such as <c>Lines[0].Qty: 2</c>.</summary>
internal sealed record BoundIndexedFieldUpdate(SyntaxNode Syntax, BoundType? Type, ImmutableArray<BoundPathSegment> Segments, BoundExpr Value)
    : BoundExpr(Syntax, Type);

/// <summary><c>base with { … }</c>.</summary>
internal sealed record BoundWith(SyntaxNode Syntax, BoundType? Type, BoundExpr Base, ImmutableArray<BoundExpr> Updates)
    : BoundExpr(Syntax, Type);

/// <summary>A <c>match</c> and what its typing decides about its arms. <see cref="Handled"/> is set when the subject
/// is a call that rejects and the arms take its rejections.</summary>
internal sealed record BoundMatch(
    SyntaxNode Syntax,
    BoundType? Type,
    BoundExpr Subject,
    ImmutableArray<BoundMatchArm> Arms,
    MatchArmSubsumption.MatchDecision Decision) : BoundExpr(Syntax, Type)
{
    public bool IsFold { get; init; }
    public StructuralFold? Fold { get; init; }
    public RejectionHandling? Handled => Decision.Handled;

    /// <summary>A synthesized match runs only where one of its arms takes the subject, so its arms need not close the
    /// subject's domain.</summary>
    public bool SubjectMeetsAnArm { get; init; }
}

internal sealed record BoundMatchArm(SyntaxNode Syntax, BoundPattern Pattern, BoundExpr? Guard, BoundExpr Body) : BoundNode(Syntax);

/// <summary>A decision <c>table</c>: its input columns and its rows, each a pattern per column and a result.</summary>
internal sealed record BoundTable(SyntaxNode Syntax, BoundType? Type, ImmutableArray<BoundExpr> Inputs, ImmutableArray<BoundTableRow> Rows)
    : BoundExpr(Syntax, Type);

internal sealed record BoundTableRow(SyntaxNode Syntax, ImmutableArray<BoundPattern> Patterns, BoundExpr Result) : BoundNode(Syntax);

/// <summary>A construction <c>Type { Field: value }</c>. <see cref="Bare"/> holds when the type is left to the slot.</summary>
internal sealed record BoundRecord(SyntaxNode Syntax, BoundType? Type, BoundTypeRef Written, ImmutableArray<BoundFieldInit> Fields, bool Bare)
    : BoundExpr(Syntax, Type)
{
    /// <summary>The <c>is { … }</c> items of an expected event or rejection, checked on the held case after
    /// <see cref="Fields"/>; empty for every other construction.</summary>
    public ImmutableArray<BoundExpectationItem> Items { get; init; } = [];

    /// <summary>The case <see cref="Items"/> read, as their subject; null when there are none.</summary>
    public BoundType? PayloadCase { get; init; }

    /// <summary>The <c>is { … }</c> items of the expected event or rejection <paramref name="expected"/>.</summary>
    public static ImmutableArray<BoundExpectationItem> ItemsOf(BoundExpr? expected) =>
        expected is not null && HirBinder.Unwrap(expected) is BoundRecord record ? record.Items : [];
}

/// <summary>A map literal <c>Map&lt;K, V&gt; { key: value }</c>.</summary>
internal sealed record BoundMap(SyntaxNode Syntax, BoundType? Type, BoundTypeRef Written, ImmutableArray<BoundFieldInit> Entries)
    : BoundExpr(Syntax, Type);

internal sealed record BoundSome(SyntaxNode Syntax, BoundType? Type, BoundExpr Value) : BoundExpr(Syntax, Type);

internal sealed record BoundNone(SyntaxNode Syntax, BoundType? Type) : BoundExpr(Syntax, Type);

/// <summary>A conditional value <c>condition ? whenTrue : whenFalse</c>, written or synthesized.</summary>
internal sealed record BoundConditional(SyntaxNode Syntax, BoundType? Type, BoundExpr Condition, BoundExpr Then, BoundExpr Else)
    : BoundExpr(Syntax, Type)
{
    /// <summary>The decision-site location: the <c>?</c> of a written conditional, so a conditional that starts
    /// the condition of another never shares its outcome key.</summary>
    public SourceLocation DecisionLocation =>
        !Synthesized && View is Syntax.Views.TernaryExpressionSyntax conditional
            ? conditional.DecisionLocation
            : Location;
}

internal sealed record BoundSet(SyntaxNode Syntax, BoundType? Type, BoundTypeRef Written, ImmutableArray<BoundExpr> Elements)
    : BoundExpr(Syntax, Type);

internal sealed record BoundList(SyntaxNode Syntax, BoundType? Type, ImmutableArray<BoundExpr> Elements) : BoundExpr(Syntax, Type);

/// <summary>A lambda: its parameters, and a <c>Body</c> that is an expression or, for <c>x =&gt; { … }</c>, a
/// <see cref="BoundBlock"/> whose <c>return</c> statements give the lambda's value.</summary>
internal sealed record BoundLambda(SyntaxNode Syntax, BoundType? Type, ImmutableArray<BoundLambdaParameter> Parameters, BoundExpr Body)
    : BoundExpr(Syntax, Type)
{
    public static ImmutableArray<BoundLambdaParameter> Untyped(IReadOnlyList<string> names) =>
        [.. names.Select(name => new BoundLambdaParameter(name, null))];

    public IEnumerable<string> ParameterNames => Parameters.Select(parameter => parameter.Name);

    /// <summary>Whether the body is a statement block, <c>x =&gt; { … }</c>.</summary>
    public bool HasBlockBody => HirBinder.Unwrap(Body) is BoundBlock { Form: BoundBlockForm.Block };

    /// <summary>The value of each <c>return</c> under <paramref name="node"/>, without those of a lambda nested in it.</summary>
    public static IEnumerable<BoundExpr> ReturnedValues(BoundNode node)
    {
        if (node is BoundReturn @return)
        {
            yield return @return.Value;
            yield break;
        }
        foreach (var child in HirWalk.Children(node))
            if (child is not BoundLambda)
                foreach (var value in ReturnedValues(child))
                    yield return value;
    }
}

/// <summary>One parameter of a <see cref="BoundLambda"/> and the type the callback slot gives it.</summary>
internal readonly record struct BoundLambdaParameter(string Name, BoundType? Type);

internal sealed record BoundRounded(
    SyntaxNode Syntax, BoundType? Type, BoundExpr Operand, string Mode, int DecimalPlaces, BoundExpr? Increment)
    : BoundExpr(Syntax, Type);

/// <summary>A block in a value position: its statements, and a <c>Result</c> only for an expression-statement arm
/// body or a synthesized block. A written brace block gives its value with <c>return</c>.</summary>
internal sealed record BoundBlock(SyntaxNode Syntax, BoundType? Type, ImmutableArray<BoundStmt> Statements, BoundExpr? Result)
    : BoundExpr(Syntax, Type)
{
    /// <summary>How the block is written: braces, one expression statement such as an arm body, or one other
    /// statement.</summary>
    public BoundBlockForm Form => Synthesized ? SynthesizedForm : Syntax.Kind switch
    {
        SyntaxKind.Block => BoundBlockForm.Block,
        SyntaxKind.ExpressionStatement => BoundBlockForm.ExpressionStatement,
        _ => BoundBlockForm.Statement,
    };

    /// <summary>How a synthesized block would be written.</summary>
    public BoundBlockForm SynthesizedForm { get; init; } = BoundBlockForm.Block;
}

/// <summary>How a <see cref="BoundBlock"/> is written.</summary>
internal enum BoundBlockForm
{
    /// <summary>Statements in braces.</summary>
    Block,

    /// <summary>One expression written as a statement, such as an arm body: its value is <see cref="BoundBlock.Result"/>.</summary>
    ExpressionStatement,

    /// <summary>One other statement, the block's only statement.</summary>
    Statement,
}

/// <summary>The implicit conversion of <see cref="Operand"/> to the slot it fills. <see cref="BoundExpr.Type"/> is
/// the slot's type; the operand keeps its own.</summary>
internal sealed record BoundConversion(SyntaxNode Syntax, BoundType? Type, BoundExpr Operand, BoundConversionKind Conversion)
    : BoundExpr(Syntax, Type);

/// <summary>A landing: the position where <see cref="Operand"/> enters the <see cref="Aliases"/> it fills, so their
/// checks run there and can reject. When <see cref="ContainerElements"/> is true, the aliases are landed per element
/// while converting a stored container rather than on the container value itself.</summary>
internal sealed record BoundLanding(
    SyntaxNode Syntax, BoundType? Type, BoundExpr Operand, ImmutableArray<BoundLandingAlias> Aliases,
    bool ContainerElements = false)
    : BoundExpr(Syntax, Type);

/// <summary>A read of an option that a presence test has narrowed, such as <c>o</c> in <c>if (o != None) { o + 1 }</c>:
/// the value the option holds. <see cref="BoundExpr.Type"/> is that value's type, and <see cref="OptionType"/> the
/// option's.</summary>
internal sealed record BoundPresentRead(SyntaxNode Syntax, BoundType? Type, BoundExpr Operand, BoundType OptionType)
    : BoundExpr(Syntax, Type);

/// <summary>Syntax in a value position that is not a value, such as a pattern written where an expression goes.</summary>
internal sealed record BoundErrorExpr(SyntaxNode Syntax, BoundType? Type, ImmutableArray<BoundExpr> Children) : BoundExpr(Syntax, Type);
