# Changelog

All notable changes to this package will be documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

## [0.2.0] - 2026-12-26

### Added

- CI job `editor-tests` runs the package EditMode tests in Unity 6000.6.7f1 batchmode through a minimal host project (`game-ci/unity-test-runner`, pinned by SHA). The source of the host project is `Tests~/UnityProject`; `Tests~/prepare-unity-host.sh` copies it outside the package folder (CI uses `./.unity-host`) and points its `com.cuvara.hosting` reference at the package, because below the package root Unity does not bind the Netcode scripts and `ConnectionProfile` assets lose their script. The job fails on zero, failed or errored tests and skips green with a notice when the Unity secrets are not available. `Documentation~/EDITOR-TESTS.md` explains how to run the Editor tests locally and in CI, and why the copy is needed.

### Changed

- Regenerated the SDK for contract 0.20.0 (42 operations). New operation `getStackMetrics` (`GET /v0/tenants/{tenant_id}/stacks/{stack_id}/metrics`, scope read) is available as `HostingClient.GetStackMetricsAsync`, with the `StackMetrics` model and its series types. The contract tests cover it.

- Regenerated the SDK for contract 0.21.0 (44 operations). New operations `getCurrentApiToken` (`GET /v0/api-tokens/current`, `HostingClient.GetCurrentApiTokenAsync`) and `listApiTokenCalls` (`GET /v0/api-tokens/{token_id}/calls`, `HostingClient.ListApiTokenCallsAsync`, with the `ApiTokenCall` and `ApiTokenCallPage` models). `ApiToken` gains `Kind`, `Preset`, `LastUsedAt` and `RateLimitPerMinute`; `IssueApiTokenRequest` gains `Kind`, `Preset` and `RateLimitPerMinute`, and its `Scopes` is now optional (an agent token may omit it). The contract tests cover both new operations.

- Regenerated the SDK for contract 0.22.0 (51 operations). New analytics-sink operations `getAnalyticsSink`, `putAnalyticsSink`, `rotateAnalyticsSinkSecret`, `deleteAnalyticsSink`, `sendAnalyticsSinkTest`, `listAnalyticsDeadLetters` and `replayAnalyticsDeadLetters` are available on `HostingClient` (for example `GetAnalyticsSinkAsync`), with the `AnalyticsSink`, `AnalyticsSinkCreated`, `AnalyticsSinkSettings`, `AnalyticsSinkSecret`, `AnalyticsSinkTestResult`, `AnalyticsDeadLetterPage` and `AnalyticsDeadLetterReplay` models. The contract tests cover all seven.
- `StackEvent.OperationId` is now `string?`: it is `null` for analytics sink and analytics stream events, which have no operation. This is source-breaking for callers that assume a non-null value.
- `UsageRecord` can now carry the `analytics_events_delivered` metric.
- `HostingApiClient` now generates an `Idempotency-Key` for PUT requests too (a generated key, or `RequestOptions.IdempotencyKey`), as it already did for POST and DELETE, because `putAnalyticsSink` requires one. A PUT stays replayable and now reuses the same key on every retry.

- Regenerated the SDK for contract 0.23.0. New operation `createRepositorySetupState` (`POST /v0/tenants/{tenant_id}/repository-connection/setup-state`) is available as `HostingClient.CreateRepositorySetupStateAsync`, with the new `RepositorySetupState` model (`SetupState`, `InstallationUrl`, `ExpiresAt`) and the new response type `CreateRepositorySetupStateResponse`. `ConnectRepositoryRequest` gains the optional `AllowUnrestrictedInstallation` (`bool?`), an operator override of the one-repository check that the server honours only for a token with both the `operate` and `operator` scopes; it comes with `IsAllowUnrestrictedInstallationSet` and `ClearAllowUnrestrictedInstallation`. `connectRepository` now requires an installation restricted to exactly the requested repository and documents the new problem type `installation-not-restricted` (the problem types `installation-bound-elsewhere` and `setup-state-invalid` already existed). `RepositoryConnection` has documentation changes only and no new fields.

