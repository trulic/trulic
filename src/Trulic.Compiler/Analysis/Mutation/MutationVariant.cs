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

/// <summary>One mutation variant: where the edit is, what it writes, and the module it makes. A variant that the
/// generator writes as a text edit (<see cref="MutationTextEdit"/>) parses its module on the first read of
/// <see cref="Module"/>, so a reader that needs only the identity parses nothing.</summary>
internal sealed record MutationVariant
{
    private readonly Lazy<ModuleDecl> _module;

    public MutationVariant(
        ModuleDecl Module,
        string TargetFqn,
        MutationOp Op,
        SourceLocation Location,
        SourceLocation? End,
        string Original,
        string Replacement,
        MutationSubjectKind SubjectKind = MutationSubjectKind.Unknown,
        string? RemovedOperand = null,
        string? RemovedConnective = null)
        : this(Constant(Module),
            TargetFqn, Op, Location, End, Original, Replacement, SubjectKind, RemovedOperand, RemovedConnective)
    {
    }

    /// <summary>The variant that <paramref name="edit"/> writes. Its module parses on the first read.</summary>
    public static MutationVariant Edited(
        MutationTextEdit edit,
        string targetFqn,
        MutationOp op,
        SourceLocation location,
        SourceLocation? end,
        string original,
        string replacement,
        MutationSubjectKind subjectKind = MutationSubjectKind.Unknown,
        string? removedOperand = null,
        string? removedConnective = null) =>
        new(new Lazy<ModuleDecl>(edit.Apply, LazyThreadSafetyMode.ExecutionAndPublication),
            targetFqn, op, location, end, original, replacement, subjectKind, removedOperand, removedConnective)
        {
            Edit = edit,
        };

    private MutationVariant(
        Lazy<ModuleDecl> module,
        string targetFqn,
        MutationOp op,
        SourceLocation location,
        SourceLocation? end,
        string original,
        string replacement,
        MutationSubjectKind subjectKind,
        string? removedOperand,
        string? removedConnective)
    {
        _module = module;
        TargetFqn = targetFqn;
        Op = op;
        Location = location;
        End = end;
        Original = original;
        Replacement = replacement;
        SubjectKind = subjectKind;
        RemovedOperand = removedOperand;
        RemovedConnective = removedConnective;
    }

    private static Lazy<ModuleDecl> Constant(ModuleDecl module) =>
        new(() => module, LazyThreadSafetyMode.PublicationOnly);

    /// <summary>The mutated module: the original module with the edited declaration in place of its own.</summary>
    public ModuleDecl Module => _module.Value;

    /// <summary>This variant's identity over <paramref name="module"/>, a module a reader builds from the variant's.</summary>
    public MutationVariant WithModule(ModuleDecl module) =>
        new(module, TargetFqn, Op, Location, End, Original, Replacement, SubjectKind, RemovedOperand, RemovedConnective);

    /// <summary>The text edit that writes this variant, or null for a variant that the generator still writes by
    /// rewriting the Ast (#1651).</summary>
    public MutationTextEdit? Edit { get; private init; }

    public string TargetFqn { get; init; }

    public MutationOp Op { get; init; }

    public SourceLocation Location { get; init; }

    public SourceLocation? End { get; init; }

    public string Original { get; init; }

    public string Replacement { get; init; }

    public MutationSubjectKind SubjectKind { get; init; }

    public string? RemovedOperand { get; init; }

    public string? RemovedConnective { get; init; }
}
