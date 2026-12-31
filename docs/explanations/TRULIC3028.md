# TRULIC3028: a state cannot occur

An arrow leads to the state, so the diagram shows a route. The guards, checks and
updates on that route refuse every history that a caller can start from `init`.
Trulic took each command and fact from each start until no new state appeared, and
none of these histories entered the state.

Here each approval clears the other one, so `Unlock` never finds both:

```trulic fails TRULIC3028
module Site.ClearedLock

union DoorState {
    Locked
    Open
}

union Approval {
    First
    Second
}

error DoorError {
    NeedsBoth
}

shape Door {
    State: DoorState
    First: Boolean
    Second: Boolean

    transitions on State {
        init { State: Locked, First: false, Second: false }

        Approval {
            First: _ => unchanged
                with { First: true, Second: false }
            Second: _ => unchanged
                with { First: false, Second: true }
        }

        Unlock: Locked => Open
            check First && Second rejects DoorError.NeedsBoth

        verify "one approval is not enough" {
            [] == Door.Shut
            [Approval.Second, Approval.First] == Door.FirstOnly
            then Unlock() rejects DoorError.NeedsBoth
            [Approval.First, Approval.Second] == Door.SecondOnly
            then Unlock() rejects DoorError.NeedsBoth
        }
        verify "two approvals open the door" { Unlock(Door.Both) is { State: DoorState.Open } }
    }

    example Shut { State: DoorState.Locked, First: false, Second: false }
    example FirstOnly { State: DoorState.Locked, First: true, Second: false }
    example SecondOnly { State: DoorState.Locked, First: false, Second: true }
    example Both { State: DoorState.Locked, First: true, Second: true }
}
```

Each row passes. The last one starts from a record with both approvals, and no
history gives that record.

Ask the policy owner whether the state must occur.

## The state must occur

Correct the update, guard or check that keeps it out. Here each approval keeps the
other, and the rows start from `init`:

```trulic emit
module Site.SharedLock

union DoorState {
    Locked
    Open
}

union Approval {
    First
    Second
}

error DoorError {
    NeedsBoth
}

shape Door {
    State: DoorState
    First: Boolean
    Second: Boolean

    transitions on State {
        init { State: Locked, First: false, Second: false }

        Approval {
            First: _ => unchanged
                with { First: true }
            Second: _ => unchanged
                with { Second: true }
        }

        Unlock: Locked => Open
            check First && Second rejects DoorError.NeedsBoth

        verify "one approval is not enough" {
            [Approval.First] is { State: DoorState.Locked, First: true, Second: false }
            then Unlock() rejects DoorError.NeedsBoth
            [Approval.Second] is { First: false, Second: true }
            then Unlock() rejects DoorError.NeedsBoth
        }
        verify "two approvals open the door" {
            [Approval.First, Approval.Second] is { First: true, Second: true }
            then Unlock() is { State: DoorState.Open }
        }
    }
}
```

The guide now shows a shortest history that enters `Open`. Check that history too:
it can be shorter than the policy allows.

## The state must never occur

Remove the state and its arrows. If stored records can still have the state, keep it
and set the severity in `trulic.json`:

```json
{ "diagnostics": { "TRULIC3028": "info" } }
```

`TRULIC2021` reports a state without any route of arrows from `init`. Trulic reports
`TRULIC3028` only after a complete search. See `trulic guide exploration` for the
limits of that search.