- Regenerated the SDK for contract 0.24.0. New operation `retryStackProvision` (`POST /v0/tenants/{tenant_id}/stacks/{stack_id}/retry-provision`, scope `operate`, requires an `Idempotency-Key`, no request body) is available as `HostingClient.RetryStackProvisionAsync`. It returns the new `RetryStackProvisionResponse` (the `Operation` body and the `Location` header). A `409` response carries the problem type `provision-already-applied`. With `createRepositorySetupState` (0.23.0) and `retryStackProvision`, the SDK has 53 operations: the 51 of contract 0.22.0 plus these two.

- Regenerated the SDK for contract 0.25.0. `getStackHealth` documents the fresh-probe rule, and the documentation of the observation time in `StackHealth` changed. There is no change to any shape.

- Regenerated the SDK for contract 0.25.1. The prose of `createRelease` and `rollbackRelease` describes the rule that skips the backup for a first release. Only generated file headers and documentation comments changed.

- Regenerated the SDK for contract 0.26.0. A `setup_state` connect is bound to a fresh installation, and a failed attempt locks that setup state. The new problem type `installation-not-fresh` is documented. A locked setup state is refused with `422 setup-state-invalid` and audited with the reason `setup-state-locked`. This is a documentation-only regeneration with no change to any shape.

- Regenerated the SDK after `deleteAnalyticsSink` was marked `x-destructive: true` in the contract (still 0.26.0). Only the OpenAPI SHA-256 in the generated file headers changed; no API or model change.

- Regenerated the SDK for contract 0.27.0 (task s9b-wiring). `createRepositorySetupState` documents its refusals as the new `RepositorySetupConflict` response (including the per-tenant cap on issued, unexpired setup states), and `createBuild`, `createRelease` and `rollbackRelease` document `429 rate-limited` with `Retry-After`. Generated file headers carry the new contract version and OpenAPI SHA-256; 53 operations, no new operation.

### Fixed

- The NativeAOT smoke (`Tests~/AotSmoke`) now expects the 51 operations of contract 0.22.0 in `ContractInfo`; it still expected 44 after the 0.22.0 regeneration and failed with `contract info`.
- The default `HostingClientOptions.UserAgent` is now `Cuvara.Hosting/0.2.0`; it still said `Cuvara.Hosting/0.1.0`. It is built from the new `HostingClientOptions.SdkVersion` and `DefaultUserAgent` constants, and a unit test (`VersionConsistencyTests`) fails when `SdkVersion` differs from the `package.json` version.

## [0.1.0] - 2026-12-22

### Added

- Generated `HostingClient` for every operation in `api/openapi.yaml`, with models and reflection-free JSON code, checked by contract tests against a Prism mock and a NativeAOT smoke test.
- Initial Cuvara Hosting package skeleton and hand-written runtime core.
- Requests without a body carry no HTTP content or `Content-Type`, so GET and HEAD work on Unity's Mono `HttpClientHandler`; deterministic transport and token provider failures are not replayed.
- Editor service layer in the `Cuvara.Hosting.Editor` assembly: `ITokenStore` with OS keychain implementations (Windows Credential Manager, macOS Keychain, Linux libsecret) and a per-user `EditorPrefs` fallback, a `UnityWebRequest` transport, `HostingSession` and `ConnectionProfileWriter`, with EditMode tests in `Tests/Editor/`.
- `HostingSession.SetToken`, `DeleteToken` and `InvalidateToken`. The session reads the token once and caches it in memory; the cache is dropped by these calls and by a 401 response.
- Manual dependency on `com.cuvara.netcode` (`x-manualDependencies`, `https://github.com/Cuvara/Netcode.git#v0.55.0`). The Editor assembly is gated by `versionDefines` and `defineConstraints` and is compiled out without it. The final version is taken at merge time.
- `Cuvara Hosting` editor window (**Window > Cuvara > Hosting**), built with UI Toolkit. It has sections for the API token, tenant, stack, repository, build, release and rollback, and the connection profile, plus a base URL override under Advanced for the platform mock. EditMode tests in `HostingWindowTests` check that the window opens and binds, and that saving a token never puts it in a serialized field of the window.

### Fixed

- `HostingSession` no longer reads the token store on a thread-pool thread. Retries and operation polls resume on the thread pool, where `EditorPrefsTokenStore` threw and the request failed with `HostingTokenProviderException`. The session now captures the main thread's `SynchronizationContext` at construction and posts an off-thread token read to it.
- `ConnectionProfileWriter` explains why a binary-serialized profile is refused and tells the user to switch to Force Text. `WriteOrUpdate` documents `TokenStoreException`.
