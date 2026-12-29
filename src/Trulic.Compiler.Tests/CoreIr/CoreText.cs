using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;

namespace Trulic.Compiler.Tests.CoreIr;

/// <summary>A one-line spelling of a lowered node, so a test pins the whole lowered form. A local prints as
/// <c>name#id</c>.</summary>
internal static class CoreText
{
    public static string Of(CoreNode node) => node switch
    {
        CoreLiteral literal => literal.Value,
        CoreLocalRef local => Of(local.Local),
        CoreSelf => "self",
        CoreIt => "it",
        CoreCapabilityRef capability => $"@{capability.Name}",
        CoreSymbolRef symbol => $"{symbol.Kind}:{symbol.Name}",
        CoreMember member => $"{Of(member.Object)}.{member.Member}",
        CoreIndex index => $"{Of(index.Collection)}[{Of(index.Index)}]",
        CoreBinary binary => $"({Of(binary.Left)} {Spell(binary.Operator)} {Of(binary.Right)})",
        CoreUnary unary => $"({(unary.Operator == CoreUnaryOperator.Not ? "!" : "-")}{Of(unary.Operand)})",
        CoreRounding rounding => $"round({Of(rounding.Operand)}, {rounding.Mode}, {rounding.DecimalPlaces})",
        CoreConversion conversion => $"convert({Of(conversion.Operand)} -> {Name(conversion.Type)})",
        CoreLanding landing =>
            $"{(landing.ContainerElements ? "land-elements" : "land")}({Of(landing.Operand)} -> {string.Join("|", landing.Aliases.Select(a => a.Alias))}, {landing.Failure})",
        CoreAliasCreate create => $"create({create.Alias.Alias}, {Of(create.Argument)}, {create.Failure})",
        CoreCall call => $"{call.Name}({List(call.Arguments)})",
        CoreIndirectCall call => $"{Of(call.Callee)}({List(call.Arguments)})",
        CoreIntrinsicCall call => (call.Form == CoreCallForm.Property && call.Arguments.Length == 1
                ? $"{Of(call.Arguments[0])}.!{call.Name}"
                : $"!{call.Name}({List(call.Arguments)})")
            + (call.Rejection is { } rejection ? $" rejects {rejection.Error}/{rejection.Failure}" : ""),
        CoreTransitionCall call => $"{Name(call.Owner)}.{call.Name}({List(call.Arguments)})",
        CoreCaseConstruct construct => construct.Payload.IsEmpty
            ? $"{Name(construct.Owner)}.{construct.Case}"
            : $"{Name(construct.Owner)}.{construct.Case}({List(construct.Payload)})",
        CoreFieldValue field => field.Field is null ? Of(field.Value) : $"{field.Field}: {Of(field.Value)}",
        CoreRecord record => $"{Name(record.Type)} {{ {List(record.Fields)} }}{Recheck(record.Recheck)}",
        CoreRecordUpdate update =>
            $"{Of(update.Receiver)} with {{ {List(update.Updates)} }} keeps [{string.Join(", ", update.Copied)}]{Recheck(update.Recheck)}",
        CoreListUpdate update => $"{Of(update.List)}[{Of(update.Index)} := {Of(update.Value)}]",
        CoreMapUpdate update => $"{Of(update.Map)}[{Of(update.Key)} => {Of(update.Value)}]",
        CoreMapEntry entry => $"{Of(entry.Key)}: {Of(entry.Value)}",
        CoreMapLiteral map => $"Map {{ {List(map.Entries)} }}",
        CoreListLiteral list => $"[{List(list.Elements)}]",
        CoreSome some => $"Some({Of(some.Value)})",
        CoreNone => "None",
        CoreConditional conditional => $"if {Of(conditional.Condition)} then {Of(conditional.Then)} else {Of(conditional.Else)}",
        CoreLambda lambda => $"({string.Join(", ", lambda.Parameters.Select(Of))}) => {Of(lambda.Body)}",
        CoreBlock block => $"{{ {string.Join(" ", block.Statements.Select(Of))}{(block.Result is null ? "" : (block.Statements.IsEmpty ? "" : " ") + Of(block.Result))} }}",
        CorePayload payload => FormattableString.Invariant($"{Of(payload.Value)}.{payload.Case}[{payload.Index}:{payload.Field}]"),
        CoreOptionValue option => $"{Of(option.Option)}.value",
        CoreResultValue result => $"{Of(result.Result)}.ok",
        CoreResultError error => $"{Of(error.Result)}.error",
        CoreRejectionKind kind => $"{Of(kind.Rejection)}.kind",
        CoreNarrowed narrowed => $"({Of(narrowed.Value)} as {Name(narrowed.Type)})",
        CoreDecision decision =>
            $"{decision.Kind.ToString().ToLowerInvariant()} ({List(decision.Scrutinees)}) {{ {string.Join("; ", decision.Branches.Select(Of))} }}",
        CoreScrutinee scrutinee => $"{Of(scrutinee.Local)} = {Of(scrutinee.Value)}",
        CoreBranch branch =>
            $"{Of(branch.Test)}{string.Concat(branch.Bindings.Select(binding => $" let {Of(binding)}"))}"
            + $"{(branch.Guard is null ? "" : $" when {Of(branch.Guard)}")} => {Of(branch.Body)}",
        CoreBinding binding => $"{Of(binding.Local)} = {Of(binding.Value)}",
        CoreUnresolved unresolved => $"?({unresolved.Reason})",
        CoreTrue => "_",
        CoreAll all => string.Join(" && ", all.Tests.Select(Of)),
        CoreCaseTest test => $"{Of(test.Value)} is {Name(test.Owner)}.{test.Case}",
        CoreEnumTest test => $"{Of(test.Value)} is {Name(test.Owner)}.{test.Member}",
        CoreOptionTest test => $"{Of(test.Value)} is {(test.IsSome ? "Some" : "None")}",
        CoreResultTest test => $"{Of(test.Value)} is {(test.IsError ? "error" : "ok")}",
        CoreEqualsTest test => $"{Of(test.Value)} == {Of(test.Expected)}",
        CoreCompareTest test => $"{Of(test.Value)} {Spell(test.Operator)} {Of(test.Operand)}",
        CoreTypeCaseTest test => $"{Of(test.Value)} is {Name(test.CaseType)}",
        CoreLet let => $"let {Of(let.Local)} = {Of(let.Value)};",
        CoreReturn @return => $"return {Of(@return.Value)};",
        CoreReject reject => $"reject {Of(reject.Error)};",
        CoreEmit emit => $"emit {Of(emit.Event)};",
        CoreIf @if => $"if {Of(@if.Condition)} {Of(@if.Then)}{(@if.Else is null ? "" : " else " + Of(@if.Else))}",
        CoreExprStatement statement => $"{Of(statement.Expression)};",
        CoreCheck check => $"check {Of(check.Condition)} else {Of(check.Rejects)}",
        CoreTransitionArm arm =>
            $"{Of(arm.Source)}{string.Concat(arm.Bindings.Select(binding => $" let {Of(binding)}"))}"
            + $"{(arm.Guard is null ? "" : $" when {Of(arm.Guard)}")}"
            + string.Concat(arm.Checks.Select(check => $" {Of(check)}"))
            + $" => {Of(arm.NextState)}",
        _ => $"<{node.GetType().Name}>",
    };

    public static string Of(CoreLocal local) => $"{local.SourceName}#{local.Id}";

    private static string List(IEnumerable<CoreNode> nodes) => string.Join(", ", nodes.Select(Of));

    private static string Recheck(CoreRecheck recheck) =>
        recheck.Failure == CoreCheckFailure.None ? "" : $" recheck {recheck.Failure}";

    private static string Name(BoundType? type) => type?.Name.Format() ?? "?";

    private static string Spell(CoreBinaryOperator op) => op switch
    {
        CoreBinaryOperator.Add => "+",
        CoreBinaryOperator.Subtract => "-",
        CoreBinaryOperator.Multiply => "*",
        CoreBinaryOperator.Divide => "/",
        CoreBinaryOperator.Equal => "==",
        CoreBinaryOperator.NotEqual => "!=",
        CoreBinaryOperator.Less => "<",
        CoreBinaryOperator.LessOrEqual => "<=",
        CoreBinaryOperator.Greater => ">",
        CoreBinaryOperator.GreaterOrEqual => ">=",
        CoreBinaryOperator.And => "&&",
        _ => "||",
    };
}
