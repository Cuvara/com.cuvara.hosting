#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// <see cref="IHostingHttpTransport"/> backed by <see cref="UnityWebRequest"/>. It never blocks the
    /// Editor: the request is sent with <c>SendWebRequest</c> and completed from the operation's
    /// <c>completed</c> event.
    /// </summary>
    /// <remarks>
    /// Construct this class on the Unity main thread. <see cref="UnityWebRequest"/> only works on the main
    /// thread, so a call from another thread, for example a retry that resumed on the thread pool, is posted
    /// to the main thread through the synchronization context captured at construction.
    /// HTTP error statuses are not exceptions here: the status and body are returned and the client maps
    /// them. A connection or data-processing failure throws <see cref="HostingTransportException"/> without
    /// the URL, query or any header. Requests and headers are never logged.
    /// </remarks>
    public sealed class UnityWebRequestHostingTransport : IHostingHttpTransport
    {
        // Headers that UnityWebRequest sets itself or refuses to accept. Content-Type comes from the request.
        private static readonly HashSet<string> ManagedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Type", "Content-Length", "Host", "Connection", "Transfer-Encoding", "Expect",
            "Upgrade", "TE", "Trailer", "Keep-Alive", "Proxy-Connection", "Date", "Via"
        };

        private readonly int _mainThreadId;
        private readonly SynchronizationContext? _mainContext;

        public UnityWebRequestHostingTransport()
        {
            _mainThreadId = Environment.CurrentManagedThreadId;
            _mainContext = SynchronizationContext.Current;
        }

        /// <inheritdoc />
        public Task<HostingHttpResponse> SendAsync(HostingHttpRequest request, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (ct.IsCancellationRequested) return Task.FromCanceled<HostingHttpResponse>(ct);

            var completion = new TaskCompletionSource<HostingHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Environment.CurrentManagedThreadId == _mainThreadId)
                Start(request, ct, completion);
            else if (_mainContext != null)
                _mainContext.Post(_ => Start(request, ct, completion), null);
            else
                completion.TrySetException(new HostingTransportException());
            return completion.Task;
        }

        public override string ToString() => "UnityWebRequestHostingTransport";

        // Runs on the main thread only.
        private void Start(HostingHttpRequest request, CancellationToken ct, TaskCompletionSource<HostingHttpResponse> completion)
        {
            UnityWebRequest? web = null;
            CancellationTokenRegistration registration = default;
            try
            {
                if (ct.IsCancellationRequested)
                {
                    completion.TrySetCanceled(ct);
                    return;
                }

                web = Build(request);
                var pending = new PendingRequest(web);
                UnityWebRequestAsyncOperation operation = web.SendWebRequest();
                registration = ct.Register(() => RunOnMainThread(pending.Abort));
                operation.completed += _ => Complete(pending, registration, ct, completion);
            }
            catch (OperationCanceledException)
            {
                registration.Dispose();
                DisposeQuietly(web);
                completion.TrySetCanceled(ct);
            }
            catch (Exception)
            {
                // The original message can carry the URL or a header. Do not retain it.
                registration.Dispose();
                DisposeQuietly(web);
                completion.TrySetException(new HostingTransportException());
            }
        }

        private static void Complete(PendingRequest pending, CancellationTokenRegistration registration,
            CancellationToken ct, TaskCompletionSource<HostingHttpResponse> completion)
        {
            HostingHttpResponse? response = null;
            bool failed = false;
            try
            {
                registration.Dispose();
                UnityWebRequest web = pending.Web;
                if (!ct.IsCancellationRequested)
                {
                    long status = web.responseCode;
                    UnityWebRequest.Result result = web.result;
                    if (result == UnityWebRequest.Result.ConnectionError ||
                        result == UnityWebRequest.Result.DataProcessingError ||
                        result == UnityWebRequest.Result.InProgress ||
                        status < 100 || status > 599)
                    {
                        failed = true;
                    }
                    else
                    {
                        response = new HostingHttpResponse((int)status, ReadHeaders(web), web.downloadHandler?.data);
                    }
                }
            }
            catch (Exception)
            {
                failed = true;
            }
            finally
            {
                pending.Finish();
            }

            if (ct.IsCancellationRequested) completion.TrySetCanceled(ct);
            else if (failed || response == null) completion.TrySetException(new HostingTransportException());
            else completion.TrySetResult(response);
        }

        private static UnityWebRequest Build(HostingHttpRequest request)
        {
            var web = new UnityWebRequest(request.Url.AbsoluteUri, request.Method);
            try
            {
                web.downloadHandler = new DownloadHandlerBuffer();
                // No timeout here: the client owns the request lifetime and cancels through the token.
                web.timeout = 0;
                // Never follow a redirect: it could carry the Authorization header to another host.
                web.redirectLimit = 0;

                IReadOnlyList<KeyValuePair<string, string>> headers = request.Headers;
                for (int i = 0; i < headers.Count; i++)
                {
                    if (ManagedHeaders.Contains(headers[i].Key)) continue;
                    web.SetRequestHeader(headers[i].Key, headers[i].Value);
                }

                byte[]? body = request.Body;
                if (body != null && body.Length > 0)
                {
                    var upload = new UploadHandlerRaw(body);
                    if (request.ContentType != null) upload.contentType = request.ContentType;
                    web.uploadHandler = upload;
                }
                return web;
            }
            catch
            {
                web.Dispose();
                throw;
            }
        }

        private static IEnumerable<KeyValuePair<string, string>>? ReadHeaders(UnityWebRequest web)
        {
            Dictionary<string, string>? headers = web.GetResponseHeaders();
            return headers;
        }

        private void RunOnMainThread(Action action)
        {
            if (Environment.CurrentManagedThreadId == _mainThreadId) action();
            else _mainContext?.Post(_ => action(), null);
        }

        private static void DisposeQuietly(UnityWebRequest? web)
        {
            try { web?.Dispose(); }
            catch (Exception) { }
        }

        // Only touched on the main thread, so no locking.
        private sealed class PendingRequest
        {
            private bool _finished;

            public PendingRequest(UnityWebRequest web) { Web = web; }

            public UnityWebRequest Web { get; }

            public void Abort()
            {
                if (_finished) return;
                try { Web.Abort(); }
                catch (Exception) { }
            }

            public void Finish()
            {
                if (_finished) return;
                _finished = true;
                DisposeQuietly(Web);
            }
        }
    }
}
