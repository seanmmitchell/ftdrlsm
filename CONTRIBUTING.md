# Contributing to the realism mods

This file covers how to make a change: branches, tests, review, pull requests and the
screenshot rule. [LLM.md](LLM.md) owns what the code is, the guardrails in its
**What NOT to Do** section, and the exact check commands. [README.md](README.md) is the
player's tour, and each mod's `DESIGN.md` explains how it works.

## Do and don't

| Do | Don't |
|---|---|
| Branch from `main`, one change and one mod per branch | Mix changes to several mods, unless they fix how the mods work together |
| Run the checks in [LLM.md](LLM.md#checks) and count skipped tests | Call a run with the relevant tests skipped a pass |
| Get a CLEAN independent review before every push | Push mid-review, or force-push |
| Attach pictures and recordings to the PR | Commit images or videos to the repository |
| Update the doc that owns a fact in the same PR | Leave "fix the docs" for a follow-up |
| Leave merging to the maintainer | Merge or enable auto-merge without explicit approval |

## Branches and commits

- Branch from `main` and open the PR into `main`.
- Name branches `<type>/<slug>`: `feat/`, `fix/`, `docs/`, `ci/`, `chore/`.
- Commits written with an agent carry a `Co-Authored-By:` trailer for that agent.
- The repository is public. Commit with your GitHub noreply address.

## Tests

- The builds and tests need the game's own files, so they run on your PC and not in CI. The PR
  says which commands ran, on what hardware, and what was skipped.
- A bug fix comes with a regression test that fails without the fix, where the tests can reach
  it. For a fault that only shows in the game, say which probe scene shows it, before and after.
- Changes to drawing order, the camera or shared game state are tried alone and beside the other
  mods.

## Review before you push

Every push follows a review round that comes back **CLEAN** from at least one independent
reviewer: a person or agent that did not write the change.

- Agents run the [review-loop skill](.agents/skills/review-loop/SKILL.md). It asks whether to
  use one reviewer, two split by scope, or something else; runs the checks; gives the
  committed diff to reviewer agents in a separate review worktree; fixes what they demonstrate; and
  repeats until a round is CLEAN.
- People can run the same skill through their agent, or get an equivalent review from another
  person before pushing.
- One reviewer is the minimum. Two suit a substantial or risky change.
- A finding is fixed only after it is reproduced, and not by the reviewer who raised it.
- CLEAN counts only with the reviewer's coverage, at least one cleared `file:line`, the
  commands run with skip counts, and mutation results where behavior changed.
- Record the result in the PR's **Review** section.

Nothing blocks a push mechanically: this rule holds because contributors keep it.

## Pull requests

- Fill in the [template](.github/pull_request_template.md). A PR with no description is not
  ready for review.
- **Agent docs**, **PR evidence** and **No DO NOT MERGE label** run on PRs and must pass
  before a merge. Review threads must be resolved.
- Label the PR: `bug`, `feature` or `docs`, and `feature-visual`, `feature-auditory` or
  `feature-settings` where one fits.
- Nobody merges their own PR, or enables auto-merge, without the maintainer's explicit approval
  for that merge.

## Screenshots and recordings

These mods exist for how they look, so a PR that changes what the player sees must show it. In
the PR template, "UI" means anything a mod draws. Pictures and recordings are **attached to the
PR for review and never committed**. The one exception is documentation: a few pictures are
allowed where a README needs them, each listed by path in `allowMedia`, added in the same PR and
judged by the review.

- **Tooling:** gh 2.99 or later. `gh pr create`, `gh pr edit` and `gh pr comment` take
  `--attach './file.png#alt text'`.
- **How many:** 1 to 5 of the most critical previews, in the PR description, which is what CI
  counts. More than 5 fails the check.
- **What:** the same scene before and after, from the game where possible; say when a picture
  comes from the lab. A short recording for motion.
- **Redact** player names, chat and local paths.
- **Where to keep them:** outside the repository, or in the git-ignored `.evidence/` folder.

The **PR evidence** check ([agent-checks.yml](.github/workflows/agent-checks.yml)) fails a PR
that adds or changes image or video files outside the allowlist in
[.github/pr-evidence.json](.github/pr-evidence.json), or touches the `uiPaths` listed there (the
shaders, and the explosion mod's pieces, overlay and settings tab) without 1 to 5 attached
previews. If those paths changed but nothing looks different, tick **No rendered UI change** in the
PR template and say why. The list is a minimum: other code can change the picture too, such as the
water mod's overlay in `WaterDirector.cs`, and then the PR shows it all the same.

## Keeping docs current

| What changed | Update |
|---|---|
| Looks, keys, settings, limits or cost of a mod | that mod's `README.md` |
| How a mod works, or a lesson learned | that mod's `DESIGN.md`, or `PIECES.md` for broken pieces |
| A rule for every mod, or the list of mods | [README.md](README.md) and [LLM.md](LLM.md) |
| A check command or the code layout | [LLM.md](LLM.md) |
| How changes are made, reviewed or merged | this file |

`AGENTS.md` and `CLAUDE.md` only point at `LLM.md` and this file; don't add instructions to
them. The shared review workflow lives in [.agents](.agents/skills/review-loop/SKILL.md), with
thin adapters in `.claude/` and `.codex/`. `node .agents/scripts/check-agent-docs.mjs` checks the
routing and links.
