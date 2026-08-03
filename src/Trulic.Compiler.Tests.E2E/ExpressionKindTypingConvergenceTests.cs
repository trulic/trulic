using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The convergence gate for <c>UfcsRewriter.TryResolveExprType</c> — the one
/// resolver that types a <c>match</c> subject, a <c>let</c> value and a UFCS
/// receiver (#602 review round 16).
/// <para>
/// That resolver <b>enumerates</b> the expression kinds it can type, and four
/// consecutive review rounds each found a different kind it did not: a
/// <c>let</c>-bound subject, a UFCS call, a nested aggregate hop, and finally an
/// indexed element. Every round fixed the kind in front of it and left the rest
/// of an enumeration nobody had written down. Declining is legitimate — the
/// repo's "determine positively, or decline" rule — but declining <b>by
/// omission</b> is not, because an omission is indistinguishable from an
/// oversight and its symptom is a broken emit rather than a diagnostic.
/// </para>
/// <para>
/// So the axis is DERIVED, not listed: the expression kinds are read out of
/// <c>ExpressionEmitter.Emit</c>'s IL — every node kind the emitter lowers as a
/// C# expression is a node kind that can be a subject — and each one must be
/// classified here as <c>typed</c> or <c>declined</c> with a reason. Teaching
/// the emitter a new expression kind fails this gate until the resolver is
/// taught it too, or the decline is written down.
/// </para>
/// <para>
/// The evidence is emit → Roslyn, never the annotation:
/// <c>MatchExpr.SubjectIsBoolean == false</c> means "not determined", so
/// asserting it cannot tell "correctly declined" from "failed to resolve, and
/// the emitted switch is broken". Only the C# compiler can. Every probe below
/// is a legal Trulic program whose exact classification is pinned.
/// </para>
/// </summary>
public class ExpressionKindTypingConvergenceTests
{
    /// <param name="Classification">
    /// <c>typed</c> — the resolver has a case for this kind, and the probe is a
    /// program whose emit depends on it. <c>declined</c> — the resolver returns
    /// <see langword="null"/>, and <paramref name="Reason"/> says why that is
    /// safe.
    /// </param>
    /// <param name="Probe">
    /// A legal Trulic program that puts a node of this kind on the path from a
    /// <c>match</c> subject, or — for the kinds the grammar cannot put there —
    /// the closest spelling, expected to fail parsing.
    /// </param>
    /// <param name="Expected">
    /// The exact classification: <c>clean</c>, <c>not-spellable</c>, or a
    /// violation with its full Roslyn code set. Codes are matched as a SET, so a
    /// cell that gains or loses a failure mode drifts visibly.
    /// </param>
    private sealed record Coverage(string Classification, string Reason, string Probe, string Expected);

    private const string Prelude = """
        module App

        shape Settings {
          Enabled: Boolean

          example On {
            Enabled: true
          }

          example Off {
            Enabled: false
          }
        }

        pure Read(s: Settings): Boolean
          verify "reads the field" {
            (Settings.On) == true
            (Settings.Off) == false
          }
        {
          return s.Enabled;
        }


        """;

    private static string Pick(string signature, string onInput, string offInput, string body) =>
        Prelude
        + $"pure Pick({signature}): Integer\n"
        + "  verify \"smoke\" {\n"
        + $"    ({onInput}) == 1\n"
        + $"    ({offInput}) == 2\n"
        + "  }\n"
        + body;

    private static string Subject(string signature, string onInput, string offInput, string subject) =>
        Pick(signature, onInput, offInput,
            $"{{\n  return match {subject} {{\n    true => 1\n    false => 2\n  }};\n}}\n");

