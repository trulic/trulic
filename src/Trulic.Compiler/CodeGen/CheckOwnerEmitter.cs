using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal static class CheckOwnerEmitter
{
    internal static string Condition(
        CodeGenSession session,
        CheckClause check,
        int index,
        IReadOnlyList<(string Name, string Type)> parameters) =>
        session.Expressions.EmittingModuleName is null ? session.Expressions.Emit(check.Condition)
            : $"__Check{index}({string.Join(", ", Parameters(session, check, parameters).Select(p => CSharpSpelling.EscapeCSharpIdentifier(p.Name)))})";

    internal static HashSet<string> References(AstNode condition, IEnumerable<string> names)
    {
        var heads = new HashSet<string>(StringComparer.Ordinal);
        FreeIdentifiers.CollectEvaluatedHeads(condition, heads);
        heads.IntersectWith(names);
        return heads;
    }

    private static IEnumerable<(string Name, string Type)> Parameters(
        CodeGenSession session,
        CheckClause check,
        IReadOnlyList<(string Name, string Type)> parameters)
    {
        if (session.KeepAllCheckParameters)
            return parameters;
        var references = References(check.Condition, parameters.Select(p => p.Name.TrimStart('@')));
        return parameters.Where(p => references.Contains(p.Name.TrimStart('@')));
    }

    internal static void Emit(
        CodeGenSession session,
        StringBuilder sb,
        string name,
        IReadOnlyList<(string Name, string Type)> parameters,
        IReadOnlyList<CheckClause> checks)
    {
        if (session.Expressions.EmittingModuleName is not { } module || checks.Count == 0) return;
        if (session.IsProductionEmit)
        {
            for (var i = 0; i < checks.Count; i++)
            {
                var check = checks[i];
                var signature = string.Join(", ", Parameters(session, check, parameters).Select(p => $"{p.Type} {CSharpSpelling.EscapeCSharpIdentifier(p.Name)}"));
                sb.AppendLine($"    private static bool __Check{i}({signature}) => {session.Expressions.Emit(check.Condition)};");
            }
            return;
        }
        var tracking = session.Expressions.BranchTrackingEnabled;
        session.Expressions.SetBranchTrackingEnabled(true);
        session.Branches.BeginFunction();
        try
        {
            var vc = EmittedTypeNames.VerificationContext;
            for (var i = 0; i < checks.Count; i++)
            {
                var check = checks[i];
                var condition = session.Expressions.EmitCheckCondition(check.Condition);
                var signature = string.Join(", ", Parameters(session, check, parameters).Select(p => $"{p.Type} {CSharpSpelling.EscapeCSharpIdentifier(p.Name)}"));
                sb.AppendLine($"    private static bool __Check{i}({signature})");
                sb.AppendLine("    {");
                sb.AppendLine($"        long __call = {vc}.IsActive ? {vc}.EnterCheckCall(\"{CSharpSpelling.EscapeStringLiteral(Analysis.CheckOwners.CheckTarget(module, name))}\", {i}) : -1;");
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
            session.Branches.EndFunction(Analysis.CheckOwners.CheckTarget(module, name));
            session.Expressions.SetBranchTrackingEnabled(tracking);
        }
    }
}
