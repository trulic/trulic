# Evidence: did the gate open or did someone just try the ticket?

An invalid ticket should leave the gate closed. A valid ticket should open it.
Both calls reach the same arrow. Only one completes the transition.

```trulic emit
module Shop.Admission

error GateError {
    WrongTicket
}

union Gate {
    Closed
    Open

    transitions {
        init Closed

        Enter(valid: Boolean): Closed => Open
            check valid rejects GateError.WrongTicket

        verify "try again with the right ticket" {
            Enter(Closed, false) rejects GateError.WrongTicket
            then Enter(true) == Open
        }
    }
}
```

## Read the two steps

Run `trulic compile`. Open `docs/generated/Shop.Admission.md` and find
**Verified transitions**.

| Step | Before | What the example checks | After |
|---|---|---|---|
| 1 | Closed | The gate refuses the ticket with `WrongTicket` | Closed |
| 2 | Closed | The gate accepts the next ticket | Open |

Under **State transitions**, the arrow has both a **Verified rejection**
and a **Verified transition**. Both examples passed. The first verified
the refusal. A route marked **Explored transition** records a move that
Trulic observed in its search. That observation supplies no expected result.

In the HTML guide, select the arrow under **Routes and evidence**.
Use **Previous** and **Next** to follow the history. For a failed history,
start with **First failure**. A later mismatch may follow from that step.
See `trulic guide documentation` to create the HTML guide.

## Read the evidence for the rule

**Evidence in this build** lists two passed examples and three outcomes.
The outcomes are the command route and the two answers to its check.
A row can exercise more than one outcome. Look at what each row expects
before you use these counts to judge the rule.

- **Examples** check the listed inputs. A proof covers its stated domain.
  A sample covers only the cases it checked. See `trulic guide verification`.
- **Would we notice a change?** Look under **Evidence** for the row that
  catches each change. Step 1 catches a check that always accepts.
  Step 2 catches a gate that stays closed. See `trulic guide mutation`.
- **Assumptions and limits** points to **Trust**. Look for an external
  implementation, a default input or a claim that the prover could not settle.
  For example, the directory in `trulic guide text` uses the default collation
  in one row. Decide whether that matches the host.

To decide what to check next, open **Weakest evidence** in the generated
index. Read **Verification work** on the module page for the inputs the
search tried and where it stopped. A search can miss an allowed route.
