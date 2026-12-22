using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

internal static class FlowEmitter
{
    internal static ParsedModule Owner(ParsedModule module, IReadOnlyList<ParsedModule> modules, TrulicProjectConfig? config) =>
        modules.Where(m => config?.ProjectOf(m.Name) == config?.ProjectOf(module.Name)
                && TransitionFacts.Participates(VariantDomains.TryModuleSyntax(m)))
            .OrderBy(m => m.Name, StringComparer.Ordinal).First();

    // A project can publish the event contract before a project that references it supplies an emitter.
    internal static void AddKeyedEvents(IReadOnlyList<ParsedModule> modules,
        Func<ParsedModule, ModuleAnalysis> analysisOf, HashSet<string> names)
    {
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax) continue;
            ModuleAnalysis? analysis = null;
            foreach (var entity in syntax.Declarations.OfType<EntityDeclarationSyntax>())
                if (entity.Transitions is { } block)
                    foreach (var group in block.Handles)
                        if (group.Key.Count > 0 && group.Union is { } type
                            && (analysis ??= analysisOf(module)).VisibleTypeIdentity(type) is { } union)
                            names.Add($"{union.ModuleName}.{union.Name}");
        }
    }

    internal static string NamespaceOf(ParsedModule owner, TrulicProjectConfig? config) =>
        EmitNamespaceResolver.Resolve(owner, config) + ".Generated";

    internal static string Emit(CSharpEmitter.PreparedModule prepared, CodeGenSession session)
    {
        var modules = prepared.AllModules ?? [prepared.Module];
        var project = prepared.Config?.ProjectOf(prepared.Module.Name);

        var protectedProject = TransitionFacts.ProtectsFlow(modules, CSharpEmitter.CollectRedactingTags(modules));
        var identities = new StringBuilder();
        var equalities = new StringBuilder();
        var routes = new StringBuilder();
        var owners = modules.Where(m => prepared.Config?.ProjectOf(m.Name) == project && VariantDomains.TryModuleSyntax(m)?.Declarations.OfType<EntityDeclarationSyntax>().Any() == true)
            .Select(m => m == prepared.Module ? prepared.Hir : HirBinder.BindOver(m, ModuleAnalysis.Build(m, modules)))
            .SelectMany(hir => hir.DeclarationsOf<BoundEntityDecl>().Where(e => e.TypeParameters.IsEmpty && !e.Identity.IsEmpty)
                .Select(entity => (hir, entity, name: $"{hir.Name}.{entity.Name}")))
            .OrderBy(x => x.name, StringComparer.Ordinal);
        int sequence = 0;
        foreach (var (hir, entity, name) in owners)
        {
            var owner = $"global::{EmitNamespaceResolver.Resolve(hir, prepared.Config)}.{entity.Name}";
            identities.AppendLine($"            {owner} item => (\"{name}\", {Key("item", entity.Identity)}),");
            var tests = entity.Fields.Select(field => $"object.Equals(a.{field.Name}, b.{field.Name})");
            equalities.AppendLine($"            ({owner} a, {owner} b) => {string.Join(" && ", tests)},");
            if (entity.Transitions is not { } block) continue;
            foreach (var group in block.Handles.Where(g => !g.Key.IsEmpty))
            {
                if (hir.Analysis.VisibleTypeIdentity(group.Union) is not { } union) continue;
                var type = $"global::{prepared.BoundTypeNamespaces[union.ModuleName]}.{union.Name}";
                foreach (var variant in group.VariantsNamed)
                {
                    var fact = $"fact{sequence++}";
                    var pattern = session.Expressions.CaseHoldingPattern(group.Union.Type!, variant, fact, hir.Analysis)
                        ?? throw new InvalidOperationException($"The keyed group of {name} has no case {variant}.");
                    var rejects = group.ErrorIn(hir.Analysis) is not null;
                    var result = rejects ? "step.Value" : "step";
                    routes.AppendLine($"                if (message is {pattern})");
                    routes.AppendLine("                {");
                    routes.AppendLine($"                    var key = (\"{name}\", (object){Key(fact, group.Key)});");
                    routes.AppendLine($"                    steps.Add(new Step(\"{union.ModuleName}.{union.Name}.{variant}\", key.Item1, key.Item2, senders[cursor]));");
                    routes.AppendLine("                    if (steps.Count > limit) return Stop(\"Delivery limit reached\");");
                    routes.AppendLine("                    states.TryGetValue(key, out var previous);");
                    if (!group.Facts.Any(f => f.Name == variant && f.Arrows.Any(a => a.FromInit)))
                        routes.AppendLine("                    if (previous is null) return Stop(\"Missing recipient\");");
                    routes.AppendLine($"                    var step = {owner}Transitions.Apply(({owner})previous!, ({type})message);");
                    if (rejects) routes.AppendLine("                    if (!step.IsOk) return Stop(\"Recipient rejected\", step.Error);");
                    routes.AppendLine($"                    var next = {result}{(group.ReturnsOutcome ? ".Result" : "")};");
                    routes.AppendLine("                    if (next is not null)");
                    routes.AppendLine("                    {");
                    routes.AppendLine("                        if (!Identity(next).Equals(key)) return Stop(\"Recipient identity changed\");");
                    routes.AppendLine("                        states[key] = next;");
                    if (group.ReturnsOutcome) routes.AppendLine($"                        Enqueue(key.Item1, {result}.Events);");
                    routes.AppendLine("                    }");
                    routes.AppendLine("                }");
                }
            }
        }

        return $$"""
            // <auto-generated/>
            #nullable enable
            using System;
            using System.Collections.Generic;
            using Trulic.Runtime;

            namespace {{session.FlowNamespace}};

            public static class Flow
            {
                internal sealed class MissingRecipientException : InvalidOperationException
                {
                    public MissingRecipientException() : base("Missing fact recipient.") { }
                }

                private static string Display(object key) => {{(protectedProject ? "\"[redacted]\"" : "Convert.ToString(key, global::System.Globalization.CultureInfo.InvariantCulture)!.Replace(\"\\r\", \"\\\\r\").Replace(\"\\n\", \"\\\\n\")")}};

                public sealed record Step(string Event, string Recipient, object Key, string Sender)
                {
                    public string DisplayKey => Display(Key);
                }
                public sealed record Batch(IReadOnlyList<object> Instances, IReadOnlyList<IDomainEvent> Events);
                public sealed record RunResult(string? Failure, object? Rejection, IReadOnlyList<Step> Steps);

                public static (string Owner, object Key) Identity(object instance) => instance switch
                {
            {{identities}}        _ => throw new ArgumentException("Expected a project entity.", nameof(instance)),
                };

                public static bool SameState(object actual, object expected) => (actual, expected) switch
                {
            {{equalities}}        _ => false,
                };

                public static string Describe(RunResult run)
                {
                    var lines = new List<string>();
                    foreach (var step in run.Steps)
                        lines.Add($"{step.Event} → {step.Recipient}({step.DisplayKey})");
                    if (run.Failure != null) lines.Add(run.Failure);
                    return string.Join("\n", lines);
                }

                public static string? Difference(Batch? batch, object subject, IEnumerable<object> expected)
                {
                    if (batch is null) return "No commit";
                    var seen = new HashSet<(string, object)>();
                    foreach (var item in expected)
                    {
                        var id = Identity(item);
                        if (!seen.Add(id)) return "Duplicate expected identity";
                        object? found = null;
                        foreach (var state in batch.Instances)
                            if (Identity(state).Equals(id)) { found = state; break; }
                        if (found is null) return $"Missing {id.Owner}({Display(id.Key)})";
                        if (!SameState(found, item)) return $"Wrong state for {id.Owner}({Display(id.Key)})";
                    }
                    foreach (var state in batch.Instances)
                    {
                        var id = Identity(state);
                        if (seen.Contains(id)) continue;
                        if (!id.Equals(Identity(subject))) return $"Unexpected {id.Owner}({Display(id.Key)})";
                        if (!SameState(state, subject)) return $"Wrong final state for {id.Owner}({Display(id.Key)})";
                    }
                    return null;
                }

                public static RunResult Run<T, E>(IEnumerable<object> initial, Result<DomainOutcome<T>, E> command,
                    Action<Batch> commit, int limit = 1024) where T : notnull
                {
                    var steps = new List<Step>();
                    RunResult Stop(string reason, object? error = null) => new(reason, error, steps.AsReadOnly());
                    if (!command.IsOk) return Stop("Command rejected", command.Error);
                    var states = new Dictionary<(string Owner, object Key), object>();
                    foreach (var item in initial)
                    {
                        var id = Identity(item);
                        if (states.ContainsKey(id)) return Stop("Duplicate identity");
                        states.Add(id, item);
                    }
                    var subject = command.Value.Result;
                    var source = Identity(subject);
                    if (states.ContainsKey(source)) return Stop("Duplicate subject identity");
                    states.Add(source, subject);
                    var pending = new List<IDomainEvent>();
                    var senders = new List<string>();
                    void Enqueue(string sender, IEnumerable<IDomainEvent> events)
                    {
                        foreach (var item in events)
                        {
                            senders.Add(sender);
                            pending.Add(item);
                        }
                    }
                    Enqueue(source.Owner, command.Value.Events);
                    try
                    {
                        for (int cursor = 0; cursor < pending.Count; cursor++)
                        {
                            object message = pending[cursor];
            {{routes}}            }
                    }
                    catch (MissingRecipientException)
                    {
                        return Stop("Missing recipient");
                    }
                    commit(new Batch(new List<object>(states.Values).AsReadOnly(), pending.AsReadOnly()));
                    return new RunResult(null, null, steps.AsReadOnly());
                }
            }
            """.Replace("\r\n", "\n");
    }

    private static string Key(string value, IReadOnlyList<string> fields) => fields.Count == 1
        ? $"{value}.{fields[0]}" : $"({string.Join(", ", fields.Select(field => $"{value}.{field}"))})";
}
