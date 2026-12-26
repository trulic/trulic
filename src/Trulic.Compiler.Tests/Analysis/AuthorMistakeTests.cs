using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>Mistakes in a module that a Trulic diagnostic must report. Without one, the author gets an error of the C#
/// compiler about generated code.</summary>
public sealed class AuthorMistakeTests
{
    /// <summary>The declarations that each case can use.</summary>
    private const string Declarations = """
        module Test.Mistakes

        error Problem { Low, Short(Length: Integer) }
        enum Color { Red, Blue }
        union Status { Open, Shut, Paid(By: String) }
        trait Named { Name: String }
        trait Priced { Price: Integer }
        type Weight: Integer
          check value > 0 rejects "positive"
        shape Item { Count: Integer, Text: String }
        shape Box { Item: Item, Status: Status, Color: Color, Owner: Option<String> }
        union Held(Item) { Nothing }

        pure Twice(n: Integer): Integer {
          return n * 2

          verify "twice" { (1) == 2 }
        }

        pure Stored(n: Integer): Box {
          return Box { Item: Item { Count: n, Text: "a" }, Status: Open, Color: Color.Red, Owner: None }

          verify "stored" { (1) is { Item.Count: 1 } }
        }


        """;

    private static string Returns(string type, string value) =>
        $"pure F(n: Integer): {type} {{\n  return {value}\n}}";

    private static string Matches(string type, string pattern) =>
        $"pure F(x: {type}): Integer {{\n  return match x {{\n    {pattern} => 1\n    _ => 2\n  }}\n}}";

    private static string MatchesBoth(string number, string flag) =>
        $"pure F(x: Integer, y: Boolean): Integer {{\n  return match (x, y) {{\n    ({number}, {flag}) => 1\n    (_, _) => 2\n  }}\n}}";

    private static string Row(string expected) =>
        $"pure F(n: Integer): Box {{\n  return Stored(n)\n\n  verify \"row\" {{ (1) is {{ {expected} }} }}\n}}";

    private static string Entity(string transitions) =>
        $"entity Order {{\n  Id: Integer\n  Status: Status\n  Note: String\n\n  transitions on Status {{\n{transitions}\n  }}\n}}";

    private static string Generic(string transitions) =>
        $"entity Crate<T> {{\n  Id: Integer\n  Value: T\n  Status: Status\n\n  transitions on Status {{\n{transitions}\n  }}\n}}";

    private const string Go = "Go(Order { Id: 1, Status: Open, Note: \"\" })";

