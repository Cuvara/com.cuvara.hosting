# Cuvara Hosting

[![CI](https://github.com/Cuvara/com.cuvara.hosting/actions/workflows/ci.yml/badge.svg)](https://github.com/Cuvara/com.cuvara.hosting/actions/workflows/ci.yml)

Cuvara Hosting is a C# client package for the Cuvara hosting platform API.

## Installation

Install the preview package from its Git URL through Unity Package Manager (**Add package from git URL**):

```text
https://github.com/Cuvara/com.cuvara.hosting.git#v0.1.0
```

This URL is available once the public `Cuvara/com.cuvara.hosting` repository and its `v0.1.0` tag exist. Replace `#v0.1.0` with the `#vX.Y.Z` tag of the required release.

### Editor tools and the Netcode dependency

The Editor tools write a `ConnectionProfile`, which lives in `com.cuvara.netcode`. Unity Package Manager cannot resolve Git dependencies, so install the packages in this order:

1. Install `com.cuvara.netcode` from its Git URL. `v0.55.0` is the first release that carries `ConnectionProfile`:

   ```text
   https://github.com/Cuvara/Netcode.git#v0.55.0
   ```

2. Install the manual dependencies of `com.cuvara.netcode` (UniTask and Shared.GameLogic). See the Netcode README for their current versions; they are not repeated here.
3. Install this package with the Git URL above.

The Editor tools need `com.cuvara.netcode` 0.55.0 or later. Without it the `Cuvara.Hosting.Editor` assembly is compiled out (`versionDefines` sets `CUVARA_HOSTING_NETCODE` and the assembly has a matching `defineConstraints` entry). The runtime client is not affected.

## Editor services

The `Cuvara.Hosting.Editor` assembly provides the service layer for the Editor tools:

- `ITokenStore` keeps the API token for the current user on the current machine. It uses the OS keychain where available: Windows Credential Manager, macOS Keychain through the `security` CLI, and Linux libsecret through `secret-tool` when present. The fallback is `EditorPrefs`, which is per user and per machine and is never stored under the project. The token is never written to an asset, a `ScriptableObject`, a `SerializedProperty`, a project `Library` file, a log or an exception message.
- A `UnityWebRequest` transport implements `IHostingHttpTransport` with Editor-safe async calls and cancellation.
- `HostingSession` keeps the selected tenant and stack ids (ids only, in `EditorPrefs` or `SessionState`) and wraps the generated `HostingClient`: status, connect repository, create build, create release, rollback and operation polling.
  - Construct it on the Unity main thread. It captures the main thread's `SynchronizationContext` and throws `InvalidOperationException` when there is none.
  - The client resumes retries and operation polls on the thread pool. A token read that starts there is posted to the main thread, because `EditorPrefs` and the OS keychain helpers are read on the main thread only. Do not block the main thread on a session task.
  - The token is read from the store once and cached for the session in memory only. `SetToken`, `DeleteToken`, `InvalidateToken` and a 401 response drop the cache. Call `InvalidateToken` after you change the token in the store without the session.
- `ConnectionProfileWriter` creates or updates a `ConnectionProfile` asset from the endpoints of a stack. It writes non-secret fields only. After writing, it scans the asset YAML. If a token-shaped value or the stored token appears, it deletes the write and reports an error.
  - The scan reads text YAML only. A project with Asset Serialization Mode **Force Binary**, or **Mixed** with a binary profile asset, is always refused (`ConnectionProfileWriteException`, rule `NotTextYaml`). Set **Project Settings > Editor > Asset Serialization > Mode** to **Force Text**.
  - `WriteOrUpdate` also throws `TokenStoreException` when the token store cannot read the stored token for the scan. Nothing is written then.

## Cuvara Hosting window

Open the window through **Window > Cuvara > Hosting**. It is built with UI Toolkit: UXML and USS files live in `Editor/Window/UI/`, and every USS class has the prefix `cuvara-hosting-`. The window uses the Editor services above and does not depend on `com.cuvara.uitoolkit`.

<!-- TODO screenshot: Documentation~/images/hosting-window-overview.png - token and stack sections -->
<!-- TODO screenshot: Documentation~/images/hosting-window-build-release.png - build and release sections -->

The window has these sections:

- **API token**: a password field. **Save** stores the token through `ITokenStore` (OS keychain, or the `EditorPrefs` fallback). **Clear** deletes it. The window shows only `Token set` and the last 4 characters. The token is never in a serialized field of the window, an asset or a log.
- **Tenant**: a picker and the tenant status.
- **Stack**: a picker, the stack status, health and the deployed game logic. **Refresh** reloads them.
- **Repository**: connect a repository with its full name and the GitHub App installation id, show the current connection, and disconnect. Disconnect asks for confirmation.
- **Build**: start a build from a commit SHA or a ref, list recent builds with their state, and cancel a running build.
- **Release**: create a release from a successful build, list releases, and roll back. Rollback opens a confirm dialog that names the target release.
- **Write Connection Profile**: choose an asset path under `Assets/`. The window writes the profile through `ConnectionProfileWriter`. It writes non-secret fields only, and the write is refused if a secret appears.
- **Advanced**: a base URL override, stored in the `EditorPrefs` key `Cuvara.Hosting.BaseUrl`. Use it to point the window at the platform mock:

  ```bash
  cd sdk/mock && MOCK_PORT=4010 npm start
  ```

  Then set the base URL to `http://127.0.0.1:4010/`.

Long operations poll in the background and do not block the Editor. When a call fails, the window shows the problem title and type.

<!-- TODO screenshot: Documentation~/images/hosting-window-advanced.png - Advanced foldout with the mock base URL -->

## Status

Version 0.1.0 preview.

## Layout

- `Runtime/Core/` contains the hand-written runtime client and transport code.
- `Runtime/Generated/` will contain API models generated by a later task.
- `Editor/` contains the Editor-only assembly `Cuvara.Hosting.Editor`; `Editor/Services/` holds the token store, transport, session and profile writer.
- `Editor/Window/` contains the window code; `Editor/Window/UI/` contains its UXML and USS files.
- `Tests/Editor/` contains the EditMode tests (`Cuvara.Hosting.Tests.Editor`), including `HostingWindowTests` for the window.
- `Tests~/` contains the .NET build and unit test projects used outside the Unity editor.

## Running tests

From the package directory, run `dotnet test Tests~/Unit` after restoring the test project. The runtime library can be built with `dotnet build Tests~/Build`.

## Contributing

Every C# file under `Runtime/` starts with `#nullable enable` because Unity does not enable nullable reference types for the package project by default. Keep runtime code self-contained under this package and avoid reflection so it remains suitable for IL2CPP and NativeAOT.