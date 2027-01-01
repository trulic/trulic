using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.CoreIr.Evaluation;

internal sealed partial class CoreInterpreter
{
    private object? FoldValue(CoreDecision decision, Frame frame)
    {
        var meta = MetaOf(decision);
        var subject = decision.Scrutinees.Single();
        var root = Eval(subject.Value, frame) ?? throw Refuse(subject, "a missing fold input");
        return TrulicTree.Fold<object, object?>(root, Visit);

        Func<Queue<object?>, object?> Visit(object node, List<object> children)
        {
            _budget.Step();
            var staged = new Staged(meta.Site, meta.Live, subject.Local, new Held(node, subject.Local.Type), false);
            var tests = new BranchTests(this, staged, frame);
            var branch = meta.Live.FirstOrDefault(b => tests.Holds(b.Test)) ?? throw NonExhaustive();
            foreach (var binding in branch.Bindings)
            {
                if (binding.Child is null) continue;
                var field = tests.Read(binding.Value).Value;
                switch (binding.Child)
                {
                    case StructuralFold.Route.Direct:
                        children.Add(field!);
                        break;
                    case StructuralFold.Route.List:
                        children.AddRange(AsList(field, binding)!);
                        break;
                    case StructuralFold.Route.Option:
                        if (AsOption(field, binding) is { IsSome: true } some) children.Add(some.Value!);
                        break;
                }
            }

            return results =>
            {
                foreach (var binding in branch.Bindings)
                {
                    var field = tests.Read(binding.Value).Value;
                    object? value = binding.Child switch
                    {
                        StructuralFold.Route.Direct => results.Dequeue(),
                        StructuralFold.Route.List => TrulicList.From(AsList(field, binding).Select(_ => results.Dequeue())),
                        StructuralFold.Route.Option => AsOption(field, binding).Map(_ => results.Dequeue()),
                        _ => field,
                    };
                    if (binding.Local.SourceName != "_") frame.Bind(binding.Local, value);
                }
                RecordBranch(meta.Site, branch.SourceIndex);
                return BranchAt(branch.Body, decision.Type, frame);
            };
        }
    }
}
