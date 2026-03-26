using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class ParseDiagTests
{
    [Fact]
    public void Diag_TableNoWildcard()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(x: String): Decimal
            {
              return table (x) {
                ("a") => 1.00
                ("b") => 2.00
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_TableSimpleWildcard()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(x: String): Decimal
            {
              return table (x) {
                ("a") => 1.00
                (_)   => 0.00
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_TableTwoColumnWildcard()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(x: String, y: Decimal): Decimal
            {
              return table (x, y) {
                ("a", _) => 1.00
                (_, _)   => 0.00
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_TableWithComparisonPattern()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(x: String, y: Decimal): Decimal
            {
              return table (x, y) {
                ("a", >= 100.00) => 1.00
                (_, _)           => 0.00
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_EmitsVerifyWithConstructor()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            union OrderEvent { OrderSubmitted(OrderId: String) }
            error OrderError { Bad }
            contextual SubmitOrder(order: String): String
              rejects OrderError
              emits OrderEvent
              using [Moment]
              verify "emits event" {
                ("draft", moment: "2026-01-20T12:00:00Z")
                  == "submitted"
                  emits [OrderEvent.OrderSubmitted { OrderId: "aaa" }]
              }
            {
              return "submitted";
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_TaggedParam()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            tag PII
            pure Extract(email: @PII String): String
            {
              return email;
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_MultiLineParams()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Argon2id(
              password: String,
              salt: String,
              iterations: Integer
            ): String
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_TwoLineParams()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(
              a: String, b: String
            ): String
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_ParamsWithNewlineBeforeClose()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(a: String
            ): String
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_DocCommentBeforeBodiless()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            /// A hash function.
            pure Sha256(data: String): String
            /// Another hash.
            pure Sha512(data: String): String
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_MultiDocMultiLineBodiless()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            /// Doc line 1.
            /// Doc line 2.
            pure Argon2id(
              password: String,
              salt: String
            ): String
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_UsingCapabilityList()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            contextual GetTime(label: String): String
              using [Moment]
            {
              return label;
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_UsingMultipleCapabilities()
    {
        var m = TrulicParser.Parse("""
            module Test.Diag
            contextual Audit(userId: String): String
              using [Moment, CauseId]
              verify "Audit stamp" {
                ("user-1", moment: "2026-02-01T10:00:00Z", causeId: "10000000-0000-0000-0000-000000000001")
                  == "user-1"
              }
            {
              return userId;
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Match expression with block arms (EventsAndProjections lines 67-74)
    // =========================================================================

    [Fact]
    public void Diag_MatchWithBlockArm()
    {
        // Match arm whose body is a block { ... } rather than a single expression
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(x: String): String
            {
              return match x {
                "a" => {
                  return "yes";
                }
                _ => "no"
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_MatchBlockArmWithEmit()
    {
        // Match arm containing emit + return (EventsAndProjections pattern)
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Evt { Happened(Id: String) }
            error Err { Bad }
            contextual Fn(status: String): String
              rejects Err
              emits Evt
              using [Moment]
            {
              match status {
                "draft" => {
                  emit Evt.Happened("123");
                  return "ok";
                }
                _ => reject Err.Bad
              };
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Match as a statement (terminated by semicolon)
    // =========================================================================

    [Fact]
    public void Diag_MatchStatementWithSemicolon()
    {
        // match used as a statement (not inside return), terminated by ;
        var m = TrulicParser.Parse("""
            module Test.Diag
            error Err { Bad }
            pure Fn(x: String): String
              rejects Err
            {
              match x {
                "a" => {
                  return "yes";
                }
                _ => reject Err.Bad
              };
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Emit statement standalone
    // =========================================================================

    [Fact]
    public void Diag_EmitStatement()
    {
        // emit as a standalone statement with constructor call
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Evt { Happened(Id: String, At: String) }
            contextual Fn(id: String): String
              emits Evt
              using [Moment]
            {
              emit Evt.Happened(id, Moment);
              return "done";
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Indexing syntax (NOT in v0.2 scope - expect failure)
    // =========================================================================

    [Fact(Skip = "Requires v0.2: indexing syntax expr[n] not yet supported")]
    public void Diag_IndexingSyntax_NotSupported()
    {
        // Indexing: expr[1] — used in Governance line 73
        // This is expected to fail since PostfixOp only supports . and ()
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(s: String): String
            {
              return s.split("@")[1];
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Encoding.trulic patterns (all bodiless pure + error declaration)
    // =========================================================================

    [Fact]
    public void Diag_EncodingFile_BodilessPureWithResultType()
    {
        // Pattern from Encoding.trulic: bodiless pure returning Result<T, E>
        var m = TrulicParser.Parse("""
            module Test.Diag
            error EncodingError {
              InvalidHexCharacter(Position: Integer, Character: String)
              InvalidHexLength(Length: Integer)
            }
            pure ToHex(data: Bytes): String
            pure FromHex(text: String): Result<Bytes, EncodingError>
            pure ToBase64(data: Bytes): String
            pure FromBase64(text: String): Result<Bytes, EncodingError>
            pure ToUtf8(text: String): Bytes
            pure FromUtf8(data: Bytes): Result<String, EncodingError>
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // AdvancedPatterns after line 80: generic constructors, is-pattern, list args
    // =========================================================================

    [Fact]
    public void Diag_AdvancedPatterns_GenericShapeConstructor()
    {
        // Return a generic shape constructor: Page<Product> { ... }
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
              PageSize: Integer
              TotalCount: Integer
            }
            shape Product {
              Name: String
            }
            pure FirstPage(products: List<Product>): Page<Product>
            {
              return Page<Product> {
                Items: products,
                PageNumber: 1,
                PageSize: 50,
                TotalCount: products.length,
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_AdvancedPatterns_VerifyIsPattern()
    {
        // verify ... is { field: value, ... } structural assertion
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
              PageSize: Integer
              TotalCount: Integer
            }
            shape Product {
              Name: String
              example Widget { Name: "Widget" }
            }
            pure FirstPage(products: List<Product>): Page<Product>
              verify "First page envelope" {
                ([Product.Widget]) is {
                  PageNumber: 1,
                  PageSize: 50,
                  TotalCount: 1,
                }
              }
            {
              return Page<Product> {
                Items: products,
                PageNumber: 1,
                PageSize: 50,
                TotalCount: products.length,
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_AdvancedPatterns_ListLiteralInVerifyArg()
    {
        // verify arg is a list literal: ([Product.Widget])
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Product {
              Name: String
              example Widget { Name: "Widget" }
            }
            pure Count(products: List<Product>): Integer
              verify "count" {
                ([Product.Widget]) == 1
              }
            {
              return products.length;
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_AdvancedPatterns_BytesLiteral()
    {
        // Bytes literal with hex values: [0x48, 0x69]
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Attachment {
              Name: String
              Content: Bytes
              example Tiny {
                Name: "hello.bin"
                Content: [0x48, 0x69]
              }
            }
            pure AttachmentSize(a: Attachment): Integer
              verify "Attachment size" {
                (Attachment.Tiny) == 2
              }
            {
              return a.Content.length;
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // EventsAndProjections: full contextual with match+emit+block arms
    // =========================================================================

    [Fact]
    public void Diag_ContextualWithMatchEmitBlockArm()
    {
        // Full pattern from EventsAndProjections SubmitOrder
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Status {
              Draft
              Submitted
            }
            union Evt {
              OrderSubmitted(Id: String, At: String)
            }
            error Err {
              InvalidStateTransition(From: String, To: String)
            }
            contextual SubmitOrder(status: String): String
              rejects Err
              emits Evt
              using [Moment]
            {
              match status {
                "draft" => {
                  emit Evt.OrderSubmitted("123", Moment);
                  return "submitted";
                }
                _ => reject Err.InvalidStateTransition("NonDraft", "Submitted")
              };
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // EventsAndProjections: projection declaration
    // =========================================================================

    [Fact]
    public void Diag_ProjectionDeclaration()
    {
        // projection ... handles ... { init { ... } when Variant(evt) { ... } }
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Evt {
              OrderSubmitted(Id: String)
              PaymentCaptured(Amount: Decimal)
            }
            shape Dashboard {
              OrdersSubmitted: Integer
              TotalPaid: Decimal
            }
            projection Dashboard handles Evt {
              init {
                OrdersSubmitted: 0,
                TotalPaid: 0.00,
              }
              when OrderSubmitted(evt) {
                return state with {
                  OrdersSubmitted: state.OrdersSubmitted + 1,
                };
              }
              when PaymentCaptured(evt) {
                return state with {
                  TotalPaid: state.TotalPaid + evt.Amount,
                };
              }
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Governance: tagged verify assertion
    // =========================================================================

    [Fact]
    public void Diag_VerifyTaggedAssertion()
    {
        // verify with `tagged [@PII]` assertion
        var m = TrulicParser.Parse("""
            module Test.Diag
            tag PII propagates
            pure Extract(email: @PII String): String
              verify "Extract domain keeps PII tag" {
                ("alice@example.com") is "example.com" tagged [@PII]
              }
            {
              return email;
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Governance: match with with-expression in return
    // =========================================================================

    [Fact]
    public void Diag_MatchArmWithWithExpression()
    {
        // match arm returning: order with { Status: OrderStatus.Submitted }
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Status {
              Draft
              Submitted
            }
            shape Order {
              Id: String
              Status: Status
            }
            pure Fn(order: Order): Order
            {
              return match order.Status {
                Draft => order with { Status: Status.Submitted }
                _ => order
              };
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Narrowing diagnostics: isolating what fails in the 4 broken tests
    // =========================================================================

    // --- Union with comma-separated simple variants (not valid Trulic — variants are newline-separated) ---
    [Fact]
    public void Diag_UnionCommaSeparatedSimpleVariants()
    {
        // union Status { Draft, Submitted } — comma-separated bare variants are not valid
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Diag
            union Status { Draft, Submitted }
            """);
        Assert.True(module is null || diagnostics.Count > 0);
    }

    [Fact]
    public void Diag_UnionNewlineSeparatedSimpleVariants()
    {
        // Same union but newline-separated (no commas)
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Status {
              Draft
              Submitted
            }
            """);
        Assert.NotNull(m);
    }

    // --- Generic shape declaration ---
    [Fact]
    public void Diag_GenericShapeDeclaration()
    {
        // shape Page<T> { ... } — generic type parameter on shape
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_NonGenericShapeDeclaration()
    {
        // Baseline: non-generic shape should parse fine
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Product {
              Name: String
            }
            """);
        Assert.NotNull(m);
    }

    // --- Generic shape + function using it ---
    [Fact]
    public void Diag_FunctionReturningGenericShape()
    {
        // pure Fn(): Page<Product> — generic type in return position
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Product { Name: String }
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }
            pure Fn(p: Product): Page<Product>
            {
              return Page<Product> {
                Items: [p],
                PageNumber: 1,
              };
            }
            """);
        Assert.NotNull(m);
    }

    // --- Generic constructor expression ---
    [Fact]
    public void Diag_GenericConstructorExpr()
    {
        // Page<Product> { Items: ..., PageNumber: 1 } as expression
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }
            shape Product { Name: String }
            pure Fn(p: Product): Page<Product>
            {
              return Page<Product> { Items: [p], PageNumber: 1 };
            }
            """);
        Assert.NotNull(m);
    }

    // --- Verify with "is { ... }" structural assertion ---
    [Fact]
    public void Diag_VerifyIsStructuralAssertion()
    {
        // verify "..." { (...) is { field: value } }
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Point {
              X: Integer
              Y: Integer
            }
            pure Origin(): Point
              verify "origin" {
                () is { X: 0, Y: 0 }
              }
            {
              return Point { X: 0, Y: 0 };
            }
            """);
        Assert.NotNull(m);
    }

    // --- List literal in verify args ---
    [Fact]
    public void Diag_VerifyWithListLiteralArg()
    {
        // verify arg using list literal: ([item])
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Product {
              Name: String
              example Widget { Name: "W" }
            }
            pure Count(ps: List<Product>): Integer
              verify "count" {
                ([Product.Widget]) == 1
              }
            {
              return ps.length;
            }
            """);
        Assert.NotNull(m);
    }

    // --- With-expression in match arm ---
    [Fact]
    public void Diag_WithExpressionAlone()
    {
        // x with { Field: value } outside of match
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Point {
              X: Integer
              Y: Integer
            }
            pure MoveX(p: Point): Point
            {
              return p with { X: p.X + 1 };
            }
            """);
        Assert.NotNull(m);
    }

    // --- Match arm using bare identifier (union variant) as pattern ---
    [Fact]
    public void Diag_MatchOnUnionVariantBareIdent()
    {
        // match x { Draft => ... } where Draft is a union variant (not string)
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Status {
              Draft
              Submitted
            }
            pure Fn(s: Status): String
            {
              return match s {
                Draft => "d"
                Submitted => "s"
              };
            }
            """);
        Assert.NotNull(m);
    }

    // --- Encoding.trulic: full file parse (bodiless pures + error with doc comments) ---
    [Fact]
    public void Diag_EncodingFullFile()
    {
        var m = TrulicParser.Parse("""
            module Standard.Encoding

            /// Converts bytes to hexadecimal string (lowercase).
            pure ToHex(data: Bytes): String

            /// Converts hexadecimal string to bytes.
            pure FromHex(text: String): Result<Bytes, EncodingError>

            /// Converts bytes to Base64 string.
            pure ToBase64(data: Bytes): String

            /// Converts Base64 string to bytes.
            pure FromBase64(text: String): Result<Bytes, EncodingError>

            /// Converts string to UTF-8 bytes.
            pure ToUtf8(text: String): Bytes

            /// Converts UTF-8 bytes to string.
            pure FromUtf8(data: Bytes): Result<String, EncodingError>

            /// Errors for encoding/decoding operations.
            error EncodingError {
              /// Invalid hexadecimal character encountered
              InvalidHexCharacter(Position: Integer, Character: String)
              /// Hexadecimal string has odd length
              InvalidHexLength(Length: Integer)
              /// Invalid Base64 character encountered
              InvalidBase64Character(Position: Integer, Character: String)
              /// Invalid UTF-8 byte sequence
              InvalidUtf8Sequence(Position: Integer)
            }
            """);
        Assert.NotNull(m);
    }

    // --- AdvancedPatterns: narrowing what fails after line 80 ---

    [Fact]
    public void Diag_AdvancedPatterns_ContextualCreateAuditStamp()
    {
        // contextual with using + verify from AdvancedPatterns line 70-78
        var m = TrulicParser.Parse("""
            module Test.Diag
            contextual CreateAuditStamp(userId: String): String
              using [Moment, CauseId]
              verify "Audit stamp" {
                ("user-1", moment: "2026-02-01T10:00:00Z", causeId: "10000000-0000-0000-0000-000000000001")
                  == "user-1"
              }
            {
              return userId;
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_AdvancedPatterns_ListTypeInParam()
    {
        // List<Product> as parameter type
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Product { Name: String }
            pure Count(ps: List<Product>): Integer
            {
              return ps.length;
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_AdvancedPatterns_ReturnGenericType()
    {
        // Return type Page<Product> (generic concrete type)
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Product { Name: String }
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }
            pure Fn(p: Product): Page<Product>
            """);
        Assert.NotNull(m);
    }

    // --- EventsAndProjections: narrowing match+emit+block ---

    [Fact]
    public void Diag_MatchWithBlockArm_NoEmit()
    {
        // Block arm with return only (no emit) — isolates block arm parsing
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure Fn(x: String): String
            {
              match x {
                "a" => {
                  return "yes";
                }
                _ => {
                  return "no";
                }
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_EmitThenReturn()
    {
        // emit followed by return in same block (no match)
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Evt { Happened(Id: String) }
            contextual Fn(id: String): String
              emits Evt
              using [Moment]
            {
              emit Evt.Happened(id);
              return "done";
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_MatchWithRejectArm()
    {
        // match arm that uses reject (not return)
        var m = TrulicParser.Parse("""
            module Test.Diag
            error Err { Bad }
            pure Fn(x: String): String
              rejects Err
            {
              match x {
                "ok" => {
                  return "yes";
                }
                _ => reject Err.Bad
              };
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_MatchEmitInsideBlockArm()
    {
        // emit inside a match block arm
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Evt { Happened(Id: String) }
            contextual Fn(id: String): String
              emits Evt
              using [Moment]
            {
              match id {
                "x" => {
                  emit Evt.Happened(id);
                  return "done";
                }
                _ => {
                  return "skip";
                }
              };
            }
            """);
        Assert.NotNull(m);
    }

    // --- Projection: narrowing individual parts ---

    [Fact]
    public void Diag_ProjectionInitOnly()
    {
        // Minimal projection with just init block
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Evt { Something(Id: String) }
            shape State { Count: Integer }
            projection State handles Evt {
              init {
                Count: 0,
              }
              when Something(evt) {
                return state with { Count: state.Count + 1 };
              }
            }
            """);
        Assert.NotNull(m);
    }

    // --- Verify emits assertion (EventsAndProjections line 58) ---

    [Fact]
    public void Diag_VerifyEmitsAssertion()
    {
        // verify assertion with emits [...] clause
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Evt { Happened(Id: String) }
            contextual Fn(id: String): String
              emits Evt
              using [Moment]
              verify "emits event" {
                ("x", moment: "2026-01-01T00:00:00Z")
                  == "done"
                  emits [Evt.Happened { Id: "x" }]
              }
            {
              emit Evt.Happened(id);
              return "done";
            }
            """);
        Assert.NotNull(m);
    }

    // --- Shape with inline fields (comma-separated on one line) ---
    [Fact]
    public void Diag_ShapeInlineFields()
    {
        // shape Point { X: Integer, Y: Integer } — comma-separated fields not valid Trulic
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Diag
            shape Point { X: Integer, Y: Integer }
            """);
        Assert.True(module is null || diagnostics.Count > 0);
    }

    // --- Shape with example containing inline fields ---
    [Fact]
    public void Diag_ShapeExampleInlineFields()
    {
        // shape with example that has inline comma-separated fields
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Product {
              Name: String
              example Widget { Name: "Widget" }
            }
            """);
        Assert.NotNull(m);
    }

    // =========================================================================
    // Narrowing: comma-separated vs newline-separated in shapes and unions
    // =========================================================================

    [Fact]
    public void Diag_ShapeTwoFieldsNewlineSep()
    {
        // Two fields, newline-separated (no commas)
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Point {
              X: Integer
              Y: Integer
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_ShapeTwoFieldsCommaSep()
    {
        // Two fields, comma-separated on one line — not valid Trulic
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Diag
            shape Point {
              X: Integer, Y: Integer
            }
            """);
        Assert.True(module is null || diagnostics.Count > 0);
    }

    [Fact]
    public void Diag_ShapeTwoFieldsCommaMultiLine()
    {
        // Two fields, comma-terminated on separate lines — not valid Trulic
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Diag
            shape Point {
              X: Integer,
              Y: Integer,
            }
            """);
        Assert.True(module is null || diagnostics.Count > 0);
    }

    [Fact]
    public void Diag_UnionSimpleVariantsNewlineSep()
    {
        // Simple (no-payload) union variants, newline-separated
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Status {
              Draft
              Submitted
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_UnionSimpleVariantsCommaSepInline()
    {
        // Simple union variants, comma-separated on one line — not valid Trulic
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Diag
            union Status {
              Draft, Submitted
            }
            """);
        Assert.True(module is null || diagnostics.Count > 0);
    }

    [Fact]
    public void Diag_UnionMixedVariants()
    {
        // Mix of simple and payload variants
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Status {
              Draft
              Submitted
              Paid
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_UnionSingleSimpleVariant()
    {
        // Single simple (no-payload) variant
        var m = TrulicParser.Parse("""
            module Test.Diag
            union Status { Draft }
            """);
        Assert.NotNull(m);
    }

    // --- Encoding: doc comment before error (isolating the break point) ---

    [Fact]
    public void Diag_ErrorWithDocComments()
    {
        // error declaration with doc comments on variants
        var m = TrulicParser.Parse("""
            module Test.Diag
            /// Errors for encoding/decoding.
            error EncodingError {
              /// Invalid hex character
              InvalidHexCharacter(Position: Integer, Character: String)
              /// Odd hex length
              InvalidHexLength(Length: Integer)
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_ErrorWithoutDocComments()
    {
        // error declaration without doc comments
        var m = TrulicParser.Parse("""
            module Test.Diag
            error EncodingError {
              InvalidHexCharacter(Position: Integer, Character: String)
              InvalidHexLength(Length: Integer)
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_BodilessPureThenDocThenError()
    {
        // bodiless pure, then doc comment, then error — like Encoding.trulic
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure ToHex(data: Bytes): String
            /// Errors doc.
            error EncodingError {
              InvalidHexCharacter(Position: Integer)
            }
            """);
        Assert.NotNull(m);
    }

    [Fact]
    public void Diag_MultipleBodilessPureThenError()
    {
        // Multiple bodiless pures then error — Encoding.trulic pattern
        var m = TrulicParser.Parse("""
            module Test.Diag
            pure ToHex(data: Bytes): String
            pure FromHex(text: String): Result<Bytes, EncodingError>
            error EncodingError {
              InvalidHexCharacter(Position: Integer)
            }
            """);
        Assert.NotNull(m);
    }

    // --- With-expression isolation ---

    [Fact]
    public void Diag_WithExpressionNewlineFields()
    {
        // x with { Field: value } using newline-separated fields
        var m = TrulicParser.Parse("""
            module Test.Diag
            shape Point {
              X: Integer
              Y: Integer
            }
            pure MoveX(p: Point): Point
            {
              return p with {
                X: p.X + 1,
              };
            }
            """);
        Assert.NotNull(m);
    }
}
