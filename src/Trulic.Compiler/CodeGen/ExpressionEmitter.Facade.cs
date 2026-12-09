using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static partial class ExpressionEmitter
{
    public readonly record struct VariantFactory(string OwnerName, string VariantName, IReadOnlyList<FieldDecl> Fields);

    internal sealed record SpelledConversion(
        AstNode Node, BoundType Source, BoundType Target,
        Conversion? Conversion, bool FromTable, ModuleAnalysis Analysis)
    {
        public bool ComparesAsWritten { get; init; }
    }

    public static bool CanEmit(AstNode node) => ExpressionEmitSession.CanEmit(node);

    public static string Emit(AstNode node) =>
        new CodeGenSession().Expressions.Emit(node);

    public static string EmitCoerced(AstNode expr, TypeRef? targetType, bool typeUntypedNone = false) =>
        new CodeGenSession().Expressions.EmitCoerced(expr, targetType, typeUntypedNone);

    public static string EmitBlock(Block block, string indent = "        ",
        string? resultReturnType = null, string? resultErrorType = null,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null) =>
        new CodeGenSession().Expressions.EmitBlock(block, indent, resultReturnType, resultErrorType, rejectingFunctions);

    public static string EmitStatement(AstNode node, string indent = "        ",
        string? resultReturnType = null, string? resultErrorType = null,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null)
    {
        var tempCounter = 0;
        return new CodeGenSession().Expressions.EmitStatement(
            node, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter);
    }

    public static string EmitStatement(AstNode node, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter) =>
        new CodeGenSession().Expressions.EmitStatement(node, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter);

    public static string EmitAliasLift(string expr, TypeRef? declaredType) =>
        new CodeGenSession().Expressions.EmitAliasLift(expr, declaredType);

    public static string EmitAliasHopsDown(string expr, TypeRef? declaredType) =>
        new CodeGenSession().Expressions.EmitAliasHopsDown(expr, declaredType);

    public static string EmitBindingRecord(string csharpName, string csharpType, string sourceName, bool pii, string indent) =>
        new CodeGenSession().Expressions.EmitBindingRecord(csharpName, csharpType, sourceName, pii, indent);

    public static string ResetLineMapping(string indent) => string.Empty;

    public static IReadOnlyDictionary<string, IReadOnlyList<ParamDecl>> BuildCalleeParams(
        IEnumerable<FunctionDecl> scope) =>
        ExpressionEmitSession.BuildCalleeParams(scope);

    public static IReadOnlyDictionary<(string Qualifier, string Type), string> BuildHiddenTypesByQualifier(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? moduleLookup) =>
        ExpressionEmitSession.BuildHiddenTypesByQualifier(module, moduleLookup);

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> BuildImportedTypesByQualifier(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? moduleLookup) =>
        ExpressionEmitSession.BuildImportedTypesByQualifier(module, moduleLookup);

    internal static IReadOnlyList<string> EmittedPathParts(
        IReadOnlyList<string> parts,
        ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? importedTypesByQualifier) =>
        new CodeGenSession().Expressions.EmittedPathParts(parts, analysis, importedTypesByQualifier);

    internal static IReadOnlyList<RejectionKind> EntryRejections(
        FunctionDecl function, ChannelSet channels, ModuleAnalysis analysis, bool includeRecordChecks = true) =>
        ExpressionEmitSession.EntryRejections(function, channels, analysis, includeRecordChecks);

    internal static List<AstNode> GuardLeaves(AstNode guard) =>
        ExpressionEmitSession.GuardLeaves(guard);

    internal static AstNode? FallOff(
        AstNode node, ModuleAnalysis? analysis,
        Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms = null,
        bool literalConditions = false) =>
        ExpressionEmitSession.FallOff(node, analysis, keptArms, literalConditions);

    internal static string EntryBodyName(string function) =>
        ExpressionEmitSession.EntryBodyName(function);

    internal static string RuntimeEntryWalk(string value, string indent) =>
        ExpressionEmitSession.RuntimeEntryWalk(value, indent);

    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicConstructorNames =>
        ExpressionEmitSession.IntrinsicConstructorNames;

    internal static string? IntrinsicValueDenotes(string head, string member) =>
        ExpressionEmitSession.IntrinsicValueDenotes(head, member);

    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicValueNames =>
        ExpressionEmitSession.IntrinsicValueNames;

    internal static string? IntrinsicConstructorDenotes(string head, string member, int arguments) =>
        ExpressionEmitSession.IntrinsicConstructorDenotes(head, member, arguments);

    internal static IReadOnlyCollection<string> LoweredMethodNames =>
        ExpressionEmitSession.LoweredMethodNames;

    internal static IReadOnlyCollection<string> CollectionContractMethodNames =>
        ExpressionEmitSession.CollectionContractMethodNames;

    internal static HashSet<string> LoweredBeforeTheirSignature =>
        ExpressionEmitSession.LoweredBeforeTheirSignature;

    internal static bool ReceiverStaysBare(AstNode receiver) =>
        ExpressionEmitSession.ReceiverStaysBare(receiver);

    internal static string BuildDeepWith(string root, IReadOnlyList<string> path, string value) =>
        ExpressionEmitSession.BuildDeepWith(root, path, value);

    internal static string TypeUnionValuePattern(UnionDecl union, string casePattern) =>
        ExpressionEmitSession.TypeUnionValuePattern(union, casePattern);

    internal static void MarkComparedAsWritten(List<SpelledConversion> spelled, int before) =>
        ExpressionEmitSession.MarkComparedAsWritten(spelled, before);

    internal static bool IsRowRuleGap(SpelledConversion entry) =>
        ExpressionEmitSession.IsRowRuleGap(entry);
}
