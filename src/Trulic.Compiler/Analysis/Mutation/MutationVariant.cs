using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>The declaration kind that owns a mutation site. Together with the
/// target FQN this distinguishes legal cross-kind name collisions.</summary>
internal enum MutationSubjectKind
{
    Unknown,
    Function,
    TypeAlias,
    Shape,
    Entity,
    Union,
}

/// <summary>
/// One derived variant (CONTEXT.md): the module rewritten by a single
/// deliberate semantic edit at an executable code root, with everything a
/// report needs to render the edit — the declaration it lives under, the edit
/// operator, the edited node's source span, and a source-form rendering of the
/// fragment before and after. Purely a value: generation is a deterministic
/// function of the analyzed modules, so two runs over the same input produce
/// identical variant lists in identical order.
/// </summary>
/// <param name="Module">The rewritten module, differing from the original by
/// exactly this variant's edit.</param>
/// <param name="TargetFqn">The FQN (<c>Module.Decl</c>) of the declaration
/// whose code root carries the edit — the mutation subject.</param>
/// <param name="Op">The edit operator applied.</param>
/// <param name="Location">Start of the edited node's source span.</param>
/// <param name="End">End of the edited node's source span (end-exclusive),
/// when the parser recorded one.</param>
/// <param name="Original">Source-form rendering of the edited fragment before
/// the edit (an operator, a rounding mode, or a rendered expression).</param>
/// <param name="Replacement">Source-form rendering of the fragment after the
/// edit.</param>
/// <param name="RemovedOperand">The source fragment removed by an operand
/// drop, for a rule-level diagnostic.</param>
/// <param name="RemovedConnective">The connective whose operand was removed.</param>
internal sealed record MutationVariant(
    ModuleDecl Module,
    string TargetFqn,
    MutationOp Op,
    SourceLocation Location,
    SourceLocation? End,
    string Original,
    string Replacement,
    MutationSubjectKind SubjectKind = MutationSubjectKind.Unknown,
    string? RemovedOperand = null,
    string? RemovedConnective = null);
