PENDING: sdkpub integration QA PASS at 33e6fe1; origin/main already merged (no change); gate, push, PR and CI follow in this run.

# Run report - s15-mvp-gaps / sdkpub (integration)

Candidate SHA: 33e6fe1ce78851357600adfa66652ac91d2db6c0   (`git rev-parse HEAD` in the QA tree: 33e6fe1ce78851357600adfa66652ac91d2db6c0 - equal)
QA agent: claude   Implementers: sdkpub-ci: claude
Tree: C:/Workspaces/UnityIndie/s15-mvp-gaps-int-sdkpub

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
Earlier run (2026-12-24): NOT READY (exit 1). Rerun after this report is committed; see the PR conversation for the final result.
Command: `python3 -B rpg-factory/scripts/factory-pipeline.py gate C:\Users\duycu\.claude\plans\s15-mvp-gaps.plan.json`
- Blockers:
  - hub: integration tree C:/Workspaces/UnityIndie/feat-mvp-s15-mvp-gaps has uncommitted changes
  - netcode: integration tree C:/Workspaces/UnityIndie/s15-mvp-gaps-int-netcode has uncommitted changes
  - netcode: fast checks not PASS on the integrated tree: check-metas STALE
  - platform: integration tree C:/Workspaces/UnityIndie/s15-mvp-gaps-int-platform has uncommitted changes
  - server: integration tree C:/Workspaces/UnityIndie/s15-mvp-gaps-int-server has uncommitted changes
  - server: fast checks not PASS on the integrated tree: verify-test-counters STALE
- No blocker names sdkpub.
- Commands the gate printed: not printed - gate NOT_READY

## PR
- URL: not opened - gate NOT_READY
- Title: n/a
- Base: main   Head: feat/mvp/s15-mvp-gaps (not pushed)

## CI
Command: `gh pr checks <pr> --watch` - not run
| Check | State | Link |
|---|---|---|
| CI / package.json | not run | - |
| CI / source match | not run | - |

Final state: not run - no PR (gate NOT_READY)

## Release
- Content changed on the topic (CI workflow, README badge, CHANGELOG entry); no package code changed. After merge: READY_TO_TAG v0.1.1 is a human gate (package.json still says 0.1.0; a v0.1.1 tag needs a version bump in hosting-platform first, or the source-match job fails on the tag commit).

## Cost
- Sessions: 1 integrator (this session) for sdkpub
- Models: claude-opus-5-5 (integrator QA and gate)
- Tokens: not recorded

VERDICT: PASS
