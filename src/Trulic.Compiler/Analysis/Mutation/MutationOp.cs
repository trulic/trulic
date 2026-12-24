namespace Trulic.Compiler.Analysis.Mutation;

internal enum MutationOp
{
    RelationalSwap,

    ArithmeticSwap,

    BooleanConnectiveSwap,

    CheckOperandDrop,

    NegationRemoval,

    RoundingModeFlip,

    RejectionKindSwap,

    TableCellFlip,

    MatchArmResultStep,

    IntrinsicCallReplacement,

    CollationCapabilityElision,

    ArrowTargetSwap,

    ArrowGuardEdit,

    ArrowReorder,

    EventDeletion,

    EventReorder,

    ArgumentTransposition,

    ParameterTransposition,

    RoundingDigitStep,

    VariantValueStep,

    GuardDeletion,

    ConditionNegation,

    ArmReorder,

    CheckReorder,

    UpdateDeletion,

    UpdateLiteralStep,
}
