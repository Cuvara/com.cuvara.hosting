# Editor tests

The package has four EditMode fixtures in `Tests/Editor/` (assembly `Cuvara.Hosting.Tests.Editor`): `HostingWindowTests`, `HostingSessionTests`, `TokenStoreTests` and `ConnectionProfileWriterTests`. The source of the host project that runs them is `Tests~/UnityProject/`, which lives inside the package folder. Unity ignores folders that end in `~`, so the project is not imported into a consuming project.

Do not open or run `Tests~/UnityProject/` in place. Run a copy of it that lives outside the package folder (see "Run locally"). Reason: when the host project is below the package root, `Library/PackageCache/com.cuvara.netcode@...` is also below the package root and below a `~` folder. Unity then does not bind the scripts of the Netcode package: `MonoScript.GetClass()` is null for `ConnectionProfile`, `CreateAsset` logs `No script asset for ConnectionProfile` and writes `m_Script: {fileID: 0}`, so a reimported `ConnectionProfile` asset is a missing-script object and `AssetDatabase.LoadAssetAtPath<ConnectionProfile>` returns null. A copy outside the package folder has no such problem and `ConnectionProfileWriterTests.WriteOrUpdate_ExistingAsset_KeepsTlsPinAndRestoresFileOnRefusal` passes in full.

The host project is minimal: Unity 6000.6.7f1 (the version the client uses), an empty `Assets/` folder, and a `Packages/manifest.json` that:

- references the package with `file:../../..` (a `file:` path is relative to the `Packages/` folder, so this is the package root as seen from the in-package source) and lists it in `testables`. The copy script rewrites this reference;
- pins `com.cuvara.netcode` at `v0.55.0`;
- pins the dependencies Unity cannot resolve from a Git URL: UniTask, VContainer, `com.rpgmmo.shared-gamelogic` (`sgl-v0.7.0`) and the OpenUPM scoped registry.

The Editor and test assemblies compile only when `com.cuvara.netcode` 0.55.0 is installed (`CUVARA_HOSTING_NETCODE`).

## Run locally

Run from the repository root. Step 1 copies the project (without `Library/`) to a directory outside the package folder and rewrites the `com.cuvara.hosting` reference in `Packages/manifest.json` and `Packages/packages-lock.json`. Use any directory outside `sdk/com.cuvara.hosting/`: inside the repository (for example `.unity-host`, the path CI uses; add it to `.git/info/exclude`) it gets a relative `file:` reference, elsewhere an absolute one. Run the script again to refresh the copy after a change to the source project; it keeps an existing `Library/`.

```bash
bash 'sdk/com.cuvara.hosting/Tests~/prepare-unity-host.sh' .unity-host
HOST="$PWD/.unity-host"
"<Unity Hub>/Editor/6000.6.7f1/Editor/Unity.exe" -batchmode \
  -projectPath "$HOST" -runTests -testPlatform EditMode \
  -testResults "$HOST/artifacts/editmode-results.xml" \
  -logFile "$HOST/artifacts/editmode.log"
```

Do not add `-nographics`. `HostingWindowTests` opens real `EditorWindow` instances, and with `-nographics` all seven fail with `No graphic device is available to initialize the view`.

The first run resolves packages from GitHub and OpenUPM and imports the project. It needs network access and takes a few minutes. Unity exits with a non-zero code when a test fails. Read the totals in `artifacts/editmode-results.xml` (the `test-run` element).

Unity needs absolute paths for `-testResults` and `-logFile`, so build them as shown. The project `.gitignore` excludes `Library/`, `Logs/`, `Temp/`, `UserSettings/` and `artifacts/`.

## Run in CI

The job `editor-tests` in `.github/workflows/sdk.yml` runs the same suite on `ubuntu-latest`. A step first runs `prepare-unity-host.sh` to copy the host project to `./.unity-host` (outside the package folder, inside the workspace so the docker mount sees it), then `game-ci/unity-test-runner` (pinned by SHA) runs it with `projectPath: .unity-host` and uploads the results XML as the artifact `editor-test-results`. The step `Assert tests ran and passed` fails the job on zero tests, a failed test or an errored test.

The job needs the secrets `UNITY_LICENSE`, `UNITY_EMAIL` and `UNITY_PASSWORD`. When any of the three is empty (a fork pull request, or the org secret is not shared with the repository), the job skips every Unity step, prints a `::notice::` and ends green. A green `editor-tests` run therefore proves the tests ran only when its log shows the `total=... passed=...` line of the assert step. Never add these secrets to the repository from a change.

## Known skip

`TokenStoreTests.OsKeychain_RoundTrip` ends as `Ignored` (shown as skipped) on the Linux runner. The Secret Service (`secret-tool`) needs a session bus there, so the OS keychain store is used only on Windows, or on macOS and Linux when `CUVARA_HOSTING_KEYCHAIN_TESTS=1` is set. The test calls `Assert.Ignore` with that reason and stays in the suite. The other `TokenStoreTests` use the `EditorPrefs` store on Linux.
