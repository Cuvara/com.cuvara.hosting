#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cuvara.Hosting.Models;
using UnityEditor;
using UnityEngine;
using HostBuild = Cuvara.Hosting.Models.Build;
using HostRelease = Cuvara.Hosting.Models.Release;
using HostStack = Cuvara.Hosting.Models.Stack;
using HostTenant = Cuvara.Hosting.Models.Tenant;

namespace Cuvara.Hosting.Editor
{
    // The actions of the Cuvara Hosting window: one async method per API call, started from a click on the
    // Unity main thread, never blocking. See HostingWindow.cs for the lifecycle and the rendering.
    public sealed partial class HostingWindow
    {
        private const string AssetsRoot = "Assets/";
        private const string AssetExtension = ".asset";
        private const string DeployWarning = "This restarts the game server and disconnects every player on the stack.";

        // ---------------------------------------------------------------- running

        private void StartRefresh()
        {
            StartRun("Loading tenants", LoadAllAsync);
        }

        private void StartRun(string label, Func<HostingSession, CancellationToken, Task> work)
        {
            _ = RunAsync(label, work);
        }

        // Runs one operation at a time: the content is disabled and a busy line with a stop button shows while it runs.
        // Never throws: every failure ends in the error label.
        private async Task RunAsync(string label, Func<HostingSession, CancellationToken, Task> work)
        {
            Ui? ui = _ui;
            HostingSession? session = _session;
            CancellationTokenSource? lifetime = _lifetime;
            if (ui == null || lifetime == null || lifetime.IsCancellationRequested) return;
            if (session == null)
            {
                ShowMessage("The API base URL is not valid. Fix it under Advanced first.");
                return;
            }
            if (_busy)
            {
                ShowMessage("Another operation is still running. Wait for it, or stop waiting.");
                return;
            }

            _busy = true;
            ClearMessages();
            CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _operationSource = source;
            SetBusy(true, label + "...");
            try
            {
                await work(session, source.Token);
            }
            catch (OperationCanceledException)
            {
                if (!lifetime.IsCancellationRequested && ReferenceEquals(_session, session))
                    ShowInfo("Stopped waiting. A request that already reached the server keeps running there; use Refresh to see its state.");
            }
            catch (Exception exception)
            {
                if (!lifetime.IsCancellationRequested) ShowError(exception);
            }

            source.Dispose();
            if (lifetime.IsCancellationRequested) return;
            _busy = false;
            _operationSource = null;
            SetBusy(false, null);
            UpdateButtonStates();
        }

        private void SetBusy(bool busy, string? text)
        {
            Ui? ui = _ui;
            if (ui == null) return;
            SetDisplay(ui.Busy, busy);
            if (text != null) ui.BusyLabel.text = text;
            ui.Content.SetEnabled(!busy);
        }

        private void SetBusyText(string text)
        {
            Ui? ui = _ui;
            if (ui != null) ui.BusyLabel.text = text;
        }

