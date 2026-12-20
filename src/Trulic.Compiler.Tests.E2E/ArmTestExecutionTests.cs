namespace Trulic.Compiler.Tests.E2E;

/// <summary>Each test a <c>match</c> arm or a <c>table</c> row makes, and each value it binds, as the emitted code runs
/// it: a case and its payload, nested below <c>Some</c> and over a generic union's instance, an enum member, an option, a
/// rejection kind of one owner and of an alias that combines owners, a literal and a comparison over a number and over an
/// alias of one, a type case and a value it narrows, a member of a built-in scalar, and table rows, in a held value, a
/// statement, a lambda and a verify row's predicate.</summary>
public sealed class ArmTestExecutionTests
{
    private const string Source = """
            module Test.ArmTests

            error MathError {
              DivideByZero
              Bad(Why: String)
            }

            error NameError {
              Empty
            }

            error LengthError {
              TooLong(Max: Integer)
            }

            type Money: Decimal
            type Age: Integer

            type Handle: String
              check value.Length > 0 rejects NameError.Empty
              check value.Length <= 8 rejects LengthError.TooLong(8)

            union Shape {
              Circle(Radius: Integer)
              Rect(W: Integer, H: Integer)
              Blank
            }

            union Box<T> {
              Wide(W: T)
              Empty
            }

            shape Card {
              Number: String
            }

            shape Invoice {
              Due: Integer
              Amount: Money
            }

            union Payment(Card, Invoice) {
              Cash(Paid: Money)
            }

            enum Channel {
              Web
              Store
              Phone
            }

            shape Person {
              Name: String
              Years: Age
              Born: Date
            }

            pure Risky(n: Integer): Integer
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
            {
              if (n < 0) {
                reject MathError.Bad("negative")
              }
              return n * 2

              verify "doubles" {
                (2) == 4
                (0) rejects MathError.DivideByZero
                (-3) rejects MathError.Bad
              }
            }

            pure Handled(n: Integer): Integer
            {
              return match Risky(n) {
                DivideByZero => -1
                Bad(why) => -2
                v => v
              }

              verify "handled" {
                (2) == 4
                (0) == -1
                (-3) == -2
              }
            }

            pure HandledStatement(n: Integer): String
            {
              match Risky(n) {
                MathError.DivideByZero => {
                  return "zero"
                }
                MathError.Bad(why) => {
                  return "bad:" + why
                }
                v => {
                  return "ok"
                }
              }

              verify "handled statement" {
                (2) == "ok"
                (0) == "zero"
                (-3) == "bad:negative"
              }
            }

            pure HandleName(text: String): String
            {
              return match Handle(text) {
                NameError.Empty => "empty"
                LengthError.TooLong(max) => "long:" + max.Text
                h => h.Value
              }

              verify "handle" {
                ("ann") == "ann"
                ("") == "empty"
                ("abcdefghij") == "long:8"
              }
            }

            pure Area(s: Shape): Integer
            {
              return match s {
                Circle(r) when r > 1 => r * r * 3
                Circle(r) => r
                Rect { W: w, H: h } => w * h
                Blank => 0
              }

              verify "area" {
                (Shape.Circle(2)) == 12
                (Shape.Circle(1)) == 1
                (Shape.Rect { W: 2, H: 3 }) == 6
                (Shape.Blank) == 0
              }
            }

            pure Big(s: Option<Shape>): String
            {
              return match s {
                Some(Circle { Radius: >= 10 }) => "big circle"
                Some(Circle(_)) => "circle"
                Some(Rect { W: _, H: _ }) => "rect"
                Some(Blank) => "blank"
                None => "none"
              }

              verify "big" {
                (Some(Shape.Circle(20))) == "big circle"
                (Some(Shape.Circle(2))) == "circle"
                (Some(Shape.Rect { W: 2, H: 3 })) == "rect"
                (Some(Shape.Blank)) == "blank"
                (None) == "none"
              }
            }

            pure Price(amount: Money): String
            {
              return match amount {
                >= 100.00 => "high"
                10.00 => "ten"
                _ => "low"
              }

              verify "price" {
                (100.50) == "high"
                (10.00) == "ten"
                (1.00) == "low"
              }
            }

            pure Adult(age: Age): Boolean
            {
              return match age {
                >= 18 => true
                _ => false
              }

              verify "adult" {
                (20) == true
                (3) == false
              }
            }

            pure Pay(p: Payment): Money
            {
              return match p {
                Card c => 0.00
                Invoice { Due: 3, Amount: a } => a
                Invoice i => i.Amount
                Cash(paid) => paid
              }

              verify "pay" {
                (Card { Number: "1" }) == 0.00
                (Invoice { Due: 3, Amount: 5.00 }) == 5.00
                (Invoice { Due: 4, Amount: 6.00 }) == 6.00
                (Payment.Cash(2.00)) == 2.00
              }
            }

            pure Route(c: Channel): Integer
            {
              return match c {
                Channel.Web => 1
                Store => 2
                _ => 3
              }

              verify "route" {
                (Channel.Web) == 1
                (Channel.Store) == 2
                (Channel.Phone) == 3
              }
            }

            pure Unbox(b: Box<Integer>): Integer
            {
              return match b {
                Wide { W: > 3 } => 4
                Wide(w) => w
                Empty => 0
              }

              verify "unbox" {
                (Box.Wide(4)) == 4
                (Box.Wide(2)) == 2
                (Box.Empty) == 0
              }
            }

            pure Era(p: Person): String
            {
              return match p {
                Person { Born: Date { Year: 2000 }, Name: n } => "millennial:" + n
                Person { Years: >= 18 } => "adult"
                _ => "young"
              }

              verify "era" {
                (Person { Name: "a", Years: 30, Born: Date("2000-01-02") }) == "millennial:a"
                (Person { Name: "bb", Years: 3, Born: Date("2022-03-04") }) == "young"
                (Person { Name: "cc", Years: 40, Born: Date("1986-03-04") }) == "adult"
              }
            }

            pure Shipping(zip: String, subtotal: Money): Money
            {
              return match (zip, subtotal) {
                ("90210", _) => 15.00
                ("10001", >= 100.00) => 0.00
                ("10001", _) => 8.00
                (_, _) => 10.00
              }

              verify "shipping" {
                ("90210", 1.00) == 15.00
                ("10001", 150.00) == 0.00
                ("10001", 1.00) == 8.00
                ("x", 1.00) == 10.00
              }
            }

            pure Grid(s: Shape, n: Integer): Integer
            {
              return match (s, n) {
                (Circle(r), 1) => r
                (Rect { W: w, H: h }, _) => w + h
                (_, k) => k
              }

              verify "grid" {
                (Shape.Circle(2), 1) == 2
                (Shape.Rect { W: 2, H: 3 }, 2) == 5
                (Shape.Blank, 3) == 3
              }
            }

            pure Flag(lit: Boolean): String
            {
              return match lit {
                true => "on"
                false => "off"
              }

              verify "flag" {
                (true) == "on"
                (false) == "off"
              }
            }

            pure Held(s: Shape): Integer
            {
              let size = match s {
                Circle(r) => r
                Rect { W: w, H: _ } => w
                Blank => 0
              }
              return size

              verify "held" {
                (Shape.Circle(2)) == 2
                (Shape.Rect { W: 5, H: 1 }) == 5
                (Shape.Blank) == 0
              }
            }

            pure Sizes(shapes: List<Shape>): List<Integer>
            {
              return shapes.map(s => match s {
                Circle(r) => r
                _ => 0
              })

              verify "sizes" {
                ([Shape.Circle(2), Shape.Blank]) == [2, 0]
              }
            }

            pure Named(s: Shape): Integer
            {
              return match s {
                Circle c => c.Radius
                _ => 0
              }

              verify "named" {
                (Shape.Circle(2)) == 2
                (Shape.Blank) == 0
              }
            }

            pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "row predicates decide over it" {
                (2) is {
                  match it(3) { 6 => true, _ => false },
                  match Some(it(5)) { Some(>= 10) => true, _ => false },
                }
              }
            }

            """;

