namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An unannotated <c>let</c> over a list or a <c>Some</c> of a generic construction holds its
/// instance (§3.15.3), so the host compiles each use of its name as it compiles the program with
/// the type written on the <c>let</c>: in a list, a <c>Some</c>, a field, <c>==</c>, a branch, an
/// <c>add</c>, a callback and a binder. Each cell's rows pass, and so do the rows of its annotated
/// program.
/// </summary>
public partial class ValueSlotTypingE2ETests
{
    private const string BoxIntegers = ": List<Box<Integer>>";

    private const string BoxOption = ": Option<Box<Integer>>";

    public static TheoryData<string, string, string> GenericLetCells => new()
    {
        { "let q@T = [Box { V: n }]; let z = Some(q); return match z { Some(l) => l.Length, None => 0 };", BoxIntegers, "(3, true) == 1" },
        { "let q@T = [Box { V: n }]; let w = W { X: q }; return w.X.map(x => x.V).fold(0, acc => x => acc + x);", BoxIntegers, "(3, true) == 3" },
        { "let q@T = [Box { V: n }]; let z = [q, q]; return z.Length;", BoxIntegers, "(3, true) == 2" },
        { "let q@T = [Box { V: n }]; let z = [q, [Box { V: 2 }]]; return z.Length;", BoxIntegers, "(3, true) == 2" },
        { "let q@T = [Box { V: n }]; return if (q == [Box { V: 1 }]) { 1 } else { 2 };", BoxIntegers, "(1, true) == 1|(3, true) == 2" },
        { "let q@T = [Box { V: n }]; let z = if (b) { q } else { [] }; return z.Length;", BoxIntegers, "(3, true) == 1|(3, false) == 0" },
        { "let q@T = Some(Box { V: n }); let z = if (b) { q } else { None }; return match z { Some(x) => x.V, None => 0 };", BoxOption, "(3, true) == 3|(3, false) == 0" },
        { "let q@T = Some(Box { V: n }); let z = if (b) { q } else { Some(Box { V: 0 }) }; return match z { Some(x) => x.V, None => 9 };", BoxOption, "(3, true) == 3|(3, false) == 0" },
        { "let q@T = [Box { V: n }]; return q.add(Box { V: n }).map(x => x.V).Length;", BoxIntegers, "(3, true) == 2" },
        { "let q@T = [Box { V: n }]; return q.fold(0, acc => x => acc + x.V);", BoxIntegers, "(3, true) == 3" },
        { "let q@T = [Box { V: n }]; return match q.get(0) { Some(x) => x.V, None => 0 };", BoxIntegers, "(3, true) == 3" },
        { "let z@T = if (b) { [Box { V: n }] } else { [] }; return z.fold(0, acc => x => acc + x.V);", BoxIntegers, "(3, true) == 3|(3, false) == 0" },
        { "let z@T = match n { 3 => [Box { V: n }], _ => [] }; return z.map(x => x.V).Length;", BoxIntegers, "(3, true) == 1|(2, true) == 0" },
        { "let q = [Box { V: n }]; let z@T = if (b) { q } else { [] }; return z.map(x => x.V).fold(0, acc => x => acc + x);", BoxIntegers, "(3, true) == 3|(3, false) == 0" },
        { "let z@T = if (b) { Some(Box { V: n }) } else { None }; return match z { Some(x) => x.V, None => 0 };", BoxOption, "(3, true) == 3|(3, false) == 0" },
    };

    [Theory]
    [MemberData(nameof(GenericLetCells))]
    public void ALetOverAGenericConstruction_CompilesAndItsRowsPass_AsItsAnnotatedProgram(string body, string annotation, string rows)
    {
        AssertRowsPass(GenericLetModule(body.Replace("@T", "", StringComparison.Ordinal), rows));
        AssertRowsPass(GenericLetModule(body.Replace("@T", annotation, StringComparison.Ordinal), rows));
    }

    private static string GenericLetModule(string body, string rows) =>
        "module Test.GenericLet\nshape Box<T> { V: T }\nshape W<T> { X: T }\npure F(n: Integer, b: Boolean): Integer\n"
        + string.Concat(rows.Split('|').Select((row, i) => $"  verify \"row{i}\" {{ {row} }}\n"))
        + $"{{ {body} }}\n";
}
