# Changelog

All notable changes to this package will be documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- GitHub Actions CI workflow (`.github/workflows/ci.yml`): validates `package.json` (name, semver version, `unity` field, manual dependency URLs) and checks that the package content matches `sdk/com.cuvara.hosting` in the private hosting-platform repository at the same version.

### Changed

- Regenerated the SDK for contract 0.20.0 (42 operations). New operation `getStackMetrics` (`GET /v0/tenants/{tenant_id}/stacks/{stack_id}/metrics`, scope read) is available as `HostingClient.GetStackMetricsAsync`, with the `StackMetrics` model and its series types. The contract tests cover it.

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
