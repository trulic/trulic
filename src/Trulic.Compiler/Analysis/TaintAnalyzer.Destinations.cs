using System.Collections.Immutable;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static partial class TaintAnalyzer
{
    private static string TagName(string key) => key.Substring(key.LastIndexOf('.') + 1);

    private sealed record Destination(string Tag, string Path);

    private sealed class Destinations
    {
        private readonly Dictionary<string, HashSet<string>> _blocked = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Module, string Function, int Parameter), HashSet<(Destination Target, string Dependency)>> _writes = [];
        private readonly Dictionary<(string Module, string Function), bool> _complete = [];
        public bool Summarizing { get; private set; }

        public static Destinations? Bind(BoundModule hir, TaintContext root, List<Diagnostic> diagnostics)
        {
            if (hir.Imports.IsEmpty)
            {
                var restricted = false;
                foreach (var declaration in hir.Declarations)
                    if (declaration is BoundTagDecl { Blocks.IsEmpty: false }) { restricted = true; break; }
                if (!restricted) return null;
            }
            var modules = hir.WithImports();
            var policy = new Destinations();
            foreach (var module in modules)
                foreach (var source in module.DeclarationsOf<BoundTagDecl>())
                {
                    if (source.Blocks.IsEmpty) continue;
                    var blocked = policy._blocked[module.Name + "." + source.Name] = [];
                    foreach (var token in new TagDeclarationSyntax(source.Syntax).Destinations)
                    {
                        if (module.ResolveTag(token.Value) is not { } target)
                        {
                            if (module == hir)
                                diagnostics.Add(new Diagnostic(DiagnosticCodes.UnknownTagReference,
                                    $"Unknown destination tag '@{token.Value}'. Declare or import a tag. A capability cannot be a destination.",
                                    DiagnosticSeverity.Error, token.Location));
                        }
                        else if (!blocked.Add(target.Module.Name + "." + target.Declaration.Name) && module == hir)
                            diagnostics.Add(new Diagnostic(DiagnosticCodes.DuplicateDeclaration,
                                $"Destination tag '@{token.Value}' occurs twice in `blocks`.", DiagnosticSeverity.Error, token.Location));
                    }
                }
            if (policy._blocked.Count == 0) return null;

            // A helper can write an argument without returning it. Summarize each callee before its callers.
            foreach (var module in modules)
                root.ContextForModule(module.Name).Policy = policy;
            policy.Summarizing = true;
            foreach (var module in modules)
                foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
                    policy.Summarize(function, root.ContextForModule(module.Name));
            policy.Summarizing = false;
            return policy;
        }

        private bool Summarize(BoundFunctionDecl function, TaintContext context)
        {
            var key = (context.ModuleName, function.Name);
            // TRULIC2038 rejects cycles. Do not expand an incomplete summary back into itself.
            if (_complete.TryGetValue(key, out var ready)) return ready;
            _complete[key] = false;
            AnalyzeFunction(function, context, []);
            _complete[key] = true;
            return true;
        }

        public bool Check(string input, Destination target, SourceLocation at, BoundFunctionDecl? caller,
            TaintContext ctx, List<Diagnostic> diagnostics)
        {
            var unknown = input.StartsWith(Unknown, StringComparison.Ordinal);
            var source = KnownSource(input);
            if (TryParseParamMarker(source, out var slot, out _))
            {
                if (Summarizing && caller is not null)
                {
                    var key = (ctx.ModuleName, caller.Name, slot);
                    if (!_writes.TryGetValue(key, out var writes))
                        _writes[key] = writes = [];
                    writes.Add((target, input));
                }
                return true;
            }
            if (!_blocked.TryGetValue(source, out var destinations) || !destinations.Contains(target.Tag))
                return false;
            if (!Summarizing)
            {
                var message = unknown
                    ? $"Cannot check flow from '@{TagName(source)}' to '@{TagName(target.Tag)}' on '{target.Path}'."
                    : $"Tag '@{TagName(source)}' blocks flow to '@{TagName(target.Tag)}' on '{target.Path}'.";
                var diagnostic = new Diagnostic(unknown ? DiagnosticCodes.UncheckedTagFlow : DiagnosticCodes.ProhibitedTagFlow,
                    message, DiagnosticSeverity.Error, at);
                if (!diagnostics.Contains(diagnostic)) diagnostics.Add(diagnostic);
            }
            return true;
        }

        public void Call(BoundCall call, BoundFunctionDecl? caller, TaintContext ctx, LocalScope locals, List<Diagnostic> diagnostics)
        {
            if (AppliedCallee(call, ctx) is not { } applied) return;
            var (callee, home, arguments) = applied;
            if (Summarizing && !Summarize(callee, home)) return;
            for (var i = 0; i < Math.Min(arguments.Length, callee.Parameters.Length); i++)
            {
                var parameter = callee.Parameters[i];
                var transfers = _writes.TryGetValue((home.ModuleName, callee.Name, i), out var writes);
                if (!transfers && parameter.Tags.IsEmpty) continue;
                var argument = arguments[i];
                var inputs = InferExpressionTags(argument, caller, ctx, locals);
                foreach (var tag in parameter.Tags)
                    foreach (var input in inputs)
                        Check(input, new Destination(home.Key(tag), callee.Name + "." + parameter.Name),
                            argument.Location, caller, ctx, diagnostics);
                if (!transfers) continue;
                foreach (var (target, dependency) in writes!)
                    foreach (var input in ExpandSummaryAtCallSite([dependency], arguments, caller, ctx, locals))
                        if (!parameter.Tags.Any(tag => home.Key(tag) == input))
                            Check(input, target, argument.Location, caller, ctx, diagnostics);
            }
        }

        public readonly record struct Write(string Path, BoundExpr Value, ImmutableArray<Destination> Targets);

        public static IEnumerable<Write> Writes(BoundType? owner, BoundExpr assignment, TaintContext context)
        {
            if (AssignedField(assignment) is not { } target) yield break;
            var steps = assignment switch
            {
                BoundFieldInit field => field.Path.Select(name => (Field: name, Index: (BoundExpr?)null)),
                BoundIndexedFieldUpdate update => update.Segments.Select(s => (s.Field, s.Index)),
                _ => [],
            };
            var path = new List<string>();
            var targets = new List<Destination>();
            foreach (var (name, index) in steps)
            {
                path.Add(name);
                if (owner is null) continue;
                if (owner.Identity is BoundTypeIdentity.Case variant && context.Analysis.UnionOfCase(owner) is { } union)
                {
                    if (context.VariantDomainOf(union)?.PayloadOf(variant.CaseName)?.FirstOrDefault(f => f.Name == name) is { } payload)
                        foreach (var tag in payload.Tags)
                            targets.Add(new Destination(context.Key(tag), variant.UnionName + "." + variant.CaseName + "." + name));
                }
                else if (context.Analysis.ResolvedDeclarationOf(context.Analysis.ResolveBaseType(owner)?.Base ?? owner) is { } declared)
                {
                    var home = context.ContextForModule(declared.Module.Name);
                    if (home.Record(declared.Name)?.Fields.FirstOrDefault(field => field.Name == name) is { } field)
                        foreach (var tag in field.Tags)
                            targets.Add(new Destination(home.Key(tag), declared.Name + "." + name));
                }
                owner = context.Analysis.MemberTypeOf(owner, name);
                if (index is null) continue;
                if (IsMap(owner, context))
                {
                    path.Add(Entry);
                    yield return new Write(string.Join("|", path) + "|Key", index, [.. targets]);
                    path.Add("Value");
                }
                else path.Add(Element);
                owner = owner is null ? null : LandingSites.ElementOf(owner, context.Analysis);
            }
            yield return new Write(string.Join("|", path), target.Value, [.. targets]);
        }
    }

    private const string FoldNode = "<node>";
    private const string PayloadCase = "<case>";
    private const string Cardinality = "<count>";
    private const string MappedCount = "<mapped-count>";
    private const string SetMembership = "<membership>";
    private const string EqualityField = "<key>/";
    private const string Element = "[]";
    private const string Entry = "{}";

    // A map callback receives an entry. A lookup returns only the value of that entry.
    private static string CallbackElement(BoundExpr receiver, BoundFunctionDecl? caller, TaintContext context, LocalScope scope) =>
        IsMap(ResolveSubjectType(receiver, caller, context, scope), context) ? Entry : Element;

    private static bool IsMap(BoundType? type, TaintContext context) =>
        type is not null && context.Analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Map" };

    private const string Unknown = "\u0001unknown:";
    private static string KnownSource(string input) => input.StartsWith(Unknown, StringComparison.Ordinal) ? input.Substring(Unknown.Length) : input;
    private static string Uncertain(string input) => input.StartsWith(Unknown, StringComparison.Ordinal) ? input : Unknown + input;

    private static string Qualify(BoundType? type, string path, TaintContext context)
    {
        if (type is null || context.Analysis.ResolvedDeclarationOf(type) is not { Declaration: TraitDeclarationSyntax } trait)
            return path;
        var slash = path.IndexOf('/');
        var end = path.IndexOf('|');
        if (slash >= 0 && (end < 0 || slash < end)) return path;
        return trait.Module.Name + "." + trait.Name + "/" + path;
    }

    // A parameter dependency keeps the path selected by the helper. A trait step also names
    // the trait so the caller can replace it with the path in the concrete implementation.
    private static HashSet<string> Project(BoundExpr value, string path, BoundFunctionDecl? caller, TaintContext context, LocalScope scope) =>
        scope.Projected(HirBinder.UnwrapConversions(value), path, caller, context);

    private static HashSet<string> CollectionCountTags(BoundCall transform, BoundMemberAccess receiver, string count,
        BoundFunctionDecl? caller, TaintContext context, LocalScope scope)
    {
        var selected = receiver.Member == "split" ? InferExpressionTags(receiver.Object, caller, context, scope)
            : Project(receiver.Object, count, caller, context, scope);
        if (transform.Arguments.Length == 0) return selected;
        var argument = transform.Arguments[0];
        switch (receiver.Member)
        {
            case "concat":
                selected.UnionWith(Project(argument, count, caller, context, scope));
                break;
            case "take" or "drop" or "split":
                selected.UnionWith(InferExpressionTags(argument, caller, context, scope));
                break;
            case "filter" or "groupBy" when HirBinder.Unwrap(argument) is BoundLambda selector:
                selected.UnionWith(LambdaResult(selector, caller, context, CallbackScope(transform, selector, caller, context, scope)));
                break;
            case "remove" or "set" when IsMap(receiver.Object.Type, context):
                selected.UnionWith(Project(receiver.Object, Entry + "|Key", caller, context, scope));
                selected.UnionWith(InferExpressionTags(argument, caller, context, scope));
                break;
        }
        return selected;
    }

    private static HashSet<string> ProjectCore(BoundExpr source, string path, BoundFunctionDecl? caller, TaintContext context, LocalScope scope)
    {
        BoundType? owner;
        if (source is BoundPresentRead present)
        {
            owner = present.OptionType;
            source = present.Operand;
            path = Element + "|" + Qualify(present.Type, path, context);
        }
        else
        {
            owner = ResolveSubjectType(source, caller, context, scope);
            if ((path == "Value" || path.StartsWith("Value|", StringComparison.Ordinal))
                && OptionOrdering.IsOption(owner, context.Analysis))
                path = Element + path.Substring("Value".Length);
        }
        var declared = owner is null ? null : context.Analysis.ResolvedDeclarationOf(owner);
        var step = path.IndexOf('|');
        var name = step < 0 ? path : path.Substring(0, step);
        var tail = step < 0 ? null : path.Substring(step + 1);
        if (name.StartsWith(EqualityField, StringComparison.Ordinal)) name = name.Substring(EqualityField.Length);
        string? payloadCase = null;
        var separator = name.IndexOf('/');
        if (separator >= 0)
        {
            var trait = name.Substring(0, separator);
            name = name.Substring(separator + 1);
            if (trait.StartsWith(PayloadCase, StringComparison.Ordinal))
            {
                payloadCase = trait.Substring(PayloadCase.Length);
                if (owner?.Identity is BoundTypeIdentity.Case actual && actual.CaseName != payloadCase) return [];
            }
            else if (declared is { } concrete && context.ContextForModule(concrete.Module.Name) is { } home
                && home.Record(concrete.Name) is { } implementation)
            {
                var mapped = home.SourceOf(implementation, trait, name);
                if (mapped.IsEmpty) return [.. InferExpressionTags(source, caller, context, scope).Select(Uncertain)];
                return Project(source, string.Join("|", mapped) + (tail is null ? "" : "|" + tail), caller, context, scope);
            }
        }
        var entryField = name is "Key" or "Value" && owner is not null
            && context.Analysis.ResolveBaseType(owner)?.Base is { } pair && MapEntry.Is(pair);
        if (!entryField && IntrinsicMemberCalls.IsReserved(name) && owner is not null && !context.Analysis.DeclaresMember(owner, name))
        {
            if (name == "Length" && context.Analysis.ResolveBaseType(owner)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Set" })
                return Project(source, Cardinality, caller, context, scope);
            if (name is "Keys" or "Values" && CallbackElement(source, caller, context, scope) == Entry)
            {
                var memberPath = name == "Keys" ? "Key" : "Value";
                var list = Project(source, Entry + "|" + memberPath, caller, context, scope);
                list.UnionWith(Project(source, Cardinality, caller, context, scope));
                return list;
            }
            return InferExpressionTags(source, caller, context, scope);
        }

        var count = name is Cardinality or MappedCount;
        if (count && source is BoundSet { Elements.Length: < 2 }) return [];
        var selected = PathTags(owner, path, context, out var countedSet);
        var selection = Qualify(owner, path, context);
        if (source is BoundReference binding && scope.Selector(binding.Name) is { } select)
        {
            selected.UnionWith(select(selection));
            return selected;
        }
        if (source is BoundReference read && scope.FieldTags(read.Name, name) is { } local)
        {
            selected.UnionWith(local);
            return selected;
        }
        var foldCase = name.StartsWith(FoldNode, StringComparison.Ordinal) ? name.Substring(FoldNode.Length) : null;
        var projectsField = declared is not null || entryField || count || name is Element or Entry or SetMembership || foldCase is not null;
        if (source is BoundMemberAccess member && projectsField)
        {
            if (count && IntrinsicMemberCalls.IsReserved(member.Member)
                && member.Object.Type is { } container && !context.Analysis.DeclaresMember(container, member.Member))
            {
                selected.UnionWith(Project(member.Object, name, caller, context, scope));
                if (member.Member == "Flatten")
                    selected.UnionWith(Project(member.Object, Element + "|" + name, caller, context, scope));
                else if (member.Member == "Distinct")
                    selected.UnionWith(InferExpressionTags(member.Object, caller, context, scope));
                return selected;
            }
            if (name == Element && member.Member is "Keys" or "Values" or "Entries" && CallbackElement(member.Object, caller, context, scope) == Entry)
            {
                var mapped = member.Member switch
                {
                    "Keys" => Entry + "|Key",
                    "Values" => Entry + "|Value",
                    _ => Entry,
                };
                return Project(member.Object, mapped + (tail is null ? "" : "|" + tail), caller, context, scope);
            }
            var prefix = member.Member + "|";
            if (name == Element && ResolveSubjectType(member.Object, caller, context, scope) is { } receiver
                && !context.Analysis.DeclaresMember(receiver, member.Member))
                prefix = member.Member switch
                {
                    "FirstOrNone" or "LastOrNone" or "Reverse" or "Distinct" or "Values" => "",
                    "Flatten" => Element + "|",
                    _ => prefix,
                };
            selected.UnionWith(Project(member.Object, prefix + selection, caller, context, scope));
            return selected;
        }
        if (source is BoundCall call && AppliedCallee(call, context) is { } applied)
        {
            if (countedSet is not null && applied.Callee.Body is null)
                selected.UnionWith(context.Contents(countedSet));
            var dependencies = InferCalleeOutputSummary(applied.Callee, applied.Context, selection);
            selected.UnionWith(ExpandSummaryAtCallSite(dependencies, applied.Arguments, caller, context, scope));
            return selected;
        }
        if (entryField && source is BoundCall { Target: BoundDeclarationSymbol target, Arguments: [var argument] }
            && context.Analysis.TypeDeclarationIn(target.Module, target.Name) is { Kind: TypeDeclarationKind.Alias })
        {
            selected.UnionWith(Project(argument, selection, caller, context, scope));
            return selected;
        }
        if (source is BoundCall aggregate && Operation(aggregate) is
            { CallbackKind: CollectionCallbackKind.Fold or CollectionCallbackKind.Reduce, CallbackArgumentIndex: var index } contract
            && index >= 0 && index < aggregate.Arguments.Length
            && HirBinder.Unwrap(aggregate.Arguments[index]) is BoundLambda combine
            && HirBinder.Unwrap(aggregate.Callee) is BoundMemberAccess reduction)
        {
            selected.UnionWith(Project(reduction.Object, Cardinality, caller, context, scope));
            if (contract.SeedArgumentIndex >= 0 && contract.SeedArgumentIndex < aggregate.Arguments.Length)
                selected.UnionWith(Project(aggregate.Arguments[contract.SeedArgumentIndex], selection, caller, context, scope));
            else
                selected.UnionWith(Project(reduction.Object, CallbackElement(reduction.Object, caller, context, scope)
                    + "|" + selection, caller, context, scope));
            var callbackScope = CallbackScope(aggregate, combine, caller, context, scope);
            selected.UnionWith(LambdaResult(combine, caller, context, callbackScope, selection));
            return selected;
        }
        if ((count || name == SetMembership) && owner is not null
            && context.Analysis.ResolveBaseType(owner)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Set" })
        {
            // Resolve local and helper results before assuming that set equality can affect the count.
            if (countedSet is not null && source is BoundSet or BoundCall)
                selected.UnionWith(context.Contents(countedSet));
            if (source is BoundSet literal)
            {
                foreach (var item in literal.Elements)
                    selected.UnionWith(Project(item, SetMembership, caller, context, scope));
                return selected;
            }
            if (source is BoundCall { Arguments: [var operand] } change
                && HirBinder.Unwrap(change.Callee) is BoundMemberAccess { Member: "add" or "remove" or "union" or "intersect" or "except" } set)
            {
                selected.UnionWith(Project(set.Object, SetMembership, caller, context, scope));
                selected.UnionWith(Project(operand, SetMembership, caller, context, scope));
                return selected;
            }
        }
        if (count)
        {
            if (source is BoundMap { Entries.Length: > 1 })
                return Project(source, Entry + "|Key", caller, context, scope);
            if (source is BoundList or BoundMap) return selected;
            if (source is BoundCall transform && HirBinder.Unwrap(transform.Callee) is BoundMemberAccess receiver
                && (receiver.Member == "remove" || Operation(transform)?.ResultKind is CollectionResultKind.LambdaList
                    or CollectionResultKind.Walk or CollectionResultKind.Receiver or CollectionResultKind.Groups or CollectionResultKind.StringList))
                return CollectionCountTags(transform, receiver, name, caller, context, scope);
        }
        if (name is Element or Entry)
        {
            if (source is BoundSome some) return AssignedTags(some.Value);
            if (source is BoundSet set)
                return [.. set.Elements.SelectMany(AssignedTags)];
            if (source is BoundList list)
                return [.. list.Elements.SelectMany(AssignedTags)];
            if (source is BoundMap map)
            {
                if (name == Element) return [.. map.Entries.SelectMany(entry => AssignedTags(entry.Value))];
                foreach (var entry in map.Entries)
                    AddEntry(entry.Key, entry.Value);
                return selected;
            }
            if (source is BoundCall operation && HirBinder.Unwrap(operation.Callee) is BoundMemberAccess access)
            {
                var behavior = Operation(operation);
                if (behavior is { ResultKind: CollectionResultKind.LambdaList or CollectionResultKind.Zipped or CollectionResultKind.Groups,
                        CallbackArgumentIndex: var position }
                    && position >= 0 && position < operation.Arguments.Length && HirBinder.Unwrap(operation.Arguments[position]) is BoundLambda callback)
                {
                    if (behavior.ResultKind == CollectionResultKind.Groups)
                    {
                        if (name == Entry && tail is null)
                            return InferExpressionTags(operation, caller, context, scope);
                        if (name == Element || tail == "Value" || tail?.StartsWith("Value|", StringComparison.Ordinal) == true)
                        {
                            var group = name == Element ? tail : AfterStep(tail);
                            if (group is null or Cardinality or MappedCount)
                                selected.UnionWith(Project(operation, Cardinality, caller, context, scope));
                            if (group is not (Cardinality or MappedCount))
                                selected.UnionWith(Project(access.Object, group ?? Element, caller, context, scope));
                            return selected;
                        }
                        tail = AfterStep(tail);
                    }
                    else if (behavior.ResultKind == CollectionResultKind.Zipped)
                    {
                        if (tail is Cardinality or MappedCount && operation.Arguments.Length == 2)
                            return [.. Project(access.Object, Cardinality, caller, context, scope),
                                .. Project(operation.Arguments[0], Cardinality, caller, context, scope)];
                        tail = AfterStep(tail);
                    }
                    return LambdaResult(callback, caller, context, CallbackScope(operation, callback, caller, context, scope), tail);
                }
                if (behavior?.ResultKind == CollectionResultKind.Receiver && access.Member is "add" or "set"
                    && operation.Arguments.Length > 0)
                {
                    selected.UnionWith(Project(access.Object, selection, caller, context, scope));
                    if (access.Member == "set" && operation.Arguments.Length == 2 && !IsMap(access.Object.Type, context))
                        selected.UnionWith(InferExpressionTags(operation.Arguments[0], caller, context, scope));
                    if (name == Entry && operation.Arguments.Length == 2)
                        AddEntry(operation.Arguments[0], operation.Arguments[1]);
                    else selected.UnionWith(AssignedTags(operation.Arguments[^1]));
                    return selected;
                }
                if (access.Member is "concat" or "union" or "intersect" && operation.Arguments.Length == 1)
                {
                    selected.UnionWith(Project(access.Object, selection, caller, context, scope));
                    selected.UnionWith(Project(operation.Arguments[0], selection, caller, context, scope));
                    return selected;
                }
                if (access.Member is "remove" or "except")
                    return Project(access.Object, selection, caller, context, scope);
                if (behavior?.ResultKind == CollectionResultKind.StringList)
                    return InferExpressionTags(access.Object, caller, context, scope);
                if (access.Member == "get")
                {
                    var lookup = CallbackElement(access.Object, caller, context, scope) == Entry ? Entry + "|Value" : Element;
                    return Project(access.Object, lookup + (tail is null ? "" : "|" + tail), caller, context, scope);
                }
                if (behavior?.ResultKind is CollectionResultKind.Walk or CollectionResultKind.ElementOption)
                    return Project(access.Object, CallbackElement(access.Object, caller, context, scope)
                        + (tail is null ? "" : "|" + tail), caller, context, scope);
            }
        }
        if (source is BoundConditional conditional)
        {
            selected.UnionWith(Project(conditional.Then, selection, caller, context, scope));
            selected.UnionWith(Project(conditional.Else, selection, caller, context, scope));
            return selected;
        }
        if (source is BoundMatch match)
        {
            var subject = InferMatchSubject(match, caller, context, scope);
            foreach (var arm in match.Arms)
            {
                var body = HirBinder.Unwrap(arm.Body);
                if (body is BoundBlock { Form: BoundBlockForm.Block }) continue;
                var result = body is BoundBlock { Result: { } inner } ? inner : body;
                selected.UnionWith(Project(result, selection, caller, context, ArmScope(subject, arm, context, scope)));
            }
            return selected;
        }
        if (source is BoundTable table)
        {
            var columns = InferTableColumns(table, caller, context, scope);
            foreach (var row in table.Rows)
                selected.UnionWith(Project(row.Result, selection, caller, context, RowScope(columns, row, context, scope)));
            return selected;
        }
        if (source is BoundRecord record)
        {
            foreach (var part in record.Fields)
                ReadField(part.Path[0], part.Value, foldCase is null && payloadCase is null ? "" : record.Written.CaseName);
            return selected;
        }
        if (source is BoundCall { Target: BoundVariantSymbol variant } construct
            && context.VariantDomainOf(variant.Owner)?.PayloadOf(variant.Name) is { } fields)
        {
            for (var i = 0; i < Math.Min(fields.Count, construct.Arguments.Length); i++)
                ReadField(fields[i].Name, construct.Arguments[i], variant.Name);
            return selected;
        }
        if (source is BoundWith update)
        {
            if (foldCase is not null && tail is not null && owner is not null && context.Analysis.DeclarationOf(owner) is { } shape)
            {
                foreach (var field in shape.FieldNames)
                {
                    if (context.Analysis.MemberTypeOf(owner, field) is { } slot && StructuralFold.RouteOf(slot, owner) is { } route)
                        selected.UnionWith(Project(source, field + "|" + (route == StructuralFold.Route.Direct ? "" : Element + "|") + path,
                            caller, context, scope));
                    else if (tail == field || tail.StartsWith(field + "|", StringComparison.Ordinal))
                        selected.UnionWith(Project(source, tail, caller, context, scope));
                }
                return selected;
            }
            var replaced = false;
            var writeTarget = (payloadCase is null ? path : path.Substring(separator + 1)).Replace(EqualityField, "");
            foreach (var part in update.Updates)
                foreach (var write in Destinations.Writes(owner, part, context))
                {
                    var readPath = AtWrite(owner, writeTarget, write.Path, context);
                    // Project each field of an updated set element so a write replaces only its own dependency.
                    if (readPath.EndsWith(SetMembership, StringComparison.Ordinal))
                    {
                        var prefix = readPath.Substring(0, readPath.Length - SetMembership.Length);
                        if (write.Path.StartsWith(prefix, StringComparison.Ordinal))
                        {
                            var type = owner;
                            foreach (var stepName in prefix.Split(['|'], StringSplitOptions.RemoveEmptyEntries))
                                if (type is not null) type = StepType(type, stepName, context);
                            if (type is not null && context.Analysis.DeclarationOf(type) is { IsRecord: true } element)
                            {
                                var through = path.Substring(0, path.Length - SetMembership.Length);
                                foreach (var field in element.FieldNames)
                                    selected.UnionWith(Project(source, through + EqualityField + field + "|" + SetMembership, caller, context, scope));
                                return selected;
                            }
                            selected.UnionWith(InferExpressionTags(write.Value, caller, context, scope));
                            continue;
                        }
                    }
                    // A key can replace an existing entry or insert a new one. The value cannot change the size.
                    if ((readPath.EndsWith("|" + Cardinality, StringComparison.Ordinal) || readPath.EndsWith("|" + MappedCount, StringComparison.Ordinal))
                        && write.Path == readPath.Substring(0, readPath.LastIndexOf('|') + 1) + Entry + "|Key")
                    {
                        selected.UnionWith(Project(update.Base, write.Path, caller, context, scope));
                        selected.UnionWith(InferExpressionTags(write.Value, caller, context, scope));
                    }
                    else if (write.Path == readPath || write.Path.StartsWith(readPath + "|", StringComparison.Ordinal))
                        selected.UnionWith(InferExpressionTags(write.Value, caller, context, scope));
                    else if (readPath.StartsWith(write.Path + "|", StringComparison.Ordinal))
                    {
                        var remaining = readPath.Substring(write.Path.Length + 1);
                        if (path != writeTarget && readPath == writeTarget)
                        {
                            remaining = path;
                            foreach (var _ in write.Path.Split('|')) remaining = AfterStep(remaining)!;
                        }
                        // A replacement of Parts supplies both its size here and the Parts at lower levels.
                        var field = write.Path.Substring(write.Path.LastIndexOf('|') + 1);
                        if (remaining == Element + "|" + FoldNode + "|" + field)
                            selected.UnionWith(Project(write.Value, Cardinality, caller, context, scope));
                        selected.UnionWith(Project(write.Value, remaining, caller, context, scope));
                    }
                    else continue;
                    // Replacing a field at one depth leaves the same field on other nodes intact.
                    replaced |= part is BoundFieldInit && readPath == writeTarget && write.Path.Length <= writeTarget.Length;
                }
            if (!replaced) selected.UnionWith(Project(update.Base, selection, caller, context, scope));
            return selected;
        }
        var inputs = InferDirectTags(source, caller, context, scope);
        // A parameter projection gets its concrete count when the caller supplies the set.
        if (countedSet is not null && (context.HidesValues || !inputs.Any(input => TryParseParamMarker(input, out _, out var direct) && direct)))
            selected.UnionWith(context.Contents(countedSet));
        foreach (var input in inputs)
        {
            if (projectsField && TryParseParamMarker(input, out _, out var direct) && direct)
                // A computed dependency already has its source path. Extending it on each fold pass cannot converge.
                selected.Add(input.IndexOf('.') < 0 ? input + "." + selection : Uncertain(input));
            else
                selected.Add(input);
        }
        return selected;

        void ReadField(string field, BoundExpr value, string caseName)
        {
            if (payloadCase is not null && caseName != payloadCase) return;
            if (name == SetMembership)
            {
                selected.UnionWith(InferExpressionTags(value, caller, context, scope));
                return;
            }
            if (foldCase is null || tail is null || owner is null)
            {
                if (field == name) selected.UnionWith(AssignedTags(value));
                return;
            }

            // A fold reads the same field on each descendant, including after a let or a helper call.
            if (value.Type is { } held && StructuralFold.RouteOf(context.Analysis.AtItsUnion(held),
                context.Analysis.AtItsUnion(owner)) is { } route)
            {
                if (route == StructuralFold.Route.List && tail == field && (foldCase.Length == 0 || foldCase == caseName))
                    selected.UnionWith(Project(value, Cardinality, caller, context, scope));
                selected.UnionWith(Project(value, route == StructuralFold.Route.Direct ? path : Element + "|" + path,
                    caller, context, scope));
            }
            else if (foldCase.Length > 0 && foldCase != caseName)
                return;
            else if (tail == field)
                selected.UnionWith(InferExpressionTags(value, caller, context, scope));
            else if (tail.StartsWith(field + "|", StringComparison.Ordinal))
                selected.UnionWith(Project(value, tail.Substring(field.Length + 1), caller, context, scope));
        }

        void AddEntry(BoundExpr? key, BoundExpr value)
        {
            if (tail is null)
            {
                if (key is not null) selected.UnionWith(InferExpressionTags(key, caller, context, scope));
                selected.UnionWith(InferExpressionTags(value, caller, context, scope));
                return;
            }
            var next = tail.IndexOf('|');
            var field = next < 0 ? tail : tail.Substring(0, next);
            if ((field == "Key" ? key : value) is { } part)
                selected.UnionWith(next < 0 ? InferExpressionTags(part, caller, context, scope)
                    : Project(part, tail.Substring(next + 1), caller, context, scope));
        }

        HashSet<string> AssignedTags(BoundExpr expression) => tail is null
            ? InferExpressionTags(expression, caller, context, scope)
            : Project(expression, tail, caller, context, scope);
    }

    // A write to Parts[0].Parts[1].Name gives a concrete depth to a read of Name at every node.
    private static string AtWrite(BoundType? owner, string path, string write, TaintContext context)
    {
        const string node = FoldNode + "|";
        var at = path.IndexOf(node, StringComparison.Ordinal);
        if (at < 0 || owner is null) return path;
        var prefix = path.Substring(0, at);
        if (!write.StartsWith(prefix, StringComparison.Ordinal)) return path;
        foreach (var step in prefix.TrimEnd('|').Split('|'))
            if (owner is not null) owner = StepType(owner, step, context);
        while (owner is not null)
        {
            var end = write.IndexOf('|', prefix.Length);
            var field = end < 0 ? write.Substring(prefix.Length) : write.Substring(prefix.Length, end - prefix.Length);
            if (context.Analysis.MemberTypeOf(owner, field) is not { } slot || StructuralFold.RouteOf(slot, owner) is not { } route)
                break;
            prefix += field + "|" + (route == StructuralFold.Route.Direct ? "" : Element + "|");
            if (!write.StartsWith(prefix, StringComparison.Ordinal)) return prefix + path.Substring(at);
        }
        return prefix + path.Substring(at + node.Length);
    }

    private static string? AfterStep(string? path)
    {
        if (path is null) return null;
        var split = path.IndexOf('|');
        return split < 0 ? null : path.Substring(split + 1);
    }

    private static bool RepeatsStep(BoundType? owner, string path, TaintContext context)
    {
        var visited = new List<(BoundType? Owner, string Step)>();
        foreach (var step in path.Split('|'))
        {
            foreach (var previous in visited)
            {
                if (previous.Step != step || previous.Owner?.Identity != owner?.Identity) continue;
                if (owner is null || ModuleAnalysis.SameType(previous.Owner!, owner)) return true;
                // A type rejected by TRULIC2193 can give each step a different type argument.
                if (owner.Identity is BoundTypeIdentity.Declared type
                    && context.ContextForModule(type.ModuleName).GrowsRecursively(type.Name)) return true;
            }
            visited.Add((owner, step));
            owner = owner is null ? null : StepType(owner, step, context);
        }
        return false;
    }

    private static BoundType? StepType(BoundType owner, string step, TaintContext context)
    {
        var resolved = context.Analysis.ResolveBaseType(owner)?.Base ?? owner;
        if (step == Entry && resolved.TypeArguments.Count == 2)
            return MapEntry.Of(resolved.TypeArguments[0], resolved.TypeArguments[1], resolved.Location, context.Analysis);
        if (step == Element)
            return LandingSites.ElementOf(resolved, context.Analysis) ?? (resolved.TypeArguments.Count == 1 ? resolved.TypeArguments[0] : null);
        var name = step.Substring(step.IndexOf('/') + 1);
        var member = context.Analysis.MemberTypeOf(owner, name);
        if (member is not null || context.VariantDomainOf(resolved) is not { } domain) return member;

        // A payload selector names the field, without the case that supplied it.
        foreach (var variant in domain.EffectiveVariants)
        {
            if (!variant.Fields.Any(field => field.Name == name)) continue;
            var narrowed = context.CaseType(resolved, variant.Name);
            if (narrowed is null || context.Analysis.MemberTypeOf(narrowed, name) is not { } fieldType
                || member is not null && !ModuleAnalysis.SameType(member, fieldType)) return null;
            member = fieldType;
        }
        return member;
    }

    private static HashSet<string> PathTags(BoundType? owner, string path, TaintContext context, out BoundType? countedSet)
    {
        countedSet = null;
        BoundType? foldInput = null;
        var tags = new HashSet<string>();
        foreach (var step in path.Split('|'))
        {
            if (owner is null) break;
            if (step is Cardinality or MappedCount or SetMembership)
            {
                // A count reads equality fields. A projection of Values reads the fields that the selector chooses.
                if (step == Cardinality && context.Analysis.ResolveBaseType(owner)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Set" })
                    countedSet = owner;
                return tags;
            }
            if (step.StartsWith(FoldNode, StringComparison.Ordinal))
            {
                foldInput = context.Analysis.UnionOfCase(owner) ?? owner;
                if (step.Length > FoldNode.Length)
                    owner = context.CaseType(foldInput, step.Substring(FoldNode.Length));
                continue;
            }
            // An equality field identifies the part of an updated key that survives the write.
            if (step is Entry or Element || step.StartsWith(EqualityField, StringComparison.Ordinal))
            {
                owner = StepType(owner, step, context);
                continue;
            }
            var slash = step.IndexOf('/');
            var name = step.Substring(slash + 1);
            if (slash >= 0 && step.StartsWith(PayloadCase, StringComparison.Ordinal))
                owner = context.CaseType(context.Analysis.UnionOfCase(owner) ?? owner, step.Substring(PayloadCase.Length, slash - PayloadCase.Length)) ?? owner;
            else if (slash >= 0 && context.Analysis.ResolvedDeclarationOf(owner) is { } declaration
                && context.ContextForModule(declaration.Module.Name) is { } home && home.Record(declaration.Name) is { } record)
            {
                var mapped = home.SourceOf(record, step.Substring(0, slash), name);
                tags.UnionWith(FieldTags(owner, mapped, context));
                foreach (var field in mapped)
                    owner = owner is null ? null : context.Analysis.MemberTypeOf(owner, field);
                continue;
            }
            if (context.GetFieldTags(owner)?.TryGetValue(name, out var own) == true)
                tags.UnionWith(own);
            owner = context.Analysis.MemberTypeOf(owner, name);
        }
        if (owner is not null && (foldInput is null || StructuralFold.RouteOf(owner, foldInput) is null))
            tags.UnionWith(context.Contents(owner));
        return tags;
    }

    private static void WalkChecks(ImmutableArray<BoundCheck> checks, BoundFunctionDecl? function, TaintContext context,
        LocalScope locals, List<Diagnostic> diagnostics)
    {
        foreach (var check in checks)
        {
            WalkExpression(check.Condition, function, context, locals, null, diagnostics);
            WalkExpression(check.Rejects, function, context, locals, null, diagnostics);
        }
    }

    private static void CheckFieldValue(BoundRecordDecl record, BoundField field, BoundExpr value, TaintContext context,
        LocalScope scope, List<Diagnostic> diagnostics)
    {
        foreach (var tag in field.Tags)
            foreach (var input in InferExpressionTags(value, null, context, scope))
                context.Policy!.Check(input, new Destination(context.Key(tag), record.Name + "." + field.Name),
                    value.Location, null, context, diagnostics);
    }

    private static void CheckInitializers(BoundModule module, TaintContext context, List<Diagnostic> diagnostics)
    {
        foreach (var owner in BoundCheckOwner.Of(module))
            if (owner.IsCheckedType)
                WalkChecks(owner.Checks, null, context, ArrowScope(context,
                    owner.Declaration is BoundTypeAliasDecl ? owner.AsBoundFunction().Parameters : [],
                    owner.Declaration as BoundRecordDecl, null, null, null, [], null), diagnostics);
        foreach (var record in module.DeclarationsOf<BoundRecordDecl>())
        {
            var scope = ArrowScope(context, [], record, null, null, null, [], null);
            if (record.Transitions?.InitRecord is { } init)
            {
                CheckFieldAssignments(record.Name, init, null, context, scope, diagnostics);
                foreach (var field in init) WalkExpression(field.Value, null, context, scope, null, diagnostics);
            }
            foreach (var field in record.Fields)
                if (field.Default is { } value)
                {
                    WalkExpression(value, null, context, scope, null, diagnostics);
                    CheckFieldValue(record, field, value, context, scope, diagnostics);
                }
        }
        foreach (var constant in module.DeclarationsOf<BoundConstDecl>())
            WalkExpression(constant.Value, null, context, new LocalScope(), null, diagnostics);
    }
}