    /// <summary>
    /// Every expression kind <c>ExpressionEmitter.Emit</c> lowers, and what the
    /// resolver does with it. The keys are asserted EQUAL to the derived set in
    /// both directions by
    /// <see cref="EveryExpressionKindTheEmitterLowers_IsTypedOrDeclinedWithAReason"/>,
    /// so neither a missing classification nor a stale one survives.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Coverage> Kinds =
        new Dictionary<string, Coverage>(StringComparer.Ordinal)
        {
            // ---- typed ------------------------------------------------------
            ["LiteralExpr"] = new("typed",
                "a Boolean literal denotes Boolean by the language's own typing rules",
                Subject("", "", "", "true"), "clean"),
            ["IdentifierExpr"] = new("typed",
                "a bound name carries its declared type in the scope the walk threads",
                Subject("b: Boolean", "true", "false", "b"), "clean"),
            ["QualifiedIdentifierExpr"] = new("typed",
                "a dotted path whose head is a bound value, or an aggregate's named example; "
                + "the parser produces this node rather than a member-access chain whenever the "
                + "head is capitalized, so handling only MemberAccessExpr typed one spelling of "
                + "the same path and declined the other (round 16)",
                Subject("Cfg: Settings", "Settings.On", "Settings.Off", "Cfg.Enabled"), "clean"),
            ["BinaryExpr"] = new("typed",
                "a comparison or a logical connective denotes Boolean",
                Subject("n: Integer", "1", "0", "(n > 0)"), "clean"),
            ["UnaryExpr"] = new("typed",
                "a negation denotes Boolean, in both surface spellings CommonEmitter.MapOperator "
                + "accepts — a spelling one of them knows and the other does not is how a "
                + "let-bound predicate would silently lose its type",
                Subject("b: Boolean", "false", "true", "!b"), "clean"),
            ["CallExpr"] = new("typed",
                "a call resolves to the callee's declared return type, and a Boolean-returning "
                + "INTRINSIC member call to Boolean — the latter never reaches functionsByName, "
                + "because the UFCS lowering refuses reserved intrinsic names (round 16)",
                Subject("s: Settings", "Settings.On", "Settings.Off", "Read(s)"), "clean"),
            ["MemberAccessExpr"] = new("typed",
                "a field hop, resolved through the declared TypeRef occurrence first so a hop "
                + "through a type the consumer cannot name still types",
                Subject("s: Settings", "Settings.On", "Settings.Off", "s.Enabled"), "clean"),
            ["IndexExpr"] = new("typed",
                "an element read is the collection's element type — the type ARGUMENT, which "
                + "nothing else in this resolver descends into (round 16)",
                Subject("flags: List<Boolean>", "[true]", "[false]", "flags[0]"), "clean"),
            ["WithExpr"] = new("typed",
                "an immutable update has its base's type; load-bearing one hop up, since a "
                + "`with` result is never itself Boolean",
                Subject("s: Settings", "Settings.On", "Settings.Off",
                    "(s with { Enabled: true }).Enabled"), "clean"),
            ["ConstructExpr"] = new("typed",
                "a construction has its written type; load-bearing one hop up for the same reason "
                + "as WithExpr",
                Subject("s: Settings", "Settings.On", "Settings.Off",
                    "(Settings { Enabled: true }).Enabled"), "clean"),
            ["IfExpr"] = new("typed",
                "the one type both branches agree on, or nothing",
                Subject("n: Integer", "1", "0", "(if (n > 0) { true } else { false })"), "clean"),
            ["MatchExpr"] = new("typed",
                "the one type every ARM BODY agrees on, or nothing — the same join as IfExpr",
                Subject("b: Boolean", "true", "false",
                    "match b {\n    true => true\n    false => false\n  }"), "clean"),
            ["TableExpr"] = new("typed",
                "the one type every ROW RESULT agrees on, or nothing — the same join again",
                Subject("b: Boolean", "true", "false",
                    "table (b) {\n    (true) => true\n    (false) => false\n  }"), "clean"),
            ["ListExpr"] = new("typed",
                "List<T> for the one element type they all agree on; typed because the element "
                + "READ is, or an indexed literal would be the one element read still undetermined",
                Subject("b: Boolean", "true", "false", "[b][0]"), "clean"),
            ["ExprStatement"] = new("typed",
                "a transparent wrapper the match-arm parser puts around an expression body, and "
                + "which ExpressionEmitter.Emit unwraps the same way — without it every arm body "
                + "of a nested match types as nothing and the MatchExpr join declines for a "
                + "wrapper's sake (the probe is that nested match)",
                Subject("b: Boolean", "true", "false",
                    "match b {\n    true => true\n    false => false\n  }"), "clean"),

            // ---- declined ---------------------------------------------------
            ["SomeExpr"] = new("declined",
                "an Option-typed subject: `Option<T>` is a wrapper no pair of literal patterns "
                + "exhausts, so the emitter's fallback stays reachable and an undetermined "
                + "`Some(...)` cannot produce CS8510. The probe's failure is #642 (literal "
                + "patterns are never type-checked against the subject), which typing this kind "
                + "would not move",
                Subject("b: Boolean", "true", "false", "Some(b)"),
                "invariant-violation CS0029"),
            ["NoneExpr"] = new("declined",
                "the empty Option, for the same reason as SomeExpr — and it carries no type at "
                + "all to determine",
                Subject("", "", "", "None"),
                "invariant-violation CS8716"),
            ["RoundedDivisionExpr"] = new("declined",
                "a Decimal result. No pair of literal patterns exhausts a C# decimal, so an "
                + "undetermined rounded division cannot reach the appended fallback; its probe "
                + "fails as #642 does",
                Subject("d: Decimal", "1.0", "0.0", "(d / 2 rounded HalfUp to 2)"),
                "invariant-violation CS0029"),
            ["LambdaExpr"] = new("declined",
                "a lambda is an argument to an intrinsic, never an expression the grammar admits "
                + "in a typed position of its own — the probe does not parse",
                Subject("b: Boolean", "true", "false", "(x => x)"),
                "not-spellable"),
            ["FieldAssignment"] = new("declined",
                "a `with`/construct child. The WithExpr and ConstructExpr cases type the whole "
                + "expression, never an individual assignment, and the grammar admits none on "
                + "its own — the probe does not parse",
                Subject("b: Boolean", "true", "false", "(Enabled: b)"),
                "not-spellable"),
            ["ItExpr"] = new("declined",
                "the verify subject keyword. UNSAFE, and filed rather than argued away: "
                + "`match it(x)` inside a verify row IS analysis-clean and DOES emit CS8510 "
                + "(the probe below, committed broken). It is not fixed here because "
                + "ManifestEmitter rewrites with no module set, so this pass cannot determine "
                + "whether the emitted call is wrapped in Result<,> or DomainOutcome<> — and a "
                + "WRONG annotation drops a fallback the switch needs, which is strictly worse "
                + "than a missing one. Tracked by #651",
                "module App\n\n"
                + "pure Flip(b: Boolean): Boolean\n"
                + "  verify \"it in a match subject\" {\n"
                + "    (match it(true) { true => false\n      false => true }) == true\n"
                + "  }\n"
                + "{\n  return !b;\n}\n",
                "invariant-violation CS8510"),
        };

