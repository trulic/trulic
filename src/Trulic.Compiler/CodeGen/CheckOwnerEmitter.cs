using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.CodeGen;

internal static class CheckOwnerEmitter
{
    [ThreadStatic]
    internal static bool KeepAllCheckParameters;

    internal static string Condition(CheckClause check, int index, IReadOnlyList<(string Name, string Type)> parameters) =>
        ExpressionEmitter.EmittingModuleName is null ? ExpressionEmitter.Emit(check.Condition)
            : $"__Check{index}({string.Join(", ", Parameters(check, parameters).Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)))})";

    internal static HashSet<string> References(AstNode condition, IEnumerable<string> names)
    {
        var heads = new HashSet<string>(StringComparer.Ordinal);
        FreeIdentifiers.CollectEvaluatedHeads(condition, heads);
        heads.IntersectWith(names);
        return heads;
    }

    private static IEnumerable<(string Name, string Type)> Parameters(CheckClause check, IReadOnlyList<(string Name, string Type)> parameters)
    {
        if (KeepAllCheckParameters)
            return parameters;
        var references = References(check.Condition, parameters.Select(p => p.Name.TrimStart('@')));
        return parameters.Where(p => references.Contains(p.Name.TrimStart('@')));
    }

    internal static void Emit(StringBuilder sb, string name, IReadOnlyList<(string Name, string Type)> parameters, IReadOnlyList<CheckClause> checks)
    {
        if (ExpressionEmitter.EmittingModuleName is not { } module || checks.Count == 0) return;
        if (ExpressionEmitter.IsProductionEmit)
        {
            for (var i = 0; i < checks.Count; i++)
            {
                var check = checks[i];
                var signature = string.Join(", ", Parameters(check, parameters).Select(p => $"{p.Type} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}"));
                sb.AppendLine($"    private static bool __Check{i}({signature}) => {ExpressionEmitter.Emit(check.Condition)};");
            }
            return;
        }
        var tracking = ExpressionEmitter.BranchTrackingEnabled;
        ExpressionEmitter.SetBranchTrackingEnabled(true);
        BranchTableCollector.BeginFunction();
        try
        {
            var vc = EmittedTypeNames.VerificationContext;
            for (var i = 0; i < checks.Count; i++)
            {
                var check = checks[i];
                var condition = ExpressionEmitter.EmitCheckCondition(check.Condition);
                var signature = string.Join(", ", Parameters(check, parameters).Select(p => $"{p.Type} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}"));
                sb.AppendLine($"    private static bool __Check{i}({signature})");
                sb.AppendLine("    {");
                sb.AppendLine($"        long __call = {vc}.IsActive ? {vc}.EnterCheckCall(\"{CommonEmitter.EscapeStringLiteral(Analysis.CheckOwners.CheckTarget(module, name))}\", {i}) : -1;");
                sb.AppendLine("        try");
                sb.AppendLine("        {");
                sb.AppendLine($"            return {vc}.Exited<bool>(__call, 0, {check.Condition.End?.Line ?? check.Condition.Location.Line}, {condition});");
                sb.AppendLine("        }");
                sb.AppendLine($"        catch (global::System.Exception __thrown) when ({vc}.Threw(__call, 0, {check.Condition.Location.Line}, __thrown))");
                sb.AppendLine("        { throw; }");
                sb.AppendLine("    }");
            }
        }
        finally
        {
            BranchTableCollector.EndFunction(Analysis.CheckOwners.CheckTarget(module, name));
            ExpressionEmitter.SetBranchTrackingEnabled(tracking);
        }
    }
}
