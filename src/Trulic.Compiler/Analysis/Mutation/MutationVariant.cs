using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Mutation;

internal enum MutationSubjectKind
{
    Unknown,
    Function,
    TypeAlias,
    Shape,
    Entity,
    Union,
}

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