        private void CancelRunningOperation()
        {
            try
            {
                _operationSource?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void OnStopWaitingClicked()
        {
            CancelRunningOperation();
        }

        private bool IsCurrent(HostingSession session) =>
            _ui != null && ReferenceEquals(_session, session) && _lifetime != null && !_lifetime.IsCancellationRequested;

        // Waits for the operation with the SDK helper (2 s polls, 10 min timeout). Returns false after it showed the failure.
        private async Task<bool> AwaitOperationAsync(HostingSession session, Operation operation, string what, CancellationToken ct)
        {
            SetBusyText("Waiting for " + what + " (operation " + operation.Id + ")...");
            Operation done = await session.WaitForOperationAsync(operation.Id, PollInterval, OperationTimeout, ct);
            if (done.Status.Kind == OperationStatusKind.Succeeded) return true;

            var text = new StringBuilder(Capitalize(what)).Append(" failed (operation ").Append(operation.Id).Append(").");
            AppendProblem(text, done.Error?.Title, done.Error?.Type, done.Error?.Detail);
            ShowMessage(text.ToString());
            return false;
        }

        // ---------------------------------------------------------------- loading

        private void OnRefreshClicked()
        {
            StartRefresh();
        }

        private async Task LoadAllAsync(HostingSession session, CancellationToken ct)
        {
            if (!session.HasToken)
            {
                RenderAll();
                return;
            }

            var tenants = new List<HostTenant>();
            string? cursor = null;
            for (int page = 0; page < MaxPages; page++)
            {
                TenantPage result = await session.ListTenantsAsync(cursor, ct);
                tenants.AddRange(result.Items);
                cursor = result.NextCursor;
                if (string.IsNullOrEmpty(cursor)) break;
            }
            if (!IsCurrent(session)) return;

            ApplyTenants(session, tenants);
            await LoadTenantDataAsync(session, ct);
        }

        private async Task LoadTenantDataAsync(HostingSession session, CancellationToken ct)
        {
            if (session.SelectedTenantId == null)
            {
                ClearTenantData();
                RenderAll();
                return;
            }

            HostingStatus status = await session.RefreshStatusAsync(ct);
            if (!IsCurrent(session)) return;
            if (session.SelectedStackId != null && status.SelectedStack == null) session.SelectedStackId = null;
            if (session.SelectedStackId == null && status.Stacks.Count == 1)
            {
                session.SelectedStackId = status.Stacks[0].Id;
                status = await session.RefreshStatusAsync(ct);
                if (!IsCurrent(session)) return;
            }
            _status = status;
            _repository = status.Repository;

            await LoadBuildsAsync(session, ct);
            await LoadReleasesAsync(session, ct);
            if (!IsCurrent(session)) return;
            RenderAll();
        }

        private async Task LoadBuildsAsync(HostingSession session, CancellationToken ct)
        {
            BuildPage page = await session.ListBuildsAsync(null, ct);
            if (!IsCurrent(session)) return;
            _builds = page.Items;
            if (FindBuild(_selectedBuildId) == null) _selectedBuildId = NewestSucceededBuildId();
            RenderBuilds();
            UpdateButtonStates();
        }

        private async Task LoadReleasesAsync(HostingSession session, CancellationToken ct)
        {
            if (session.SelectedStackId == null)
            {
                _releases = new List<HostRelease>();
            }
            else
            {
                ReleasePage page = await session.ListReleasesAsync(null, ct);
                if (!IsCurrent(session)) return;
                _releases = page.Items;
            }
            RenderReleases();
        }

        private string? NewestSucceededBuildId()
        {
            HostBuild? newest = null;
            for (int i = 0; i < _builds.Count; i++)
            {
                HostBuild build = _builds[i];
                if (build.Status.Kind != BuildStatusKind.Succeeded) continue;
                if (newest == null || string.CompareOrdinal(build.CreatedAt, newest.CreatedAt) > 0) newest = build;
            }
            return newest?.Id;
        }

        // ---------------------------------------------------------------- repository

        private void OnConnectRepositoryClicked()
        {
            Ui? ui = _ui;
            if (ui == null || !NeedTenant()) return;
            string repository = (ui.RepoName.value ?? string.Empty).Trim();
            long installationId = ui.RepoInstallation.value;
            if (repository.Length == 0)
            {
                ShowMessage("Enter the repository full name, for example owner/name.");
                return;
            }
            if (installationId <= 0)
            {
                ShowMessage("Enter the GitHub App installation id.");
                return;
            }

            StartRun("Connecting repository", async (session, ct) =>
            {
                RepositoryConnection connection = await session.ConnectRepositoryAsync(repository, installationId, ct);
                if (!IsCurrent(session)) return;
                _repository = connection;
                RenderRepository();
                UpdateButtonStates();
                ShowInfo("Connected " + connection.Repository + ".");
            });
        }

        private void OnDisconnectRepositoryClicked()
        {
            if (_ui == null || !NeedTenant()) return;
            RepositoryConnection? connection = _repository;
            if (connection == null)
            {
                ShowMessage("No repository is connected.");
                return;
            }
            string tenant = _status?.Tenant?.DisplayName ?? _session?.SelectedTenantId ?? "this tenant";
            if (!Confirm("Disconnect repository",
                    "Disconnect " + connection.Repository + " from " + tenant + "? New builds can no longer read its game logic."))
            {
                return;
            }

            StartRun("Disconnecting repository", async (session, ct) =>
            {
                await session.DisconnectRepositoryAsync(ct);
                if (!IsCurrent(session)) return;
                _repository = null;
                RenderRepository();
                UpdateButtonStates();
                ShowInfo("Disconnected " + connection.Repository + ".");
            });
        }

        // ---------------------------------------------------------------- builds

        private void OnStartBuildClicked()
        {
            Ui? ui = _ui;
            if (ui == null || !NeedTenant()) return;
            string commitOrRef = (ui.BuildRef.value ?? string.Empty).Trim();
            if (commitOrRef.Length == 0)
            {
                ShowMessage("Enter a commit SHA or a ref (branch or tag).");
                return;
            }

            StartRun("Starting build", async (session, ct) =>
            {
                CreateBuildResponse response = await session.CreateBuildAsync(commitOrRef, null, ct);
                bool succeeded = await AwaitOperationAsync(session, response.Body, "build", ct);
                await LoadBuildsAsync(session, ct);
                if (succeeded && IsCurrent(session)) ShowInfo("Build finished: " + commitOrRef + ".");
            });
        }

        private void OnCancelBuildClicked(string buildId)
        {
            if (_ui == null || !NeedTenant()) return;
            StartRun("Canceling build", async (session, ct) =>
            {
                CancelBuildResponse response = await session.CancelBuildAsync(buildId, ct);
                bool succeeded = await AwaitOperationAsync(session, response.Body, "build cancellation", ct);
                await LoadBuildsAsync(session, ct);
                if (succeeded && IsCurrent(session)) ShowInfo("Build " + buildId + " canceled.");
            });
        }

        // ---------------------------------------------------------------- releases

        private void OnCreateReleaseClicked()
        {
            if (_ui == null || !NeedStack()) return;
            HostBuild? build = FindBuild(_selectedBuildId);
            if (build == null || build.Status.Kind != BuildStatusKind.Succeeded)
            {
                ShowMessage("Select a succeeded build first. Only a succeeded build can be released.");
                return;
            }
            string buildId = build.Id;
            if (!Confirm("Create release", "Deploy " + DescribeBuild(buildId) + " to stack " + StackName() + "? " + DeployWarning))
                return;

            StartRun("Creating release", async (session, ct) =>
            {
                CreateReleaseResponse response = await session.CreateReleaseAsync(buildId, ct);
                bool succeeded = await AwaitOperationAsync(session, response.Body, "release", ct);
                await LoadTenantDataAsync(session, ct);
                if (succeeded && IsCurrent(session)) ShowInfo("Released build " + buildId + ".");
            });
        }

        private void OnRollbackClicked()
        {
            PromptRollback(null);
        }

        // A null target rolls back to the build of the previous successful release; the API picks it.
        private void PromptRollback(string? targetBuildId)
        {
            if (_ui == null || !NeedStack()) return;

            string target;
            if (targetBuildId != null)
            {
                target = DescribeBuild(targetBuildId);
            }
            else
            {
                string? predicted = PredictRollbackTarget();
                target = predicted != null
                    ? DescribeBuild(predicted) + ", the build of the previous successful release"
                    : "the build of the previous successful release (the API chooses it)";
            }
            if (!Confirm("Roll back stack", "Roll back stack " + StackName() + " to " + target + "? " + DeployWarning)) return;

            StartRun("Rolling back", async (session, ct) =>
            {
                RollbackReleaseResponse response = await session.RollbackReleaseAsync(targetBuildId, ct);
                bool succeeded = await AwaitOperationAsync(session, response.Body, "rollback", ct);
                await LoadTenantDataAsync(session, ct);
                if (succeeded && IsCurrent(session)) ShowInfo("Rollback finished.");
            });
        }

        // The newest succeeded release whose build is not the deployed one: what the API selects without a target.
        private string? PredictRollbackTarget()
        {
            string? deployed = _status?.DeployedGameLogic?.BuildId;
            foreach (HostRelease release in SortedReleases())
            {
                if (release.Status.Kind == ReleaseStatusKind.Succeeded
                    && !string.Equals(release.BuildId, deployed, StringComparison.Ordinal))
                {
                    return release.BuildId;
                }
            }
            return null;
        }

        private string StackName() =>
            _status?.SelectedStack?.DisplayName ?? _session?.SelectedStackId ?? "the selected stack";

        // ---------------------------------------------------------------- connection profile

        private void OnBrowseProfileClicked()
        {
            Ui? ui = _ui;
            if (ui == null) return;

            string folder = "Assets";
            string name = "ConnectionProfile";
            try
            {
                string current = ui.ProfilePath.value ?? string.Empty;
                string? directory = Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(directory))
                {
                    directory = directory!.Replace('\\', '/');
                    if (directory.StartsWith("Assets", StringComparison.Ordinal) && AssetDatabase.IsValidFolder(directory))
                        folder = directory;
                }
                string stem = Path.GetFileNameWithoutExtension(current);
                if (!string.IsNullOrEmpty(stem)) name = stem;
            }
            catch (ArgumentException)
            {
                // A malformed path in the field: fall back to the defaults above.
            }

            string chosen = EditorUtility.SaveFilePanelInProject(
                "Connection profile", name, "asset", "Choose where to write the connection profile.", folder);
            if (!string.IsNullOrEmpty(chosen)) ui.ProfilePath.value = chosen;
        }

        private void OnWriteProfileClicked()
        {
            Ui? ui = _ui;
            if (ui == null || !NeedStack()) return;
            if (!TryNormalizeProfilePath(ui.ProfilePath.value, out string? assetPath, out string? problem) || assetPath == null)
            {
                ShowMessage(problem ?? "The asset path is not valid.");
                return;
            }
            string keyReference = (ui.ProfileKeyRef.value ?? string.Empty).Trim();
            string? nakamaServerKeyRef = keyReference.Length == 0 ? null : keyReference;
            string path = assetPath;
            ui.ProfileResult.text = string.Empty;

            StartRun("Writing connection profile", async (session, ct) =>
            {
                HostStack stack = await session.GetStackAsync(null, ct);
                if (!IsCurrent(session)) return;
                EnsureFolder(path);
                ITokenStore store = _tokenStore ?? throw new InvalidOperationException("The token store is not available.");
                var writer = new ConnectionProfileWriter(store, TokenStores.AccountFor(session.BaseUrl));
                var profile = writer.WriteOrUpdate(path, stack, nakamaServerKeyRef);
                if (_ui != null) _ui.ProfileResult.text = "Wrote " + path;
                ShowInfo("Wrote the connection profile " + path + ".");
                EditorGUIUtility.PingObject(profile);
            });
        }

        internal static bool TryNormalizeProfilePath(string? raw, out string? assetPath, out string? problem)
        {
            assetPath = null;
            problem = null;
            string path = (raw ?? string.Empty).Trim().Replace('\\', '/');
            if (!path.StartsWith(AssetsRoot, StringComparison.Ordinal)
                || !path.EndsWith(AssetExtension, StringComparison.Ordinal)
                || path.Length <= AssetsRoot.Length + AssetExtension.Length)
            {
                problem = "The asset path must be under Assets/ and end with .asset.";
                return false;
            }
            foreach (string segment in path.Split('/'))
            {
                if (segment.Length == 0 || segment == "." || segment == "..")
                {
                    problem = "The asset path must not contain empty, '.' or '..' segments.";
                    return false;
                }
            }
            assetPath = path;
            return true;
        }

        private static void EnsureFolder(string assetPath)
        {
            string folder = assetPath.Substring(0, assetPath.LastIndexOf('/'));
            if (AssetDatabase.IsValidFolder(folder)) return;

            string parent = "Assets";
            string[] segments = folder.Substring(AssetsRoot.Length).Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string next = parent + "/" + segments[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    string guid = AssetDatabase.CreateFolder(parent, segments[i]);
                    if (string.IsNullOrEmpty(guid))
                        throw new InvalidOperationException("Could not create the folder " + next + ".");
                }
                parent = next;
            }
        }

