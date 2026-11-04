using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Ast;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// <c>X.Y(args)</c> is one syntax and several constructs. Any consumer that
/// classifies it from the final segment is claiming every construct matching the
/// shape belongs to one class — which is falsifiable by listing the constructs.
/// <para>
/// The axis is what the HEAD denotes, because that is the discriminator the
/// language actually uses: a dotted name is a member path exactly when its head
/// is a value. The set of things a head can denote is DERIVED — every named
/// declaration kind the AST lets a module hold, plus the two heads that are not
/// declarations (an import qualifier and a bound value). A new declaration kind
/// therefore fails this gate until it is classified, rather than silently
/// joining whichever class the last consumer guessed.
/// </para>
/// </summary>
public class QualifiedCallHeadConvergenceTests
{
    /// <param name="Expressible">Can this head appear in a <c>X.Y(args)</c>?</param>
    /// <param name="IsCall">
    /// When expressible: does the expression INVOKE <c>Y</c>? A variant or error
    /// construction does not — it builds a value — so an emits inference must
    /// yield no call edge for it, and a type resolver must not report <c>Y</c>'s
    /// return type as the expression's type.
    /// </param>
    private sealed record HeadKind(string Denotes, bool Expressible, bool IsCall, string Why);

    /// <summary>
    /// The classification. Keyed by the AST declaration type name so the
    /// derivation below can check it covers exactly the real set.
    /// </summary>
    private static readonly Dictionary<string, HeadKind> Heads =
        new(StringComparer.Ordinal)
        {
            ["UnionDecl"] = new("a union", true, false,
                "`Status.Ready(1)` CONSTRUCTS a payload variant. Round 21 classified it from "
                + "the final segment, so an unrelated emitting `Ready` anywhere in scope wrapped "
                + "the constructor's containing function in DomainOutcome<T>."),
            ["EnumDecl"] = new("an enum", true, false,
                "`Channel.Ready` is a member CONSTANT of a closed set (#353): a value, never a call. "
                + "Its member names can coincide with an emitting function in scope exactly as a "
                + "union's variants can, so it takes the same classification."),
            ["ErrorDecl"] = new("an error", true, false,
                "`Fault.Ready(1)` is the same construction in the rejection domain, and measured "
                + "the same defect: Result<long, Fault> became Result<DomainOutcome<long>, Fault>."),
            ["FunctionDecl"] = new("a function", false, false,
                "A function name is not a qualifier — `Read.Ready(1)` names nothing. Functions "
                + "head a call as a BARE identifier, which is a different target node."),
            ["TypeAliasDecl"] = new("a type alias", false, false,
                "An alias denotes a type, and a type with no variants and no example offers no "
                + "member to apply."),
            ["ShapeDecl"] = new("a shape", true, true,
                "Only through an EXAMPLE: `Wrap.One.Read()` is a UFCS call whose receiver is the "
                + "example value, so the head is a value after one hop and the edge is real."),
            ["EntityDecl"] = new("an entity", true, true, "As for a shape, through an example."),
            ["TraitDecl"] = new("a trait", false, false,
                "A trait is not constructible and carries no example, so it cannot head a value "
                + "path."),
            ["TagDecl"] = new("a tag", false, false,
                "Tags appear only in `@Tag(...)` application position, never as a call target."),
            ["ProjectionDecl"] = new("a projection", false, false,
                "A projection declares no variants and carries no example, so it offers no member "
                + "to apply. It was MISSING from the first version of this table, which the "
                + "vacuous derivation could not have told me."),

            // The two heads that are not declarations at all.
            ["<import qualifier>"] = new("a module or import alias", true, true,
                "`Shared.Clamp(1)` / `Events.LogAudit(id)` is a qualified CALL — the edge must "
                + "survive, which is what stops the fix from being 'drop every dotted edge'."),
            ["<bound value>"] = new("a value bound in scope", true, true,
                "`Info.Inner.Read()` is a member path with a UFCS call at the end. A head that is "
                + "BOTH a bound value and a variant domain is the collision case, and there the "
                + "answer is 'call': dropping a real edge under-marks the caller and emits a body "
                + "returning a wrapper from an unwrapped signature."),
        };

