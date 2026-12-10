using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>Forwards the analysis passes that do not read the typed HIR yet to the synthesis of a node's type in
/// <see cref="HirReader"/>, reading typed modules.</summary>
internal static class ExpressionTypes
{
    internal static string? AggregateName(BoundType type, ModuleAnalysis analysis) =>
        HirReader.AggregateName(type, analysis);

    internal static BoundType? AliasValue(BoundType owner, string member, ModuleAnalysis analysis) =>
        HirReader.AliasValue(owner, member, analysis);

    internal static string? ArithmeticOperand(AstNode operand, BoundSite site, ModuleAnalysis analysis) =>
        HirReader.After.ArithmeticOperand(operand, site, analysis);

    internal static (string? Left, string? Right) ArithmeticOperands(
        BinaryExpr node,
        BoundSite site,
        ModuleAnalysis analysis) =>
        HirReader.After.ArithmeticOperands(node, site, analysis);

    internal static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(AstNode pattern) =>
        HirReader.ArmBindingIdentifiers(pattern);

    internal static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(AstNode pattern, RejectionHandling? handling) =>
        HirReader.ArmBindingIdentifiers(pattern, handling);

    internal static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(MatchExpr match, MatchArm arm) =>
        HirReader.ArmBindingIdentifiers(match, arm);

    internal static IEnumerable<HirReader.ArmBindingPosition> ArmBindingPositions(AstNode pattern) =>
        HirReader.ArmBindingPositions(pattern);

    internal static IEnumerable<(string Name, TypeRef Type)> ArmBindingTypeRefs(
        AstNode pattern,
        TypeRef? subjectType,
        string? subjectOwner = null,
        ModuleAnalysis? analysis = null,
        BoundType? subjectUnion = null) =>
        HirReader.ArmBindingTypeRefs(pattern, subjectType, subjectOwner, analysis, subjectUnion);

    internal static IEnumerable<(string Name, TypeRef Type)> ArmBindingTypeRefs(
        MatchExpr match,
        MatchArm arm,
        TypeRef? subjectType,
        string? subjectOwner,
        ModuleAnalysis? analysis,
        BoundType? subjectUnion = null) =>
        HirReader.ArmBindingTypeRefs(match, arm, subjectType, subjectOwner, analysis, subjectUnion);

    internal static IEnumerable<string> ArmBoundNames(AstNode pattern, RejectionHandling? handling = null) =>
        HirReader.ArmBoundNames(pattern, handling);

    internal static IEnumerable<string> ArmBoundNames(MatchExpr match, MatchArm arm) =>
        HirReader.ArmBoundNames(match, arm);

