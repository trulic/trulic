using Trulic.Compiler.Hir;

namespace Trulic.Cli.Inspection;

internal sealed class RuleIndex
{
    private readonly Dictionary<Target, HashSet<Target>> _callers = [];
    private readonly Dictionary<Target, string> _owners = [];

    public Target[] Callers(Target target) => [.. (_callers.GetValueOrDefault(target) ?? [])
        .OrderBy(t => t.Selector, StringComparer.Ordinal)];

    public string? EvidenceTarget(Target target) => _owners.GetValueOrDefault(target);

    private void Add(Target caller, Target called)
    {
        if (!_callers.TryGetValue(called, out var set)) _callers.Add(called, set = []);
        set.Add(caller);
    }

    public void Read(BoundModule module)
    {
        void Calls(Target caller, IEnumerable<BoundNode> bodies)
        {
            foreach (var call in bodies.SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundCall>())
            {
                var target = call.Target ?? BoundModule.SymbolOf(HirBinder.Unwrap(call.Callee));
                if (target is BoundDeclarationSymbol symbol && module.Analysis.FunctionIn(symbol.Module, symbol.Name) is not null)
                    Add(caller, new(symbol.Module, "function", null, symbol.Name));
                if (target is not BoundTransitionSymbol { Owner: { } state, Index: { } index } ||
                    module.Analysis.ResolvedDeclarationOf(state) is not { Declaration.Name: { } owner } declared) continue;
                var scope = module.Declaring(declared.Module);
                var block = scope.Declaration<BoundRecordDecl>(owner)?.Transitions ?? scope.Declaration<BoundUnionDecl>(owner)?.Transitions;
                if (block is null) continue;
                var key = block.Decorating ? block.CommandKey(block.Lent[index]) : block.CommandKey(block.Entries[index]);
                Add(caller, new(scope.Name, "transition", owner, key));
            }
        }

        foreach (var owner in BoundTransitionOwner.Of(module))
        {
            var key = owner.Lent is { } lent ? owner.Block.CommandKey(lent) :
                owner.Command is { } entry ? owner.Block.CommandKey(entry) : null;
            if (key is not null)
                _owners[new(module.Name, "transition", owner.Host[(module.Name.Length + 1)..], key)] = owner.Target;
        }

        foreach (var declaration in module.Declarations)
        {
            Target Named(string kind) => new(module.Name, kind, null, declaration.Name);
            var name = $"{module.Name}.{declaration.Name}";
            switch (declaration)
            {
                case BoundFunctionDecl function:
                    _owners[Named("function")] = name;
                    Calls(Named("function"), function.Checks);
                    if (function.Body is not null) Calls(Named("function"), [function.Body]);
                    break;
                case BoundConstDecl constant:
                    Calls(Named("const"), [constant.Value]);
                    break;
                case BoundTypeAliasDecl alias:
                    _owners[Named("alias")] = "check:" + name;
                    Calls(Named("alias"), alias.Checks);
                    break;
                case BoundRecordDecl record:
                    var type = Named(record is BoundShapeDecl ? "shape" : "entity");
                    _owners[type] = "check:" + name;
                    Calls(type, record.Checks);
                    if (record.Transitions is { } block) Transitions(block, record);
                    break;
                case BoundUnionDecl { Transitions: { } transitions }:
                    Transitions(transitions, null);
                    break;
            }

            void Transitions(BoundTransitions block, BoundRecordDecl? record)
            {
                Target Command(string key) => new(module.Name, "transition", declaration.Name, key);
                var host = Named(record is null ? "union" : record is BoundShapeDecl ? "shape" : "entity");
                Calls(host, block.Handles);
                if (block.InitRecord is { } initial) Calls(host, initial);
                if (!block.Decorating)
                {
                    foreach (var entry in block.Entries) Calls(Command(block.CommandKey(entry)), [entry]);
                    return;
                }
                if (record is null ||
                    record.Fields.FirstOrDefault(field => field.Name == block.TargetField)?.Type.Type is not { } state ||
                    module.Analysis.ResolvedDeclarationOf(state) is not { Declaration.Name: { } decorated } union ||
                    module.GovernedUnion(record)?.Transitions is not { } original) return;
                foreach (var lent in block.Lent)
                {
                    var caller = Command(block.CommandKey(lent));
                    if (lent.Clauses is { } clauses) Calls(caller, [clauses]);
                    var entry = original.Entries[lent.LentFrom];
                    Add(caller, new(union.Module.Name, "transition", decorated, original.CommandKey(entry)));
                }
            }
        }
    }
}
