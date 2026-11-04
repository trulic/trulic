using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal static class CheckOwnerEmitter
{
    internal static string Condition(CheckClause check, int index, IReadOnlyList<(string Name, string Type)> parameters) =>
        ExpressionEmitter.EmittingModuleName is null ? ExpressionEmitter.Emit(check.Condition)
            : $"__Check{index}({string.Join(", ", parameters.Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)))})";

    internal static void Emit(StringBuilder sb, string name, IReadOnlyList<(string Name, string Type)> parameters, IReadOnlyList<CheckClause> checks)
    {
        if (ExpressionEmitter.EmittingModuleName is not { } module || checks.Count == 0) return;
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
                var signature = string.Join(", ", parameters.Select(p => $"{p.Type} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}"));
                sb.AppendLine($"    private static bool __Check{i}({signature})");
                sb.AppendLine("    {");
                sb.AppendLine($"        long __call = {vc}.IsActive ? {vc}.EnterCall(\"{CommonEmitter.EscapeStringLiteral(module + "." + name)}\", 0, new object[0]) : -1;");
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
            BranchTableCollector.EndFunction(module + "." + name);
            ExpressionEmitter.SetBranchTrackingEnabled(tracking);
        }
    }
}
