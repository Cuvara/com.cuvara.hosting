PASS: PR pending creation; CI pending (filled after `gh pr checks --watch`).

# Run report - s15-mvp-gaps / sdkpub (integration)

Candidate SHA: 33e6fe1ce78851357600adfa66652ac91d2db6c0   (`git rev-parse HEAD` in the QA tree: 33e6fe1ce78851357600adfa66652ac91d2db6c0 - equal)
QA agent: claude   Implementers: sdkpub-ci: claude
Tree: ${RPG_FACTORY_WORKSPACE}/s15-mvp-gaps-int-sdkpub

## Acceptance criteria
| Task | Criterion | State | Evidence |
|---|---|---|---|
| sdkpub-ci | public SDK repo has a green CI run | PASS (pre-push) | Both CI jobs run green locally on the candidate: `package-json` exit 0 ("result: valid"), `source-match` exit 0 ("Mirror matches hosting-platform a49870f4725702bb431710494da687e3def1f0b3 (sdk/com.cuvara.hosting, version 0.1.0)"). The GitHub run on the PR is checked in integrator step 4. |

## Checks
`run-checks.py` does not apply: sdkpub is not a registry repo (`run-checks: --repo <server|client|netcode|unitydots|uitoolkit|unityvfx|authoring> required`, exit 2). The checks below ran by hand.
| Tier | Check | State | Evidence |
|---|---|---|---|
| fast | actionlint .github/workflows/ci.yml | PASS | exit 0, 0 findings |
| fast | `package-json` job script (taken from ci.yml) on the candidate | PASS | exit 0; name com.cuvara.hosting, version 0.1.0, unity 6000.6, tag v0.1.0 exists (7a47771) |
| fast | `source-match` job script (taken from ci.yml) against a fresh clone of Cuvara/hosting-platform | PASS | exit 0; matched commit a49870f; 1 warning (README/CHANGELOG differ from the source copy, expected for the badge and the CI entry); 1 notice (hosting-platform main has unpublished SDK changes at 0.1.0) |
| external | workflow green on the PR | pending | checked in integrator step 4 (`gh pr checks --watch`) |
| external | workflow green on main | NOT_RUN | the push-to-main run happens only after the run lead merges the PR |

## Regressions
- none run - the change adds only .github/workflows/ci.yml, a README badge and a CHANGELOG entry; no package code changed (`git diff --stat origin/main...HEAD`: 3 files, 252 insertions).

Failing at base: none (origin/main has no CI workflow)
Fixed: none

## Edge and failure cases
- name not com.cuvara.hosting - jq-edited package.json - exit 1, `name must be com.cuvara.hosting, got 'x'`
- version "0.1" - exit 1, `version '0.1' is not a strict semver 2.0 version`
- unity "6" - exit 1, `unity '6' must match YYYY.N (for example 6000.6)`
- description " " - exit 1, `description must be a non-empty string`
- manual dependency on a non-Cuvara URL - exit 1, `x-manualDependencies[a] ... must be https://github.com/Cuvara/<repo>.git#v<semver>`
- x-manualDependencies is a string - exit 1, `x-manualDependencies must be an object`
- invalid JSON - exit 1, `package.json is not valid JSON`
- source drift: one line appended to a Runtime .cs file in a local clone of the candidate - `source-match` exit 1, `mirror content differs from hosting-platform sdk/com.cuvara.hosting at version 0.1.0`
- missing APP_ID secret (fork PR) - not exercised; the org secret APP_ID has visibility ALL, so the PR run uses the real path

## NOT_RUN
- workflow green on main - `gh run list --repo Cuvara/com.cuvara.hosting --branch main --workflow ci.yml` - runs only after the merge, which the run lead owns

## Findings
- none

## Gate
Final run (2026-12-25, integrator session, HEAD f129ea8): READY_FOR_PR (exit 0, deliver: pr).
Command: `python3 -B rpg-factory/scripts/factory-pipeline.py gate ~/.claude/plans/s15-mvp-gaps.plan.json`
- Blockers: none
- sdkpub note: QA at 33e6fe1ce7 covers HEAD f129ea8927: only run lead files changed since
- Open notes for other repos (not sdkpub): netcode release-ready STALE, ci HUMAN_REQUIRED; server aot-publish STALE, ci-dotnet HUMAN_REQUIRED, integration-e2e STALE, ci-integration HUMAN_REQUIRED
- Commands the gate printed for sdkpub: `git push -u origin feat/mvp/s15-mvp-gaps`; `gh pr create --base main --head feat/mvp/s15-mvp-gaps --title '<plan title>' --body-file <report.md>`; `gh pr checks <pr> --watch`

## PR
- URL: see the first line
- Title: MVP gap closure: uncovered inventory rows (capacity, custom commands, quickstart, hosting SDK CI and Editor tests, agent-docs tests)
- Base: main   Head: feat/mvp/s15-mvp-gaps
- Required status checks on main: none (`branches/main/protection/required_status_checks` returns 404 "Branch not protected"; `rules/branches/main` and `rulesets` return `[]`)

## CI
Command: `gh pr checks <pr> --watch`
| Check | State | Link |
|---|---|---|
| CI / package.json | pending | - |
| CI / source match | pending | - |

Final state: pending

## Release
- Package content changed on the topic (CI workflow, README badge, CHANGELOG entry; README.md and CHANGELOG.md ship in the package); no package code changed.
- HUMAN GATE: READY_TO_TAG v0.1.1 (after merge; package.json still says 0.1.0, so a v0.1.1 tag needs a version bump in hosting-platform first, or the source-match job fails on the tag commit). Never tagged by this session.

## Cost
- Sessions: 2 integrator sessions for sdkpub (QA and gate; PR and CI)
- Models: claude-opus-5-5
- Tokens: not recorded

VERDICT: PASS
