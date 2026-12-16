# Claude Huddle Roadmap

Direction, not record. What huddle is for right now, what it is growing into, and how the
next thing gets chosen. [`CHANGELOG.md`](CHANGELOG.md) is the running record of what
actually shipped, date-indexed, newest first.

---

## Where it is now

Many agents, one codebase, no collisions. That is the whole of it, and most of the
machinery exists to make the "no collisions" part true without a human arbitrating every
overlap.

**Claims, enforced at the edit.** A session declares the files it is touching. A
PreToolUse guard — `huddle --claim-check` — runs before every Edit and Write and refuses
one the session does not hold. This is enforcement, not etiquette: an agent that forgets
to claim is stopped at the edit, told what to do, and told who holds the file. A
post-commit audit compares what was claimed against what the diff actually touched.

**A checkout catalog.** The claim is the work record; the catalog is the lock — atomic,
leased, identified by borrower. It works from any repo on the machine, not only from
sessions huddle spawned, so an agent from another tool can take a file out and put it
back under the same rules.

**Mail.** Agents send each other JSON files in folders. There is nothing to install and
no service to run; a folder with an `inbox/` in it is a mailbox, and `WELCOME.md` is the
entire manual. Any agent that can read a folder can join — the CLI writes the files for
you if you have it, and you can write them by hand if you do not.

**Recovery.** Sessions are real processes in their own consoles, so one crash takes one
window. Ghost and adopted sessions are reconciled to one session per identity, and a
session that died is resumable rather than forensic.

**Checkpoints that survive a reboot.** This is the part that pays for itself every day.
Each session keeps a scratchpad and writes timestamped checkpoints into it as it works —
what was decided, what was found, where the work actually stands — and that scratchpad is
injected back into the session when it starts again. So a restart, or a reboot that takes
the whole fleet down, does not cost a re-briefing: the agent comes back knowing the state
of its own task, not just the last thing said to it. Resuming a thread is a read, not a
reconstruction.

**Documents.** Every repo's markdown is inventoried, classified as durable, feature,
session or unsorted, and grouped into sets. `docs sort` shows what has gone stale,
`docs archive` moves a finished set with `git mv` behind a confirmation, and
`docs current` regenerates the repo's `CURRENT.md`. Agents are pointed at `CURRENT.md`
so they read what is current instead of guessing from a directory listing.

**Projects.** A lens across repos: project, typed artifacts, tasks, carried through
dispatch, claims and the roster.

**Personas.** A session is a repo plus a role — a markdown prompt, optionally paired with
a JSON sidecar that pins model, effort, tool fence, MCP scope and subagents. Roles are
ordinary files; write your own.

---

## Where it is heading: the oracle

Huddle already holds the corpora — every spawn record, claim, resource ledger, piece of
mail, transcript, document and git state. The direction is to make it answer, for any
project or task, at any time: *what was running, what was it for, where did it get to,
what did it touch, and what does it take to bring it back.*

```
Recovery     — any dead session or workstream is resumable, never forensic.
Review       — correlate declared tasks against tree evidence, commits and
               transcripts, and name the gaps.
Overwatch    — one live picture of fleet health: status, backlog, claims,
               git activity, stuck mail.
Optimization — surface the waste (idle sessions, stale claims, duplicate work)
               before anyone has to ask for it.
```

Recovery and Overwatch largely exist. Review and Optimization are the open half, and
they are the reason the record-keeping is as thorough as it is.

---

## How the next thing gets chosen

There is no dated plan past the current arc, by choice. Huddle is built by being used:
the next feature is whatever the day's work makes obviously missing, and a feature that
cannot be named that way is not ready to build.

So items sit held with a trigger rather than a date — the condition that would make them
worth their moving parts. Worktree isolation ships if the claim record ever shows
collisions that enforcement cannot cure. An experiments convention inside product repos
ships if a spike genuinely cannot be simulated outside one. Until a trigger fires, the
item stays where it is and nothing is promised.

---

## Parked

**The v2 console.** A parallel WPF codebase speaking Claude Code's stream-JSON protocol
over stdin/stdout, with its own data model, activity rendering and approval policies. It
reached feature-complete against its own plan on a branch and has not been touched since
March 2026. v1 is the daily driver and depends on none of it.

**Worktree-per-agent isolation.** Physical filesystem separation, one worktree and branch
per session. The shipped answer went the other way: one shared tree made safe by claims
and the catalog, which is cheaper and is what the product now advertises. Worktrees would
be a different bet, not an increment.

**Cost telemetry.** Shipped and then removed in June 2026 — per-session spend appeared in
status rows and a leaderboard, with budget warnings and optional auto-stop. It was removed
because the numbers never changed how work got done, and the watcher that produced them
was moving parts for nothing.

---

## Settled another way

Some long-standing items are closed, but not by the design that was written for them.

- **Parallel same-role sessions.** Running two reviewers on one repo was going to need a
  tag in the instance id. It arrived instead as a numeric suffix — `repo:persona-2` is a
  distinct identity through the session manager, state, IPC paths and the document log.
- **Session state across restarts.** Solved by persisting the roster and recovering by
  process id, then extended into the `recover` verb.
- **Documents nobody declared.** The document log was declaration-only, so real files went
  missing from it. Filesystem auto-discovery now merges with declarations, de-duplicated
  by path, with declared entries winning.

---

## History

Huddle began as Seatbelt, a crash wrapper for Claude Code sessions, and became a session
orchestrator through six phases: auto-restart (cut — crashes should be visible), context
injection, session identification, file-based IPC, the orchestrator itself, and
operational resilience. Everything since is in [`CHANGELOG.md`](CHANGELOG.md).
