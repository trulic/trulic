namespace Trulic.Cli.Tests;

public sealed partial class GuideStatementTests
{
    private static readonly (string Topic, string Module)[] Allowed =
    [
        ("functions", """
            module Shop.Batch

            shape Batch {
                Results: List<Result<Integer, String>>
            }

            pure Collect(batch: Batch): «List<Result<Integer, String>>» {
                return batch.Results

                verify "empty" { (Batch { Results: [] }) == [] }
            }
            """),
        ("collections", """
            module Shop.Forms

            pure Inspect(codes: List<String>): List<Boolean> {
                return [«codes.any(code => code == "tea")», «codes.contains("tea")», «codes.Reverse.FirstOrNone» == «codes.LastOrNone»]

                verify "which codes" {
                    ([]) == [false, false, true]
                    (["tea", "cup"]) == [true, true, true]
                    (["cup"]) == [false, false, true]
                }
            }
            """),
        ("text", """
            module Shop.Codes

            pure InspectCode(code: String): String {
                return «code.contains("-")» ? «code.Reverse» : code

                verify "reverse a code" {
                    ("S-12") == "21-S"
                    ("12") == "12"
                }
            }
            """),
        ("rounding", """
            module Shop.Receipt

            pure Total(a: Decimal, b: Decimal): List<Rational> {
                return [(a + b) rounded HalfEven by 0.05, (a rounded HalfEven by 0.05) + (b rounded HalfEven by 0.05)]

                verify "one payment" {
                    (a: 1.03, b: 1.03) == [2.05, 2.10]
                    (a: 1.025, b: 1.00) == [2.00, 2.00]
                    (a: 1.00, b: 1.025) == [2.00, 2.00]
                }
            }
            """),
        ("options", """
            module OptionalDates

            pure Before(a: Option<Date>, b: Option<Date>): Boolean {
                return a < b

                verify "absence sorts first in comparisons" {
                    (a: None, b: None) == false
                    (a: None, b: Some("2026-03-01")) == true
                    (a: Some("2026-02-01"), b: Some("2026-03-01")) == true
                    (a: Some("2026-03-01"), b: None) == false
                }
            }

            pure Present(name: Option<String>): Boolean {
                «if (name == None) { return false }»
                return «name.Value.Length» > 0

                verify "guarded read" {
                    (None) == false
                    (Some("")) == false
                    (Some("A")) == true
                }
            }
            """),
        ("types", """
            module Types

            pure Empty(): Integer {
                «let names: List<String> = []»
                return «names.Length»

                verify "empty" { () == 0 }
            }
            pure NoExpiry(): Option<Date> {
                «let expiry: Option<Date> = None»
                return expiry

                verify "no expiry" { () == None }
            }

            «type Quantity: Integer check value > 0 rejects NotPositive»

                verify "one" {
                    (1) == 1
                    (0) rejects Quantity.NotPositive
                }

            type Money: Decimal
            «union Stock { InStock(Count: Integer), SoldOut }»
            «union Contact(String, Integer)»
            «enum Size { Small as "S", Large as "L" }»
            «shape Address { Street: String, City: String }»
            «entity Order { Id: Uuid, Total: Money }»
            «error OrderError { Empty, TooMany(Max: Integer) }»
            shape Report { Day: «Option<Date>», Orders: «List<Order>», Counts: «Map<String, Integer>» }
            entity Customer { CustomerId: Integer, Name: String }
            «entity Seat(Row, Number)» { Row: Integer, Number: Integer, Free: Boolean }

            pure SameAddress(a: Address, b: Address): Boolean {
                return a == b

                verify "two shapes are equal when all fields are equal" {
                    (a: Address { Street: "Elm", City: "Rome" }, b: Address { Street: "Elm", City: "Rome" }) == true
                    (a: Address { Street: "Elm", City: "Rome" }, b: Address { Street: "Elm", City: "Oslo" }) == false
                    (a: Address { Street: "Elm", City: "Rome" }, b: Address { Street: "Oak", City: "Rome" }) == false
                }
            }
            pure SameCustomer(a: Customer, b: Customer): Boolean {
                return a == b

                verify "the field with the name of the entity is its identity" {
                    (a: Customer { CustomerId: 1, Name: "Ann" }, b: Customer { CustomerId: 1, Name: "Bo" }) == true
                    (a: Customer { CustomerId: 1, Name: "Ann" }, b: Customer { CustomerId: 2, Name: "Ann" }) == false
                }
            }
            pure SameSeat(a: Seat, b: Seat): Boolean {
                return a == b

                verify "the declaration names the identity" {
                    (a: Seat { Row: 1, Number: 2, Free: true }, b: Seat { Row: 1, Number: 2, Free: false }) == true
                    (a: Seat { Row: 1, Number: 2, Free: true }, b: Seat { Row: 1, Number: 3, Free: true }) == false
                    (a: Seat { Row: 1, Number: 2, Free: true }, b: Seat { Row: 2, Number: 2, Free: true }) == false
                }
            }
            pure Highest(): Integer {
                return 9223372036854775807

                verify "64 bits" { () == 9223372036854775807 }
            }
            pure Smallest(): Decimal {
                return 0.0000000000000000000000000001

                verify "28 decimal places" { () != 0.0 }
            }
            pure Within(day: Date, at: Instant, wait: Duration): Instant {
                return day.Year > 2000 ? at + wait : at

                verify "text for a time" {
                    («"2026-03-01"», «"2026-03-01T12:00:00Z"», «"PT24H"») == "2026-03-02T12:00:00Z"
                    ("2000-12-31", "2026-03-01T12:00:00Z", "PT24H") == "2026-03-01T12:00:00Z"
                }
            }
            pure PayDay(day: Date): Date {
                return day.plusClamping(CalendarDuration.Months(1))

                verify "a calendar duration counts months" { ("2026-01-31") == "2026-02-28" }
            }
            pure Sent(size: Size): String {
                return size.Text

                verify "the text a client sends" { (Size.Small) == "S" }
            }
            """),
        ("types", """
            module Refusals

            import Shop.Catalog

            shape Box { Price: Money }

            pure Same(price: Money): Money {
                return price

                verify "same" { (1.0) == 1.0 }
            }
            pure Converted(a: Decimal): Money
                «rejects Money.Negative»
            {
                return Money(a)

                verify "a conversion" {
                    (1.0) == 1.0
                    (-1.0) rejects Money.Negative
                }
            }
            pure Returned(a: Decimal): Money
                rejects Money.Negative
            {
                return a

                verify "a return" {
                    (1.0) == 1.0
                    (-1.0) rejects Money.Negative
                }
            }
            pure Named(a: Decimal): Money
                rejects Money.Negative
            {
                let price: Money = a
                return price

                verify "a let" {
                    (1.0) == 1.0
                    (-1.0) rejects Money.Negative
                }
            }
            pure Passed(a: Decimal): Money
                rejects Money.Negative
            {
                return Same(a)

                verify "an argument" {
                    (1.0) == 1.0
                    (-1.0) rejects Money.Negative
                }
            }
            error PeriodError { EndsFirst }
            shape Period {
                From: Integer
                Until: Integer
                «check From <= Until rejects PeriodError.EndsFirst»
            }
            pure Between(from: Integer, until: Integer): Period
                rejects PeriodError
            {
                return Period { From: from, Until: until }

                verify "a check over two fields" {
                    (from: 1, until: 1) is { From: 1, Until: 1 }
                    (from: 2, until: 1) rejects PeriodError.EndsFirst
                }
            }
            pure Boxed(a: Decimal): Box
                rejects Money.Negative
            {
                return Box { Price: a }

                verify "a field" {
                    (1.0) is { Price: 1.0 }
                    (-1.0) rejects Money.Negative
                }
            }
            """),
        ("collections", """
            module Pages

            entity Item { Id: Integer, Price: Integer }

            pure FirstPrices(products: List<Item>): List<Integer> {
                return «products.Distinct.map(p => p.Price)»

                verify "the first price for each identity" {
                    ([Item { Id: 2, Price: 8 }, Item { Id: 1, Price: 8 }, Item { Id: 2, Price: 5 }]) == [8, 8]
                }
            }

            pure Extremes(prices: List<Decimal>): List<Option<Decimal>> {
                return [«prices.min(p => p)», «prices.max(p => p)»]

                verify "an empty list has neither" {
                    ([]) == [None, None]
                    ([2.00, 1.00, 5.00]) == [Some(1.00), Some(5.00)]
                }
            }

            pure FreeItems(prices: List<Decimal>): Integer {
                return «prices.count(p => p == 0.00)»

                verify "free items" {
                    ([]) == 0
                    ([1.00, 0.00, 0.00]) == 2
                }
            }

            pure Page(prices: Map<String, Decimal>): List<Decimal> {
                let updated = «prices.set("cup", 3.00)»
                return updated.Values.drop(2).take(2)

                verify "in key order" {
                    (Map<String, Decimal> { "cup": 1.00, "bag": 2.00, "box": 4.00 }) == [3.00]
                    (Map<String, Decimal> { }) == []
                }
            }

            pure Codes(prices: Map<String, Decimal>): String {
                let codes = «prices.remove("cup")».Keys
                return «codes.join(", ")»

                verify "no cup" {
                    (Map<String, Decimal> { "tea": 4.00, "cup": 1.00, "box": 2.00 }) == "box, tea"
                    (Map<String, Decimal> { "cup": 1.00 }) == ""
                }
            }
            """),
        ("stdlib", """
            module Header

            pure First(label: Bytes): Option<Integer> {
                return «label.get(0)»

                verify "a byte or nothing" {
                    (Bytes.Empty) == «None»
                    (Bytes.FromString("HI")) == «Some(72)»
                }
            }
            """),
        ("transitions", """
            module Tenders

            type Coupons: Integer
            type Points: Integer
            «const TenPoints: Points = 10»
            union Sale {
                Open
                Redeemed
                Paid
                transitions {
                    init Open
                    Pay(amount: Coupons): Open => Paid
                    Pay(amount: Points): Open => Redeemed
                    verify "typed arguments" {
                        Pay(Open, TenPoints) == Redeemed
                        Pay(Open, Coupons(10)) == Paid
                    }
                }
            }
            """),
        ("time", """
            module ClockChange

            pure Both(local: LocalDateTime, zone: Zone): List<Instant> {
                return [local«.atEarlier(zone)», local«.atLater(zone)»]

                verify "the two occurrences" {
                    ("2026-10-25T02:30", Zone.Of("Europe/Stockholm")) == ["2026-10-25T00:30:00Z", "2026-10-25T01:30:00Z"]
                }
            }
            pure Local(instant: Instant, zone: Zone): LocalDateTime {
                return «instant.in(zone)»

                verify "the same label" {
                    ("2026-10-25T00:30:00Z", Zone.Of("Europe/Stockholm")) == "2026-10-25T02:30"
                    ("2026-10-25T01:30:00Z", Zone.Of("Europe/Stockholm")) == "2026-10-25T02:30"
                }
            }
            """),
        ("text", """
            module CaseMapping

            pure CountLabel(count: Integer): String {
                return «"Names: " + count.Text»

                verify "a label" { (2) == "Names: 2" }
            }

            pure Parts(): List<String> {
                return «"aaa".replace("aa", "b")».split("")

                verify "no overlap, no empty separator" { () == ["ba"] }
            }

            pure Same(a: String, b: String): Boolean {
                return a.equalsIgnoringCase(b)

                verify "invariant case mapping" {
                    (a: "straße", b: "STRASSE") == false
                    (a: "straße", b: "STRAßE") == true
                }
            }
            """),
        ("arithmetic", """
            module Arithmetic

            error ShareError { NoParts }
            type Amount: Rational
                check value >= 0 && value <= 1000 rejects OutOfRange

                verify "both ends" {
                    (0) == 0
                    (1000) == 1000
                    (-1) rejects Amount.OutOfRange
                    (1001) rejects Amount.OutOfRange
                }

            pure Third(): Rational {
                return «1 / 3 * 3»

                verify "exact" { () == «1» }
            }
            pure Share(total: Integer, parts: Integer): Rational
                rejects ShareError
                check parts != 0 rejects ShareError.NoParts
            {
                return total / parts

                verify "a share" {
                    (total: 3, parts: 2) == 1.5
                    (total: 1, parts: 0) rejects ShareError.NoParts
                }
            }
            pure Cents(value: Amount): Decimal {
                return (value «rounded HalfUp to 2»)«.toDecimalExact()»

                verify "cents" {
                    (0.125) == 0.13
                    (0.124) == 0.12
                }
            }
            pure Coins(value: Amount): Decimal {
                return (value «rounded HalfUp by 0.05»).toDecimalExact()

                verify "coins" {
                    (0.125) == 0.15
                    (0.12) == 0.10
                }
            }
            pure Remainders(values: List<Integer>): List<Integer> {
                return values

                verify "sign and precedence" {
                    ([«(-7).mod(3)», «(-7).rem(3)», «-7.mod(3)»]) == [2, -1, -1]
                }
            }
            """),
        ("functions", """
            module Functions

            import Shop.Invoices
            «import Shop.Invoices { Total }»

            pure Handles(lines: List<Line>, discount: Decimal): Rational {
                return match «Total(lines, 0.0)» {
                    NoLines => 0
                    TooMany(max) => max
                    total => total * (1 - discount)
                }

                verify "a value for each refusal" {
                    ([], 0.0) == 0
                    (List.Repeat(Line { Price: 1.00, Count: 1 }, 4), 0.0) == 3
                    ([Line { Price: 2.00, Count: 1 }], 0.5) == 1
                }
            }
            pure Declares(lines: List<Line>): Rational
                rejects InvoiceError
            {
                return «Total(lines, discount: 0.0)»

                verify "passes the refusal on" {
                    ([Line { Price: 2.00, Count: 1 }]) == 2
                    ([]) rejects InvoiceError.NoLines
                    (List.Repeat(Line { Price: 1.00, Count: 1 }, 4)) rejects InvoiceError.TooMany(3)
                }
            }
            pure Fee(x: Quantity): Integer {
                return x * 10

                verify "ten each" { (3) == 30 }
            }
            pure Fees(xs: List<Quantity>): List<Integer> {
                return «xs.map(x => Fee(x))»

                verify "each element" { ([2, 3]) == [20, 30] }
            }
            pure Large(xs: List<Quantity>): List<Quantity> {
                return xs.filter(x => x > 2)

                verify "some elements" { ([2, 3]) == [3] }
            }
            pure AnyLarge(xs: List<Quantity>): Boolean {
                return xs.any(x => x > 2)

                verify "one element" {
                    ([2, 3]) == true
                    ([2]) == false
                }
            }
            type Quantity: Integer
                check value >= 0 && value <= 1000 rejects OutOfRange

                verify "both ends" {
                    (0) == 0
                    (1000) == 1000
                    (-1) rejects Quantity.OutOfRange
                    (1001) rejects Quantity.OutOfRange
                }

            pure Joined(xs: List<String>): String {
                return «xs.fold("", (all, x) => all + x)»

                verify "fold" { (["a", "b"]) == "ab" }
            }
            pure Sizes(xs: List<Integer>): Integer {
                return «xs.Length» - «xs.Distinct».Length

                verify "without parentheses" { ([3, 3, 3, 1]) == 2 }
            }
            pure First(xs: List<Integer>): Option<Integer> {
                return «xs.FirstOrNone»

                verify "first" {
                    ([3, 1]) == Some(3)
                    ([]) == None
                }
            }
            pure At(xs: List<Integer>, i: Integer): Option<Integer> {
                return «xs.get(i)»

                verify "at" {
                    ([7, 8], 1) == Some(8)
                    ([7], 1) == None
                }
            }
            """),
        ("branching", """
            module Decisions

            union Region { Domestic, Abroad(Zone: Integer) }
            error FeeError { NoFee }
            shape Order { Total: Integer, Paid: Boolean }

            pure Number(n: Integer): String {
                return match n {
                    «90» => "ninety"
                    «-1» => "minus one"
                    «> 20000» => "large"
                    «n when n > 0 && n < 4» => "few"
                    «<= 1000» => "up to a thousand"
                    «_» => "other"
                }

                verify "a number" {
                    (90) == "ninety"
                    (-1) == "minus one"
                    (20001) == "large"
                    (20000) == "other"
                    (1001) == "other"
                    (1000) == "up to a thousand"
                    (4) == "up to a thousand"
                    (3) == "few"
                    (1) == "few"
                    (0) == "up to a thousand"
                }
            }
            pure Zone(region: Region): Integer {
                return match region {
                    «Domestic» => 0
                    «Abroad(1)» => 10
                    Abroad { Zone: 2 } => 20
                    Abroad(«n») => n
                }

                verify "a case and its content" {
                    (Region.Domestic) == 0
                    (Region.Abroad(1)) == 10
                    (Region.Abroad(2)) == 20
                    (Region.Abroad(3)) == 3
                }
            }
            pure IsFirst(region: Region): Boolean {
                return match region {
                    «Abroad { Zone: 1 }» => true
                    _ => false
                }

                verify "a field of the content" {
                    (Region.Abroad(1)) == true
                    (Region.Abroad(2)) == false
                }
            }
            pure Everywhere(region: Region): Integer {
                return match region {
                    _ => 1
                    Domestic => 0
                }

                verify "a hidden row that gives only a warning" {
                    (Region.Domestic) == 1
                    (Region.Abroad(1)) == 1
                }
            }
            pure Country(code: String): Integer {
                return match code {
                    «"SE"» => 1
                    _ => 0
                }

                verify "a text" {
                    ("SE") == 1
                    ("se") == 0
                }
            }
            pure Year(day: Option<Date>): Integer {
                return match day {
                    «Some(day)» => day.Year
                    «None» => 0
                }

                verify "an option" {
                    (Some("2026-03-01")) == 2026
                    (None) == 0
                }
            }
            pure Fee(order: Order): Integer
                rejects FeeError
            {
                let fee = match («order.Total», order.Paid) {
                    (> 10, _) => 1
                    (_, «true») => 2
                    (_, _) => reject FeeError.NoFee
                }
                return fee * 2

                verify "a field as the input, and a refusal in a let" {
                    (Order { Total: 11, Paid: false }) == 2
                    (Order { Total: 11, Paid: true }) == 2
                    (Order { Total: 10, Paid: true }) == 4
                    (Order { Total: 10, Paid: false }) rejects FeeError.NoFee
                }
            }
            """),
        ("transitions", """
            module Transitions

            union Door {
                Open
                Shut
                Locked

                transitions {
                    init Open
                    Close: Open => Shut
                    Lock: [Open, Shut] => Locked
                    Knock: Locked => unchanged

                    never Shut => Open
                    never Locked => Open
                    never ever Shut => Open

                    verify "a history" {
                        Close(Door.Open) == Door.Shut
                        then Close() rejects NotAllowed
                        and IsShut() == true
                        and IsShut() == true
                        then Lock() == Door.Locked
                        then Knock() == Door.Locked
                    }
                    verify "each state of the list" { Lock(Door.Open) == Door.Locked }
                }
            }
            pure IsShut(door: Door): Boolean {
                return match door {
                    Shut => true
                    _ => false
                }

                verify "each state" {
                    (Door.Shut) == true
                    (Door.Open) == false
                }
            }

            union OrderStatus { Draft, Paid }
            union OrderEvent { Paid(At: Instant) }
            entity Order {
                Id: Uuid
                Total: Decimal
                PaidAt: Option<Instant>
                Status: OrderStatus

                transitions on Status {
                    init { Id: "11111111-1111-1111-1111-111111111111", Total: 1.00, PaidAt: None, Status: Draft }

                    OrderEvent {
                        «Paid(at): Draft => Paid with { PaidAt: Some(at) }»
                        Paid(_): _ => unchanged
                    }

                    verify "facts start from the first record" {
                        [OrderEvent.Paid("2026-03-01T12:00:00Z"), OrderEvent.Paid("2026-03-02T12:00:00Z")] is {
                            Status: OrderStatus.Paid
                            PaidAt: Some("2026-03-01T12:00:00Z")
                            Total: 1.00
                        }
                    }
                }
            }
            """),
        ("capabilities", """
            module Capabilities

            import Shop.Offers

            type Email: String
            error CustomerError { EmailTaken }
            shape Customer { Email: Email }

            contextual Now(): Instant using [Moment] {
                return «Moment»

                verify "the time of a row" {
                    () == "«2026-01-01T00:00:00Z»"
                    (Moment: "2027-01-01T00:00:00Z") == "2027-01-01T00:00:00Z"
                }
            }
            contextual Twice(): Boolean using [Moment] {
                return Now() == Moment

                verify "one time in a call" { (Moment: "2027-01-01T00:00:00Z") == true }
            }
            contextual Cause(): Uuid using [CauseId] {
                return «CauseId»

                verify "the cause" {
                    () == "«00000000-0000-0000-0000-000000000001»"
                    (CauseId: "22222222-2222-2222-2222-222222222222") == "22222222-2222-2222-2222-222222222222"
                }
            }
            contextual Sorted(names: List<String>): List<String> using [Collation] {
                return «names.sort(name => name, Collation)»

                verify "the order of a language" {
                    (["b", "B", "a"], Collation: "sv-SE") == ["a", "b", "B"]
                    (["b", "B", "a"]) == ["B", "a", "b"]
                }
            }
            contextual Calls(offer: Offer): Decimal
                rejects OfferError
                using [Moment]
            {
                return Accept(offer)

                verify "the same capability" {
                    (Offer.Spring, Moment: "2026-03-01T12:00:00Z") == 9.00
                    (Offer.Spring, Moment: "2026-03-01T12:00:01Z") rejects OfferError.Expired
                }
            }
            pure Register(email: Email, emailIsFree: Boolean): Customer
                rejects CustomerError
                check emailIsFree rejects CustomerError.EmailTaken
            {
                return Customer { Email: email }

                verify "a row for each answer" {
                    ("a@b.se", true) is { Email: "a@b.se" }
                    ("a@b.se", false) rejects CustomerError.EmailTaken
                }
            }
            """),
        ("verification", """
            module Verification

            import Shop.Discounts

            union Status { Draft, Paid }
            error OrderError { Empty, TooMany(Max: Integer) }
            shape Order { Status: Status, Total: Decimal }

            pure Price(price: Money, off: Percent): Money {
                return Discounted(price, off)

                verify "with names, or without" {
                    «(80.00, 25) == 60.00»
                    «(price: 80.00, off: 25) == 60.00»
                }
            }
            pure Limited(n: Integer): Integer
                rejects OrderError
                check n > 0 rejects OrderError.Empty
                check n <= 10 rejects OrderError.TooMany(10)
            {
                return n

                verify "the forms of a row" {
                    (1) == 1
                    (1) != 2
                    (1) < 2
                    (1) <= 1
                    (1) > 0
                    (10) >= 10
                    «(0) rejects OrderError.Empty»
                    (11) rejects OrderError.TooMany
                    (11) rejects OrderError.TooMany(10)
                }
                verify "the accepted inputs" forall (n) { «(n) <= 10» }
                verify "the refused inputs" forall (n) where n > 10 { (n) rejects OrderError.TooMany }
                verify "no refusal" forall (n) where n > 0 && n <= 10 { (n) never rejects }
            }
            pure Pay(order: Order): Order {
                return order with { Status: Status.Paid }

                verify "named fields" {
                    (Order { Status: Status.Draft, Total: 2.00 }) is { Status: Paid, Total: > 0.0 }
                }
            }
            pure Five(): Integer {
                return 5

                verify "no inputs" { «() == 5» }
            }
            """),
        ("traps", """
            module Traps

            union Status { Draft, Paid }
            shape Line { Price: Decimal, Count: Integer }
            entity Order { Id: Uuid, Total: Decimal }
            type Small: Integer
                «check value >= 0 && value <= 1000 rejects OutOfRange»

                verify "both ends" {
                    (0) == 0
                    (1000) == 1000
                    (-1) rejects Small.OutOfRange
                    (1001) rejects Small.OutOfRange
                }

            pure Limited(n: Small): Integer {
                return n * 2

                verify "a limit on both sides" { (3) == 6 }
            }
            pure Exact(n: Rational): Rational {
                return n * 2

                verify "or a rational" { (3) == 6 }
            }
            pure Case(status: Status): Integer {
                return match status {
                    «Draft => 1»
                    Paid => 2
                }

                verify "a capital letter" {
                    (Status.Draft) == 1
                    (Status.Paid) == 2
                }
            }
            pure Between(n: Integer): Integer {
                return match n {
                    «n when n > 5 && n < 10 => 1»
                    _ => 0
                }

                verify "both limits" {
                    (5) == 0
                    (6) == 1
                    (9) == 1
                    (10) == 0
                }
            }
            pure Choice(a: Boolean): Integer {
                «return a ? 1 : 2»

                verify "both values" {
                    (true) == 1
                    (false) == 2
                }
            }
            pure Fee(order: Order): Decimal {
                let total = order.Total
                «return total»

                verify "the total" {
                    (Order { Id: "11111111-1111-1111-1111-111111111111", Total: 2.00 }) == 2.00
                }
            }
            pure FeeOf(order: Order): Decimal {
                return «Fee(order)»

                verify "a call by name" {
                    (Order { Id: "11111111-1111-1111-1111-111111111111", Total: 2.00 }) == 2.00
                }
            }
            pure One(price: Decimal): Line {
                return «Line { Price: price, Count: 1 }»

                verify "a record" { (2.00) == Line { Price: 2.00, Count: 1 } }
            }
            pure Firsts(xs: List<Integer>): Boolean {
                return «xs.get(0)» == «xs.FirstOrNone» && «xs.Length» == 2

                verify "both give an option" {
                    ([4, 5]) == true
                    ([4]) == false
                }
            }
            pure Due(day: Option<Date>, today: Date): Date {
                return «match day { Some(d) => d, None => today }»

                verify "a value for none" {
                    (Some("2026-03-01"), "2026-03-02") == "2026-03-01"
                    (None, "2026-03-02") == "2026-03-02"
                }
            }
            pure Label(count: Integer): String {
                return «"Items: " + count.Text»

                verify "a number as text" { (3) == "Items: 3" }
            }
            pure Half(n: Integer): Integer {
                return «(n / 2 rounded Floor to 0).toIntegerExact()»

                verify "down" {
                    (5) == 2
                    (-5) == -3
                }
            }
            pure Noon(): Instant {
                return «"2026-03-01T12:00:00Z"»

                verify "with a zone" { () == "2026-03-01T12:00:00Z" }
            }
            """),
    ];