    public static TheoryData<string, string, string> Mistakes => new()
    {
        // Constructions without a name take their type from the slot.
        { Returns("Item", "{ Count: n }"), DiagnosticCodes.ConstructionMissingField, "does not assign field 'Text'" },
        { Returns("Item", "{ Count: n, Text: \"a\", Size: 1 }"), DiagnosticCodes.InvalidFieldAccess, "'Size'" },
        { Returns("Item", "{ Count: Color.Red, Text: \"a\" }"), DiagnosticCodes.DeclaredTypeMismatch, "by field 'Count' of 'Item'" },
        { "const Limit: Weigth = 1", DiagnosticCodes.UndefinedType, "'Weigth'" },
        { Returns("Item", "Item { \"Count\": n }"), DiagnosticCodes.UnexpectedToken, "not the entries of a map" },
        { Returns("Status", "Status.Open { \"Count\": n }"), DiagnosticCodes.UnexpectedToken, "not the entries of a map" },

        // Values at a slot of another type.
        { Returns("Weight", "Date(\"2024-01-01\")"), DiagnosticCodes.ScalarSlotTypeMismatch, "`Weight`" },
        { "pure F(n: Integer): Integer {\n  let w: Weight = Bytes.FromHex(\"01\")\n  return w + n\n}", DiagnosticCodes.ScalarSlotTypeMismatch, "`Bytes`" },
        { "const Heavy: Weight = Bytes.FromHex(\"01\")", DiagnosticCodes.ScalarSlotTypeMismatch, "`Bytes`" },
        { Returns("Integer", "Locale.Turkic"), DiagnosticCodes.ScalarSlotTypeMismatch, "`Locale`" },
        { Returns("Integer", "DaylightSavingFault.SkippedByDaylightSaving"), DiagnosticCodes.DeclaredTypeMismatch, "a case of a built-in error" },
        { Returns("CalendarDuration", "CalendarDuration.Days(\"a\")"), DiagnosticCodes.ScalarSlotTypeMismatch, "`\"a\"` is `String`" },
        { "pure F(n: Integer): Integer rejects DaylightSavingFault.SkippedByDaylightSaving {\n  reject DaylightSavingFault.SkippedByDaylightSaving(1)\n}", DiagnosticCodes.PositionalVariantArity, "'DaylightSavingFault.SkippedByDaylightSaving' has no payload" },
        { Returns("Held", "Held.Item"), DiagnosticCodes.TypeNotInferred, "the case that holds a `Item`" },
        { "shape Answer { Value: Result<Uuid, String> }\n" + Returns("Answer", "Answer { Value: Status.Open }"), DiagnosticCodes.DeclaredTypeMismatch, "`Result<Uuid, String>`" },
        { "shape Answer { Value: Result<Uuid, String> }\n" + Returns("Answer", "Answer { Value: [1] }"), DiagnosticCodes.ScalarSlotTypeMismatch, "`Result<Uuid, String>`" },
        { "shape Answer { Fault: ExternFault }\n" + Returns("Answer", "Answer { Fault: n }"), DiagnosticCodes.DeclaredTypeMismatch, "`Integer` cannot fill the `ExternFault` slot" },
        { "pure F(rs: List<Result<Integer, Problem>>): List<List<Result<Integer, Problem>>> {\n  return rs\n}", DiagnosticCodes.DeclaredTypeMismatch, "`List<Result<Integer, Problem>>` cannot fill" },
        { "pure F(ns: List<Integer>): Boolean {\n  return ns.fold(true, (acc, n) => Color.Red)\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Color` cannot fill the `Boolean` slot" },
        { "pure F(items: List<Item>): List<Named> {\n  return items\n}", DiagnosticCodes.DeclaredTypeMismatch, "`List<Item>` cannot fill" },

        // A text that names no value of its slot.
        { Returns("Date", "\"09:30\""), DiagnosticCodes.ScalarLiteralNamesNoValue, "written as `yyyy-MM-dd`" },
        { Returns("Date", "\"January 2\""), DiagnosticCodes.ScalarLiteralNamesNoValue, "written as `yyyy-MM-dd`" },
        { Returns("Time", "\"2026-01-20\""), DiagnosticCodes.ScalarLiteralNamesNoValue, "written as `HH:mm` or `HH:mm:ss`" },
        { "pure F(ns: List<Integer>): List<Instant> {\n  return ns.map(n => \"bad\")\n}", DiagnosticCodes.InstantLiteralWithoutOffset, "\"bad\"" },
        { "pure F(ns: List<Integer>): Uuid {\n  return ns.fold(\"bad\", (id, n) => id)\n}", DiagnosticCodes.ScalarLiteralNamesNoValue, "\"bad\"" },
        { Returns("Map<String, Duration>", "Map<String, Duration> { \"a\": \"bad\" }"), DiagnosticCodes.DurationLiteralNotADuration, "\"bad\"" },
        { "union Slot<T> { Full(V: T), Empty }\n" + Returns("Slot<LocalDateTime>", "Slot.Full(\"bad\")"), DiagnosticCodes.ZonedDateTimeLiteral, "\"bad\"" },

        // Arithmetic over a value that is no number.
        { Returns("Integer", "n + Color.Red"), DiagnosticCodes.UndefinedScalarArithmetic, "`Integer + Color`" },
        { Returns("Integer", "Item { Count: 1, Text: \"\" } * n"), DiagnosticCodes.UndefinedScalarArithmetic, "`Item`" },
        { "pure F(n: Integer, item: Item): Rational {\n  return n / item\n}", DiagnosticCodes.UndefinedScalarArithmetic, "`Integer / Item`" },
        { Returns("Rational", "n / missing"), DiagnosticCodes.UndefinedSymbol, "'missing'" },
        { "shape Hold<T> {\n  Value: T\n  check Value.Size > 0 rejects \"bad\"\n}", DiagnosticCodes.UndeclaredMember, "'Size'" },

        // Equality between two types that do not convert to each other.
        { "pure F(a: Result<Integer, Problem>, b: Result<Integer, Item>): Boolean {\n  return a == b\n}", DiagnosticCodes.DeclaredTypeMismatch, "is not an equality this language defines" },
        { "pure F(a: List<Named>, b: List<Status>): Boolean {\n  return a == b\n}", DiagnosticCodes.DeclaredTypeMismatch, "is not an equality this language defines" },
        { "pure F(fault: ExternFault, n: Integer): Boolean {\n  return fault != n\n}", DiagnosticCodes.DeclaredTypeMismatch, "`ExternFault != Integer` is not an equality" },
        { "pure F(held: Held, item: Item): Boolean {\n  return item == held\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Item` fills the `Item` case of `Held`, and an equality converts neither operand" },
        { "pure F(held: Held, item: Item): Boolean {\n  return held != item\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Item` fills the `Item` case of `Held`, and an equality converts neither operand" },

        // Patterns over a type that declares no cases.
        { Matches("Result<Integer, Problem>", "Low"), DiagnosticCodes.ForeignUnionVariantPattern, "declares no variants" },
        { Matches("Result<Integer, Problem>", "Problem.Low"), DiagnosticCodes.QualifiedPatternOverNonUnion, "'Problem.Low'" },
        { Matches("Result<Integer, Problem>", "1"), DiagnosticCodes.LiteralPatternTypeMismatch, "`Result<Integer, Problem>`" },
        { Matches("Named", "Open"), DiagnosticCodes.ForeignUnionVariantPattern, "declares no variants" },
        { Matches("Named", "Color.Red"), DiagnosticCodes.QualifiedPatternOverNonUnion, "'Color.Red'" },
        { Matches("Option<Integer>", "Status.Open"), DiagnosticCodes.QualifiedPatternOverNonUnion, "whose type is an Option" },
        { Matches("List<Integer>", "Status.Open"), DiagnosticCodes.QualifiedPatternOverNonUnion, "'Status.Open'" },
        { Matches("Integer", "Integer.From(1)"), DiagnosticCodes.QualifiedPatternOverNonUnion, "'Integer.From'" },
        { Matches("Bytes", "Bytes.FromString(\"a\")"), DiagnosticCodes.QualifiedPatternOverNonUnion, "'Bytes.FromString'" },
        { Matches("Uuid", "Uuid.Empty()"), DiagnosticCodes.QualifiedPatternOverNonUnion, "'Uuid.Empty'" },
        { Matches("Option<Integer>", "Some(Integer.From(1))"), DiagnosticCodes.QualifiedPatternOverNonUnion, "'Integer.From'" },

        // Patterns that test a value of a type parameter.
        { "shape Hold<T> {\n  Value: T\n  check match Value { 1 => true\n _ => false } rejects \"bad\"\n}", DiagnosticCodes.LiteralPatternTypeMismatch, "`T` is a type parameter, which could stand for any type" },
        { "shape Hold<T> {\n  Value: T\n  check match Value { > 1 => true\n _ => false } rejects \"bad\"\n}", DiagnosticCodes.LiteralPatternTypeMismatch, "`T` is a type parameter, which could stand for any type" },
        { "shape Hold<T> {\n  Value: T\n  check match Value { Color.Red => true\n _ => false } rejects \"bad\"\n}", DiagnosticCodes.LiteralPatternTypeMismatch, "`T` is a type parameter, which could stand for any type" },
        { "shape Hold<T> {\n  Value: T\n  check match Value { Some(1) => true\n _ => false } rejects \"bad\"\n}", DiagnosticCodes.LiteralPatternTypeMismatch, "`T` is a type parameter, which could stand for any type" },
        { "shape Hold<T> {\n  Value: T\n  check match Value { Item { Count: 1 } => true\n _ => false } rejects \"bad\"\n}", DiagnosticCodes.LiteralPatternTypeMismatch, "`T` is a type parameter, which could stand for any type" },

        // A name that a generated C# type holds for its own members.
        { "pure MistakesFunctions(n: Integer): Integer {\n  return n\n}", DiagnosticCodes.HostMemberName, "holds the functions and constants of module `Test.Mistakes`" },
        { "const MistakesFunctions: Integer = 1", DiagnosticCodes.HostMemberName, "the constant `MistakesFunctions`" },
        { "const Equals: Integer = 1", DiagnosticCodes.HostMemberName, "the constant `Equals` emits a member" },
        { "tag Owner { OwnerAttribute: String }", DiagnosticCodes.HostMemberName, "tag `Owner` emits as the C# class `OwnerAttribute`" },
        { "tag Owner { ToString: String }", DiagnosticCodes.HostMemberName, "the field `ToString` of tag `Owner`" },
        { "shape Crate {\n  N: Integer\n  check N > 0 rejects With\n}", DiagnosticCodes.DuplicateDeclaration, "names the rejection 'With'" },

        // One mistake that two rules read.
        { "pure F(day: DayOfWeek): Boolean {\n  return day == DayOfWeek.Monday(1)\n}", DiagnosticCodes.PositionalVariantArity, "'DayOfWeek.Monday' has no payload" },
        { "pure F(color: Color): Boolean {\n  return color == Color.Red(1)\n}", DiagnosticCodes.EnumMemberApplied, "'Color.Red' is a constant" },
        { "shape Pair<Pair> { Left: Pair }", DiagnosticCodes.DuplicateDeclaration, "a type parameter with its own name" },
        { Entity("init { Id: 1, Status: 1, Note: \"\" }\nGo: Open => Shut"), DiagnosticCodes.DeclaredTypeMismatch, "`Integer` cannot fill the `Status` slot" },

        { Generic("Go: Open => Shut\n with { Value: 1 }"), DiagnosticCodes.DeclaredTypeMismatch, "`T` is a type parameter" },
        { Generic("Go {\n Open => Shut when Value == 1\n Open => Paid(\"a\")\n}"), DiagnosticCodes.DeclaredTypeMismatch, "`T` is a type parameter" },
        { "pure F(m: Map<String, Integer>): List<Integer> {\n  return m.map(kv => kv)\n}", DiagnosticCodes.ScalarSlotTypeMismatch, "Read its `Key` or its `Value`" },
        { "pure F(m: Map<String, Item>): Item {\n  return m.fold(Item { Count: 1, Text: \"\" }, (acc, kv) => kv)\n}", DiagnosticCodes.ScalarSlotTypeMismatch, "Read its `Key` or its `Value`" },
        { Returns("Boolean", "[1] == (0 - 1)"), DiagnosticCodes.MismatchedScalarEquality, "`List<Integer> == Integer`" },
        { "pure F(b: Box): Box {\n  return match b.Status { Paid p => b with { Item.Count: p }\n _ => b }\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Status` cannot fill the `Integer` slot" },
        { "pure F(s: Status): Option<Integer> {\n  return match s { Paid p => Some(p)\n _ => None }\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Option<Status>` cannot fill the `Option<Integer>` slot" },
        { "union Slot<T> { Full(V: T), Empty }\n" + Returns("Slot<Integer>", "Slot.Full([n])"), DiagnosticCodes.ScalarSlotTypeMismatch, "`List<Integer>` cannot fill the `Integer` slot" },
        { "union Slot<T> { Many(V: List<T>), Free }\nshape Desk {\n  Spot: Slot<Integer>\n  transitions on Spot {\n    init { Spot: Slot.Free }\n    Take(i: Item): Free => Many { V: [i] }\n  }\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Item` cannot fill the `Integer` slot" },
        { "type Age: Integer\n  check value > 0 rejects [1]", DiagnosticCodes.ScalarSlotTypeMismatch, "the message of a check of 'Age'" },
        { "pure Read(v: Priced): Integer {\n  return v.Price\n}\npure F(v: Named): Integer {\n  return Read(v)\n}", DiagnosticCodes.TraitConformanceNotDeclared, "A trait declares no traits" },

        // Callbacks.
        { Returns("List<Integer>", "[n].map(Twice)"), DiagnosticCodes.IntrinsicCallTypeMismatch, "write `x => Twice(x)`" },
        { Returns("List<Integer>", "[n].map(5)"), DiagnosticCodes.IntrinsicCallTypeMismatch, "`map` takes a callback" },
        { Returns("Boolean", "[n].any(1)"), DiagnosticCodes.IntrinsicCallTypeMismatch, "`any` takes a callback" },
        { Returns("Boolean", "[n].all(true)"), DiagnosticCodes.IntrinsicCallTypeMismatch, "`all` takes a callback" },
        { Returns("Integer", "Twice(x => x)"), DiagnosticCodes.IntrinsicCallTypeMismatch, "`Twice` takes a value here" },
        { "pure F(n: Integer): Integer rejects Problem.Short {\n  reject Problem.Short(x => x)\n}", DiagnosticCodes.IntrinsicCallTypeMismatch, "`Problem.Short` takes a value here" },

        // Patterns.
        { Matches("Integer", "> 5 && < 10"), DiagnosticCodes.UnexpectedToken, "test the rest in a guard: `_ when n > 5 && n < 10 => …`" },
        { Matches("Integer", "> 5 and < 10"), DiagnosticCodes.UnexpectedToken, "test the rest in a guard" },
        { Matches("Integer", "< 5 || > 10"), DiagnosticCodes.UnexpectedToken, "write one arm for each pattern" },
        { Matches("Integer", "1 or 2"), DiagnosticCodes.UnexpectedToken, "write one arm for each pattern" },
        { Matches("Option<Integer>", "Some(> 5 && < 10)"), DiagnosticCodes.UnexpectedToken, "test the rest in a guard" },
        { Matches("Item", "Item { Count: > 5 && < 10 }"), DiagnosticCodes.UnexpectedToken, "test the rest in a guard" },
        { Matches("Boolean", "!true"), DiagnosticCodes.UnexpectedToken, "write the value that matches" },
        { Matches("Option<Boolean>", "Some(true) or None"), DiagnosticCodes.UnexpectedToken, "write one arm for each pattern, or use a guard" },
        { Matches("Status", "Open or Shut"), DiagnosticCodes.UnexpectedToken, "write one arm for each pattern, or use a guard" },
        { Matches("Status", "Open and Shut"), DiagnosticCodes.UnexpectedToken, "test the rest in a guard" },
        { MatchesBoth("> 5 && < 10", "true"), DiagnosticCodes.UnexpectedToken, "name the test before the `match`, `let within = n > 5 && n < 10`" },
        { MatchesBoth("< 5 || > 10", "true"), DiagnosticCodes.UnexpectedToken, "or name the test before the `match`: `let outside" },
        { MatchesBoth("1", "!true"), DiagnosticCodes.UnexpectedToken, "or name the test before the `match`: `let open" },
        { "pure F(v: Status): Integer {\n  return match v { (1 + 1) => 1\n _ => 2 }\n}", DiagnosticCodes.LiteralPatternTypeMismatch, "the pattern `1 + 1` is `Integer`" },
        { "pure F(v: Integer): Integer {\n  return match v { (0 - 1).Size => 1\n _ => 2 }\n}", DiagnosticCodes.PatternOperandNotConstant, "`(0 - 1).Size`" },
        { "pure F(s: Status): Integer {\n  return match s { None => 1\n _ => 2 }\n}", DiagnosticCodes.UnknownVariantPattern, "name a variant of 'Status'" },

        // The expected value of a row.
        { "pure F(n: Integer): Integer {\n  return n\n\n  verify \"row\" { (1) == 9223372036854775808 }\n}", DiagnosticCodes.IntegerCheckOutOfRange, "9223372036854775808" },
        { "pure F(n: Integer): List<Integer> {\n  return [n]\n\n  verify \"row\" { (1) == [1, \"a\"] }\n}", DiagnosticCodes.ScalarSlotTypeMismatch, "`String`" },
        { "pure F(i: Item): List<Item> {\n  return [i]\n\n  verify \"row\" { (Item { Count: 1, Text: \"\" }) == [Item { Count: 1, Text: \"\" }, Problem.Low] }\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Problem` cannot fill the `Item` slot" },
        { "union Slot<T> { Full(V: T), Empty }\npure F(n: Integer): Slot<Option<Color>> {\n  return Slot.Full(Some(Color.Red))\n\n  verify \"row\" { (1) == Slot.Full(Some(0)) }\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Option<Integer>` cannot fill the `Option<Color>` slot" },
        { Row("Size: > 0"), DiagnosticCodes.InvalidFieldAccess, "'Size' does not exist on 'Box'" },
        { Row("Status: Paid"), DiagnosticCodes.TypeNotInferred, "`Paid` carries a payload" },
        { Row("Owner"), DiagnosticCodes.TypeMismatch, "A predicate in `is { … }`" },
        { Row("match Status { Open => Status, _ => false }"), DiagnosticCodes.DeclaredTypeMismatch, "`Status` cannot fill the `Boolean` slot" },
        { Row("Color: { Text: 1 }"), DiagnosticCodes.MismatchedScalarEquality, "`String == Integer`" },
        { Row("Item.Text.Length: \"a\""), DiagnosticCodes.MismatchedScalarEquality, "`Integer == String`" },
        { Row("Color.Text: > 1"), DiagnosticCodes.UndefinedScalarArithmetic, "`String > Integer`" },

        // Records that are copied.
        { "pure F(v: Named): Named {\n  return v with { Name: \"a\" }\n}", DiagnosticCodes.InvalidFieldAccess, "a trait, whose fields can only be read" },
        { "pure F(b: Box): Box {\n  return b with { Status.By: \"a\" }\n}", DiagnosticCodes.InvalidFieldAccess, "'Status' has no field 'By' to set" },
        { "shape Shelf { Item: Named }\npure F(s: Shelf): Shelf {\n  return s with { Item.Name: \"a\" }\n}", DiagnosticCodes.InvalidFieldAccess, "'Named' has no field 'Name' to set" },
        { "pure F(b: Box): Box {\n  return b with { Item.Count: Color.Red }\n}", DiagnosticCodes.DeclaredTypeMismatch, "`Color` cannot fill the `Integer` slot" },
        { "pure F(b: Box): Box {\n  return b with { Item.Count[0]: 1 }\n}", DiagnosticCodes.InvalidFieldAccess, "'Integer' has no item to set through 'Item.Count[0]'" },
        { "pure F(b: Box): Box {\n  return b with { Item[0].Count: 1 }\n}", DiagnosticCodes.InvalidFieldAccess, "set the field whole, `Item: …`" },
        { "pure F(b: Box): Box {\n  return b with { Owner[0]: \"a\" }\n}", DiagnosticCodes.InvalidFieldAccess, "'Option<String>' has no item to set" },
        { "shape Shelf { Items: List<Item> }\npure F(s: Shelf): Shelf {\n  return s with { Items[\"a\"].Count: 1 }\n}", DiagnosticCodes.ScalarSlotTypeMismatch, "`String` cannot fill the `Integer` slot" },
        { "shape Shelf { Items: List<Item> }\npure F(s: Shelf): Shelf {\n  return s with { Items[0].Count: 9223372036854775808 }\n}", DiagnosticCodes.IntegerCheckOutOfRange, "9223372036854775808" },

        // A call of a value.
        { "pure F(xs: List<Integer>): List<Integer> {\n  return xs(x => x > 1)\n}", DiagnosticCodes.TypeNotInferred, "`xs` is a value, and only a function can be called" },
        { "pure F(xs: List<Integer>): List<Integer> {\n  return xs(x => { if (x > 1) { return x }\n return 0 })\n}", DiagnosticCodes.TypeNotInferred, "`xs` is a value, and only a function can be called" },
        { "pure F(n: Integer): Integer {\n  let once = Twice(n)\n  return once(1)\n}", DiagnosticCodes.TypeNotInferred, "`once` is a value, and only a function can be called" },
        { Returns("Integer", "Twice(1)(2)"), DiagnosticCodes.TypeNotInferred, "`Twice(1)` is a value, and only a function can be called" },
        { "const Limit: Integer = 1\n" + Returns("Integer", "Limit(x => x)"), DiagnosticCodes.TypeNotInferred, "`Limit` names nothing callable here" },

        // A name that names no value.
        { Returns("String", "Twice.Text"), DiagnosticCodes.TypeNotInferred, "`Twice.Text` names nothing here" },
        { Returns("Integer", "Test.Mistakes.Twice.Red.Text.Length"), DiagnosticCodes.TypeNotInferred, "`Test.Mistakes.Twice.Red.Text.Length` names nothing here" },
        { Returns("Integer", "match z { z => z.filter(x => x > 0).Length }"), DiagnosticCodes.UndefinedSymbol, "'z'" },

        // Declarations.
        { "tag Label { Text: String }\nshape Tagged { @Label(Text: \"a\") @Label(Text: \"b\") Name: String }", DiagnosticCodes.DuplicateDeclaration, "'@Label' is written twice" },
        { "shape Pair<Pair> { Left: Integer }", DiagnosticCodes.DuplicateDeclaration, "a type parameter with its own name" },
        { "union Choice<Left> { Left, Other(Value: Left) }", DiagnosticCodes.DuplicateDeclaration, "a variant and a type parameter named 'Left'" },
        { "union Loop(Item, Loop) { Nothing }", DiagnosticCodes.SelfNamedVariant, "lists itself" },
        { "shape Node { Next: Node }", DiagnosticCodes.RecursiveValueLayout, "Node → Node" },
        { "shape Priceless: Named {\n  Name: String\n  implement Named { Name = Name }\n  implement Named { Name = Name }\n}", DiagnosticCodes.InvalidTraitFieldAlias, "two implement blocks for trait 'Named'" },
        { "shape Priceless: Named {\n  Name: String\n  implement Named { Price = Name }\n}", DiagnosticCodes.InvalidTraitFieldAlias, "maps 'Price'" },
        { "shape Priceless {\n  Label: String\n  implement Named { Name = Label }\n}", DiagnosticCodes.InvalidTraitFieldAlias, "does not list after ':'" },
        { "shape Priceless: Priced {\n  Label: String\n  implement Priced { Price = Label.Length }\n}", DiagnosticCodes.InvalidTraitFieldAlias, "has no field 'Length'" },

        // Transitions.
        { Entity("Go: [Open, Open] => Shut"), DiagnosticCodes.DuplicateDeclaration, "lists the state 'Open' twice" },
        { Entity("Go: Open => Shut\n with { Status: Shut }"), DiagnosticCodes.InvalidFieldAccess, "which the target of the arrow sets" },
        { "union Gate {\n  Up\n  Down\n\n  transitions {\n    init Up\n    Go: Up => Down\n  }\n}\nshape Desk {\n  Gate: Gate\n\n  transitions on Gate {\n    init { Gate: Gate.Up }\n    Go\n      with { Gate: Gate.Up }\n  }\n}", DiagnosticCodes.InvalidFieldAccess, "the arrows of 'Gate' name the target" },
        { Entity("init { Id: 1, Status: Open, Note: Color.Red }\nGo: Open => Shut"), DiagnosticCodes.DeclaredTypeMismatch, "`Color` cannot fill the `String` slot" },
        { Entity("Go(n: Integer): Open => n"), DiagnosticCodes.DeclaredTypeMismatch, "`Integer` cannot fill the `Status` slot" },
        { Entity("init Paid\nGo: Paid => Shut"), DiagnosticCodes.InvalidTransitionState, "`init Paid`" },
        { Entity($"Go: Open => Shut\nverify \"flow\" {{ {Go} is {{ Status: Shut }}\n given [Order {{ Id: 2 }}]\n expect [Order {{ Id: 2, Status: Open, Note: \"\" }}] }}"), DiagnosticCodes.ConstructionMissingField, "'Status', 'Note'" },
        { Generic("Go: Open => Shut\nverify \"row\" { Go(Crate<Integer> { Id: 1, Value: 1, Status: Open }) is { Value: > \"a\" } }"), DiagnosticCodes.UndefinedScalarArithmetic, "`Integer > String`" },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void AMistake_GetsOneDiagnostic(string source, string code, string says)
    {
        var (module, unparsed) = TrulicParser.TryParse(Declarations + source);
        var errors = (unparsed.Count > 0 ? unparsed : SemanticAnalyzer.Analyze([module!]).Diagnostics)
            .Where(d => d.Severity == DiagnosticSeverity.Error && !IsMissingEvidence(d.Code))
            .ToList();

        var error = Assert.Single(errors);
        Assert.Equal(code, error.Code);
        Assert.Contains(says, error.Message + error.Help, StringComparison.Ordinal);
    }

    /// <summary>The wrapper of an extern builds the case <c>Unexpected</c> of the extern's error, so an error that
    /// declares the case declares the payload the wrapper fills.</summary>
    [Theory]
    [InlineData("Unexpected(Position: Integer)", "Fault", "builds the case `Unexpected(Extern: String, ExceptionType: String, Detail: String)`")]
    [InlineData("Unexpected", "Fault", "builds the case `Unexpected(")]
    [InlineData("Low", "Unexpected", "a case cannot have the name of its error")]
    [InlineData("Unexpected(Extern: String, ExceptionType: String, Detail: String)", "Fault", null)]
    [InlineData("Low", "Fault", null)]
    public void AnExternsError_HoldsTheCaseItsWrapperBuilds(string variant, string error, string? says)
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(
                $"extern module Test.Host\nextern Read(text: String): Result<Integer, {error}>\nerror {error} {{ {variant} }}")])
            .Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        if (says is null)
            Assert.Empty(errors);
        else
            Assert.Contains(says, Assert.Single(errors, e => e.Code == DiagnosticCodes.HostMemberName).Message, StringComparison.Ordinal);
    }

    /// <summary>A case writes only the rows that it is about.</summary>
    private static bool IsMissingEvidence(string code) =>
        code is DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification;
}
