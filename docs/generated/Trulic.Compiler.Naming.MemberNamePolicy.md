# Module: Trulic.Compiler.Naming.MemberNamePolicy

[Source file](../../src/Trulic.Compiler/Naming/MemberNamePolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- a wrapper reserves its own fields and methods · `IsWrapperMember` · verified
- a transition block owns updates · `GeneratesWith` · verified
- only a method can override a virtual method · `HidesVirtualMethod` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 14 passed ([IsWrapperMember](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/function/4973577261707065724d656d626572) 6, [GeneratesWith](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/function/47656e65726174657357697468) 4, [HidesVirtualMethod](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/function/48696465735669727475616c4d6574686f64) 4)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [5 changes](Trulic.Compiler.Naming.MemberNamePolicy.md#/evidence) · 4 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/5265636f7264466f7262696464656e4d656d626572"></a>

### `private const RecordForbiddenMember`

**Type:** `String`

**Value:** `"Clone"`

<a id="/declarations/const/496e6c696e6552656a656374696f6e54797065"></a>

### `private const InlineRejectionType`

**Type:** `String`

**Value:** `"Rejection"`

<a id="/declarations/const/496e6c696e6556617269616e7473486f6c646572"></a>

### `private const InlineVariantsHolder`

**Type:** `String`

**Value:** `"Variants"`

<a id="/declarations/const/43726561746552656a656374696f6e4e616d65"></a>

### `private const CreateRejectionName`

**Type:** `String`

**Value:** `"CreateRejection"`

<a id="/declarations/const/4d6573736167654d656d626572"></a>

### `private const MessageMember`

**Type:** `String`

**Value:** `"Message"`

<a id="/declarations/const/576974684d656d626572"></a>

### `private const WithMember`

**Type:** `String`

**Value:** `"With"`

<a id="/declarations/const/457175616c6974794d656d62657273"></a>

### `private const EqualityMembers`

**Type:** `Set<String>`

**Defined as:** `Set<String> { "Equals", "GetHashCode", "ToString" }`

<a id="/declarations/const/52657365727665644f626a6563744d656d62657273"></a>

### `private const ReservedObjectMembers`

**Type:** `Set<String>`

**Defined as:** `Set<String> { "GetType", "MemberwiseClone", "ReferenceEquals" }`

<a id="/declarations/const/48696464656e4f626a6563744d656d62657273"></a>

### `private const HiddenObjectMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.EqualityMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/457175616c6974794d656d62657273), [Trulic.Compiler.Naming.MemberNamePolicy.ReservedObjectMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/52657365727665644f626a6563744d656d62657273)

**Type:** `Set<String>`

**Defined as:** `EqualityMembers.union(ReservedObjectMembers)`

<a id="/declarations/const/4f626a6563744d656d62657273"></a>

### `private const ObjectMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.HiddenObjectMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/48696464656e4f626a6563744d656d62657273)

**Type:** `Set<String>`

**Defined as:** `HiddenObjectMembers.add("Finalize")`

<a id="/declarations/const/5265636f72644d656d62657273"></a>

### `private const RecordMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.EqualityMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/457175616c6974794d656d62657273)

**Type:** `Set<String>`

**Defined as:** `EqualityMembers.add("PrintMembers").add("EqualityContract")`

<a id="/declarations/const/506f736974696f6e616c4d656d62657273"></a>

### `private const PositionalMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.RecordMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5265636f72644d656d62657273)

**Type:** `Set<String>`

**Defined as:** `RecordMembers.add("Deconstruct")`

<a id="/declarations/const/5061727365724d656d62657273"></a>

### `private const ParserMembers`

**Type:** `Set<String>`

**Defined as:** `Set<String> { "Parse", "ParseInput", "ParseAt" }`

<a id="/declarations/const/53686170654d656d62657273"></a>

### `private const ShapeMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.ParserMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5061727365724d656d62657273), [Trulic.Compiler.Naming.MemberNamePolicy.PositionalMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/506f736974696f6e616c4d656d62657273)

**Type:** `Set<String>`

**Defined as:** `PositionalMembers.union(ParserMembers).add("Create")`

<a id="/declarations/const/436865636b65644d656d62657273"></a>

### `private const CheckedMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.ShapeMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/53686170654d656d62657273), [Trulic.Compiler.Naming.MemberNamePolicy.WithMember](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/576974684d656d626572) = `"With"`

**Type:** `Set<String>`

**Defined as:** `ShapeMembers.add(WithMember)`

<a id="/declarations/const/416c6961734d656d62657273"></a>

### `private const AliasMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.EqualityMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/457175616c6974794d656d62657273), [Trulic.Compiler.Naming.MemberNamePolicy.ParserMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5061727365724d656d62657273)

**Type:** `Set<String>`

**Defined as:** `Set<String> { "Value", "Create", "CompareTo", "PrintMembers", "Deconstruct", "Checked", "Validate" }.union(EqualityMembers).union(ParserMembers)`

<a id="/declarations/const/577261707065724d656d62657273"></a>

### `private const WrapperMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.EqualityMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/457175616c6974794d656d62657273), [Trulic.Compiler.Naming.MemberNamePolicy.ParserMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5061727365724d656d62657273)

**Type:** `Set<String>`

**Defined as:** `Set<String> { "Value", "Case", "TryGet" }.union(EqualityMembers).union(ParserMembers)`

<a id="/declarations/const/577261707065724d6574686f6473"></a>

### `private const WrapperMethods`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.ParserMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5061727365724d656d62657273)

**Type:** `Set<String>`

**Defined as:** `ParserMembers.add("TryGet")`

<a id="/declarations/const/54797065556e696f6e4d656d62657273"></a>

### `private const TypeUnionMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.InlineVariantsHolder](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/496e6c696e6556617269616e7473486f6c646572) = `"Variants"`, [Trulic.Compiler.Naming.MemberNamePolicy.WrapperMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/577261707065724d656d62657273)

**Type:** `Set<String>`

**Defined as:** `WrapperMembers.add(InlineVariantsHolder)`

<a id="/declarations/const/556e696f6e4d656d62657273"></a>

### `private const UnionMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.InlineVariantsHolder](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/496e6c696e6556617269616e7473486f6c646572) = `"Variants"`, [Trulic.Compiler.Naming.MemberNamePolicy.ParserMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5061727365724d656d62657273), [Trulic.Compiler.Naming.MemberNamePolicy.RecordMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5265636f72644d656d62657273)

**Type:** `Set<String>`

**Defined as:** `RecordMembers.union(ParserMembers).add(InlineVariantsHolder)`

<a id="/declarations/const/496e6c696e654d656d62657273"></a>

### `private const InlineMembers`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.MessageMember](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/4d6573736167654d656d626572) = `"Message"`, [Trulic.Compiler.Naming.MemberNamePolicy.RecordMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/5265636f72644d656d62657273)

**Type:** `Set<String>`

**Defined as:** `RecordMembers.add(MessageMember)`

<a id="/declarations/function/4973577261707065724d656d626572"></a>

### `private pure IsWrapperMember`(name: `String`): `Boolean`

`Set.contains` The result is true if the set contains the value.

**Rule:** `WrapperMembers.contains(name)`

**Reads constants:** [Trulic.Compiler.Naming.MemberNamePolicy.WrapperMembers](Trulic.Compiler.Naming.MemberNamePolicy.md#/declarations/const/577261707065724d656d62657273)

**Verified behaviors:**

- **a wrapper reserves its own fields and methods** _[verified]_ — listed examples checked
  - `"Value"` == true _[verified]_ — returned a value
  - `"Equals"` == true _[verified]_ — returned a value
  - `"ParseInput"` == true _[verified]_ — returned a value
  - `"TryGet"` == true _[verified]_ — returned a value
  - `"value"` == false _[verified]_ — returned a value
  - `"Order"` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/47656e65726174657357697468"></a>

### `private pure GeneratesWith`(checkedRecord: `Boolean`, transitionsPresent: `Boolean`): `Boolean`

**Rule:** `checkedRecord && !transitionsPresent`

**Verified behaviors:**

- **a transition block owns updates** _[verified]_ — listed examples checked
  - <a id="/functions/GeneratesWith/verify/1/row/1"></a>`(checkedRecord: true, transitionsPresent: false)` == true _[verified]_ — returned a value
  - <a id="/functions/GeneratesWith/verify/1/row/2"></a>`(checkedRecord: true, transitionsPresent: true)` == false _[verified]_ — returned a value
  - <a id="/functions/GeneratesWith/verify/1/row/3"></a>`(checkedRecord: false, transitionsPresent: false)` == false _[verified]_ — returned a value
  - <a id="/functions/GeneratesWith/verify/1/row/4"></a>`(checkedRecord: false, transitionsPresent: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `(checkedRecord: Boolean, transitionsPresent: Boolean) -> (transitionsPresent: Boolean, checkedRecord: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Naming.MemberNamePolicy.GeneratesWith` ["a transition block owns updates", row 1](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/GeneratesWith/verify/1/row/1), `Trulic.Compiler.Naming.MemberNamePolicy.GeneratesWith` ["a transition block owns updates", row 4](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/GeneratesWith/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Naming.MemberNamePolicy.GeneratesWith` ["a transition block owns updates", row 2](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/GeneratesWith/verify/1/row/2), `Trulic.Compiler.Naming.MemberNamePolicy.GeneratesWith` ["a transition block owns updates", row 3](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/GeneratesWith/verify/1/row/3)
- `!transitionsPresent -> transitionsPresent` (occurrence 1) caught by `Trulic.Compiler.Naming.MemberNamePolicy.GeneratesWith` ["a transition block owns updates", row 1](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/GeneratesWith/verify/1/row/1), `Trulic.Compiler.Naming.MemberNamePolicy.GeneratesWith` ["a transition block owns updates", row 2](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/GeneratesWith/verify/1/row/2)

<a id="/declarations/function/48696465735669727475616c4d6574686f64"></a>

### `private pure HidesVirtualMethod`(byMethod: `Boolean`, virtualMethod: `Boolean`): `Boolean`

**Rule:** `byMethod && virtualMethod`

**Verified behaviors:**

- **only a method can override a virtual method** _[verified]_ — listed examples checked
  - `(byMethod: true, virtualMethod: true)` == true _[verified]_ — returned a value
  - <a id="/functions/HidesVirtualMethod/verify/1/row/2"></a>`(byMethod: true, virtualMethod: false)` == false _[verified]_ — returned a value
  - <a id="/functions/HidesVirtualMethod/verify/1/row/3"></a>`(byMethod: false, virtualMethod: true)` == false _[verified]_ — returned a value
  - `(byMethod: false, virtualMethod: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 1 caught by examples · 1 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Naming.MemberNamePolicy.HidesVirtualMethod` ["only a method can override a virtual method", row 2](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/HidesVirtualMethod/verify/1/row/2), `Trulic.Compiler.Naming.MemberNamePolicy.HidesVirtualMethod` ["only a method can override a virtual method", row 3](Trulic.Compiler.Naming.MemberNamePolicy.md#/functions/HidesVirtualMethod/verify/1/row/3)

## Verification work

- `Trulic.Compiler.Naming.MemberNamePolicy.IsWrapperMember` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Boundary 2, Draw 4. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Naming.MemberNamePolicy.GeneratesWith` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Naming.MemberNamePolicy.HidesVirtualMethod` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 1.
- Inputs from the budget 18. Evaluator calls 18, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 3

**Mutation:** 5 changes · 4 caught by examples · 1 proved equivalent

## Trust

No trust entries.

