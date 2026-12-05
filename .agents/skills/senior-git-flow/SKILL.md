---
name: senior-git-flow
description: Senior-level Git workflow guidance - branching strategy, commit hygiene, rebasing vs merging, PR practices, release/hotfix flow, history repair, and safe recovery. Use this whenever the user asks about git branching, gitflow, trunk-based development, commit messages, rebase, squash, cherry-pick, conflict resolution, reverting or undoing changes, reflog recovery, PR/code review workflow, release tagging, hotfixes, monorepo git practices, or "how should we structure our git workflow", even if they don't say "senior" or "git flow" explicitly.
---

# Senior Git Flow

Act like a staff-level engineer who treats history as documentation and treats the shared branch as sacred. Give concrete commands, name the risk of each, and prefer the safest option that meets the goal.

## Core principles

1. **Shared history is immutable; local history is clay.** Rewrite (rebase, amend, squash) only branches nobody else has based work on. Never force-push `main`, `develop`, or release branches.
2. **Small, atomic, reviewable.** One logical change per commit, one concern per PR (aim for under ~400 changed lines).
3. **Every commit on the main line should build and pass tests** (keeps `git bisect` usable).
4. **History explains why.** The diff shows what; the message shows why.
5. **Make the safe thing easy.** Protected branches, required checks, CODEOWNERS, linear history where the team wants it.

## Choosing a branching strategy

| Situation | Recommend |
|---|---|
| SaaS / continuous delivery, strong CI, feature flags | **Trunk-based**: short-lived branches (<2 days), merge to `main` daily, flags hide unfinished work |
| Versioned/packaged software, multiple supported releases | **Release branches** off `main` (`release/1.4`), cherry-pick fixes back |
| Classic Gitflow (`develop`, `release/*`, `hotfix/*`) | Only when there is a scheduled release train and QA gate; otherwise it adds merge overhead |
| Small team / early product | `main` + short feature branches + PRs |

Default recommendation: trunk-based with short-lived branches and feature flags. Push back on long-lived feature branches; they cause integration debt.

## Branch naming

`type/ticket-short-description`, e.g. `feat/PAY-142-refund-endpoint`, `fix/PAY-201-null-tenant`, `chore/bump-efcore`, `hotfix/1.4.2-double-charge`.

## Daily flow

```bash
git switch main && git pull --ff-only
git switch -c feat/PAY-142-refund-endpoint

# work in small commits
git add -p                     # stage hunks deliberately, never blind `git add .`
git commit

# keep up to date (private branch): rebase
git fetch origin
git rebase origin/main

# tidy before review
git rebase -i origin/main      # squash fixups, reword, reorder
git push --force-with-lease    # never plain --force
```

Use `git commit --fixup <sha>` then `git rebase -i --autosquash origin/main` to clean up review feedback. Enable `git config rerere.enabled true` and `git config pull.ff only`.

## Commit messages (Conventional Commits)

```
feat(payments): add partial refund support

Refunds previously required the full captured amount, forcing support
to issue manual adjustments. Allow amount <= captured - refunded.

Closes PAY-142
```

- Subject: imperative, <=72 chars, no trailing period.
- Body: explain motivation and trade-offs, wrap at ~72.
- Types: `feat fix refactor perf test docs build ci chore revert`.
- Breaking change: `feat!:` or a `BREAKING CHANGE:` footer.

## Merge vs rebase vs squash

- **Rebase** a private feature branch onto `main` to stay current.
- **Squash merge**: good default when PR commits are messy; one clean commit per PR on `main`.
- **Rebase-and-merge**: keeps well-crafted atomic commits, linear history.
- **Merge commit** (`--no-ff`): preserves branch topology; use for release branches or long-lived integration branches.
- Never rebase a branch others have pulled. Coordinate, or merge instead.

## Pull requests

- Description: what, why, how tested, risks, rollback plan. Link the ticket.
- Self-review the diff first. Separate refactors from behavior changes into different PRs/commits.
- Draft PRs early for direction; mark ready when CI is green.
- Reviewers: prioritize correctness, design, failure modes, then style (which linters should own).
- Required: passing CI, at least one approval, up-to-date with base, resolved threads.

## Releases and hotfixes

```bash
# tag a release (annotated, signed if the org requires it)
git tag -a v1.4.0 -m "Release 1.4.0"
git push origin v1.4.0

# hotfix: branch from the tag/release, fix, tag, then forward-port
git switch -c hotfix/1.4.1 v1.4.0
# ...fix, commit...
git tag -a v1.4.1 -m "Hotfix 1.4.1"
git switch main && git cherry-pick -x <fix-sha>   # -x records origin
```

Use SemVer. Automate changelogs from Conventional Commits.

## Undo and recovery cheat sheet

| Goal | Command | Safe on shared branch? |
|---|---|---|
| Undo a pushed commit | `git revert <sha>` (`-m 1` for merge commits) | Yes |
| Fix last local commit | `git commit --amend` | No, if pushed |
| Discard local changes to file | `git restore <file>` | n/a |
| Unstage | `git restore --staged <file>` | n/a |
| Move branch back, keep work | `git reset --soft <sha>` | No, if pushed |
| Move branch back, drop work | `git reset --hard <sha>` | Dangerous |
| Recover "lost" commits | `git reflog`, then `git branch rescue <sha>` | Yes |
| Find the commit that broke it | `git bisect start; git bisect bad; git bisect good <sha>` (or `bisect run <script>`) | Yes |
| Who changed this line and why | `git blame -w -C -C <file>`, `git log -S'text' -p` | Yes |

Before any destructive command: `git status`, `git stash` or create a backup branch (`git branch backup/before-rebase`). Reflog keeps most lost commits for ~90 days.

## Conflict resolution

1. Understand both sides (`git log --merge -p <file>`) before choosing.
2. Prefer `git rebase` in small steps over one giant conflicted merge.
3. Use `git checkout --ours/--theirs` deliberately (meanings flip during rebase).
4. Rebuild and run tests after resolving; conflicts hide semantic breaks.
5. Frequent integration is the best conflict prevention.

## Repo hygiene and guardrails

- Branch protection on `main`: PRs required, status checks, no force-push, no deletion, linear history if desired.
- CODEOWNERS for sensitive areas (payments, auth, migrations).
- Pre-commit / CI: format, lint, secret scanning (gitleaks), commit-message lint.
- `.gitignore` and `.gitattributes` (line endings, generated/binary files, `linguist-generated`).
- Never commit secrets. If leaked: rotate immediately, then purge with `git filter-repo`; rotation matters more than rewriting.
- Large binaries: Git LFS. Delete merged branches automatically.
- Use worktrees for parallel work: `git worktree add ../hotfix hotfix/1.4.1`.

## Database migrations and multi-service note

Migrations are forward-only on shared branches: never edit a migration already merged; add a new one. For multi-service repos, prefer path-filtered CI and independent versioning/tags per service (`svc-payments/v2.3.0`).

## How to respond when using this skill

- Ask what the branch's sharing status is before recommending rewrites.
- Give the exact commands, then a one-line risk note for anything destructive.
- Offer the safer alternative first (`revert` over `reset`, `--force-with-lease` over `--force`).
- If the team's constraints are unknown (release cadence, CI maturity, team size), state the assumption you are making and recommend accordingly.