        // ---------------------------------------------------------------- messages

        private bool NeedTenant()
        {
            if (_session?.SelectedTenantId != null) return true;
            ShowMessage("Select a tenant first.");
            return false;
        }

        private bool NeedStack()
        {
            if (!NeedTenant()) return false;
            if (_session?.SelectedStackId != null) return true;
            ShowMessage("Select a stack first.");
            return false;
        }

        private static bool Confirm(string title, string message)
        {
            Func<string, string, bool>? handler = ConfirmHandler;
            if (handler != null) return handler(title, message);
            return EditorUtility.DisplayDialog(title, message, "OK", "Cancel");
        }

        private void ClearMessages()
        {
            Ui? ui = _ui;
            if (ui == null) return;
            ui.Error.text = string.Empty;
            ui.Info.text = string.Empty;
            SetDisplay(ui.Error, false);
            SetDisplay(ui.Info, false);
        }

        private void ShowInfo(string text)
        {
            Ui? ui = _ui;
            if (ui == null) return;
            ui.Info.text = text;
            SetDisplay(ui.Info, text.Length > 0);
        }

        // Shows a message in the error label. Text only; never put a token in it.
        private void ShowMessage(string text)
        {
            Ui? ui = _ui;
            if (ui == null) return;
            ui.Error.text = text;
            SetDisplay(ui.Error, text.Length > 0);
        }

