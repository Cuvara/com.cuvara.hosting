# Cuvara Hosting runtime design

The runtime is a small client for the Cuvara Hosting HTTP API, with explicit serialization and predictable retry bounds. The package remains self-contained. Generated API models and operation methods are added under `Runtime/Generated` by the code generation step; the hand-written runtime has no dependency on those models. `HostingApiClient` is partial so generated methods can call its shared `SendAsync` pipeline.

## No reflection

The JSON reader and writer are explicit token code and the HTTP client uses explicit request and response types. Reflection, runtime code generation, and serializer metadata are deliberately absent. This keeps serialization deterministic, avoids IL2CPP stripping surprises, and lets NativeAOT analyze every reachable call. The runtime defines no generic virtual methods. **`link.xml` is not needed because nothing in this runtime is reflected.** The public API targets netstandard2.1 and C# 9, with nullable reference types enabled and no Unity engine dependency.

## JSON

`JsonReader` consumes UTF-8 tokens from memory and reports byte positions for malformed input. `JsonWriter` emits UTF-8 directly. Strings support JSON escapes, numbers preserve their raw lexeme and can be read as `long`, `double`, or `decimal`, and unknown object members can be skipped without materializing a model. Reader and writer instances belong to one serialization operation and are not shared concurrently. Problem details consume unknown members into valid JSON text so new server fields remain observable. Insignificant whitespace and string escapes may be normalized; number lexemes, including values larger than CLR numeric types, are retained.

## Token handling and redaction

`HostingClientOptions` stores a caller-supplied token provider delegate, never a token string. Its delegate backing field is marked nonserialized. The client snapshots options at construction and asks the provider for a token for each HTTP attempt. A token is placed in the outgoing `Authorization: Bearer` header. Request and response objects intentionally expose HTTP data to the transport and caller; their diagnostic `ToString()` methods hide it. Options show the base URL and only `TokenProvider=<set>` or `<none>`. Neither this runtime nor its transport emits logs.

Underlying transport and provider exception messages and inner exceptions are discarded because they may contain credentials. API error fields and excerpts redact matching credentials obtained during that logical call, including credentials from earlier attempts. Tokens remain in local call state only as needed for HTTP authorization and redaction; managed strings cannot be reliably erased from memory. Applications must also avoid logging outgoing headers, provider state, and raw successful responses. Base URLs cannot contain URI credentials, query strings, or fragments. Relative request paths cannot change the origin or escape the configured base path.

## Idempotency and retries

An idempotency key is generated once per logical POST, PUT, or DELETE call and reused for every replay. The default factory emits 128 random bits as 32 lowercase hexadecimal characters. A caller may provide a key through `RequestOptions`; GET, HEAD, PUT, and DELETE are replayable, and POST or PATCH are replayable when a key is present. Other methods are not automatically replayed. GET, HEAD, and PATCH carry no key unless the caller supplies one.

| Response or failure | Replay condition | Wait |
| --- | --- | --- |
| Transport failure | Replayable request | Exponential backoff with jitter |
| 502, 503, 504 | Replayable request | Valid `Retry-After`, otherwise exponential backoff with jitter |
| 409 | Replayable and `Retry-After` is valid | Parsed `Retry-After`, capped at 30 seconds |
| 429 | Replayable and `Retry-After` is valid | Parsed `Retry-After`, capped at 30 seconds |
| Other 4xx/5xx | Never | None |

`Retry-After` accepts nonnegative integer seconds or an RFC 9110 HTTP date in IMF-fixdate form (for example `Tue, 22 Dec 2026 10:00:00 GMT`); other date forms are invalid, and a past date means no wait. Backoff starts at 250 milliseconds before jitter and caps at 30 seconds. `MaxRetries` defaults to two replays (three total attempts) and can be overridden per request. Each logical call keeps the same method, URL, body, and idempotency key across attempts; authorization is acquired afresh. The delay delegate is injectable for deterministic tests. The timeout budget includes token acquisition, HTTP attempts, and all retry delays.

## Errors

Non-success responses with an `application/json`, `application/problem+json`, or another `+json` content type are parsed as RFC 9457 `ProblemDetails`. A non-success response becomes `HostingApiException`, which exposes the actual HTTP status, optional problem fields, extension JSON, and `X-Request-Id`. The message contains only status, title, and detail. The problem's optional `status` member remains available separately from the authoritative HTTP status. Non-JSON or malformed problem bodies have `Problem=null` and a redacted excerpt of at most 512 characters in `ResponseBodyExcerpt`; the excerpt never enters the exception message. Network failures become `HostingTransportException` with a fixed message and no inner exception. A failing token provider becomes `HostingTokenProviderException`, also with a fixed message and no inner exception, and is not replayed. Deterministic request errors from the HttpClient transport (an invalid header, or a content header on a request without a body) become `ArgumentException` or `InvalidOperationException` with fixed messages and are not replayed.

## Threading and cancellation

There is no thread affinity. Client calls are safe to issue concurrently because each call owns its retry state and request buffers, and the client snapshots mutable configuration at construction. Awaited operations use `ConfigureAwait(false)`; a Unity main-thread continuation is the caller's choice. Caller-provided transport, token, key, and delay delegates must themselves support concurrent use. Requests and responses copy their body buffers and headers to prevent mutation between retries. The supplied HttpClient transport supports concurrent sends; dispose it after its callers have finished. It owns only an HttpClient it creates itself. Its owned handler disables redirects; configure an injected HttpClient to do the same when redirects are not desired. The client sends `Content-Type: application/json` only with a body. A request without a body has no HTTP content at all, so GET and HEAD never carry `Content-Type` or `Content-Length: 0`; Unity's Mono `HttpClientHandler` (backed by `HttpWebRequest`) rejects GET and HEAD with content. An injected HttpClient may keep a finite `Timeout`; when it expires without caller cancellation, the transport reports a replayable `HostingTransportException`.

Cancellation tokens are passed through token acquisition, transport, retry delay, and operation polling. Linked cancellation sources are disposed after each logical call. A caller cancellation produces `OperationCanceledException` carrying the caller token; an expired request or polling budget produces `TimeoutException`. A wait races asynchronous delegates against cancellation, so timeout still ends the caller's wait when a delegate ignores its token. Such a delegate may continue running; callers must ensure custom implementations honor cancellation to release their own resources. Synchronous work inside a delegate or predicate cannot be preempted. A timeout may be infinite; finite budgets must fit the netstandard2.1 cancellation timer range.

`OperationPoller` immediately fetches an operation, checks the supplied terminal predicate, and delays only between nonterminal results. The interval and delay implementation are caller-controlled. Errors fetching an operation propagate through the normal client pipeline. Polling adds no second HTTP retry policy.

## IL2CPP notes

The runtime does not require a Unity main thread. An editor-specific transport can be supplied separately through `IHostingHttpTransport`. The runtime avoids generic virtual methods and runtime reflection so IL2CPP can strip unused code safely. No `link.xml` is needed because nothing is reflected. The standalone build compiles runtime sources for netstandard2.1 with warnings as errors; unit tests and an independent NativeAOT smoke executable validate serialization without requiring the Unity editor.