    [Fact]
    public void EveryArmAndRow_TakesTheValuesItsVerifyRowsName()
    {
        var rows = ListSlotElementGridTests.RunRows([Source], withActual: true, fullNames: true);

        Assert.Equal(
            [
                "Risky_doubles_Case1: Pass",
                "Risky_doubles_Case2: Pass",
                "Risky_doubles_Case3: Pass",
                "Handled_handled_Case1: Pass",
                "Handled_handled_Case2: Pass",
                "Handled_handled_Case3: Pass",
                "HandledStatement_handled_statement_Case1: Pass",
                "HandledStatement_handled_statement_Case2: Pass",
                "HandledStatement_handled_statement_Case3: Pass",
                "HandleName_handle_Case1: Pass",
                "HandleName_handle_Case2: Pass",
                "HandleName_handle_Case3: Pass",
                "Area_area_Case1: Pass",
                "Area_area_Case2: Pass",
                "Area_area_Case3: Pass",
                "Area_area_Case4: Pass",
                "Big_big_Case1: Pass",
                "Big_big_Case2: Pass",
                "Big_big_Case3: Pass",
                "Big_big_Case4: Pass",
                "Big_big_Case5: Pass",
                "Price_price_Case1: Pass",
                "Price_price_Case2: Pass",
                "Price_price_Case3: Pass",
                "Adult_adult_Case1: Pass",
                "Adult_adult_Case2: Pass",
                "Pay_pay_Case1: Pass",
                "Pay_pay_Case2: Pass",
                "Pay_pay_Case3: Pass",
                "Pay_pay_Case4: Pass",
                "Route_route_Case1: Pass",
                "Route_route_Case2: Pass",
                "Route_route_Case3: Pass",
                "Unbox_unbox_Case1: Pass",
                "Unbox_unbox_Case2: Pass",
                "Unbox_unbox_Case3: Pass",
                "Era_era_Case1: Pass",
                "Era_era_Case2: Pass",
                "Era_era_Case3: Pass",
                "Shipping_shipping_Case1: Pass",
                "Shipping_shipping_Case2: Pass",
                "Shipping_shipping_Case3: Pass",
                "Shipping_shipping_Case4: Pass",
                "Grid_grid_Case1: Pass",
                "Grid_grid_Case2: Pass",
                "Grid_grid_Case3: Pass",
                "Flag_flag_Case1: Pass",
                "Flag_flag_Case2: Pass",
                "Held_held_Case1: Pass",
                "Held_held_Case2: Pass",
                "Held_held_Case3: Pass",
                "Sizes_sizes: Pass",
                "Named_named_Case1: Pass",
                "Named_named_Case2: Pass",
                "Twice_row_predicates_decide_over_it: Pass",
            ],
            rows);
    }

