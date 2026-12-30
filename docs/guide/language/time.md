# Time: when does a monthly renewal fall due?

A customer signs up on 31 January. The shop must decide what to do when
February has no 31st. It also needs a rule for a charge at 02:30 when the
clocks change.

```trulic emit
module Shop.Renewals

pure NextBill(start: Date): Date {
    return start.plusClamping(CalendarDuration.Months(1))

    verify "use the last available day" {
        ("2026-01-31") == "2026-02-28"
        ("2024-01-31") == "2024-02-29"
        ("2026-02-28") == "2026-03-28"
    }
}

pure ExactDate(start: Date): Date
    rejects CalendarShiftFault
{
    return start.plus(CalendarDuration.Months(1))

    verify "require the same day number" {
        ("2026-01-31") rejects CalendarShiftFault.NoSuchDayInMonth
        ("2026-01-28") == "2026-02-28"
    }
}

pure ChargeAt(local: LocalDateTime): Instant
    rejects DaylightSavingFault
{
    return local.at(Zone.Of("Europe/Stockholm"))

    verify "02:30 in Stockholm" {
        ("2026-06-11T02:30") == "2026-06-11T00:30:00Z"
        ("2026-03-29T02:30") rejects DaylightSavingFault.SkippedByDaylightSaving
        ("2026-10-25T02:30") rejects DaylightSavingFault.AmbiguousByDaylightSaving
    }
}

shape Period {
    Days: Integer
    Span: CalendarDuration
}

pure BillingPeriod(start: Date, due: Date): Period {
    return Period { Days: start.daysUntil(due), Span: start.calendarDurationUntil(due) }

    verify "same dates in either direction" {
        (start: "2026-01-31", due: "2026-02-28") is { Days: 28, Span: CalendarDuration.Months(1) }
        (start: "2026-02-28", due: "2026-01-31") is { Days: -28, Span: CalendarDuration.Days(-28) }
    }
}

pure ClosesOn(date: Date): DayOfWeek {
    return date.EndOfMonth.DayOfWeek

    verify "the final day" { ("2026-02-01") == DayOfWeek.Saturday }
}

pure InOffset(local: LocalDateTime): Instant {
    return local.at(Zone.FixedOffset(2, 0))

    verify "two hours east" { ("2026-06-11T02:30") == "2026-06-11T00:30:00Z" }
}
```

## Choose a calendar rule

- `NextBill` uses the last available day. A leap year changes the answer.
- `ExactDate` refuses the shift if the same day does not exist. The caller
  must decide how to handle that refusal.

Watch the third row of `NextBill`. A month after 28 February is 28 March.
If the contract keeps the original day, calculate each due date from the
original start. Repeated shifts can lose the 31st.

Use `CalendarDuration.Months(1)` for a calendar month. For an exact interval
such as 24 hours, use `Duration("PT24H")` with an `Instant`. See
`trulic guide capabilities` for the time of the call.

## Measure a billing period

`BillingPeriod` answers two different questions about the same dates.
From 31 January to 28 February 2026, `daysUntil` counts 28 days.
`calendarDurationUntil` counts one whole month because the shift can
use the last available day.

Read the reverse row too. A month back from 28 February would land on
28 January and pass the target. The span back is minus 28 days.
For dates, `start.plusClamping(start.calendarDurationUntil(due))`
returns the due date. A calendar span carries no time of day.

`ClosesOn` reads the weekday of the last day of the month. February
2026 closes on Saturday. Use `date.StartOfMonth` for the first day
and `date.DaysInMonth` for the number of days in that month.

## Turn a local time into an instant

A `LocalDateTime` names a date and a time on the clock. It has no zone.
`ChargeAt` supplies the customer's zone explicitly. In Stockholm, 02:30
occurs once on the June date, never on the March date and twice on the
October date. The last two rows check different refusals.

Use `.at(zone)` when the rule requires a unique instant. If the policy
chooses one occurrence of a repeated time, `.atEarlier(zone)` and
`.atLater(zone)` select the first and second. Test the spring gap separately.
Use `instant.in(zone)` to go from an instant to the local date and time.

`InOffset` uses a fixed offset of two hours east of UTC. It agrees with
Stockholm in June. In winter the fixed offset stays the same while the
city changes. Use `Zone.Utc` for UTC. A fixed offset suits a contract
that specifies the offset itself.
