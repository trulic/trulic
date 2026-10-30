using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses an intrinsic member a <c>Bytes</c> receiver does not carry
/// (<c>TRULIC2118</c>).
///
/// <para>A byte string is a small binary VALUE — a digest, a key, a salt, a
/// signature. It is not a sequence a rule maps, folds, sorts or extends, so
/// <c>map</c>, <c>fold</c>, <c>add</c>, <c>Head</c> and the rest name no
/// operation on one. <see cref="BytesMembers"/> owns the members it DOES
/// carry, and this rule reads the refusal off that table.</para>
///
/// <para>Without the rule the member reaches the host, and what arrives there
/// is not one answer: <c>.map</c> is CS1929, <c>.take</c> COMPILED into a
/// <c>TrulicList&lt;byte&gt;</c> that no <c>Bytes</c> slot accepts (CS0029),
/// and each one names a C# type the source never spells — on a program
/// analysis accepted.</para>
///
/// <para>Positive determination on the RECEIVER. A receiver the binder cannot
/// resolve to <c>Bytes</c> yields no site and no diagnostic, because over-fire
/// is the expensive failure for a hard error. An alias over <c>Bytes</c>
/// resolves to <c>Bytes</c>, so a domain digest answers the same as the raw
/// value, and typedness is INHERITED — a <c>let</c> or a field hop over a
/// receiver the binder does not type is not typed either.</para>
///
/// <para>The decline is this rule's half. What answers a site no rule claims is
/// <c>ExpressionEmitter</c>'s member fallthrough, which writes the Trulic name
/// into C# as a positive claim; that mechanism is issue 810.
/// <c>BytesReceiverGridTests</c> derives the receiver kinds from the emitter
/// and baselines each declined one against it, so closing 810 fails the
/// baseline rather than passing quietly.</para>
/// </summary>
public static class BytesReceiverAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        foreach (var entry in BytesMembers.Collect(module, analysis))
        {
            if (!entry.Value.Refused) continue;
            // A value member given an argument is the spelling rule's alone
            // (TRULIC2174, #1249): it says the member is a value.
            if (entry.Value.Member is { Arity: 0 } value && IntrinsicMemberCalls.ZeroArgument(value.Name)) continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.BytesMemberReceiver,
                Message(entry.Value),
                DiagnosticSeverity.Error,
                entry.Key.Location));
        }
        return diagnostics;
    }

    /// <summary>
    /// Why the site is refused. A name a byte string does not carry and a name
    /// it carries at another arity are two mistakes, and the message says which
    /// one the author made: naming the members is useless advice to someone who
    /// already named one.
    /// <para>
    /// The arity clause says SPELLING rather than call. A parenless <c>d.take</c>
    /// reaches this message as the same member at zero arguments, and it is not
    /// a call — telling its author that their call passes none names a thing
    /// they did not write.
    /// </para>
    /// </summary>
    private static string Message(BytesMembers.Found site) =>
        site.Member is { } member
            ? $"'{member.Name}' on a 'Bytes' takes {Arguments(member.Arity)}; "
                + $"this spelling passes {Arguments(site.Arguments)}."
            : $"'{site.Name}' is not a member of 'Bytes'. A byte string is a binary value, "
                + $"not a sequence to work through; it carries {Members()}.";

    private static string Arguments(int count) =>
        count == 1 ? "1 argument" : $"{count} arguments";

    private static string Members() =>
        string.Join(", ", BytesMembers.Names.OrderBy(n => n, System.StringComparer.Ordinal));
}