    internal static string? BaseOrAggregateName(
        AstNode operand,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.After.BaseOrAggregateName(operand, scope, analysis);

    internal static string? BaseTypeOf(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.After.BaseTypeOf(node, scope, analysis);

    internal static string? BoundBuiltInBase(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        HirReader.After.BoundBuiltInBase(node, scope, types, boundTypes, analysis, binders);

    internal static string? BoundBuiltInBase(AstNode node, BoundSite site, ModuleAnalysis analysis) =>
        HirReader.After.BoundBuiltInBase(node, site, analysis);

    internal static BoundType? BoundTypeOf(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.After.BoundTypeOf(node, scope, analysis);

    internal static string? BuiltInBaseName(BoundType? type, ModuleAnalysis analysis) =>
        HirReader.BuiltInBaseName(type, analysis);

    internal static Func<AstNode, string?> BuiltInBaseOfParts(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        HirReader.After.BuiltInBaseOfParts(value, scope, types, boundTypes, analysis, binders);

    internal static AstNode CaseOf(AstNode pattern) =>
        HirReader.CaseOf(pattern);

    internal static HirReader.ScalarArithmeticFit ClassifyScalarArithmetic(string op, string? left, string? right) =>
        HirReader.ClassifyScalarArithmetic(op, left, right);

    internal static IReadOnlyList<TypeRef?> CollectionLambdaParameterTypes(
        CallExpr call,
        int argumentIndex,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis) =>
        HirReader.After.CollectionLambdaParameterTypes(call, argumentIndex, scope, types, analysis);

    internal static BoundType? CollectionLambdaResult(
        LambdaExpr lambda,
        BoundType parameterType,
        BoundSite site,
        ModuleAnalysis analysis) =>
        HirReader.After.CollectionLambdaResult(lambda, parameterType, site, analysis);

    internal static HirReader.ListComposition ComposeList(
        ListExpr list,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null,
        IReadOnlyDictionary<AstNode, BoundType?>? joinTypes = null) =>
        HirReader.After.ComposeList(list, scope, types, boundTypes, analysis, binders, joinTypes);

    internal static string DescribeInput(AstNode input) =>
        HirReader.DescribeInput(input);

    internal static Dictionary<string, string> ExtendWithArmBindings(
        AstNode pattern,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        string? subjectOwner = null,
        TypeRef? subjectType = null,
        BoundType? subjectUnion = null) =>
        HirReader.ExtendWithArmBindings(pattern, scope, analysis, subjectOwner, subjectType, subjectUnion);

    internal static Dictionary<string, string> ExtendWithArmBindings(
        MatchExpr match,
        MatchArm arm,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        string? subjectOwner,
        TypeRef? subjectType,
        BoundType? subjectUnion = null) =>
        HirReader.ExtendWithArmBindings(match, arm, scope, analysis, subjectOwner, subjectType, subjectUnion);

    internal static BoundType? FoldCallbackResult(
        IReadOnlyList<AstNode> arguments,
        CollectionOperationContract contract,
        BoundType accumulator,
        BoundType? element,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        HirReader.After.FoldCallbackResult(arguments, contract, accumulator, element, scope, types, boundTypes, analysis, binders);

    internal static (BoundType Accumulator, HirReader.FoldCallbackBody Step)? FoldStep(
        CallExpr call,
        BoundType? target,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        HirReader.After.FoldStep(call, target, scope, types, boundTypes, analysis, binders);

    internal static bool HoldsDivisionOrRounding(AstNode value) =>
        HirReader.HoldsDivisionOrRounding(value);

    internal static TypeRef? InferLetTypeRef(
        LetStatement let,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis) =>
        HirReader.After.InferLetTypeRef(let, scope, types, analysis);

    internal static bool IsAggregateBuiltIn(BoundType type, ModuleAnalysis analysis) =>
        HirReader.IsAggregateBuiltIn(type, analysis);

    internal static bool IsAggregateName(string? name) =>
        HirReader.IsAggregateName(name);

    internal static bool IsBinder(AstNode pattern) =>
        HirReader.IsBinder(pattern);

    internal static bool IsGovernedNonNumeric(string? baseType) =>
        HirReader.IsGovernedNonNumeric(baseType);

    internal static bool IsOrderingOperator(string op) =>
        HirReader.IsOrderingOperator(op);

    internal static bool IsValueName(string name) =>
        HirReader.IsValueName(name);

    internal static bool IsWildcard(AstNode pattern) =>
        HirReader.IsWildcard(pattern);

    internal static IEnumerable<(string Name, TypeRef? Type)> KindPayloadBindings(
        AstNode pattern,
        RejectionHandling handling,
        ModuleAnalysis analysis) =>
        HirReader.KindPayloadBindings(pattern, handling, analysis);

    internal static bool LiteralSpellsBase(LiteralExpr literal, string slotBase) =>
        HirReader.LiteralSpellsBase(literal, slotBase);

    internal static string? NameHere(BoundType type, AstNode node, ModuleAnalysis analysis) =>
        HirReader.NameHere(type, node, analysis);

    internal static bool OpenContainer(BoundType type) =>
        HirReader.OpenContainer(type);

    internal static (string? Left, string? Right) OperandBaseTypes(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null) =>
        HirReader.After.OperandBaseTypes(node, scope, types, boundTypes, analysis, binders);

    internal static (string? Left, string? Right) OperandBaseTypes(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.After.OperandBaseTypes(node, scope, analysis);

    internal static bool Orders(BoundType type, ModuleAnalysis analysis) =>
        HirReader.Orders(type, analysis);

    internal static bool Orders(string name) =>
        HirReader.Orders(name);

    internal static (AstNode Payload, int Depth, string Compared, string Element, string ElementBase)? OptionPayloadConstant(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        HirReader.SiteTypes site,
        ModuleAnalysis analysis) =>
        HirReader.After.OptionPayloadConstant(node, scope, site, analysis);

    internal static bool OwnsBoundResult(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis? analysis = null) =>
        HirReader.OwnsBoundResult(node, scope, analysis);

    internal static AstNode PeelValueAccess(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.After.PeelValueAccess(node, scope, analysis);

    internal static BoundType? Read(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null) =>
        HirReader.After.Read(node, scope, types, boundTypes, analysis, binders);

    internal static string? ResolveMember(string objType, string member, ModuleAnalysis analysis) =>
        HirReader.ResolveMember(objType, member, analysis);

    internal static MemberAccessExpr? ResolveMemberPath(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis) =>
        HirReader.After.ResolveMemberPath(node, scope, types, analysis);

    internal static string ScopeName(BoundType type) =>
        HirReader.ScopeName(type);

    internal static string ScopeName(TypeRef type, ModuleAnalysis analysis) =>
        HirReader.ScopeName(type, analysis);

    internal static (BoundType Element, string ElementBase)? SpelledOptionPayloadElement(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        HirReader.SiteTypes site,
        ModuleAnalysis analysis) =>
        HirReader.After.SpelledOptionPayloadElement(node, scope, site, analysis);

    internal static bool StringTakesOperator(string op) =>
        HirReader.StringTakesOperator(op);

    internal static BoundType? SubjectUnionTheNameMisses(
        AstNode subject,
        string? owner,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        HirReader.After.SubjectUnionTheNameMisses(subject, owner, scope, types, analysis, binders);

    internal static string? SumWidth(BoundType selected, ModuleAnalysis analysis) =>
        HirReader.SumWidth(selected, analysis);

    internal static BoundType? Synthesize(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null,
        Func<AstNode, BoundType?>? knownTypes = null) =>
        HirReader.After.Synthesize(node, scope, types, boundTypes, analysis, binders, knownTypes);

    internal static ScalarLiteralOperands.TargetTypedLiteral? TargetTypedLiteralOperand(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null) =>
        HirReader.After.TargetTypedLiteralOperand(node, scope, types, boundTypes, analysis, binders);

    internal static ScalarLiteralOperands.TargetTypedLiteral? TargetTypedLiteralOperand(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.After.TargetTypedLiteralOperand(node, scope, analysis);

    internal static IdentifierExpr? TopBinder(AstNode pattern) =>
        HirReader.TopBinder(pattern);

    internal static string? TypeNameOf(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.After.TypeNameOf(node, scope, analysis);

    internal static BoundType? VariantReferenceOf(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis) =>
        HirReader.VariantReferenceOf(value, scope, analysis);
}