    /// <summary>The declarations that the refused sources use.</summary>
    private const string Shared = """
        module Shared

        type Money: Decimal
            check value >= 0.0 rejects Negative

            verify "zero" {
                (0.0) == 0.0
                (-0.1) rejects Money.Negative
            }
        type Weight: Decimal
        type Quantity: Integer
            check value > 0 rejects NotPositive

            verify "one" {
                (1) == 1
                (0) rejects Quantity.NotPositive
            }
        union Status { Draft, Paid }
        error OrderError { Empty }
        shape Box { Price: Money }
        shape Line { Price: Decimal, Count: Integer }
        entity Order { Id: Uuid, Total: Decimal }

        pure Same(price: Money): Money {
            return price

            verify "same" { (1.0) == 1.0 }
        }
        pure Positive(n: Integer): Integer
            rejects OrderError
            check n > 0 rejects OrderError.Empty
        {
            return n

            verify "positive" {
                (1) == 1
                (0) rejects OrderError.Empty
            }
        }
        contextual Now(): Instant using [Moment] {
            return Moment

            verify "now" { () == "2026-01-01T00:00:00Z" }
        }
        private pure Hidden(): Integer {
            return 1

            verify "one" { () == 1 }
        }
        """;

    private static readonly (string Topic, string Step, string Report, string Source)[] Refused =
    [
        ("aliases", "analysis", "ERR TRULIC2093", """
            type Seats: Integer
            type RoomNumber: Integer
            pure Same(a: Seats, b: RoomNumber): Boolean { return a == b }
            """),
        ("functions", "analysis", "ERR TRULIC2044", """
            private pure Copy(item: Result<Integer, String>): «Result<Integer, String>» { return item }
            """),
        ("functions", "analysis", "ERR TRULIC2202", """
            union Payment { Due, Paid }
            pure Settled(state: Payment): Boolean {
                return match state {
                    Due => false
                    «padi» => true
                }
            }
            """),
        ("options", "analysis", "ERR TRULIC2186: `name.Value`", "pure Read(name: Option<String>): Boolean { return «name.Value.Length > 0» }"),
        ("inference", "analysis", "ERR TRULIC2157: nothing here states the type", """
            shape Parcel { Code: String }
            pure Pack(code: String): Parcel {
                let item = «{ Code: code }»
                return item
            }
            """),
        ("inference", "analysis", "ERR TRULIC2168: a `String` converts to 2 cases of `TrackingKey`", """
            type OrderCode: String
            type ParcelCode: String
            union TrackingKey(OrderCode, ParcelCode)
            pure KeyOf(code: String): TrackingKey { «return code» }
            """),
        ("branching", "analysis", "ERR TRULIC2067: Variant 'Failure.Shortage'", """
            error Failure { Shortage(Requested: Integer, Available: Integer) }
            pure Reserve(): Integer rejects Failure { reject Failure.Shortage(3, 2) }
            """),
        ("transitions", "analysis", "ERR TRULIC2161", """
            union Sale {
                Pending
                transitions {
                    init Pending
                    Start: init => Pending
                }
            }
            """),
        ("updates", "analysis", "ERR TRULIC2092", """
            shape Sale {
                Status: Status
                Total: Integer
                transitions on Status {
                    init Draft
                    Pay: Draft => Paid
                }
            }
            pure Update(sale: Sale): Sale { return sale with { Total: 5 } }
            """),
        ("reuse", "analysis", "ERR TRULIC2145: Example `Small`", """
            entity Label<T> {
                Id: Integer
                Item: T
                example Small { Id: 2, Item: 3 }
            }
            """),
        ("tags", "analysis", "ERR TRULIC2047", "«@Secret»\npure Review(): Boolean { return true }"),
        ("modules", "analysis", "ERR TRULIC2210", "private const Minimum: Decimal = BaseRate\nprivate const BaseRate: Decimal = Minimum"),
        ("modules", "analysis", "ERR TRULIC2177", "private type Code: String\npure Read(code: Code): String { return code }"),
        ("documentation", "analysis", "ERR TRULIC2074", """
            type Number: Integer
                check "positive" value > 0 rejects Low
                check "positive" value < 10 rejects High
            """),
        ("documentation", "analysis", "ERR TRULIC2075", "type Number: Integer check \"1\" value > 0 rejects Low"),
        ("machines", "analysis", "ERR TRULIC2097", """
            union ReturnStatus {
                Requested
                Approved
                transitions {
                    init Requested
                    Review(days: Integer) {
                        Requested => Approved when days <= 14
                    }
                }
            }
            """),
        ("types", "analysis", "ERR TRULIC2121", "pure Count(): Integer {\n let names = []\n return names.Length\n}"),
        ("transitions", "analysis", "ERR TRULIC2157: the inputs fit more than one `Pay`", """
            type Coupons: Integer
            type Points: Integer
            union Sale {
                Open
                Redeemed
                transitions {
                    init Open
                    Pay(amount: Coupons): Open => Redeemed
                    Pay(amount: Points): Open => Redeemed
                    verify "which one" { Pay(Open, 10) == Redeemed }
                }
            }
            """),
        // A check runs where a plain number enters the type.
        ("types", "proof", "ERR TRULIC3020", "pure F(a: Decimal): Money {\n return Same(a)\n verify \"x\" { (1.0) == 1.0 }\n}"),
        ("types", "proof", "ERR TRULIC3020", "pure F(a: Decimal): Box {\n return Box { Price: a }\n verify \"x\" { (1.0) is { Price: 1.0 } }\n}"),
        ("types", "proof", "ERR TRULIC3020", "pure F(a: Decimal): Money {\n return a\n verify \"x\" { (1.0) == 1.0 }\n}"),
        ("types", "proof", "ERR TRULIC3020", "pure F(a: Decimal): Money {\n let price: Money = a\n return price\n verify \"x\" { (1.0) == 1.0 }\n}"),
        ("types", "proof", "ERR TRULIC3020", "pure F(amount: Decimal): Money {\n return «Money(amount)»\n verify \"x\" { (1.0) == 1.0 }\n}"),
        ("types", "analysis", "ERR TRULIC2147", "pure F(w: Weight): Money { return w }"),
        ("types", "analysis", "ERR TRULIC2054", "pure F(): Integer { return 9223372036854775808 }"),

        ("functions", "analysis", "ERR TRULIC2185", "pure F(a: Integer): Integer {\n if (a > 1) {\n return 1\n }\n}"),
        ("functions", "analysis", "ERR TRULIC2027", "pure F(a: Integer): Integer { return Positive(a) }"),
        ("arithmetic", "analysis", "ERR TRULIC2053", "pure F(a: Integer, parts: Integer): Rational { return a / parts }"),
        ("functions", "analysis", "ERR TRULIC2176", "pure F(): Integer { return Hidden() }"),
        ("functions", "analysis", "ERR TRULIC2120", "pure F(xs: List<Integer>): List<Integer> { return xs.map(Positive) }"),

        ("branching", "analysis", "ERR TRULIC2077: Match on 'Status' does not cover variant 'Paid'", "pure F(s: Status): Integer { return match s {\n Draft => 1\n } }"),
        ("branching", "analysis", "ERR TRULIC2226", "pure F(a: Integer, b: Integer): Integer { return match (a + 1, b) {\n (1, 2) => 1\n (_, _) => 0\n } }"),
        ("branching", "analysis", "ERR TRULIC2050", "pure F(a: Integer): Integer rejects OrderError { return 1 + match a {\n 1 => reject OrderError.Empty\n _ => 0\n } }"),
        ("branching", "proof", "ERR TRULIC3027", "pure F(n: Integer): Integer {\n return match n {\n n when n > 0 => 1\n }\n verify \"x\" { (1) == 1 }\n}"),
        ("branching", "proof", "ERR TRULIC3027: match in `F` is not exhaustive: no arm matches n = 3", "pure F(n: Integer): Integer {\n return match n {\n > 3 => 1\n < 3 => 0\n }\n verify \"x\" {\n (4) == 1\n (2) == 0\n }\n}"),
        ("branching", "proof", "ERR TRULIC3027: decision table in `F` is not exhaustive: no row matches s = Status.Paid", "pure F(s: Status, n: Integer): Integer {\n return match (s, n) {\n (Draft, _) => 1\n (Paid, > 3) => 2\n }\n verify \"x\" {\n (Status.Draft, 1) == 1\n (Status.Paid, 4) == 2\n }\n}"),
        ("branching", "proof", "ERR TRULIC3027: match in `F` is not exhaustive: no arm matches s = Status.Paid", "pure F(s: Status): Integer {\n return match s {\n Draft when true => 1\n }\n verify \"x\" { (Status.Draft) == 1 }\n}"),
        ("branching", "proof", "ERR TRULIC3027: match in `F` is not exhaustive: no arm matches n = 3", "pure F(n: Integer): Integer {\n return match n {\n k when k > 3 => 1\n k when k < 3 => 0\n }\n verify \"x\" {\n (4) == 1\n (2) == 0\n }\n}"),
        // No input reaches the row. The build fails, whether the diagnostic is a warning or an error.
        ("branching", "proof", "FAIL vc.table.reach", "pure F(s: Status): Integer {\n return match s {\n _ => 1\n Paid => 0\n }\n verify \"x\" {\n (Status.Draft) == 1\n (Status.Paid) == 1\n }\n}"),
        ("branching", "proof", "FAIL vc.table.reach", "pure F(n: Integer): Integer {\n return match n {\n > 3 => 1\n > 5 => 2\n _ => 0\n }\n verify \"x\" {\n (4) == 1\n (3) == 0\n }\n}"),
        ("branching", "proof", "ERR TRULIC3022", "pure F(n: Integer): Integer {\n return match n {\n n when n >= 0 => 1\n n when n > 0 => 2\n _ => 0\n }\n verify \"x\" {\n (0) == 1\n (-1) == 0\n }\n}"),
        ("branching", "proof", "ERR TRULIC3022", "pure F(a: Boolean, n: Integer): Integer {\n return match (a, n) {\n (true, _) => 1\n (true, > 3) => 2\n (_, _) => 0\n }\n verify \"x\" {\n (true, 4) == 1\n (false, 4) == 0\n }\n}"),

        ("transitions", "analysis", "ERR TRULIC2020", "union Door {\n Open\n Shut\n transitions {\n init Open\n Close: Open => Shut\n never Open => Shut\n }\n}"),
        ("transitions", "analysis", "ERR TRULIC2026", "union Door {\n Open\n Shut\n Locked\n transitions {\n init Open\n Close: Open => Shut\n Lock: Shut => Locked\n never ever Open => Locked\n }\n}"),
        ("transitions", "analysis", "ERR TRULIC2029", "union Event { Captured }\nunion Payment {\n Open\n Paid\n transitions {\n init Open\n Event { Captured: Open => Paid }\n }\n}"),
        ("transitions", "analysis", "ERR TRULIC2006", "union Event { Captured }\nentity Payment {\n Id: Uuid\n Status: Status\n transitions on Status {\n init Draft\n Event { Captured: _ => Paid }\n }\n}"),

        ("capabilities", "analysis", "ERR TRULIC2119", "pure F(): Instant { return Now() }"),
        ("capabilities", "analysis", "ERR TRULIC2119", "contextual F(): Instant using [CauseId] { return Now() }"),

        ("verification", "analysis", "ERR TRULIC3001", "pure F(a: Integer): Integer { return a }"),
        ("verification", "analysis", "ERR TRULIC3002", "pure F(a: Integer): Integer rejects OrderError check a > 0 rejects OrderError.Empty {\n return a\n verify \"x\" { (1) == 1 }\n}"),
        ("verification", "proof", "ERR TRULIC3005", "pure F(a: Boolean): Integer {\n return a ? 1 : 2\n verify \"x\" { (true) == 1 }\n}"),
        ("verification", "analysis", "ERR TRULIC2002", "pure F(a: Integer): Integer {\n return a\n verify \"x\" { (1) == «___» }\n}"),

        // The left column of the table of habits.
        ("traps", "analysis", "ERR TRULIC2190", "pure F(s: Status): Integer { return match s {\n «draft => 1»\n _ => 2\n } }"),
        ("traps", "syntax", "ERR TRULIC1001", "pure F(n: Integer): Integer { return match n {\n «> 5 && < 10 => 1»\n _ => 0\n } }"),
        ("traps", "syntax", "ERR TRULIC1001", "pure F(a: Boolean): Integer { «return if (a) { 1 } else { 2 }» }"),
        ("traps", "syntax", "ERR TRULIC1001", "pure F(a: Integer): Integer {\n let total = a\n total\n}"),
        ("traps", "syntax", "ERR TRULIC1001", "pure F(a: Integer): Integer {\n let x = a\n «x = x + 1»\n return x\n}"),
        ("traps", "syntax", "ERR TRULIC1001", "pure F(a: Integer): Integer {\n «while» (a > 1) { }\n return a\n}"),
        ("traps", "analysis", "ERR TRULIC2038", "pure F(a: Integer): Integer { return a < 1 ? 0 : F(a - 1) }"),
        ("traps", "analysis", "ERR TRULIC2230", "pure Fee(order: Order): Decimal { return order.Total }\npure F(order: Order): Decimal { return «order.Fee()» }"),
        ("traps", "analysis", "ERR TRULIC2157", "pure F(price: Decimal): Line { return «Line(price, 1)» }"),
        ("traps", "analysis", "ERR TRULIC2213", "pure F(xs: List<Integer>): Integer { return «xs[0]» }"),
        ("traps", "analysis", "ERR TRULIC2175", "pure F(xs: List<Integer>): Integer { return «xs.length()» }"),
        ("traps", "analysis", "ERR TRULIC2002", "pure F(): Option<Integer> { return «null» }"),
        ("traps", "syntax", "ERR TRULIC1001", "pure F(day: Option<Date>, today: Date): Date { return «day ?? today» }"),
        ("traps", "analysis", "ERR TRULIC2159", "pure F(a: «double»): Integer { return 1 }"),
        ("traps", "analysis", "ERR TRULIC2159", "pure F(a: «int»): Integer { return 1 }"),
        ("traps", "analysis", "ERR TRULIC2159", "pure F(a: «DateTime»): Integer { return 1 }"),
        ("traps", "analysis", "ERR TRULIC2106", "pure F(count: Integer): String { return «\"Items: \" + count» }"),
        ("traps", "analysis", "ERR TRULIC2076", "pure F(n: Integer): Integer { return «n / 2» }"),
        ("traps", "analysis", "ERR TRULIC2105", "pure F(): Instant { return «\"2026-03-01T12:00:00\"» }"),
        ("traps", "analysis", "ERR TRULIC2002", "pure F(): Instant { return Moment }"),
        ("traps", "syntax", "ERR TRULIC1015", "pure F(a: Integer): Integer {\n verify \"x\" { (1) == 1 }\n return a\n}"),
        ("traps", "analysis", "ERR TRULIC2173", "pure Fee(q: Quantity): Integer {\n return 1\n verify \"x\" {\n (1) == 1\n (0) rejects Quantity.NotPositive\n }\n}"),
    ];
}
