namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>
/// The CLOSED edit-operator model of mutation analysis (ADR-0019): every
/// variant the generator can derive applies exactly one of these deliberate
/// semantic edits at an executable code root. The union is closed on purpose —
/// a new edit kind is a new member here, a seam entry in
/// <see cref="MutationOperatorSeam"/> where it rewrites an operator string,
/// and a claimed node kind in the convergence gate — never an ad-hoc rewrite
/// inside the generator.
/// </summary>
internal enum MutationOp
{
    /// <summary>Swap a relational operator with its boundary/negation
    /// counterpart: <c>&lt;</c> ↔ <c>&lt;=</c>, <c>&gt;</c> ↔ <c>&gt;=</c>,
    /// <c>==</c> ↔ <c>!=</c>.</summary>
    RelationalSwap,

    /// <summary>Swap an arithmetic operator: <c>+</c> ↔ <c>-</c>,
    /// <c>*</c> ↔ <c>/</c>, and <c>*</c> → <c>+</c> where <c>/</c> would change
    /// the type, as over two <c>Integer</c> operands (#1373). Generated only
    /// when both operands positively resolve to a scalar numeric base type and
    /// the swap keeps the expression's type.</summary>
    ArithmeticSwap,

    /// <summary>Swap a boolean connective, preserving the source spelling
    /// family: <c>&amp;&amp;</c> ↔ <c>||</c> and <c>and</c> ↔ <c>or</c>.</summary>
    BooleanConnectiveSwap,

    /// <summary>Drop one operand from a boolean connective in a
    /// <c>check</c>, or replace a check with no connective by <c>true</c>.</summary>
    CheckOperandDrop,

    /// <summary>Remove a negation: <c>!expr</c> becomes <c>expr</c>, and an
    /// arithmetic <c>-expr</c> becomes <c>expr</c> (#1372). A negative numeric
    /// literal is a literal, and no literal is edited.</summary>
    NegationRemoval,

    /// <summary>Flip a rounded division's rounding mode to its natural
    /// confusion counterpart (<c>Ceiling</c> ↔ <c>Floor</c>,
    /// <c>HalfUp</c> ↔ <c>HalfDown</c>, <c>HalfEven</c> → <c>HalfUp</c>,
    /// <c>Truncate</c> ↔ <c>Away</c>).</summary>
    RoundingModeFlip,

    /// <summary>Substitute the rejection kind at a rejection position with a
    /// sibling variant of the same declared error union carrying an identical
    /// payload signature.</summary>
    RejectionKindSwap,

    /// <summary>Flip a decision-table output cell to the adjacent value within
    /// the cell's resolved type, where that type is enumerable: a Boolean
    /// literal flips, a union variant steps to the next declared variant whose
    /// payload has the same shape. <see cref="MatchArmResultStep"/> and
    /// <see cref="VariantValueStep"/> make the same step at the other
    /// positions (#1039).</summary>
    TableCellFlip,

    /// <summary>Step a <c>match</c> arm's RESULT to the adjacent value within
    /// the result's resolved type, where that type is enumerable: a Boolean
    /// literal flips (#1039), a union variant steps to the next declared
    /// variant whose payload has the same shape. The same step
    /// <see cref="TableCellFlip"/> makes in a
    /// decision-table output cell, at the other construct that writes one
    /// result per branch — named apart because a reader of a report must know
    /// which construct the edit landed in.</summary>
    MatchArmResultStep,

    /// <summary>Replace a typed intrinsic member with a compatible sibling or
    /// receiver expression, or reverse a flattened result.</summary>
    IntrinsicCallReplacement,

    /// <summary>Remove the contextual capability from a collated sort.</summary>
    CollationCapabilityElision,

    /// <summary>Step a transition arrow's TARGET state to the next declared
    /// zero-payload variant of the state union (#744): the edit that sends an
    /// input to the wrong state while every guard and check still holds. A
    /// plain arrow (no guard, <c>with</c>, target payload or <c>check</c>)
    /// outside a guarded chain is not stepped: its target is the spec itself,
    /// and it owes no row.</summary>
    ArrowTargetSwap,

    /// <summary>Drop a transition arrow's <c>when</c> guard, or negate it
    /// (#744). Dropping it lets the arrow take every input of its source, so the
    /// arrows after it are never reached; negating it takes the arrow for
    /// exactly the inputs it refused.</summary>
    ArrowGuardEdit,

    /// <summary>Swap a transition arrow with the next arrow of the same
    /// transition that shares a source with it (#744): the first match wins, so
    /// the order of a guarded chain is part of its meaning. Two plain arrows
    /// are not swapped: the swap leaves one never taken from the shared state,
    /// which the compiler reports (TRULIC2049).</summary>
    ArrowReorder,

    /// <summary>Swap two adjacent arguments of a call whose callee declares the
    /// two parameters with the same type (#755): <c>Classify(prev, curr)</c>
    /// becomes <c>Classify(curr, prev)</c>.</summary>
    ArgumentTransposition,

    /// <summary>Make a function's body read two adjacent parameters of the same
    /// declared type in each other's place (#755), as if every caller passed
    /// them the wrong way round. It survives when every row is symmetric in
    /// the two.</summary>
    ParameterTransposition,

    /// <summary>Step a rounding's precision (#755): <c>to N</c> becomes
    /// <c>to N-1</c> and <c>to N+1</c>, never below 0, and <c>by inc</c>
    /// becomes <c>by inc/10</c> and <c>by inc*10</c>. A step that changes the
    /// result's type is judged by analysis.</summary>
    RoundingDigitStep,

    /// <summary>Step a value written outside a table cell, a match arm result
    /// and a rejection: a union variant to the next declared variant whose
    /// payload has the same shape, cyclically (#755), and a Boolean literal to
    /// the other value (#1039). A Boolean literal that is an operand, an
    /// <c>if</c> condition, a <c>when</c> guard or a whole <c>check</c>
    /// condition is left to that operator's, condition's, guard's or check's
    /// own edit.</summary>
    VariantValueStep,

    /// <summary>Delete a guard (#755): an <c>if</c> statement without
    /// <c>else</c> is removed with its body, and a match arm's <c>when</c>
    /// guard is dropped so the arm takes every input of its pattern.</summary>
    GuardDeletion,

    /// <summary>Negate the condition of an <c>if</c> with an <c>else</c>,
    /// statement or expression (#1371): <c>if (loyal)</c> becomes
    /// <c>if (!loyal)</c>, so each branch takes the inputs the other took. Only
    /// a condition that holds no comparison, connective or negation is
    /// negated: whenever the negation would survive, both branches agree on
    /// every row, so an edit inside the condition survives too.</summary>
    ConditionNegation,
}
