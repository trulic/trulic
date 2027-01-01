using System.Text;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    private string FoldValue(CoreDecision decision)
    {
        var staged = StageCoreDecision(decision);
        var subject = staged.Subjects.Single();
        var children = NextMatchTemp("children");
        var results = NextMatchTemp("results");
        var code = new StringBuilder();
        code.AppendLine($"{EmittedTypeNames.TrulicTree}.Fold<{subject.Type}, {Spelled(decision.Type!)}>({subject.Value}, ({subject.Name}, {children}) =>");
        code.AppendLine("{");
        foreach (var branch in staged.Live)
        {
            var tests = new BranchTests(this, staged.Scope, NarrowedReads(branch));
            var parts = new List<string>();
            tests.Add(branch.Test, parts);
            if (parts.Count > 0) code.AppendLine($"    if ({string.Join(" && ", parts)})");
            code.AppendLine("    {");
            var bindings = new StringBuilder();
            foreach (var binding in branch.Bindings)
            {
                var field = tests.Read(binding.Value).Code;
                var read = field;
                switch (binding.Child)
                {
                    case StructuralFold.Route.Direct:
                        code.AppendLine($"        {children}.Add({field});");
                        read = $"{results}.Dequeue()";
                        break;
                    case StructuralFold.Route.Option:
                        code.AppendLine($"        if ({field}.IsSome) {children}.Add({field}.Value);");
                        read = $"{field}.Map({NextMatchTemp("item")} => {results}.Dequeue())";
                        break;
                    case StructuralFold.Route.List:
                        code.AppendLine($"        {children}.AddRange({field});");
                        read = $"{EmittedTypeNames.TrulicList}.From(global::System.Linq.Enumerable.Select({field}, {NextMatchTemp("item")} => {results}.Dequeue()))";
                        break;
                }
                var target = binding.Local.SourceName == "_" ? "_" : "var " + NameOfLocal(binding.Local);
                bindings.AppendLine($"            {target} = {read};");
            }
            code.AppendLine($"        return {results} =>");
            code.AppendLine("        {");
            code.Append(bindings);
            var body = RecordedOutcomeTaken(staged.BranchId, branch.SourceIndex, BranchAt(branch.Body, decision.Type));
            code.AppendLine($"            return {body};");
            code.AppendLine("        };");
            code.AppendLine("    }");
        }
        if (staged.Live.All(branch => branch.Test is not CoreTrue)) code.AppendLine($"    {NonExhaustive};");
        code.Append("})");
        return code.ToString();
    }
}
