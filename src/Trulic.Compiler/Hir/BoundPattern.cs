using System.Collections.Generic;
using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>One name bound by a pattern, with its exact token span and owning syntax node.</summary>
internal sealed record PatternBinder(string Name, SourceLocation Location, SourceLocation End, SyntaxNode Syntax);

/// <summary>A pattern of a <c>match</c> arm, a <c>table</c> cell, or a transition source. <see cref="Slot"/> is the
/// type of the value the pattern meets; <see cref="Type"/> is the type the binder gives the pattern itself.</summary>
internal abstract record BoundPattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot) : BoundNode(Syntax)
{
    /// <summary>The patterns nested below this one, each with the field it destructures when one is declared.</summary>
    public ImmutableArray<BoundPatternPosition> Positions { get; init; } = ImmutableArray<BoundPatternPosition>.Empty;

    /// <summary>Every name the pattern binds, in written order, including nested binders.</summary>
    public ImmutableArray<PatternBinder> Binders { get; init; } = ImmutableArray<PatternBinder>.Empty;

    /// <summary>Where each binder sits in the case it destructures: a positional index or a field name.</summary>
    public ImmutableArray<BoundBindingPosition> BindingPositions { get; init; } = ImmutableArray<BoundBindingPosition>.Empty;

    /// <summary>The union the pattern names as written, such as <c>Status</c> in <c>Status.Active</c>.</summary>
    public string? UnionOwner { get; init; }

    /// <summary>The owner as written with the module prefix before it, such as <c>Billing.Status</c> in
    /// <c>Billing.Status.Active</c>; <see cref="UnionOwner"/> when nothing precedes it.</summary>
    public string? OwnerSpelling { get; init; }

    /// <summary>For an arm of a <c>match</c> that takes rejections: each payload binder of the error case with its declared type.</summary>
    public ImmutableArray<(string Name, WrittenType? Type)> PayloadBindings { get; init; } = ImmutableArray<(string Name, WrittenType? Type)>.Empty;

    /// <summary>The case the pattern tests: the inner pattern of <c>Case name</c>, otherwise this pattern.</summary>
    public virtual BoundPattern Case => this;

    public bool IsWildcard => Case is BoundWildcardPattern;

    /// <summary>The pattern as the canonical CST printer spells it.</summary>
    public string Spelling => Synthesized ? Docs.DocBoundSpelling.Format(this) : SyntaxSpelling.Spell(Syntax);

    public IEnumerable<BoundPattern> Descendants()
    {
        foreach (var position in Positions)
        {
            yield return position.Pattern;
            foreach (var below in position.Pattern.Descendants())
                yield return below;
        }
    }
}

internal sealed record BoundPatternPosition(BoundPattern Pattern, VariantField? Field, string? Describes);

internal sealed record BoundBindingPosition(string Name, int Positional, string? Field);

/// <summary><c>_</c>.</summary>
internal sealed record BoundWildcardPattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot) : BoundPattern(Syntax, Type, Slot);

/// <summary>A lowercase name that binds the value it meets.</summary>
internal sealed record BoundBinderPattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot, string Name, BoundSymbol? Symbol)
    : BoundPattern(Syntax, Type, Slot);

/// <summary><c>Case name</c>: <see cref="Inner"/> tests the value and <see cref="Name"/> binds it.</summary>
internal sealed record BoundAsPattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot, BoundPattern Inner, BoundBinderPattern Binder)
    : BoundPattern(Syntax, Type, Slot)
{
    public string Name => Binder.Name;

    public override BoundPattern Case => Inner;
}

internal sealed record BoundLiteralPattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot, BoundExpr Value)
    : BoundPattern(Syntax, Type, Slot);

/// <summary>A case of a union or an error, with its positional payload patterns. <see cref="Head"/> is the case name
/// of a <c>Case(…)</c> pattern as written.</summary>
internal sealed record BoundVariantPattern(
    SyntaxNode Syntax, BoundType? Type, BoundType? Slot, string Variant, BoundSymbol? Symbol, BoundExpr? Head,
    ImmutableArray<BoundPattern> Payload)
    : BoundPattern(Syntax, Type, Slot);

/// <summary>A member of an enum.</summary>
internal sealed record BoundEnumPattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot, string Member, BoundSymbol? Symbol)
    : BoundPattern(Syntax, Type, Slot);

/// <summary><c>Head { Field: pattern }</c>, with <see cref="Head"/> null for a bare <c>{ … }</c>.</summary>
internal sealed record BoundRecordPattern(
    SyntaxNode Syntax, BoundType? Type, BoundType? Slot, BoundTypeRef? Head, ImmutableArray<BoundRecordPatternField> Fields)
    : BoundPattern(Syntax, Type, Slot)
{
    /// <summary>The built-in scalar whose members the fields read, such as <c>Date</c> in <c>Date { Year: y }</c>, when
    /// the pattern meets a scalar rather than a record.</summary>
    public BoundType? Scalar { get; init; }

    /// <summary>The type name the pattern is written with, such as <c>Shape.Rect</c>; empty for a bare <c>{ … }</c>.</summary>
    public string WrittenTypeName => !Synthesized && SyntaxView.Of(Syntax) is RecordPatternSyntax record
        ? record.Type?.Name ?? ""
        : Head?.Head ?? "";
}

internal sealed record BoundRecordPatternField(SyntaxNode Syntax, ImmutableArray<string> Path, BoundPattern Pattern) : BoundNode(Syntax);

internal sealed record BoundSomePattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot, BoundPattern Value)
    : BoundPattern(Syntax, Type, Slot);

internal sealed record BoundNonePattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot) : BoundPattern(Syntax, Type, Slot);

/// <summary>A leading comparison such as <c>&gt;= 18</c>: the value meets it when it compares so with <see cref="Operand"/>.
/// <see cref="Subject"/> is the synthesized placeholder for the subject value.</summary>
internal sealed record BoundComparisonPattern(
    SyntaxNode Syntax, BoundType? Type, BoundType? Slot, BoundExpr Subject, string Operator, BoundExpr Operand)
    : BoundPattern(Syntax, Type, Slot);

/// <summary>A type case such as <c>List&lt;Money&gt; xs</c>'s head.</summary>
internal sealed record BoundTypeCasePattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot, BoundTypeRef CaseType)
    : BoundPattern(Syntax, Type, Slot);

/// <summary>A value the subject must equal, such as a constant path.</summary>
internal sealed record BoundValuePattern(SyntaxNode Syntax, BoundType? Type, BoundType? Slot, BoundExpr Value)
    : BoundPattern(Syntax, Type, Slot);