    [Fact]
    public void ScalarAliasFieldPattern_WithWholeValueBinder_CompilesAndRuns()
    {
        const string source = """
            module Test.ScalarAliasBinder

            type Birthday: Date
            type Born: Birthday

            pure BirthYear(b: Birthday): Integer
            {
              return match b {
                Date d { Year: 2000 } => d.Year
                _ => 0
              }

              verify "match" {
                ("2000-01-02") == 2000
                ("1999-01-02") == 0
              }
            }

            pure BornYear(b: Born): Integer
            {
              return match b {
                Date d { Year: 2000 } => d.Year
                _ => 0
              }

              verify "nested" {
                ("2000-03-04") == 2000
                ("2001-03-04") == 0
              }
            }

            pure TableYear(b: Birthday): Integer
            {
              return match (b, b) {
                (Date d { Year: 2000 }, _) => d.Year
                (_, _) => 0
              }

              verify "table" {
                ("2000-05-06") == 2000
                ("2002-05-06") == 0
              }
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true);
        Assert.Equal(
            [
                "BirthYear_match_Case1: Pass",
                "BirthYear_match_Case2: Pass",
                "BornYear_nested_Case1: Pass",
                "BornYear_nested_Case2: Pass",
                "TableYear_table_Case1: Pass",
                "TableYear_table_Case2: Pass",
            ],
            rows);
    }

    [Fact]
    public void RootedVerifyPredicates_ResolveAliasedMemberChainsAndListAliasLength()
    {
        const string source = """
            module Test.RootedMemberPredicates

            shape Address {
              Zip: String
            }

            type HomeAddress: Address
            type Codes: List<String>

            shape Person {
              Home: HomeAddress
              Extras: List<HomeAddress>
              Tags: Codes
            }

            pure Make(zip: String): Person
            {
              return Person {
                Home: Address { Zip: zip },
                Extras: [Address { Zip: zip }],
                Tags: ["a", "b"],
              }

              verify "predicates" {
                ("12345") is { Home.Zip == "12345" && Extras.map(a => a.Zip).get(0) == Some("12345") && Tags.Length == 2 }
              }
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true);
        Assert.Equal(["Make_predicates: Pass"], rows);
    }
}
