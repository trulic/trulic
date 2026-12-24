using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>A check of a type alias, a shape or an entity: its core IR, the typed check it lowers, its position, and the
/// parameters of the owner its condition reads.</summary>
internal sealed record OwnedCheck(int Index, CoreCheck Core, BoundCheck Declared, ImmutableHashSet<string> Reads);

/// <summary>The checks a type alias, a shape or an entity owns, from its core IR. A check reads the alias's value or the
/// record's fields as parameters of a <c>__Check{i}</c> member when a module is emitted; otherwise its condition is written
/// inline.</summary>
internal sealed class CheckOwnerEmitter
{
    private readonly CodeGenSession _session;

    private readonly ImmutableArray<CoreLocal> _locals;
    private readonly CoreLocal? _value;

    private CheckOwnerEmitter(
        CodeGenSession session, string name, IReadOnlyList<(string Name, string Type)> parameters,
        IReadOnlyList<OwnedCheck> checks, ImmutableArray<CoreLocal> locals, CoreLocal? value)
    {
        _session = session;
        Name = name;
        Parameters = parameters;
        Checks = checks;
        _locals = locals;
        _value = value;
    }

    public string Name { get; }

    /// <summary>The values a check may read, in declaration order: the alias's <c>value</c>, or the record's fields.</summary>
    public IReadOnlyList<(string Name, string Type)> Parameters { get; }

    public IReadOnlyList<OwnedCheck> Checks { get; }

    /// <summary>The checks of the alias <paramref name="decl"/>, which read its value as <c>value</c>.</summary>
    public static CheckOwnerEmitter OfAlias(CodeGenSession session, BoundTypeAliasDecl decl, string baseType)
    {
        var core = CoreOf<CoreTypeAlias>(session, decl.Name);
        return new CheckOwnerEmitter(session, decl.Name, [("value", baseType)], Pair(decl.Name, core.Checks, decl.Checks,
            check => Reads(check, node => node is CoreLocalRef { Local.Id: var id } && id == core.Value.Id ? "value" : null)),
            core.Locals, core.Value);
    }

    /// <summary>The checks of the shape or entity <paramref name="name"/>, which read its <paramref name="fields"/>.</summary>
    public static CheckOwnerEmitter OfRecord(
        CodeGenSession session, string name, ImmutableArray<BoundCheck> checks, IReadOnlyList<(string Name, string Type)> fields)
    {
        var core = CoreOf<CoreRecordDecl>(session, name);
        return new CheckOwnerEmitter(session, name, fields, Pair(name, core.Checks, checks,
            check => Reads(check, node => node is CoreMember { Object: CoreSelf, Member: var field } ? field : null)),
            core.Locals, value: null);
    }

    /// <summary>The C# condition of <paramref name="check"/>: a call of its <c>__Check{i}</c> member in a module, else
    /// the condition itself. With <paramref name="onlyReads"/> the call names no parameter that the check does not read,
    /// for a place where the other fields are not declared yet.</summary>
    public string Condition(OwnedCheck check, bool onlyReads = false) =>
        _session.Expressions.EmittingModuleName is null
            ? Written(() => _session.Expressions.Value(check.Core.Condition))
            : $"__Check{check.Index}({string.Join(", ", ParametersOf(check).Select(p => onlyReads && !IsRead(check, p.Name) ? "default!" : CSharpSpelling.EscapeCSharpIdentifier(p.Name)))})";

    private static bool IsRead(OwnedCheck check, string parameter) => check.Reads.Contains(parameter.TrimStart('@'));

    /// <summary>The value <paramref name="check"/> rejects with, from its core IR.</summary>
    public string Rejection(OwnedCheck check) => Written(() => _session.Expressions.Value(check.Core.Rejects));

    /// <summary>Writes a value of a check: the alias's value reads as <c>value</c>, and a record's field as the parameter
    /// or the member of its name.</summary>
    private string Written(Func<string> write)
    {
        var expressions = _session.Expressions;
        using var body = expressions.InBody(CoreLocalNames.ForOperation(
            new CoreEmitContext(_session.Core!, new IndentedCodeWriter()), _locals, Checks.Select(check => (CoreNode)check.Core), []));
        using var self = expressions.ReadingSelf(CSharpSpelling.EscapeCSharpIdentifier);
        using var value = expressions.ReadingLocals(_value is null ? [] : [new KeyValuePair<CoreLocal, string>(_value, "value")]);
        return write();
    }

