# Module: Trulic.Compiler.Analysis.MemberPolicy

[Source file](../../src/Trulic.Compiler/Analysis/MemberPolicy.trulic)

_Project: `src/Trulic.Compiler`_

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** none
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** no changes tested
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/54656d706f72616c"></a>

### `private const Temporal`

**Type:** List\<[TemporalMember](Trulic.Compiler.Analysis.MemberPolicy.md#/declarations/shape/54656d706f72616c4d656d626572)\>

**Defined as:** `[TemporalMember { Receiver: "Instant", Name: "in", Returns: "LocalDateTime", Argument: Some("Zone"), Fault: None, Form: TemporalForm.Project }, TemporalMember { Receiver: "Date", Name: "Year", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.Component }, TemporalMember { Receiver: "Date", Name: "Month", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.Component }, TemporalMember { Receiver: "Date", Name: "Day", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.Component }, TemporalMember { Receiver: "Date", Name: "DayOfYear", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.Component }, TemporalMember { Receiver: "Date", Name: "DayOfWeek", Returns: "DayOfWeek", Argument: None, Fault: None, Form: TemporalForm.DayOfWeek }, TemporalMember { Receiver: "Date", Name: "StartOfMonth", Returns: "Date", Argument: None, Fault: None, Form: TemporalForm.StartOfMonth }, TemporalMember { Receiver: "Date", Name: "EndOfMonth", Returns: "Date", Argument: None, Fault: None, Form: TemporalForm.EndOfMonth }, TemporalMember { Receiver: "Date", Name: "DaysInMonth", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.DaysInMonth }, TemporalMember { Receiver: "Date", Name: "daysUntil", Returns: "Integer", Argument: Some("Date"), Fault: None, Form: TemporalForm.DaysUntil }, TemporalMember { Receiver: "Date", Name: "plus", Returns: "Date", Argument: Some("CalendarDuration"), Fault: Some("CalendarShiftFault"), Form: TemporalForm.ShiftDate }, TemporalMember { Receiver: "Date", Name: "plusClamping", Returns: "Date", Argument: Some("CalendarDuration"), Fault: None, Form: TemporalForm.ClampDate }, TemporalMember { Receiver: "Date", Name: "calendarDurationUntil", Returns: "CalendarDuration", Argument: Some("Date"), Fault: None, Form: TemporalForm.BetweenDate }, TemporalMember { Receiver: "Time", Name: "Hour", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.Component }, TemporalMember { Receiver: "Time", Name: "Minute", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.Component }, TemporalMember { Receiver: "Time", Name: "Second", Returns: "Integer", Argument: None, Fault: None, Form: TemporalForm.Component }, TemporalMember { Receiver: "LocalDateTime", Name: "Date", Returns: "Date", Argument: None, Fault: None, Form: TemporalForm.Date }, TemporalMember { Receiver: "LocalDateTime", Name: "Time", Returns: "Time", Argument: None, Fault: None, Form: TemporalForm.Time }, TemporalMember { Receiver: "LocalDateTime", Name: "StartOfDay", Returns: "LocalDateTime", Argument: None, Fault: None, Form: TemporalForm.StartOfDay }, TemporalMember { Receiver: "LocalDateTime", Name: "at", Returns: "Instant", Argument: Some("Zone"), Fault: Some("DaylightSavingFault"), Form: TemporalForm.At }, TemporalMember { Receiver: "LocalDateTime", Name: "atEarlier", Returns: "Instant", Argument: Some("Zone"), Fault: None, Form: TemporalForm.AtEarlier }, TemporalMember { Receiver: "LocalDateTime", Name: "atLater", Returns: "Instant", Argument: Some("Zone"), Fault: None, Form: TemporalForm.AtLater }, TemporalMember { Receiver: "LocalDateTime", Name: "plus", Returns: "LocalDateTime", Argument: Some("CalendarDuration"), Fault: Some("CalendarShiftFault"), Form: TemporalForm.Shift }, TemporalMember { Receiver: "LocalDateTime", Name: "plusClamping", Returns: "LocalDateTime", Argument: Some("CalendarDuration"), Fault: None, Form: TemporalForm.Clamp }, TemporalMember { Receiver: "LocalDateTime", Name: "calendarDurationUntil", Returns: "CalendarDuration", Argument: Some("LocalDateTime"), Fault: None, Form: TemporalForm.Between }]`

<a id="/declarations/const/427974654d656d62657273"></a>

### `private const ByteMembers`

**Type:** List\<[ByteMember](Trulic.Compiler.Analysis.MemberPolicy.md#/declarations/shape/427974654d656d626572)\>

**Defined as:** `[ByteMember { Name: "Length", Returns: "Integer", Arity: 0, Call: ".Length", IsProperty: true }, ByteMember { Name: "get", Returns: "Option<Integer>", Arity: 1, Call: ".Get({1})", IsProperty: false }, ByteMember { Name: "contains", Returns: "Boolean", Arity: 1, Call: ".Contains({1})", IsProperty: false }, ByteMember { Name: "take", Returns: "Bytes", Arity: 1, Call: ".Take({1})", IsProperty: false }, ByteMember { Name: "drop", Returns: "Bytes", Arity: 1, Call: ".Drop({1})", IsProperty: false }, ByteMember { Name: "Reverse", Returns: "Bytes", Arity: 0, Call: ".Reverse()", IsProperty: false }]`

<a id="/declarations/enum/54656d706f72616c466f726d"></a>

### `private enum TemporalForm`

| Member | Value | Wire string |
|---|---|---|
| `Project` | 0 | `Project` |
| `Component` | 1 | `Component` |
| `DayOfWeek` | 2 | `DayOfWeek` |
| `StartOfMonth` | 3 | `StartOfMonth` |
| `EndOfMonth` | 4 | `EndOfMonth` |
| `DaysInMonth` | 5 | `DaysInMonth` |
| `DaysUntil` | 6 | `DaysUntil` |
| `ShiftDate` | 7 | `ShiftDate` |
| `ClampDate` | 8 | `ClampDate` |
| `BetweenDate` | 9 | `BetweenDate` |
| `Date` | 10 | `Date` |
| `Time` | 11 | `Time` |
| `StartOfDay` | 12 | `StartOfDay` |
| `At` | 13 | `At` |
| `AtEarlier` | 14 | `AtEarlier` |
| `AtLater` | 15 | `AtLater` |
| `Shift` | 16 | `Shift` |
| `Clamp` | 17 | `Clamp` |
| `Between` | 18 | `Between` |

<a id="/declarations/shape/54656d706f72616c4d656d626572"></a>

### `private shape TemporalMember`

| Field | Type |
|-------|------|
| `Receiver` | `String` |
| `Name` | `String` |
| `Returns` | `String` |
| `Argument` | `Option<String>` |
| `Fault` | `Option<String>` |
| `Form` | [TemporalForm](Trulic.Compiler.Analysis.MemberPolicy.md#/declarations/enum/54656d706f72616c466f726d) |

<a id="/declarations/shape/427974654d656d626572"></a>

### `private shape ByteMember`

| Field | Type |
|-------|------|
| `Name` | `String` |
| `Returns` | `String` |
| `Arity` | `Integer` |
| `Call` | `String` |
| `IsProperty` | `Boolean` |

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 0

**Mutation:** No changes tested

## Trust

No trust entries.

