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
        private bool _changed;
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

            // A helper can write an argument without returning it. Close parameter-to-write dependencies
            // over the call graph, including cycles, before checking concrete arguments.
            root.Policy = policy;
            policy.Summarizing = true;
            do
            {
                policy._changed = false;
                foreach (var module in modules)
                {
                    var context = root.ContextForModule(module.Name);
                    context.Policy = policy;
                    foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
                        AnalyzeFunction(function, context, []);
                }
            } while (policy._changed);
            policy.Summarizing = false;
            return policy;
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
                    _changed |= writes.Add((target, input));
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
                foreach (var (target, dependency) in writes!.ToArray())
                    foreach (var input in ExpandSummaryAtCallSite([dependency], arguments, caller, ctx, locals))
                        if (!parameter.Tags.Any(tag => home.Key(tag) == input))
                            Check(input, target, argument.Location, caller, ctx, diagnostics);
            }
        }

        public static IEnumerable<Destination> Fields(BoundType? type, BoundExpr write, TaintContext context, string fallback)
        {
            var steps = write switch
            {
                BoundFieldInit field => field.Path.Select(name => (Field: name, Item: false)),
                BoundIndexedFieldUpdate update => update.Segments.Select(s => (s.Field, Item: s.Index is not null)),
                _ => [],
            };
            var owner = type ?? context.Analysis.BindType(WrittenType.Simple(fallback));
            foreach (var (name, item) in steps)
            {
                if (owner is null) yield break;
                if (owner.Identity is BoundTypeIdentity.Case variant && context.Analysis.UnionOfCase(owner) is { } union)
                {
                    if (context.VariantDomainOf(union)?.PayloadOf(variant.CaseName)?.FirstOrDefault(f => f.Name == name) is { } payload)
                        foreach (var tag in payload.Tags)
                            yield return new Destination(context.Key(tag), variant.UnionName + "." + variant.CaseName + "." + name);
                }
                else if (context.Analysis.ResolvedDeclarationOf(context.Analysis.ResolveBaseType(owner)?.Base ?? owner) is { } declared)
                {
                    var home = context.ContextForModule(declared.Module.Name);
                    if (home.Record(declared.Name)?.Fields.FirstOrDefault(field => field.Name == name) is { } field)
                        foreach (var tag in field.Tags)
                            yield return new Destination(home.Key(tag), declared.Name + "." + name);
                }
                var held = context.Analysis.MemberTypeOf(owner, name);
                owner = item && held is not null ? LandingSites.ElementOf(held, context.Analysis) : held;
            }
        }
    }

    private const string Unknown = "\u0001unknown:";
    private static string KnownSource(string input) => input.StartsWith(Unknown, StringComparison.Ordinal) ? input.Substring(Unknown.Length) : input;
    private static string Uncertain(string input) => input.StartsWith(Unknown, StringComparison.Ordinal) ? input : Unknown + input;

    // A helper that selects p.Left must inspect the caller's Left initializer, even when the
    // slot itself declares no tags. Repeated projections on a cycle keep the dependency finite.
    private static HashSet<string> Project(BoundExpr value, string name, BoundFunctionDecl? caller, TaintContext context, LocalScope scope)
    {
        var source = HirBinder.Unwrap(value);
        if (source is BoundReference read && scope.FieldTags(read.Name, name) is { } local)
            return [.. local];
        var owner = ResolveSubjectType(source, caller, context, scope);
        var selected = new HashSet<string>();
        if (owner is not null && context.GetFieldTags(owner)?.TryGetValue(name, out var own) == true)
            selected.UnionWith(own);
        if (source is BoundRecord record)
        {
            foreach (var part in record.Fields.Where(field => field.Path[0] == name))
                selected.UnionWith(InferExpressionTags(part.Value, caller, context, scope));
            return selected;
        }
        if (source is BoundWith update)
        {
            var replaced = false;
            foreach (var part in update.Updates.OfType<BoundFieldInit>().Where(field => field.Path[0] == name))
            {
                selected.UnionWith(InferExpressionTags(part.Value, caller, context, scope));
                replaced |= part.Path.Length == 1;
            }
            if (!replaced) selected.UnionWith(Project(update.Base, name, caller, context, scope));
            return selected;
        }
        var recordField = owner is not null && context.Analysis.ResolvedDeclarationOf(owner)?.Declaration is RecordDeclarationSyntax;
        foreach (var input in InferDirectTags(source, caller, context, scope))
        {
            if (recordField && TryParseParamMarker(input, out _, out var direct) && direct)
                selected.Add(input.IndexOf('.') < 0 ? input + "." + name : input);
            else
                selected.Add(input);
        }
        return selected;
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

    private static void CheckInitializers(BoundModule module, TaintContext context, List<Diagnostic> diagnostics)
    {
        foreach (var owner in BoundCheckOwner.Of(module))
            if (owner.IsCheckedType)
                WalkChecks(owner.Checks, null, context,
                    ArrowScope(context, [], owner.Declaration as BoundRecordDecl, null, null, null, [], null), diagnostics);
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
                    foreach (var tag in field.Tags)
                        foreach (var input in InferExpressionTags(value, null, context, scope))
                            context.Policy!.Check(input, new Destination(context.Key(tag), record.Name + "." + field.Name),
                                value.Location, null, context, diagnostics);
                }
        }
        foreach (var constant in module.DeclarationsOf<BoundConstDecl>())
            WalkExpression(constant.Value, null, context, new LocalScope(), null, diagnostics);
        foreach (var projection in module.DeclarationsOf<BoundProjectionDecl>())
        {
            WalkBlock(projection.Init, false, null, context, new LocalScope(), null, diagnostics);
            foreach (var handler in projection.Handlers)
                WalkBlock(handler.Body, false, null, context, new LocalScope(), null, diagnostics);
        }
    }
}