    /// <summary>
    /// The gate. The kinds are read out of the EMITTER, so a new expression kind
    /// arrives here automatically instead of waiting for a reviewer to notice it
    /// is missing from the resolver.
    /// </summary>
    [Fact]
    public void EveryExpressionKindTheEmitterLowers_IsTypedOrDeclinedWithAReason()
    {
        var lowered = EmitterExpressionKinds();

        // Non-vacuity: if the IL read ever stops seeing the switch, the derived
        // set collapses and this fails loudly instead of the assertion below
        // passing over an empty axis.
        Assert.Contains("MatchExpr", lowered);
        Assert.Contains("IndexExpr", lowered);
        Assert.Contains("ItExpr", lowered);
        Assert.True(lowered.Count >= 20, $"Derived only {lowered.Count} expression kinds from the emitter.");

        var unclassified = lowered.Where(k => !Kinds.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(unclassified.Count == 0,
            "Expression kind(s) ExpressionEmitter.Emit lowers have no entry in Kinds. The resolver "
            + "must either TYPE them (add a case plus a probe that emits clean) or DECLINE them "
            + "with a reason and a probe pinning what an undetermined subject of that kind does — "
            + "declining by OMISSION is what four review rounds each found one instance of: "
            + string.Join(", ", unclassified));

        var stale = Kinds.Keys.Where(k => !lowered.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "Kinds classifies node kind(s) the emitter no longer lowers as an expression — a "
            + "reason must not outlive the position it excuses: " + string.Join(", ", stale));
    }

    public static TheoryData<string> Cells()
    {
        var data = new TheoryData<string>();
        foreach (var name in Kinds.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Probe_MatchesItsExpectedClassification(string kind)
    {
        var cell = Kinds[kind];

        if (cell.Expected == "not-spellable")
        {
            var failure = Record.Exception(() => TrulicParser.Parse(cell.Probe));
            Assert.True(failure is ParseException,
                $"'{kind}' is classified not-spellable, but its probe parsed. If the grammar now "
                + "admits it in a typed position, the kind needs a real classification — a decline "
                + $"resting on inexpressibility is only as good as this assertion.\n{cell.Reason}");
            return;
        }

        var module = TrulicParser.Parse(cell.Probe);
        var match = Descend(module).OfType<MatchExpr>().FirstOrDefault();
        Assert.True(match is not null, $"'{kind}' probe contains no `match`.");

        // The probe must actually exercise the kind. Containment rather than
        // identity, because some kinds are load-bearing one hop up: a `with`
        // result is never itself Boolean, so its type decides a FIELD HOP off it.
        var inSubject = Descend(match!.Subject).Select(n => n.GetType().Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(inSubject.Contains(kind),
            $"'{kind}' probe's match subject contains no node of that kind — the cell would pass "
            + $"for a reason unrelated to its claim. Subject holds: {string.Join(", ", inSubject.OrderBy(n => n, StringComparer.Ordinal))}");

        var outcome = InvariantClassifier.ClassifySources([("App.trulic", cell.Probe)]);
        var parts = cell.Expected.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"'{kind}' is '{outcome.Render()}' but expected '{cell.Expected}'.\n{cell.Reason}\n{outcome.Detail}");
        Assert.Equal(
            parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToArray(),
            outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The SAFETY half of a decline, asserted rather than argued. An
    /// undetermined subject is only harmless when no pair of literal patterns
    /// can exhaust its emitted C# type — otherwise the emitter appends its
    /// <c>_ =&gt; throw</c> fallback to an already-closed switch and Roslyn
    /// refuses the program (CS8510), which is #602 itself. A declined kind whose
    /// probe DOES reach that must be named here against the issue tracking it,
    /// so an unsafe decline is loud instead of buried in a reason string.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> UnsafeDeclines =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ItExpr"] = "#651",
        };

    [Fact]
    public void DecliningIsSafe_ExceptWhereAnIssueSaysOtherwise()
    {
        var reached = Kinds
            .Where(k => k.Value.Classification == "declined"
                && k.Value.Expected.Contains("CS8510", StringComparison.Ordinal))
            .Select(k => k.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(UnsafeDeclines.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), reached.ToArray());

        // Non-vacuity in the other direction: a declined kind listed as unsafe
        // whose probe stopped reaching CS8510 has been FIXED, and its entry must
        // be retired rather than left to excuse a kind that no longer needs it.
        foreach (var (kind, issue) in UnsafeDeclines)
        {
            Assert.True(Kinds[kind].Classification == "declined",
                $"'{kind}' is no longer declined; retire its {issue} entry.");
            Assert.True(Kinds[kind].Reason.Contains(issue.TrimStart('#'), StringComparison.Ordinal),
                $"'{kind}' is an UNSAFE decline but its reason does not name {issue}.");
        }
    }

    [Fact]
    public void EveryCell_CarriesAReasonAndAKnownClassification()
    {
        foreach (var (kind, cell) in Kinds)
        {
            Assert.True(cell.Classification is "typed" or "declined", $"'{kind}' has an unknown classification.");
            Assert.True(cell.Reason.Length >= 40,
                $"'{kind}' has no substantive reason. A one-word reason is an allow-list entry "
                + "wearing a justification, which is the thing this gate exists to prevent.");
        }
    }

    // ---- deriving the axis from the emitter ---------------------------------

    private static IEnumerable<AstNode> Descend(AstNode node)
    {
        yield return node;
        foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0) continue;
            object? value;
            try { value = property.GetValue(node); }
            catch (TargetInvocationException) { continue; }
            if (value is AstNode child)
            {
                foreach (var d in Descend(child)) yield return d;
            }
            else if (value is System.Collections.IEnumerable sequence and not string)
            {
                foreach (var item in sequence)
                    if (item is AstNode element)
                        foreach (var d in Descend(element)) yield return d;
            }
        }
    }

    /// <summary>
    /// The <see cref="AstNode"/> kinds <c>ExpressionEmitter.Emit</c> type-tests,
    /// read from its IL so the axis tracks the actual switch rather than a
    /// hand-maintained mirror — the same technique the binder's convergence
    /// gates use.
    /// </summary>
    private static HashSet<string> EmitterExpressionKinds()
    {
        var emitter = typeof(Trulic.Compiler.CodeGen.ExpressionEmitter);
        var emit = emitter
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Single(m => m.Name == "Emit"
                && m.GetParameters().Length == 1
                && m.GetParameters()[0].ParameterType == typeof(AstNode));

        var il = emit.GetMethodBody()?.GetILAsByteArray() ?? [];
        var module = emit.Module;
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (op, token) in WalkIl(il))
        {
            if (op != OpCodes.Isinst && op != OpCodes.Castclass) continue;
            var type = module.ResolveType(token);
            if (typeof(AstNode).IsAssignableFrom(type)) kinds.Add(type.Name);
        }
        return kinds;
    }

    // Minimal but sound IL walk: each instruction's opcode plus, for
    // token-carrying instructions, its operand — skipping every operand by the
    // exact width the runtime's OpCode metadata reports, so a token byte is
    // never mistaken for an opcode.
    private static IEnumerable<(OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var first = il[pos++];
            var op = first == 0xFE ? TwoByteOps[il[pos++]] : OneByteOps[first];
            var token = 0;
            var size = OperandSize(op.OperandType, il, pos);
            if (size == 4 && Emits4ByteToken(op.OperandType))
                token = BitConverter.ToInt32(il, pos);
            pos += size;
            yield return (op, token);
        }
    }

    private static bool Emits4ByteToken(OperandType t) => t is
        OperandType.InlineType or OperandType.InlineField or OperandType.InlineMethod
        or OperandType.InlineTok or OperandType.InlineString or OperandType.InlineSig;

    private static int OperandSize(OperandType type, byte[] il, int pos) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI
            or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString
            or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, pos)),
        _ => throw new NotSupportedException($"Unhandled operand type {type}."),
    };

    private static readonly Dictionary<byte, OpCode> OneByteOps = BuildOpcodeMap(twoByte: false);
    private static readonly Dictionary<byte, OpCode> TwoByteOps = BuildOpcodeMap(twoByte: true);

    private static Dictionary<byte, OpCode> BuildOpcodeMap(bool twoByte)
    {
        var map = new Dictionary<byte, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            var value = (ushort)op.Value;
            if (((value & 0xFF00) == 0xFE00) != twoByte) continue;
            map[(byte)(value & 0xFF)] = op;
        }
        return map;
    }
}