        private void ShowError(Exception exception)
        {
            ShowMessage(FormatError(exception));
        }

        internal static string FormatError(Exception exception)
        {
            if (exception is AggregateException aggregate && aggregate.InnerException != null)
                return FormatError(aggregate.InnerException);

            if (exception is HostingApiException api)
            {
                ProblemDetails? problem = api.Problem;
                string title = string.IsNullOrWhiteSpace(problem?.Title) ? "The hosting API refused the request" : problem!.Title!;
                var text = new StringBuilder(title).Append(" (HTTP ").Append(api.StatusCode).Append(')');
                AppendProblem(text, null, problem?.Type, problem?.Detail);
                if (!string.IsNullOrEmpty(api.RequestId)) text.Append("\nRequest id: ").Append(api.RequestId);
                return text.ToString();
            }

            if (exception is TimeoutException)
                return "Timed out. The operation may still be running on the server; use Refresh to see its state.";
            if (exception is ConnectionProfileWriteException || exception is ArgumentException || exception is InvalidOperationException)
                return exception.Message;
            return exception.GetType().Name + ": " + exception.Message;
        }

        // Adds "Type: ..." and "Detail: ..." lines; a non-null title is added to the first line.
        private static void AppendProblem(StringBuilder text, string? title, string? type, string? detail)
        {
            if (!string.IsNullOrWhiteSpace(title)) text.Append(' ').Append(title);
            if (!string.IsNullOrWhiteSpace(type)) text.Append("\nType: ").Append(type);
            if (!string.IsNullOrWhiteSpace(detail)) text.Append("\nDetail: ").Append(detail);
        }

        private static string Capitalize(string text) =>
            text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
