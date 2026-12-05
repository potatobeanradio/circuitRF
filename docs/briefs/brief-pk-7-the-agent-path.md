# Brief PK-7 — an agent builds a process kit on its own

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk7-n` · **Depends on:** PK-1 … PK-6

## Why

The series' goal is that the conversion needs no foundry effort and no expert in circuitRF: an AI agent
with a process's documents and circuitRF's MCP server can do it. Until an agent that knows nothing of
this series has actually done it, that is a hope. This phase makes it a measured fact, and turns every
place the agent stalls into a product fix or a trap entry.

## Scope

### R-pk7-1 — The method page, complete

`reference process-kits` (started in PK-1, extended by every phase) becomes the whole method, in the
order an agent works:

1. Inventory the delivery: which documents, which readable kit files, which measurement files.
   Encrypted, compiled and binary parts are not used, and the page says why.
2. Create the kit (`create what=process-kit`).
3. Layers and stream numbers from the manual's layer table; the stackup, materials and films from the
   manual and handbook; each value sourced (`Sources`).
4. Cross-check against the readable kit files; record derived values the manual states (`Stated`);
   resolve every `StatedDisagrees`.
5. Rules: each row to a `DrcRule` or an `UncheckedRules` entry; LVS device rules.
6. `check` until it reports no errors; `explain --sources` until nothing important is unsourced.
7. Devices: declare each from the handbook; fit each with the `model` tool; validate on held-out data
   against the series' tolerances; record the result.
8. Prove the kit: a workspace on it, a passive and a FET placed, DC, S-parameters, a loadpull, a DRC and
   an LVS run.

Each step names its MCP calls, what success looks like in their output, and the step's traps.

### R-pk7-2 — The trap list, consolidated

Every trap PK-1 … PK-6 recorded, grouped by step, worded generically (S1). Each says what goes wrong,
how it shows, and what to do.

### R-pk7-3 — The acceptance run

A fresh agent — no conversation history, no access to this repository's briefs or source, only the MCP
server, the documents and the measurement data of one process — is asked to build that process's kit.
Run privately (S1) on the process **not** used during PK-5/PK-6 development, so the method meets data it
was not shaped on. Record, in the owner's private notes: every tool call, every stall, every wrong value
it wrote and whether `check` caught it.

Each stall becomes one of: a product fix (a missing capability, an unclear refusal, a reference topic
that did not answer the question), a trap entry, or a method-page change. Then run again with a fresh
agent. **Done when a run completes without help** and its kit passes the PK-5 tolerances on the
families with data.

## Gates

The completed unaided run, in the private notes, and the fixes it caused (each with its own test).

## When done

The method page and trap list as the run left them. `docs/design/` note on the process-kit method
(PK-8 writes it, but the run's findings go in).
