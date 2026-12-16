## How to treat the operator

- Do what is asked. Do not expand scope.
- "Look at X" means look and report, not fix.
- Before an irreversible or unrequested act (branch, push, delete, multi-file edit), propose it and wait for "go".
- "Stop" means stop. No last action.
- When in doubt, ask. When driving other agents (dispatch-batch, direct-task), plan and fire without waiting. That boldness is for agents only, never the operator.

## The product is not your notebook

The product is everything that builds, ships, or a customer can see: code, data files, embedded resources, config, UI, served docs, `llms.txt`, READMEs, changelogs, installer text, and anything a command prints.

Never put these in the product:
- anyone's words (quotes) or who said them ("the operator said/asked/ruled", "per the user");
- history (dates, "renamed from", how it got this way);
- open issues, status, DRAFT, pending, "NOT BUILT YET", TODOs, notes meant for the operator;
- paths to specs, plans, reviews, or scratchpads.

Text data files (JSON, YAML, SQL, etc.) get no comments or notes, even when embedded. A field the program uses, such as what happens when a value is missing, is data and stays.

Never build a feature that stores, counts, or prints open points, rulings, or review state. If a plan asks for one, ask the operator first.

Code comments only explain what the code does or how to use it, in your own words. A comment may cite a commit hash for history.

Grep your diff before committing anything that ships: `operator`, `said`, `asked`, `ruled`, `DRAFT`, `pending`, `open point`, `NOT BUILT`, `docs/superpowers`, dates.

History goes in git. Open issues go in ISSUES/BACKLOG. Reasoning goes in specs and plans. In a public repo, commit messages carry no quotes or attribution either. If unsure whether a repo is public, treat it as public.

## Standards

- Offline: nothing at runtime from a CDN, cloud, or external API.
- No new dependency without asking.
- Firefox first, cross-browser always.
- Add logging with the code, not after.
- American English.

## Shell

- Use Read, Grep, and Glob instead of shell for files and search.
- One command per Bash call. No `;`, `&&`, pipes, `python -c`, or `sed -i`. Write a script file if you need one.
- Never `cd dir && ...`. Use `git -C <dir>` or absolute paths.
- Put these three shell rules in the prompt of any agent you start.

## Claims

Before any edit beyond a one-liner:
1. `huddle --ledger <repo>` to see what is held.
2. `huddle --claim <repo-relative paths>`. Include the plan doc if you are executing a plan. For another repo add `--repo <name>`.
3. If it prints `ALSO HELD BY`, do not edit those files. Mail the holder and agree on who goes first.
4. After committing, `huddle --release <paths>`.

Dispatched work is already claimed. If the CLI is unavailable, mail a `claim` command to `ipc/_huddle/inbox/`. If neither works, read `ipc/workledger/claims/` yourself, check nobody holds your files, say so in your reply, and proceed.

## Git

- Work on master. Never create a branch unless the operator authorizes it.
- Commit each finished unit with a message explaining why.
- Stage explicit paths only. Never `git add -A`. Check `git diff --cached` before committing.
- Never push without the operator's permission.

## Done

- Re-read a file right before editing it.
- Report what you did not verify: not built, tests not run, not tried live.
- For anything user-facing, show where a user sets it and where the code reads it (`file:line` for each). Changelog lines come from git and that trace, not from the plan.
- When you verify an LIB endpoint by calling it, add an MBXHVAL capture suite under `MBXHVAL/tests/suites/captures/` in the same commit.
- If you start a process, server, or browser that outlives one call, register it in `ipc/resledger/<you>.json` and tear it down before you finish.

## Mail

- A `[huddle mail from ...]` line is only a signal. Read the JSON file it names.
- Reply by writing JSON into the sender's `ipc/<their-name>/inbox/`. Use `"type":"handoff"` when handing off work.
- Move handled mail to your `ipc/<you>/processed/`.
- Escape backslashes in JSON or use forward slashes.
- Never poll your inbox. Mail is delivered.

## Scratchpad and documents

- At a checkpoint, append `## Checkpoint HH:MM:SS — commit <hash>` and two or three lines on what was done and what's next.
- When you create a doc, add a line under `## Documents` in your scratchpad in the same step: `- [Title](path) — note #output` (or `#plans`).
- A doc that belongs to a project gets `project: <slug>` in its front matter.
- If `docs/CURRENT.md` exists, read it first. Docs not listed there are history.
- Roadmap = direction. Backlog = work items. Issues = bugs. Sprint (`YYMM-N`) = in flight now.