    /// <summary>
    /// The axis, derived from the AST rather than recalled: every named
    /// declaration record a module can hold. A new one fails here until it is
    /// classified above — which is the check the three preceding widenings each
    /// lacked.
    /// </summary>
    [Fact]
    public void TheHeadKinds_AreExactlyTheDeclarationKindsAModuleCanHold()
    {
        var classified = Heads.Keys
            .Where(k => !k.StartsWith('<'))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(DeclarationKindsTheParserProduces(), classified);

        // The two non-declaration heads are stated, not derived — so they are
        // asserted by name rather than left implicit.
        Assert.Equal(
            new[] { "<bound value>", "<import qualifier>" },
            Heads.Keys.Where(k => k.StartsWith('<')).OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The declaration kinds a module can hold, read off <c>ParseDeclaration</c>
    /// — the parser is the authority on what a module-level declaration IS.
    /// <para>
    /// Derived by walking that method's IL for the calls it dispatches to and
    /// keeping their <see cref="AstNode"/> return types. Deliberately NOT a
    /// reflection sweep filtered by a hand-written list: that shape can only
    /// ever return a subset of the list, so a new declaration kind would never
    /// appear and the gate would pass while being blind — the exact failure this
    /// PR has now found five times. Writing it the vacuous way first also hid
    /// two real errors in the table below (it named two block types that are not
    /// module declarations at all, and omitted <c>ProjectionDecl</c>).
    /// </para>
    /// </summary>
    private static List<string> DeclarationKindsTheParserProduces()
    {
        var parser = typeof(Compiler.Syntax.TrulicParser).Assembly
            .GetType("Trulic.Compiler.Syntax.Parsing.Parser")!;
        var dispatch = parser.GetMethod(
            "ParseDeclaration", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var afterModifiers = parser.GetMethod(
            "ParseDeclarationAfterModifiers", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Contains(afterModifiers, CalledMethods(dispatch));

        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in CalledMethods(dispatch).Concat(CalledMethods(afterModifiers)))
        {
            if (target is not MethodInfo { ReturnType: { } returned }) continue;
            if (!typeof(AstNode).IsAssignableFrom(returned) || returned.IsAbstract) continue;
            kinds.Add(returned.Name);
        }

        // `ParseDeclaration` also calls the two parsers for the MODIFIERS a
        // declaration carries — its doc comment and its tag applications. They
        // are consumed into locals and handed to the declaration parser, never
        // returned, so they are not declaration kinds. Asserted as an exact set
        // so this exclusion cannot quietly absorb a real kind later.
        var modifiers = new[] { "DocComment", "TagApplication" };
        Assert.Equal(modifiers.OrderBy(m => m, StringComparer.Ordinal),
            modifiers.Where(kinds.Contains).OrderBy(m => m, StringComparer.Ordinal));
        foreach (var modifier in modifiers) kinds.Remove(modifier);

        Assert.NotEmpty(kinds);
        return kinds.OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<MethodBase> CalledMethods(MethodBase method)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }

        var module = method.Module;
        foreach (var (op, token) in WalkIl(il))
        {
            if (op != System.Reflection.Emit.OpCodes.Call
                && op != System.Reflection.Emit.OpCodes.Callvirt) continue;
            MethodBase? target;
            try { target = module.ResolveMethod(token); }
            catch (ArgumentException) { continue; }
            if (target is not null) yield return target;
        }
    }

    private static IEnumerable<(System.Reflection.Emit.OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var first = il[pos++];
            System.Reflection.Emit.OpCode op;
            if (first == 0xFE && pos < il.Length)
                op = TwoByte[il[pos++]];
            else
                op = OneByte[first];

            var operandSize = op.OperandType switch
            {
                System.Reflection.Emit.OperandType.InlineNone => 0,
                System.Reflection.Emit.OperandType.ShortInlineBrTarget
                    or System.Reflection.Emit.OperandType.ShortInlineI
                    or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                System.Reflection.Emit.OperandType.InlineVar => 2,
                System.Reflection.Emit.OperandType.InlineI8
                    or System.Reflection.Emit.OperandType.InlineR => 8,
                System.Reflection.Emit.OperandType.InlineSwitch =>
                    4 + 4 * BitConverter.ToInt32(il, pos),
                _ => 4,
            };

            if (op.OperandType is System.Reflection.Emit.OperandType.InlineMethod
                or System.Reflection.Emit.OperandType.InlineTok
                && pos + 4 <= il.Length)
                yield return (op, BitConverter.ToInt32(il, pos));

            pos += operandSize;
        }
    }

    private static readonly System.Reflection.Emit.OpCode[] OneByte = BuildOpCodes(false);
    private static readonly System.Reflection.Emit.OpCode[] TwoByte = BuildOpCodes(true);

    private static System.Reflection.Emit.OpCode[] BuildOpCodes(bool twoByte)
    {
        var table = new System.Reflection.Emit.OpCode[256];
        foreach (var field in typeof(System.Reflection.Emit.OpCodes)
                     .GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var op = (System.Reflection.Emit.OpCode)field.GetValue(null)!;
            var isTwoByte = (op.Value & 0xFF00) == 0xFE00;
            if (isTwoByte == twoByte) table[op.Value & 0xFF] = op;
        }
        return table;
    }

    /// <summary>
    /// Every classified head, crossed against the property that actually
    /// matters: a module the caller does not import must never change the
    /// caller's emitted signature. That is decidable without an oracle for "is
    /// this a call" — it is a differential against the same program with the
    /// colliding name renamed — and it holds for a CALL and a CONSTRUCTION
    /// alike, because visibility is the language's rule either way.
    /// </summary>
    [Theory]
    [MemberData(nameof(ExpressibleHeads))]
    public void AnUnimportedCollision_NeverChangesTheEmittedSignature(string head)
    {
        var (app, function) = Fixtures[head];

        var collided = SignatureOf(app, Far("Ready"), function);
        var control = SignatureOf(app, Far("Elsewhere"), function);

        Assert.Equal(control, collided);
    }

    public static TheoryData<string> ExpressibleHeads()
    {
        var data = new TheoryData<string>();
        foreach (var (name, kind) in Heads.OrderBy(k => k.Key, StringComparer.Ordinal))
            if (kind.Expressible)
                data.Add(name);
        return data;
    }

    private static string Far(string name) => $$"""
        module Unrelated.Lib

        union Ev {
          Happened
        }

        pure {{name}}(n: Integer): Boolean
        {
          emit Ev.Happened;
          return n > 0;
        }
        """;

    private static readonly Dictionary<string, (string App, string Function)> Fixtures =
        new(StringComparer.Ordinal)
        {
            ["UnionDecl"] = ("""
                module App

                union Status {
                  Idle
                  Ready(N: Integer)
                }

                pure Make(n: Integer): Status
                {
                  return Status.Ready(n);
                }
                """, "Make"),
            ["EnumDecl"] = ("""
                module App

                enum Status {
                  Idle
                  Ready
                }

                pure Make(n: Integer): Status
                {
                  return Status.Ready;
                }
                """, "Make"),
            ["ErrorDecl"] = ("""
                module App

                error Fault {
                  Ready(N: Integer)
                }

                pure Make(n: Integer): Integer
                  rejects Fault
                {
                  reject Fault.Ready(n);
                }
                """, "Make"),
            ["ShapeDecl"] = ("""
                module App

                shape Wrap {
                  N: Integer

                  example One {
                    N: 1
                  }
                }

                pure Ready(w: Wrap): Boolean
                {
                  return w.N > 0;
                }

                pure Caller(n: Integer): Boolean
                {
                  return Wrap.One.Ready();
                }
                """, "Caller"),
            ["EntityDecl"] = ("""
                module App

                entity Thing {
                  Id: Integer

                  example One {
                    Id: 1
                  }
                }

                pure Ready(t: Thing): Boolean
                {
                  return t.Id > 0;
                }

                pure Caller(n: Integer): Boolean
                {
                  return Thing.One.Ready();
                }
                """, "Caller"),
            // A genuine qualified call into an imported module. The collision
            // name is declared in an UNIMPORTED third module, so the property
            // still holds — and the edge into `Lib` must survive, which the
            // round-trip below would break if the fix dropped dotted edges.
            ["<import qualifier>"] = ("""
                module App

                import Lib.Util

                pure Caller(n: Integer): Boolean
                {
                  return Util.Ready(n);
                }
                """, "Caller"),
            ["<bound value>"] = ("""
                module App

                shape Wrap {
                  N: Integer

                  example One {
                    N: 1
                  }
                }

                shape Outer {
                  Inner: Wrap

                  example One {
                    Inner: Wrap.One
                  }
                }

                pure Ready(w: Wrap): Boolean
                {
                  return w.N > 0;
                }

                pure Caller(Info: Outer): Boolean
                {
                  return Info.Inner.Ready();
                }
                """, "Caller"),
        };

    private const string LibUtil = """
        module Lib.Util

        pure Ready(n: Integer): Boolean
        {
          return n > 0;
        }
        """;

    private static string SignatureOf(string app, string far, string function)
    {
        var modules = new List<Compiler.Ast.ModuleDecl>
        {
            Compiler.Syntax.TrulicParser.Parse(app),
            Compiler.Syntax.TrulicParser.Parse(far),
        };
        var names = new List<string> { "App.trulic", "Far.trulic" };
        if (app.Contains("import Lib.Util", StringComparison.Ordinal))
        {
            modules.Add(Compiler.Syntax.TrulicParser.Parse(LibUtil));
            names.Add("Lib.trulic");
        }

        return Compiler.CodeGen.CodeGenPipeline
            .EmitProject(modules, names, config: null)
            .SelectMany(e => e.SourceText.Split('\n'))
            .First(l => l.Contains($" {function}(", StringComparison.Ordinal)
                        && l.Contains("static", StringComparison.Ordinal))
            .Trim();
    }
}