    /// <summary>The parameters <paramref name="check"/>'s member takes: those it reads, or every one when the session
    /// keeps them all.</summary>
    public IEnumerable<(string Name, string Type)> ParametersOf(OwnedCheck check) =>
        _session.KeepAllCheckParameters
            ? Parameters
            : Parameters.Where(p => IsRead(check, p.Name));

    /// <summary>Writes the <c>__Check{i}</c> member of each check when a module is emitted. A verification emit records
    /// each condition's branches and the check call around it.</summary>
    public void WriteMembers(IndentedCodeWriter writer)
    {
        if (_session.Expressions.EmittingModuleName is not { } module || Checks.Count == 0) return;
        string Signature(OwnedCheck check) =>
            string.Join(", ", ParametersOf(check).Select(p => $"{p.Type} {CSharpSpelling.EscapeCSharpIdentifier(p.Name)}"));
        if (_session.IsProductionEmit)
        {
            foreach (var check in Checks)
                writer.WriteRenderedLine($"private static bool __Check{check.Index}({Signature(check)}) => {Written(() => _session.Expressions.Value(check.Core.Condition))};");
            return;
        }
        var expressions = _session.Expressions;
        var tracking = expressions.BranchTrackingEnabled;
        expressions.SetBranchTrackingEnabled(true);
        _session.Branches.BeginFunction();
        var target = Analysis.CheckOwners.CheckTarget(module, Name);
        try
        {
            var vc = EmittedTypeNames.VerificationContext;
            foreach (var check in Checks)
            {
                var condition = Written(() => expressions.CoreGuard(check.Core.Condition, BranchSiteKind.Check));
                var origin = check.Core.Condition.Origin;
                using (writer.Block($"private static bool __Check{check.Index}({Signature(check)})"))
                {
                    writer.WriteLine($"long __call = {vc}.IsActive ? {vc}.EnterCheckCall(\"{CSharpSpelling.EscapeStringLiteral(target)}\", {check.Index}) : -1;");
                    using (writer.Block("try"))
                        writer.WriteRenderedLine($"return {vc}.Exited<bool>(__call, 0, {origin.End?.Line ?? origin.Location.Line}, {condition});");
                    writer.WriteLine($"catch (global::System.Exception __thrown) when ({vc}.Threw(__call, 0, {origin.Location.Line}, __thrown))");
                    writer.WriteLine("{ throw; }");
                }
            }
        }
        finally
        {
            _session.Branches.EndFunction(target);
            expressions.SetBranchTrackingEnabled(tracking);
        }
    }

    private static T CoreOf<T>(CodeGenSession session, string name) where T : CoreDecl =>
        session.Core?.DeclarationsOf<T>().FirstOrDefault(decl => string.Equals(decl.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"'{name}' has no core IR in the module being emitted");

    private static List<OwnedCheck> Pair(
        string owner, ImmutableArray<CoreCheck> core, ImmutableArray<BoundCheck> written,
        Func<CoreCheck, ImmutableHashSet<string>> reads)
    {
        if (core.Length != written.Length)
            throw new InvalidOperationException($"'{owner}' declares {written.Length} checks and lowers {core.Length}");
        var checks = new List<OwnedCheck>(core.Length);
        for (var i = 0; i < core.Length; i++)
        {
            if (core[i].Origin.Location != written[i].Location)
                throw new InvalidOperationException($"the check of '{owner}' at {written[i].Location} lowers to the check at {core[i].Origin.Location}");
            checks.Add(new OwnedCheck(i, core[i], written[i], reads(core[i])));
        }
        return checks;
    }

    private static ImmutableHashSet<string> Reads(CoreCheck check, Func<CoreNode, string?> read) =>
        CoreWalk.DescendantsAndSelf(check.Condition).Select(read).OfType<string>().ToImmutableHashSet(StringComparer.Ordinal);
}
