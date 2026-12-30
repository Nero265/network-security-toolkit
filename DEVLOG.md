# Development Log — Network Security Toolkit

> Write an entry after every work session (the entry itself should take 5-10 min max).  
> Purpose: (1) source material for the thesis, (2) documentation for GitHub/LinkedIn, (3) a personal reminder of why something was done a certain way.

---

## How to fill this out

- **Date**: YYYY-MM-DD
- **Branch**: name of the feature branch you worked on
- **Work done**: 2-4 concrete bullets (not "worked on the scanner" but "added async TCP scan with SemaphoreSlim throttling")
- **Why / decisions**: brief rationale for choices made, alternatives considered and rejected
- **Problems & solutions**: what got you stuck and how you got past it (this is gold for the thesis — "problem analysis")
- **Next**: what's planned next, so you don't have to remember at the next session
- **Screenshots/evidence**: link to an image in `/docs/images/` if there's a visual result

Write it while it's fresh — don't leave it for "later", you'll forget details and decisions.

---

## 2026-09-14 — TCP Port Scanner (socket-based) + DNS optimization

**Branches:** `feature/port-scanner-core`, `feature/scanner-dns-resolve-once`  
**Issues/PRs:** #13/#14, #15/#16

**Work done:**
- Implemented `IPortScanner` interface + `TcpPortScanner` (Strategy pattern)
- Switched from `TcpClient` to a raw `Socket` for scanning
- Throttling via `Parallel.ForEachAsync` (`MaxDegreeOfParallelism`)
- Per-port timeout via a linked `CancellationTokenSource` (timeout + caller's token)
- DNS resolved once per scan in `ScanAsync`, instead of once per port
- Removed an overly broad `catch (Exception)`; only `SocketException` and `OperationCanceledException` are now handled explicitly

**Why / decisions:**
- **Socket over TcpClient**: direct access to `SocketErrorCode` distinguishes `Closed` (connection refused) from `Filtered` (timeout/other); `socket.Close(0)` sends RST instead of a graceful close, avoiding TIME_WAIT buildup when scanning many ports quickly; Socket also has lower allocation overhead per connection than TcpClient, which internally wraps a Socket plus its own object layer
- **DNS resolved once, not per port**: avoids N redundant DNS lookups when scanning N ports on the same host; side benefit — since `AddressFamily` is taken from the resolved `IPAddress`, the scanner now works correctly against both IPv4 and IPv6 hosts
- **Removed generic catch**: swallowing all exceptions as `Filtered` risked hiding real bugs (e.g. `ObjectDisposedException`); narrowing to expected exception types makes failures visible instead of silently misreported as a scan result

**Problems & solutions:**
- Problem: initial `TcpClient`-based implementation leaked resources on timeout because the `CancellationTokenSource` wasn't passed into `ConnectAsync`
- Solution: linked `CancellationTokenSource` (timeout token + caller's token) passed directly into `ConnectAsync`/`socket.ConnectAsync`

**Next:** unit/integration tests for `TcpPortScanner`

---

## 2026-09-15 — Add unit/integration tests for TcpPortScanner

**Branch:** feature/scanner-tests  
**Issues/PRs:** #18/#19

**Work done:**
- Implemented xUnit async unit tests for TcpPortScanner targeting unresolvable hosts and port sorting logic.
- Created a local integration test (TcpPortScannerIntegrationTests) utilizing raw sockets against a target IP address to verify the detection of various port states.
- Refactored the core ScanAsync method by removing an unreachable array-length condition (if (addresses.Length == 0)).
- Added .gitignore input for future local integration test config files.

**Why / decisions:**
- Refactoring Choice: Opted to completely remove the custom ArgumentException validation block after discovering that .NET's underlying Dns.GetHostAddressesAsync always throws a SocketException on unresolvable hosts rather than returning an empty array. This simplified the code and aligned it with native .NET network stack behavior.
- Testing Strategy: Chose to use raw OS network interfaces (127.0.0.1 and manually against the VirtualBox-bridged Kali VM via a Skip-marked test, not run in CI) for integration test validation instead of heavy mocking. For a low-level network utility like a port scanner, testing actual socket responses ensures true-to-life behavior.

**Problems & solutions:**
- Problem (Flaky Tests): The integration test for closed ports randomly failed with Xunit.Sdk.EqualException, expecting PortState.Closed but intermittently getting PortState.Filtered or PortState.Open.
- Analysis: The Actual: Open anomaly occurred because the OS dynamically allocated the hardcoded guess port (openPort + 1) to another active process. The Actual: Filtered failure was triggered by a race condition where a strict 200ms timeout expired before the OS could reply under high CPU load, or due to Windows Defender Firewall silently dropping the SYN packets (Stealth Mode).
- Solution:
  - Introduced a temporary socket binding pattern (tempSocket.Bind(..., 0)) to let the OS explicitly assign a guaranteed unused port, which was closed immediately prior to the scan.
  - Increased the test scanner timeout to TimeSpan.FromSeconds(1).
  - Relaxed the assertion using Assert.True to accept both Closed and Filtered states as valid non-open responses under unpredictable OS firewall rules.

**Next:**
- Merge the completed feature/scanner-tests branch into main.
- Update the GitHub Actions workflow (CI.yml) to introduce explicit test filtering via --filter "Category!=Integration" to elegantly isolate the Kali VM test from the cloud runner without using rigid code-level skips.

---

## 2026-09-16 — Async Job Pattern Web API via Channels & BackgroundService

**Branch:** `feature/scan-job-api`  
**Issues/PRs:** #21/#27 

**Work done:**
- Implemented the **Async Job Pattern** endpoints (`POST /api/scan/tcp` and
  `GET /api/scan/{id}/status`) to expose the TCP scanner via the Web API.
- Created an immutable `ScanJob` model (`sealed record` with `init`-only
  properties throughout, including `CreatedAt`) with `DateTimeOffset` for
  precise, time-zone-aware timestamps.
- Built a thread-safe `InMemoryScanJobStore` using `ConcurrentDictionary<Guid, ScanJob>`
  for state management (Repository pattern — swappable for a SQLite/EF Core
  implementation in Phase 2 without touching the controller).
- Replaced the initial `Task.Run` fire-and-forget design with a
  **producer-consumer architecture**: a FIFO queue (`IScanJobQueue` /
  `ChannelScanJobQueue`) backed by `System.Threading.Channels` decouples job
  submission from processing, and a hosted `BackgroundService`
  (`ScanBackgroundWorker`) drains it sequentially — avoiding uncontrolled
  thread-per-request spawning from the earlier `Task.Run` approach.
- Added a full suite of xUnit lifecycle unit tests (`ScanJobLifecycleTests`)
  covering state machine transitions (`Pending` → `Running` → `Completed`/`Failed`)
  and not-found handling.
- Added `StartPort <= EndPort` validation in the controller and configured
  `JsonStringEnumConverter` so `ScanJobStatus` serializes as a string, not a
  numeric value, in API responses.

**Why / decisions:**
- **BackgroundService + Channels over Task.Run**: `Task.Run` per request risks
  thread pool starvation and unthrottled concurrent scans under load.
  `System.Threading.Channels` (`SingleReader = true`, `SingleWriter = false`,
  since multiple HTTP request threads can enqueue concurrently) decouples the
  HTTP request from execution — a bounded, well-understood queue that a single
  worker drains sequentially.
- **Programming to `IScanJobStore` / `IScanJobQueue`**: both are Repository-pattern
  abstractions. The controller and worker only know the interface; today's
  backing implementation is in-memory, but swapping to SQLite/EF Core in
  Phase 2 is a single-line DI registration change in `Program.cs`.
- **`sealed` on new implementation classes**: enables the JIT to devirtualize
  and inline calls when it can prove no derived type exists. Individually
  small, but the .NET team seals nearly every internal class for this exact
  reason — see Stephen Toub, ["Performance Improvements in .NET 6" — "Peanut Butter"](https://devblogs.microsoft.com/dotnet/performance-improvements-in-net-6/#peanut-butter).
- **`ValueTask` pass-through in `ChannelScanJobQueue`**: `EnqueueAsync`/`DequeueAsync`
  return the channel's `ValueTask` directly rather than wrapping it in
  `async`/`await`, avoiding an unnecessary compiler-generated state machine
  for a simple pass-through operation.

**Problems & solutions:**
- *Problem (job stuck at `Running` forever on scan failure)*: in the first
  draft of `ScanBackgroundWorker`, an exception thrown by `_portScanner.ScanAsync`
  (e.g. a `SocketException` from an unresolvable host — already known to
  happen from the 2026-09-14 entry) was only logged by the outer catch block;
  `_jobStore.MarkFailed` was never called. The job silently stayed `Running`
  indefinitely, and a client polling `GET /api/scan/{id}/status` never got a
  definitive answer.
  * *Solution*: wrapped the scan call in its own inner `try/catch`, scoped
    specifically around `ScanAsync` → `MarkCompleted`, so any exception there
    (other than `OperationCanceledException`, which signals shutdown) transitions
    the job to `Failed` with the error message. The outer catch remains as a
    safety net for unexpected failures elsewhere in the loop (e.g. the store
    or logger itself failing).
- *Dilemma (record value-equality vs. optimistic concurrency)*: `ScanJob` is a
  `record`, which uses value-based `Equals`. An external CAS loop
  (`while(true)` + `TryUpdate`) built on that equality is theoretically
  susceptible to the ABA problem if state ever moved backward. Since the job
  state machine is strictly monotonic (`Pending → Running → Completed/Failed`,
  never reversed) this wasn't an exploitable bug in practice, but replaced the
  manual loop with `ConcurrentDictionary.AddOrUpdate`, which performs the
  read-transform-write atomically at the bucket level — shorter code and
  removes the theoretical risk entirely.
- *Problem (flaky time assertions in tests)*: `Assert.True(createdJob.CreatedAt
  <= DateTimeOffset.UtcNow)` intermittently failed due to clock resolution
  under tight timing.
  * *Solution*: replaced direct relational comparisons with `Assert.NotEqual(default, ...)`
    plus a delta check (`TotalSeconds < 5`) to decouple the test from exact
    OS clock alignment.
- *Problem (`CS8858` compiler error)*: `ScanJob` was accidentally declared as
  a plain `class` in an early draft, breaking the `with` expression.
  * *Solution*: changed to `sealed record`.

**Next:**
- Merge `feature/scan-job-api` into `main`.
- **#25 — Harden TCP scan API against resource abuse**: port-count limits,
  concurrent job limits, private/loopback target restriction, structured
  logging for scan-related events.
- **#26 — Refactor: seal internal and test classes for performance
  optimization ("Peanut Butter" effect)**: apply `sealed` consistently across
  `Core` and `Tests` where inheritance isn't needed.
- SQLite/EF Core persistence and ASP.NET Identity remain Phase 2.

---

## 2026-09-17 — Complete sealed-class audit across Core/Tests

**Branch:** `refactor/seal-classes`  
**Issues/PRs:** #26/#28  

**Work done:**
- Audited all classes/records in `Core`, `Tests`, and `WebApp` for the
  `sealed` modifier, following up on the pattern started in #21/#27.
- Sealed `TcpPortScannerTests` and `TcpPortScannerIntegrationTests`.
- Sealed the `PortScanResult` record.

**Why / decisions:**
- Sealing lets the JIT devirtualize and inline calls when it can prove no
  derived type exists — individually small per call site, but the .NET team
  applies it broadly across the runtime for exactly this reason (Stephen
  Toub, ["Performance Improvements in .NET 6" — "Peanut Butter"](https://devblogs.microsoft.com/dotnet/performance-improvements-in-net-6/#peanut-butter)).
- Interfaces (`IPortScanner`, `IScanJobQueue`, `IScanJobStore`) were left
  as-is — can't be sealed. Enums (`PortState`, `ScanJobStatus`) were left
  as-is — implicitly non-inheritable in C# already, so the modifier doesn't
  apply.

**Problems & solutions:**
- *Finding*: `PortScanResult` (from the original Phase 1 scanner work) was
  declared as a plain `record`, not `sealed record`. C# records are **not**
  sealed by default — a common misconception — so this predates the sealing
  convention established later in the `ScanJob` design. Fixed by adding
  `sealed` explicitly.

**Next:** Issue #25 (harden scan API against resource abuse) — port count
limits, concurrent job cap, target restriction, structured logging.

---

## 2026-09-20 — Scan API guardrails (#25)

**Branch:** `feature/scan-port-limit`  
**Issues/PRs:** #25/#32  

**Work done:**
- `MaxPortsPerScan` guardrail: `ScanApiOptions` (`WebApp/Options/`) bound via `IOptions<T>`, checked in `ScanController` before job creation, rejects with `400` when the requested port range exceeds the configured maximum.
- `MaxActiveJobs` guardrail: added `IScanJobStore.CountActive()`, backed by an `Interlocked`-managed counter in `InMemoryScanJobStore` (incremented in `Create`, decremented in `MarkCompleted`/`MarkFailed`). `ScanController` rejects new requests with `503 Service Unavailable` once the active count reaches the configured limit.
- Target restriction: new `PrivateNetworkRanges` (`Core/Network/`) checks a resolved `IPAddress` against loopback, RFC 1918 private, link-local, and IPv6 unique-local/link-local ranges using `System.Net.IPNetwork`. `ScanController` resolves the request host via DNS, rejects public targets with `403 Forbidden` unless `AllowPublicTargets` is explicitly enabled in config.
- Structured logging: added `ILogger<ScanController>` to log job creation (`Information`) and all three rejection paths — port-count, active-jobs, target-restriction, including unresolvable-host (`Warning`) — using message templates throughout, not string interpolation. `ScanBackgroundWorker`'s existing `started`/`completed`/`failed` logging was left untouched (already correct).
- Test coverage: `ScanControllerTests` extended with accept/reject cases for all three guardrails plus an `AllowPublicTargets: true` override case; new `PrivateNetworkRangesTests` using `[Theory]`/`[InlineData]` for boundary-value coverage of each CIDR range; one `Mock<ILogger<T>>` + `Verify` test confirming the target-restriction rejection is logged at `Warning` level.

**Why / decisions:**
- **`Interlocked` counter over LINQ scan for `CountActive()`**: a `_jobs.Values.Count(...)` scan over `ConcurrentDictionary` is only weakly consistent under concurrent mutation (no snapshot guarantee), and gets more expensive over time since completed/failed jobs are never pruned. An `Interlocked`-managed field is atomic, O(1), and — for a capacity guardrail rather than a billing-critical counter — more than accurate enough.
- **Redundant DNS resolve accepted in `ScanController`**: rather than resolving once and threading the `IPAddress` through `ScanJob`/the queue into `TcpPortScanner`, the controller does its own resolve for the target-restriction check. Threading a pre-resolved address through would require a larger model/signature change, and would introduce a TTL/round-robin mismatch risk between the address validated at request time and the address actually scanned later once the job is dequeued — a resolve-twice approach is simpler and safer here, at the cost of one extra (cheap, likely OS-cached) DNS call per request.
- **`403` over `Failed` job status for target-restriction rejection**: rejected hosts never become a `ScanJob` at all — the check happens before `_jobStore.Create(...)`, consistent with how port-count and active-jobs rejections already work. `403 Forbidden` was chosen over `400`/`503` because it's semantically "request understood, not permitted" rather than "malformed" or "server busy".
- **`AllowPublicTargets` as a plain `bool`, not a configurable CIDR allow-list**: the issue asked for a default-restricted, configurable toggle, not a general-purpose policy engine — a bool is sufficient scope for a demo/portfolio project and can be extended non-destructively later if ever needed.
- **Link-local (`169.254.0.0/16`, `fe80::/10`) treated as allowed**, alongside loopback and RFC 1918 private ranges — a deliberate scope decision, not an oversight.

**Problems & solutions:**
- *Problem (dependency-injection breaking change)*: adding `ILogger<ScanController>` as a 4th constructor parameter broke every existing `ScanController` test.
  - *Solution*: added a `_logger` field defaulted to `NullLogger<ScanController>.Instance` at the class level, so most tests don't need to pass a logger explicitly; the one test verifying logging behavior passes a real `Mock<ILogger<ScanController>>` instead.
- *Problem (Moq + `ILogger` verification is awkward)*: `ILogger.Log<TState>` is generic, so a normal `It.IsAny<TState>()` setup doesn't compile against a `Mock<ILogger<T>>`.
  - *Solution*: used Moq's `It.IsAnyType` wildcard with a `(state, _) => state.ToString()!.Contains(...)` predicate to assert on the formatted message content, since asserting on individual structured fields isn't directly accessible through the mock without a custom `ILogger` capture implementation.
- *Off-by-one caught before merge*: initial port-count check used `portCount >= MaxPortsPerScan` instead of `>`, which would have rejected a scan of exactly `MaxPortsPerScan` ports — caught via test review, not a failing test, since no boundary test existed yet at that point.

**Found, not fixed (filed separately):**
- `TcpPortScanner.ScanPortAsync` hardcodes `AddressFamily.InterNetwork` for the socket while `ScanAsync` picks `addresses[0]` from DNS resolution without filtering by family — an IPv6-first resolution would silently break scanning (likely returning all-`Filtered` instead of a clear error). Filed as its own issue; not part of #25's scope.

**Next:**
- Merge `feature/scan-port-limit` into `main` via PR #32 (`Closes #25`).
- Separate follow-up issue: add `Location` header to the `202 Accepted` response on `POST /api/scan/tcp` (scoped earlier, not yet started).
- Separate follow-up issue: fix hardcoded `AddressFamily.InterNetwork` in `TcpPortScanner`.
- Phase 1 still open: UDP scan (`UdpPortScanner`, Strategy pattern already in place from `TcpPortScanner`/`IPortScanner`) is the remaining item before Phase 1 is considered complete.
---

## 2026-09-21 — Fix IPv6 address family mismatch in TcpPortScanner

**Branch:** `fix/scanner-ipv6-address-family`  
**Issues/PRs:** #31/#33  

**Work done:**
- Fixed `ScanPortAsync` hardcoding `AddressFamily.InterNetwork` for the socket regardless of the resolved address's actual family.
- Socket is now created using `ipAddress.AddressFamily`, taken from the same resolved `IPAddress` already flowing through `ScanAsync`.
- Added `ScanAsync_WhenHostResolvesToIPv6_DoesNotThrowAddressFamilyMismatch`, scanning `"::1"` directly (literal IPv6 loopback, no real DNS lookup) to confirm the scanner no longer breaks on IPv6 targets.

**Why / decisions:**
- **`ipAddress.AddressFamily` over a hardcoded constant**: the resolved address already carries its own family — reading it off the address itself removes the implicit IPv4-only assumption without changing `ScanAsync`'s address-selection logic (`addresses[0]`) or introducing dual-stack scanning, which is out of scope here.
- **Scope kept to the socket family bug only**: `addresses[0]`'s non-deterministic DNS-order selection is a separate, pre-existing behavior — not touched, consistent with keeping this fix small and reviewable.
- **Test via public `ScanAsync` API, not `internal`/`InternalsVisibleTo`**: avoided widening `ScanPortAsync`'s visibility just for test access; `"::1"` as a host string exercises the real fixed code path through `Dns.GetHostAddressesAsync` (which parses the literal without a real network round-trip) while staying a true unit test — no Kali VM or `Category=Integration` marker needed.

**Problems & solutions:**
- *Background*: bug was identified during #25 (2026-09-20 entry) — `ScanPortAsync` hardcoded `AddressFamily.InterNetwork` while `ScanAsync` picked `addresses[0]` without filtering by family, meaning an IPv6-first DNS resolution would silently produce all-`Filtered` results instead of a clear error. Deliberately filed separately at the time to keep #25's scope to the API guardrails.

**Next:**
- Merge `fix/scanner-ipv6-address-family` into `main` via PR #<broj> (`Closes #<broj>`).
- Phase 1 still open: `UdpPortScanner` remains the last item before Phase 1 is considered complete.

---

## 2026-09-26 — Location header on scan job creation (#30)

**Branch:** `feature/scan-location-header`  
**Issues/PRs:** #30/#34  

**Work done:**
- Added `Name = "GetScanStatus"` to the `[HttpGet("{id}/status")]` route on `GetJobStatus`, so the existing `AcceptedAtAction(nameof(GetJobStatus), ...)` call in `StartTcpScan` reliably resolves a `Location` header pointing at the job's status endpoint.
- Added a unit test (`StartTcpScan_ReturnsAccepted_WithCorrectLocationRouteValues`) asserting `ActionName` and `RouteValues["id"]` on the returned `AcceptedAtActionResult`.
- Added the project's first integration test (`ScanControllerLocationHeaderTests`), using `WebApplicationFactory<Program>` to send a real in-memory HTTP request and assert the `Location` header's `AbsolutePath` against the expected status URL.
- Added `public partial class Program { }` to `WebApp/Program.cs` to make the top-level-statement-generated `Program` class visible to `WebApplicationFactory<Program>` in the `Tests` project.
- Pinned `Microsoft.AspNetCore.Mvc.Testing` to the `8.0.*` line in `Tests.csproj` (`dotnet add` defaulted to the `10.0.x` line, which targets `net10.0` and is incompatible with the project's `net8.0` target).

**Why / decisions:**
- **Explicit `Name` on the route over relying on convention-based action/controller matching**: `AcceptedAtAction`/`CreatedAtAction` link generation via bare `nameof(...)` is convention-based and can silently fail to resolve a URL (empty `Location` header, no compile error) if the route is ever grouped, prefixed, or restructured. An explicit route name decouples link generation from the action method's name/location.
- **`AcceptedAtAction` kept as-is, not replaced with manual `Url.Link` + header assignment**: it already returns the correct `202 Accepted` status (vs. `CreatedAtAction`'s `201`, which would incorrectly imply the resource is immediately available) and uses the same named-route mechanism internally — no need for a manual alternative once the route has a name.
- **Both a unit test and an integration test, not just one**: the unit test asserts routing *intent* (`ActionName`/`RouteValues`) cheaply and fast; it cannot observe the actual materialized `Location` header, since `IUrlHelper` isn't wired to real routes outside a running host. Only a `WebApplicationFactory`-based test exercises the real ASP.NET Core routing/middleware pipeline and can assert on the literal header value — which is what the issue's acceptance criteria actually require  — see Microsoft's guide on [Integration tests in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/test/integration-tests) for the `WebApplicationFactory` pattern used here.
- **Not marked `[Trait("Category", "Integration")]` / not excluded by the CI filter**: despite the "integration test" name, it runs fully in-memory via `TestServer` with all dependencies (`IScanJobStore`, `IScanJobQueue`) mocked — no real network I/O, no dependency on the Kali VM. The existing `--filter "Category!=Integration"` CI convention is reserved for tests that depend on real external infrastructure; this test doesn't qualify and stays in the normal CI run.
- **`Microsoft.AspNetCore.Mvc.Testing` version pinned to `8.0.*`**: `dotnet add package` without a version resolves to the latest available release across all major versions, not the latest compatible with the project's target framework.

**Problems & solutions:**
- *Problem (SSL/TLS record exception during manual verification)*: manually testing the endpoint via the JetBrains HTTP client against `https://localhost:7049` threw `NotSslRecordException`. Decoding the raw bytes in the exception showed a plaintext `400 Bad Request` from Kestrel — the app was running under the `http` launch profile (port 5104), not `https` (port 7049), so Kestrel wasn't listening for TLS on 7049 at all; the client's TLS handshake bytes were received as garbage plaintext.
  - *Solution*: ran `dotnet run --project WebApp --launch-profile https` explicitly, confirmed both `https://localhost:7049` and `http://localhost:5104` in the startup log before retesting.
- *Problem (integration test hung indefinitely)*: the first version of the integration test only mocked `IScanJobStore`/`IScanJobQueue` for the DI container but left `ScanBackgroundWorker` (registered via `AddHostedService`) running against the mocked queue. Moq's loose mock returns an immediately-completed `default(Guid)` for the unconfigured `DequeueAsync`, so the worker's dequeue loop never actually awaited anything — spinning in a tight loop and starving the thread pool the test's own HTTP call needed to complete.
  - *Solution*: added `services.RemoveAll<IHostedService>()` in the test's `WithWebHostBuilder` override, removing `ScanBackgroundWorker` from the test host entirely — the test only needs to verify the synchronous controller response, not background job processing.
- *Problem (`Microsoft.AspNetCore.Mvc.Testing` restore failure, `NU1202`)*: `dotnet add Tests package Microsoft.AspNetCore.Mvc.Testing` pulled `10.0.12`, incompatible with the project's `net8.0` target.
  - *Solution*: re-ran with `--version 8.0.*` to pin to the compatible major version line.

**Next:**
- Open PR for `feature/scan-location-header`, `Closes #30`, squash merge.
- Phase 1 remaining item unchanged: UDP scan (`UdpPortScanner`).

---

## 2026-09-27 — UdpPortScanner (skeleton) + PortState.OpenFiltered

**Branch:** `feature/udp-port-scanner`  
**Issues/PRs:** #35/—  

**Work done:**
- Extended shared `PortState` enum with `OpenFiltered`, for UDP's inherent
  Open/Filtered ambiguity (no handshake to distinguish the two — matches
  nmap's `open|filtered` convention)
- Implemented `UdpPortScanner : IPortScanner` — `ScanAsync` mirrors
  `TcpPortScanner`'s orchestration (DNS resolved once, `ConcurrentBag` +
  `Parallel.ForEachAsync`, sorted by port on return)
- `ScanPortAsync`: `ConnectAsync` (local peer set, no network I/O) →
  `SendAsync` with an empty payload → `ReceiveAsync` with a linked
  timeout/cancellation token, same linked-`CancellationTokenSource` pattern
  as `TcpPortScanner`
- `ArrayPool<byte>.Shared.Rent(64)`/`Return` in a `try/finally` around
  `ReceiveAsync`, instead of a per-call `new byte[]` allocation or a shared
  static buffer

**Why / decisions:**
- **`OpenFiltered` over reusing `Filtered`**: UDP has no handshake, so "no
  response within timeout" is genuinely ambiguous (could be open, could be
  filtered) — collapsing it into `Filtered` would overstate certainty.
  Chosen over extending `TcpPortScanner`'s existing `Filtered` semantics,
  since TCP's `Filtered` already means something more specific (timeout on
  a connection attempt) that `UdpPortScanner` doesn't share
- **`SocketError.ConnectionReset` → `Closed`**: distinct from TCP's
  `ConnectionRefused` — UDP has no connection to refuse. `ConnectionReset`
  here is what .NET surfaces when the OS receives an ICMP "Port
  Unreachable" reply for the sent datagram, which is the actual UDP-side
  signal of a closed port
- **Other `SocketException` codes (e.g. `HostUnreachable`) → `OpenFiltered`,
  not `Filtered`**: same reasoning as the timeout case — we know something
  is unusual on the path, but not confidently that the port itself is
  closed or blocked, so we don't want to claim more certainty than we have
- **Empty `SendAsync` payload**: valid at the IP/UDP layer; a generic
  scanner has no service-specific protocol to speak, so a random/non-empty
  payload would add no value
- **`ArrayPool<byte>.Shared` over `new byte[]` per call**: avoids one heap
  allocation per port under high concurrency (`maxConcurrency = 100`);
  rejected a `static` shared buffer instead — `ReceiveAsync` pins the
  buffer for the async I/O operation, so concurrent calls writing into the
  same static array would race on the same memory region, which isn't a
  supported use of the API. See
  [`ArrayPool<T>` docs](https://learn.microsoft.com/en-us/dotnet/api/system.buffers.arraypool-1?view=net-10.0)
- Buffer size `64` bytes, not `1024`: response content is never read (only
  whether `ReceiveAsync` completes), so a smaller rented buffer is enough
  and cheaper to rent

**Problems & solutions:**
- Considered a single `catch (Exception)` fallback for unmatched
  `SocketException` codes, mirroring nothing in particular — caught during
  review that this reintroduces the same broad-catch problem already
  avoided in `TcpPortScanner` (silently masks real bugs, e.g.
  `ObjectDisposedException`, as false scan results). Replaced with an
  unfiltered `catch (SocketException)` positioned after the
  `ConnectionReset`-filtered catch, letting any non-socket exception
  propagate

**Next:**
- `IScannerFactory` for scanner selection (Factory pattern, first use in
  the project)
- `POST /api/scan/udp` endpoint reusing #25's guardrails
- Wire `ScanBackgroundWorker` to dispatch via the factory
- Unit tests for `UdpPortScanner`

---

## 2026-09-28 — IScannerFactory (keyed DI), POST /api/scan/udp, UDP scanner tests

**Branch:** `feature/udp-port-scanner`  
**Issues/PRs:** #35/—#38  

**Work done:**
- Added `IScannerFactory` (`Core`) and `ScannerFactory`, which resolves the
  scanner by `ScanType` via keyed DI (`GetRequiredKeyedService<IPortScanner>`)
  and throws `ArgumentOutOfRangeException` for undefined enum values
- Registered `TcpPortScanner`/`UdpPortScanner` with `AddKeyedSingleton`
  (key = `ScanType`) and removed the old non-keyed `IPortScanner` registration
- `ScanJob` got `Type` (default `ScanType.Tcp`); `IScanJobStore.Create` takes
  an optional `ScanType`; `GetJobStatus` now returns `Type`
- `ScanBackgroundWorker` takes `IScannerFactory` and dispatches via `job.Type`
  (scan type is also logged)
- `POST /api/scan/udp`: the TCP endpoint body moved into a shared
  `StartScanAsync(request, ScanType)`, with `StartTcpScan`/`StartUdpScan` as
  thin wrappers — all #25 guardrails and the `Location` header apply to both
- `UdpPortScannerTests`: unresolvable host, sorting, cancellation, empty
  list, `Closed`, `OpenFiltered`, and `Open` (against loopback raw sockets;
  `Open` uses a background `Task.Run` UDP "server" that answers the scanner's
  empty datagram via `ReceiveFromAsync`/`SendToAsync`)
- `ScanControllerLocationHeaderTests`: added a UDP counterpart to the
  existing TCP test — `202` + correct `Location` header, plus an explicit
  `Moq` `Verify` that `IScanJobStore.Create` is called with `ScanType.Udp`
  specifically (not just "any" type), through a real HTTP request against
  `WebApplicationFactory<Program>` with `IScanJobStore`/`IScanJobQueue`
  mocked and `IHostedService` removed to keep the test isolated from real
  network I/O and the background worker

**Why / decisions:**
- **Dispatch flow**: controller stores `Type` in the job → worker reads
  `job.Type` → factory turns it into a keyed DI lookup → worker calls
  `ScanAsync` through `IPortScanner`. The enum is the only place where a
  type becomes a concrete class, so a new scanner means one enum member and
  one registration, no worker changes
- **Keyed services over `GetRequiredService<TcpPortScanner>()`**: the factory
  depends on the abstraction and a key, not on concrete scanner classes, and
  avoids service-locator style lookups by type. See
  [Keyed services](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/dependency-injection?view=aspnetcore-10.0#keyed-services)
- **`Microsoft.Extensions.DependencyInjection.Abstractions` added to `Core`**:
  first external dependency in the otherwise framework-free `Core`. Accepted
  because it is abstractions only, and keeping `ScannerFactory` in `Core`
  makes it reusable from `ConsoleApp` (moving it to `WebApp` would force
  duplicating it there)
- **`ScanType` default `Tcp` instead of `required`**: avoids touching every
  existing call site and test; trade-off is a silent default for new code
- **Shared `StartScanAsync` helper** instead of copying the endpoint body, so
  guardrails live in one place
- **Strict assert in the `Closed` test** (no `Closed || Filtered` relaxation
  like in the TCP test): loopback ICMP is reliable, and a relaxed assert
  would hide platform differences (see below) — this is exactly what caught
  the Linux issue
- **Explicit `ScanType.Udp` in the controller test's `Create` setup, plus a
  `Verify`**, instead of `It.IsAny<ScanType>()`: catches a controller bug
  that would silently send the wrong type to the store — a loose setup
  would have let that pass

**Problems & solutions:**
- *Problem (green locally, red on CI)*: `ScanAsync_ClosedPort_ReturnsClosedState`
  passed on Windows but failed on the Ubuntu runner (expected `Closed`,
  actual `OpenFiltered`)
  * *Analysis*: the test finished in 61 ms with a 1 s timeout, so it was an
    error, not a timeout. The same ICMP "port unreachable" surfaces as
    `SocketError.ConnectionReset` on Windows but `ConnectionRefused` on Linux;
    the filter caught only the former, so the exception fell into the generic
    `catch (SocketException)` → `OpenFiltered`
  * *Solution*: `when (ex.SocketErrorCode is SocketError.ConnectionReset or
    SocketError.ConnectionRefused)` → `Closed`. My earlier assumption that
    `ConnectionRefused` is TCP-only was wrong for UDP on Linux
- *Problem (tests red after `Create` gained a parameter)*: Moq setups on
  `IScanJobStore.Create` no longer compiled (CS0854, optional arguments are
  not allowed in expression trees) — fixed by adding an explicit
  `It.IsAny<ScanType>()` (or a concrete `ScanType`) third argument
- *IDE warning (captured variable disposed in outer scope)*: `serverSocket`
  in the `Open` test is `using`-scoped to the method, but also captured by
  the background `Task.Run` lambda — the IDE couldn't statically prove the
  socket wouldn't be disposed while the lambda was still using it (e.g. if
  `Act`/`Assert` threw before `await serverTask`). Fixed by wrapping
  Act/Assert in `try { ... } finally { await serverTask; }`, guaranteeing the
  background task is always awaited before the method's `using` disposes
  the socket

**Found, not fixed (filed as separate backlog issues):**
- `InMemoryScanJobStore.CountActive()` scans `_jobs.Values` with LINQ, while
  `_activeCount` is updated via `Interlocked` but never read (the 2026-09-20
  entry documents the counter version)
- `ConcurrentBag` → `ConcurrentQueue` in both scanners: the bag's
  thread-local optimization is unused (only `Add` + one final enumeration)

**Next:**
- Mark the PR ready for review and squash-merge (`Closes #35`) — Phase 1
  (`ROADMAP.md`) complete after this
---

## 2026-10-02 — EF Core + SQLite setup

**Branch:** `feature/efcore-sqlite-setup`  
**Issues/PRs:** #39/#49 

**Work done:**
- Added `Data` as a new class library project, added to the solution and referenced by `WebApp`; `Data` also references `Core` (same direction as `WebApp → Core` — implementations depend on the interfaces, never the reverse)
- Added empty `AppDbContext` (`sealed`, `DbContextOptions<AppDbContext>` constructor, no `DbSet`s yet)
- Added `Microsoft.EntityFrameworkCore.Sqlite` and `Microsoft.EntityFrameworkCore.Design` (pinned to `8.0.11`) to `Data`; added `Design` to `WebApp` as well
- Configured `ConnectionStrings:Default` in `appsettings.json` (`Data Source=app.db`) and registered `AddDbContext<AppDbContext>` with `UseSqlite` in `WebApp/Program.cs`
- Added `.gitignore` entries for `*.db`, `*.db-shm`, `*.db-wal`
- Verified wiring with `dotnet ef migrations list` (expected: no migrations found) instead of creating a migration, since the context intentionally has no entities yet

**Why / decisions:**
- **No `DbSet`s / no initial migration in this issue**: scoped this as pure setup. The first real migration (`InitialCreate`) comes with #40's `ScanJob` model — an empty-context migration would have been meaningless and the extra moving part wasn't worth it.
- **`Data` as its own project, not a `WebApp` folder**: matches the `/Data — EF Core DbContext` layer already shown in the README's architecture diagram, and keeps `Core` able to depend on nothing concrete — `IScanJobStore` stays in `Core`, `SqliteScanJobStore` (added in #40) will live in `Data`.
- **Explicit `--version 8.0.11` on both EF packages**: `dotnet add package` without a version pulls the latest on NuGet regardless of target framework (currently 10.0.12, net10.0-only), which fails at restore, not at install time. Pinned to match the solution's `net8.0` target.
- **`Design` package added to both `Data` and `WebApp`**: `Microsoft.EntityFrameworkCore.Design` ships with `PrivateAssets="all"`, so it does not flow transitively through a project reference. `dotnet ef` needs it present in the *startup* project (`WebApp`), not just wherever the `DbContext` lives (`Data`).
- **`.gitignore` covers `-shm`/`-wal` too, not just `.db`**: SQLite's WAL mode (EF Core's default) creates these alongside the main file while the DB is open; ignoring only `*.db` would let them leak into the repo if the process doesn't shut down cleanly.

**Problems & solutions:**
- *Problem*: `dotnet add Data/Data.csproj reference Core/Core.csproj` initially failed with a target-framework mismatch — `dotnet new classlib` had defaulted `Data` to a newer TFM than the rest of the solution.
  - *Solution*: set `Data`'s `<TargetFramework>` to `net8.0` to match `WebApp`/`Core`.
- *Problem*: `Microsoft.EntityFrameworkCore.Sqlite` installed at the latest version (10.0.12) failed at restore with `NU1202` (`net10.0`-only).
  - *Solution*: reinstalled both EF packages with `--version 8.0.11`, matching the solution's target framework.
- *Problem*: `dotnet ef migrations list --project Data --startup-project WebApp` failed with *"Your startup project 'WebApp' doesn't reference Microsoft.EntityFrameworkCore.Design"*, even though the package was present in `Data`.
  - *Solution*: added `Microsoft.EntityFrameworkCore.Design` to `WebApp` directly — expected EF Core behavior given the package's `PrivateAssets="all"` setting, not a misconfiguration.

**Next:**
- Open PR for `feature/efcore-sqlite-setup`, confirm CI is green, merge.
- #40 — `SqliteScanJobStore`: add `ScanJob` entity/`DbSet` to `AppDbContext`, create the first real migration (`InitialCreate`), implement `IScanJobStore` on top of EF Core, swap the DI registration in `Program.cs`.

---

## 2026-10-07 — SqliteScanJobStore, startup recovery, store contract tests

**Branch:** `feature/sqlite-scan-job-store`  
**Issues/PRs:** #40/#50  

**Work done:**
- Added `ScanJobEntity` and an `internal` `ScanJobMapper` (`ToDomain`/`ToEntity` extension methods) in `Data`; `ScanJob` in `Core` stays free of EF Core
- Mapped `AppDbContext` in `OnModelCreating`: enums as strings, `Ports`/`Results` as JSON text columns (`PortsJson`/`ResultsJson`), index on `Status`; generated the `InitialCreate` migration
- Implemented `SqliteScanJobStore : IScanJobStore` on top of `IDbContextFactory<AppDbContext>` (short-lived context per call), including `CountActive()` as a SQL `COUNT`
- Swapped DI in `Program.cs`: `AddDbContextFactory` + `AddSingleton<IScanJobStore, SqliteScanJobStore>`
- Added `ScanJobRecoveryService` (`IHostedService`, registered before `ScanBackgroundWorker`): runs `Database.Migrate()`, then marks leftover `Pending`/`Running` jobs as `Failed` ("Interrupted by application restart") via `ExecuteUpdateAsync`
- Turned `ScanJobLifecycleTests` into an abstract `ScanJobStoreContractTests` with derived `InMemoryScanJobStoreTests` and `SqliteScanJobStoreTests` (in-memory SQLite, one open connection per test); added a recovery test
- Fixed `ConnectionStrings` accidentally nested inside `Logging` in `appsettings.Development.json`

**Why / decisions:**
- **Separate entity instead of mapping `ScanJob` directly**: EF wants setters and a parameterless constructor, which would break the `sealed record` with `required`/`init` members in `Core`. The mapper keeps all EF knowledge inside `Data`.
- **`IDbContextFactory` instead of injecting `AppDbContext`**: the store is a singleton, `DbContext` is scoped, not thread-safe and meant to be short-lived. A context per call avoids sharing it across the HTTP threads and the worker.
- **JSON columns for `Ports`/`Results`**: we never filter by a single port, always read the whole job, so extra tables (joins, up to 1000 rows per job) add nothing. `JsonStringEnumConverter` keeps `PortState` readable and safe if enum order changes.
- **Synchronous interface kept**: `Microsoft.Data.Sqlite` has no true async I/O (its async methods run synchronously), operations are sub-millisecond on a local file, and traffic is small (`MaxActiveJobs = 10`, one worker). Changing `IScanJobStore` to async would touch the interface, both stores, controller, worker and tests. To be revisited if we move to a server database.
- **`Pending` jobs also marked `Failed` on startup**: the queue is an in-memory `Channel`, so a `Pending` job in the database has no matching queue entry after a restart and would never run.
- **Recovery as a hosted service registered before the worker**: hosted services start in registration order and each `StartAsync` completes before the next, so recovery finishes before the worker reads the queue. `RemoveAll<IHostedService>()` in integration tests also disables it, so tests never touch the real `app.db`.
- **`Migrate()` at startup**: simplest for a single SQLite file and one instance; with a server database and multiple instances migrations would run separately.
- **Contract tests (abstract base + derived classes)**: tests are written once against `IScanJobStore` and executed against every implementation, which proves the stores are interchangeable (Liskov substitution; the base class defines the flow and subclasses supply `CreateStore()`, i.e. Template Method). A future store needs one three-line subclass.
- **`MarkCompleted_PersistsAllPortStates`**: covers the full round trip `PortScanResult` → JSON → DB → JSON → `PortScanResult`, including `OpenFiltered`.

**Problems & solutions:**
- *Problem*: `AppDbContext` had no constructor taking `DbContextOptions`, so options from `UseSqlite` never reached the context.
  - *Solution*: added the constructor (primary constructor form).
- *Problem*: the Rider database tool showed an empty `app.db` (only `sqlite_master`).
  - *Solution*: `Data Source=app.db` is a relative path, so the data source was pointing at a different (empty) file than the one the app created; re-added the data source with the correct path.

**Next:**
- Open PR for `feature/sqlite-scan-job-store`, `Closes #40`, confirm CI is green, squash merge.
- Backlog: results retention/pruning (out of scope here); async `IScanJobStore` if we move to a server database.

---

## 2026-10-08 — ASP.NET Core Identity + seeded test accounts  

**Branch:** `feature/identity-seeded-accounts`  
**Issues/PRs:** #41/#54  

**Work done:**
- `AppDbContext` now derives from `IdentityDbContext<IdentityUser>` (`base.OnModelCreating` called first, then the existing `ScanJobEntity` mapping); added `Microsoft.AspNetCore.Identity.EntityFrameworkCore` to `Data`, pinned to `8.0.11`
- Generated the `AddIdentity` migration on top of `InitialCreate`; `Up()` contains only the `AspNet*` tables, nothing for `ScanJobs`
- Registered `AddIdentityCore<IdentityUser>().AddEntityFrameworkStores<AppDbContext>()` and a scoped `AppDbContext` created from the existing `IDbContextFactory`
- Relaxed `PasswordOptions` in Development only, so a deliberately weak password can be created
- Added `SeedOptions`/`SeedAccount` (`Seed:Accounts:<Name>`) and `IdentitySeedService : IHostedService`, registered only in Development, after `ScanJobRecoveryService` (which runs `MigrateAsync`) and before `ScanBackgroundWorker`
- Accounts: `Weak` (`demo-weak`, password in `appsettings.Development.json`) and `Strong` (`demo-strong`, password in user-secrets)
- Added `IdentitySeedServiceTests` (real `UserManager` over in-memory SQLite): creates both accounts with working passwords, idempotent on second start, skips an account with no password, throws when the password policy rejects the password

**Why / decisions:**
- **`IdentityDbContext<IdentityUser>` on the existing `AppDbContext`, not a second context**: one database, one migration history, one `DbContext` to reason about. Stock `IdentityUser` (no custom `ApplicationUser`) since no extra fields are needed yet. See [`IdentityDbContext`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.identity.entityframeworkcore.identitydbcontext?view=aspnetcore-10.0#applies-to)
- **Second migration instead of touching `InitialCreate`**: migrations are an ordered history. On the existing `app.db`, only `AddIdentity` is applied and `ScanJobs` data stays; on a fresh database both run in order. An applied migration is never edited or deleted
- **`AddIdentityCore`, not `AddIdentity`/`AddDefaultIdentity`**: only `UserManager` and the stores, no cookie schemes or UI pages (registration UI and login page are out of scope). `SignInManager` comes with the login endpoint
- **Scoped `AppDbContext` from the factory**: Identity stores need a scoped context, while `SqliteScanJobStore` is a singleton and must stay on `IDbContextFactory`. Creating the scoped context from the same factory keeps both and avoids the options-lifetime conflict of `AddDbContext` next to `AddDbContextFactory`
- **Weak password needs a relaxed policy**: the default Identity policy rejects `password`, so `CreateAsync` would fail. The relaxation is Development-only; production keeps the default. Setting the hash directly (bypassing validators) was rejected as a hack that breaks "the policy applies everywhere"
- **Named dictionary (`Weak`/`Strong`), not an array, for accounts**: configuration providers merge by key path. With an array, `Accounts:1:Password` from user-secrets and `Accounts:1:UserName` from JSON are matched by index, so a different order in the two sources could attach a password to the wrong account
- **Weak vs. strong**: the demo needs a target that falls to a wordlist and a control that does not; later, the same pair shows what the defenses add (lockout/rate limiting/captcha) with the same target
- **Credentials only in Development config**: `appsettings.json` loads in every environment, so a weak account there would exist in production configuration regardless of the `IsDevelopment()` check. With the Development file, there are two independent layers: the seeder is registered only in Development, and outside it no credentials exist (the seeder would skip with a warning anyway)
- **Strong password in user-secrets**: stored in the user profile folder outside the repo (not encrypted, so it protects against leaking into git, not against local access); loaded automatically only in Development. See [Safe storage of app secrets](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets?view=aspnetcore-10.0&tabs=windows%2Cpowershell). The weak password is intentionally public (`password` is in every wordlist)
- **Seeder behavior**: missing `UserName`/`Password` → skip with a `Warning` (cloning the repo without secrets must not crash the app); Identity rejecting a create → throw (misconfiguration); existing user → untouched (no password overwrite); passwords never logged
- **Real `UserManager` in tests instead of mocks**: `UserManager` is hard to mock and the interesting behavior (hashing, policy, uniqueness) lives in Identity itself, same reasoning as the real-socket scanner tests. The "second start" test uses different passwords so it can tell "skipped" from "overwritten"

**Problems & solutions:**
- *Problem*: the generated migration class was named `AdIdentity` (typo in the name).
  - *Solution*: `dotnet ef migrations remove` + re-add as `AddIdentity`, possible only because it had not been applied yet
- *Problem*: `dotnet user-secrets set` in PowerShell stored a truncated password: inside double quotes `$` starts a variable, so part of the value was silently expanded to empty (and a placeholder `<` from the example ended up in the value).
  - *Solution*: single quotes around values containing `$`, re-ran `set`, verified with `dotnet user-secrets list`. If the app had already started with the wrong value, the already-created user would keep the old password, because the seeder does not touch existing accounts
- *Note*: `dotnet user-secrets init` only adds a `UserSecretsId` to the `.csproj`; the secret itself is a separate `set` command

**Found, not fixed:**
- No automated test for "seeder is registered only in Development" (it would need a full host with real hosted services); verified manually by checking the startup log in and outside Development
- `ScanJobRecoveryService` also runs `Database.Migrate()`, which is now a dependency for the seeder's ordering; a dedicated migration hosted service would be clearer (filed as #53 issue)
- The password-policy options are duplicated between `Program.cs` and the test setup; could become a shared `AddAppIdentity(...)` extension

**Next:**
- Open PR for `feature/identity-seeded-accounts`, `Closes #41`, confirm CI is green, squash merge
- Phase 2: login endpoint (`.AddSignInManager()`), then `BruteForceSimulator` against the seeded accounts

---

## 2026-10-13 — Login endpoint (#42)

**Branch:** `feature/auth-login-endpoint`  
**Issues/PRs:** #42/#57 

**Work done:**
- Added `POST /api/auth/login` (`AuthController`) validating credentials via `SignInManager.CheckPasswordSignInAsync`; `200` on success, identical `401` for unknown user and wrong password
- Added `LoginRequest` DTO (`[Required]`, `[StringLength]`) and `LoginOutcome` enum
- Registered `SignInManager` (`.AddSignInManager()`) and `AddAuthentication()` in `Program.cs`
- Structured logging of username, source IP and outcome (`Information` on success, `Warning` otherwise)
- `AuthApiFactory` (`WebApplicationFactory<Program>` over in-memory SQLite with real Identity) and `AuthLoginTests`: success, wrong password, unknown user, identical-response check
- Manual checks in `test_api.http` (success, wrong password, unknown user, empty username → `400`)

**Why / decisions:**
- **`CheckPasswordSignInAsync` over `PasswordSignInAsync`**: the latter also issues an auth cookie, which is out of scope for this issue; the simulator only needs to know whether the password is correct
- **`lockoutOnFailure: false`**: lockout is the first handler of the defense pipeline (later issue); enabling Identity lockout now would defend the endpoint before the demo can show it undefended
- **Same `401` body for both failures, different log outcome**: clients cannot tell the cases apart; the server log still distinguishes `UnknownUser` from `WrongPassword` for later analysis in the Monitoring module
- **Real Identity in tests instead of mocking `UserManager`/`SignInManager`**: these types have large constructors, so mocks would test the mocks; the integration test also verifies the DI registration
- **`EnsureCreatedAsync` in the test factory instead of `Migrate()`**: creates the schema straight from the model, independent of migrations

**Problems & solutions:**
- *Problem (timing side channel)*: first draft returned `401` immediately for an unknown user, skipping the password hash check. A known user takes tens of ms (PBKDF2), an unknown one ~1 ms, so response time reveals whether a username exists, even though the response body is identical
  - *Solution*: for an unknown user, verify the submitted password against a static dummy hash (`IPasswordHasher.VerifyHashedPassword`), so both paths cost about the same. It is an approximation, not an exact guarantee
- *Problem*: `AddIdentityCore` registers only `UserManager`, not `SignInManager`
  - *Solution*: added `.AddSignInManager()` and `AddAuthentication()`

**Known limitations (not fixed):**
- The username is logged unsanitized; a username containing newlines could forge a line in a plain-text log. To revisit with Serilog JSON formatting

**Next:**
- Measure response-time difference between unknown-user and wrong-password cases to confirm the dummy-hash mitigation works in practice
- Phase 2: next issue in the brute-force module (`BruteForceSimulator` targeting this endpoint)

---

## 2026-11-07 — Extract DatabaseMigrationService (#53)

**Branch:** `refactor/extract-database-migration-service`  
**Issues/PRs:** #53/#62

**Work done:**
- Added `DatabaseMigrationService : IHostedService` that only applies pending EF Core migrations; logs the number of pending migrations before calling `MigrateAsync()`
- Removed `MigrateAsync()` from `ScanJobRecoveryService`; it now only marks leftover `Pending`/`Running` jobs as `Failed`
- Registered the migration service first in `Program.cs`, ahead of recovery, `IdentitySeedService` (Development only) and `ScanBackgroundWorker`, with a comment explaining the order
- Added a `migrate` parameter (default `true`) to the `SqliteTestDatabase` test helper, so tests can start from an empty database
- Added `DatabaseMigrationServiceTests`: all migrations applied on a fresh database (including `ScanJobs` and Identity tables), and a second `StartAsync` call is a no-op
- Verified manually on a fresh `app.db` (migration log, then seeding, login returns 401 for a wrong password) and on an existing one (no migration log, no duplicate accounts)

**Why / decisions:**
- **Own hosted service instead of a comment or a startup helper**: the dependency of recovery, seeder and worker on the schema is now visible in `Program.cs` instead of being a side effect of a service named "recovery". Registration order still carries the guarantee, but it is explicit and documented in one place
- **Startup order guarantee**: hosted services are started one after another in registration order, each `StartAsync` is awaited before the next one (`HostOptions.ServicesStartConcurrently` is `false` by default in .NET 8+). If that option were ever set to `true`, this design would break and migration would need to become an explicit step before `app.Run()`
- **Extra `GetPendingMigrationsAsync()` query kept**: `MigrateAsync()` already checks pending migrations internally, so this is one more query against `__EFMigrationsHistory` once at startup. Negligible on local SQLite; it buys a clear log line saying whether a migration was applied
- **Recovery test unchanged**: the schema is created by `SqliteTestDatabase`, so `MigrateAsync()` in the service was already a no-op there. The test now documents that recovery works on an already migrated database
- **Migration strategy unchanged**: still migrate-at-startup, single instance, SQLite. With a server database and several instances, migrations would become a separate deployment step (out of scope, see #53)

**Problems & solutions:**
- Problem: `SqliteTestDatabase` ran `Migrate()` in its constructor, so there was no way to test the migration service against an empty database
  - Solution: optional `migrate` constructor parameter, default `true`, so existing tests are untouched
- Problem: the branch was behind `main` (missing `.AddSignInManager()` / `AddAuthentication()` from #42), found while reviewing `Program.cs`
  - Solution: committed the work in progress and rebased on `origin/main`

**Found, not fixed (filed separately):**
- Rider warns about unlimited string length on four `ScanJobEntity` properties (`Host`, `PortsJson`, `ResultsJson`, `Error`). No effect on SQLite, but worth fixing for portability; needs its own migration. See #61

**Next:**
- Open PR, `Closes #53`, confirm CI is green, squash merge
- Phase 2: `BruteForceSimulator` against `POST /api/auth/login`; measure response times (unknown user vs wrong password) on the server side

---

## 2026-11-08 — BruteForceSimulator (#43)

**Branch:** `feature/brute-force-simulator`  
**Issues/PRs:** #43/#65

**Work done:**
- Added `BruteForceSimulator` to `Core/BruteForce/`: sends login attempts (`{ username, password }` JSON) to the project's own `POST /api/auth/login`, one password at a time, and returns a `BruteForceResult` (`Attempts`, `Elapsed`, `Outcome`)
- `BruteForceOptions` (target URL, username, password list, `MaxAttempts`, `DelayBetweenAttempts`, configurable `BlockedStatusCodes`, default 423/429) and `BruteForceOutcome` (`Found` / `Blocked` / `Exhausted`)
- Target guard inside the simulator: IP literals skip DNS, hostnames go through an injectable resolver (default `Dns.GetHostAddressesAsync`), and **all** resolved addresses must pass `PrivateNetworkRanges.IsAllowed`; the check runs before the first request is sent
- Response handling: 2xx → `Found`, status in `BlockedStatusCodes` → `Blocked`, 401 → next password, anything else → `HttpRequestException`
- `BruteForceSimulatorTests`: `Found`, `Exhausted`, `Blocked` (423 and 429), `MaxAttempts` cap, request body, public/mixed/private hostnames, non-http scheme, unexpected status, pre-cancelled token, cancellation during the delay, empty password list

**Why / decisions:**
- **`HttpClient` injected, fake `HttpMessageHandler` in tests**: no network in unit tests, and the test can inspect every request body. A small hand-written `StubHttpMessageHandler` (status chosen per attempt number) instead of `Moq.Protected`, which would need `SendAsync` as a string.
- **Sequential loop, no `Parallel.ForEachAsync`**: unlike the scanners, the delay between attempts is the point of the tool, and parallel attempts would defeat it and distort the rate-limiting demo.
- **Result has no found password**: results are logged and serialized, and the password is not needed — on `Found`, `Attempts` is the password's position in the caller's list.
- **Unexpected status throws instead of becoming `Exhausted`**: a `500` or `404` must not make the demo claim "the defense held". Same principle as removing the broad `catch (Exception)` in the scanners.
- **Cancellation throws `OperationCanceledException`**: idiomatic .NET and consistent with the scanners; the cost is that a partial result is lost. `HttpClient.Timeout` also surfaces as a cancellation, so it is told apart by `cancellationToken.IsCancellationRequested` and rethrown as `TimeoutException`.
- **Guardrail inside the simulator, not the caller**: it cannot be bypassed by forgetting to call it. Unlike `ScanController` (which checks only `addresses[0]`), all resolved addresses must be allowed, because `HttpClient` may connect to any of them. A mixed result (`127.0.0.1` + a public address) is rejected, and has its own test.
- **Kept hostname support instead of IP literals/`localhost` only**: more flexible for other setups (e.g. running against an IDS). Cost is one DNS lookup per run, which is negligible next to the HTTP attempts. To make the check testable without real DNS, the resolver is an optional constructor parameter; production code uses the default.
- **Guardrail failure is an exception, not a result**: a target outside the allowed ranges is a configuration error, not an outcome of the attack.

**Problems & solutions:**
- *Problem*: `Exhausted` and `MaxAttempts` tests failed with `Expected: Exhausted, Actual: Found`.
  - *Cause*: the final `return` after the loop used `BruteForceOutcome.Found` instead of `Exhausted` (copy mistake — the two returns are almost identical).
  - *Solution*: fixed the outcome. Both tests exercise the "loop ended without a hit" path, which is why they caught it.
- *Problem*: cancellation during `Task.Delay` was untested because every test used a zero delay.
  - *Solution*: test with a one-hour delay and a token cancelled after 200 ms; it asserts that only one request was sent, and `WaitAsync(5s)` turns a missing token on `Task.Delay` into a failure instead of a one-hour hang.

**Found, not fixed:**
- **DNS rebinding** — the target is validated by one lookup, but `HttpClient` resolves the name again on connect (also true for `ScanController`). Accepted for now because targets are entered by the operator on their own network; becomes real if targets ever come from untrusted input. Filed as #64 (Backlog).
- **Redirects** — `HttpClient` follows redirects by default, which could bypass the target check. The simulator is safe if auto-redirect is off (`302` is an unexpected status and throws), so whoever creates the `HttpClient` must set `AllowAutoRedirect = false`. Will be done in #63, the first real consumer.
- **Timeout branch is untested** — hard to trigger deterministically with a stub, and small.

**Next:**
- Open PR #65 (`Closes #43`), confirm CI is green, squash merge.
- #63 — ConsoleApp `brute-force` command (first consumer of the simulator, owns the `HttpClient` setup with `AllowAutoRedirect = false`).
- Phase 2 continues with the defense pipeline (lockout → rate limiting → captcha).

---

## 2026-11-11 — Defense pipeline skeleton (Chain of Responsibility) (#44)

**Branch:** `feature/defense-pipeline-skeleton`  
**Issues/PRs:** #44/#66

**Work done:**
- Added the defense pipeline to `Core/Defense/`: `DefenseContext` (username + nullable IP), `DefenseResult` (allow / block + reason + `BlockedBy`), `DefenseDelegate`, `IDefenseHandler`, `IDefensePipeline`, `DefensePipelineBuilder`
- `DefensePipelineBuilder.Build()` composes handlers in the order they were added into a single delegate; an empty chain is a pass-through (terminal delegate returns `Allowed`)
- Registered the pipeline as a singleton in `Program.cs` (empty for now; concrete handlers will be added there in execution order)
- `AuthController.Login` runs the request through the pipeline before the credential check; a blocked request gets `429` with a generic message and is logged at `Warning` with `BlockedBy`/`Reason`
- `DefensePipelineTests` (ordering, short-circuit, result propagation, post-`next` observation, context/token passing, immutability after `Build()`) and `LoginDefensePipelineTests` (`WebApplicationFactory`: blocking pipeline gives `429` and never calls `FindByNameAsync`; empty pipeline keeps the old behavior)

**Why / decisions:**
- **Middleware-style handler (`next` delegate) instead of GoF `SetNext`**: the chain is immutable after `Build()` (no mutable `_next` field), short-circuiting is simply not calling `next`, and a handler can act after `next` returns (e.g. to record an outcome). Still Chain of Responsibility, in the same idiom as ASP.NET middleware.
- **`Build()` walks the handlers backwards**: every handler needs a `next` that already exists, so the terminal delegate is created first and each handler wraps the previous one. `handler` and `following` are declared inside the loop so each lambda captures its own pair; capturing the loop-level `next` directly would make every handler call itself.
- **Default is Allow**: the terminal delegate returns `Allowed`, so an empty chain needs no special case and handlers act as guards that block, not as approvers.
- **`ValueTask` and a shared `DefenseResult.Allowed` instance**: in-memory handlers complete synchronously, so the common allow path allocates nothing per request. All closures are allocated once in `Build()`.
- **`DefenseResult` with a private constructor + `Allowed`/`Block(...)` factories**: no inconsistent states (e.g. allowed with a reason); `Block` rejects empty `reason`/`blockedBy`.
- **No `Timestamp` in `DefenseContext`**: handlers that need time (rate limiting, lockout) get `TimeProvider` via constructor, which is the standard way to control time in tests.
- **`DefensePipeline` is `internal`, exposed as `IDefensePipeline`**: controller depends on the interface and can be tested with a fake; tests build pipelines through the builder.
- **Pipeline runs before `FindByNameAsync`**: a blocked request never touches the database or the password hasher, so rejecting is cheap.
- **`429` with a generic message, details only in the log**: returning `Reason` could later reveal that an account exists or is locked, which is exactly what the `DummyHash` in the controller prevents. `429` is also what `BruteForceSimulator` will treat as `Blocked`; `BlockedBy` will pick the status once real handlers exist (lockout → `423`, rate limit → `429`).
- **Hand-written fake handlers instead of Moq in the pipeline tests**: they record into a shared list, so call order is a plain list comparison. The names `lockout`/`rateLimit`/`captcha` in the tests are just labels; the tests verify the chain mechanics, not any real defense.

**Problems & solutions:**
- No blocking problems in this task.

**Open question (for the first concrete handler):**
- The pipeline runs *before* the credential check, but lockout and rate limiting also need the *outcome* of an attempt (failed login). Two options: a separate `IDefenseOutcomeSink` (`RecordFailureAsync`) called by the controller after a failed check, or extending the pipeline to wrap the credential check. To be decided in the lockout issue. `AuthController` still uses `lockoutOnFailure: false` because lockout belongs to this pipeline.
- Handlers will be singletons shared across requests, so their state (attempt counters, lockouts) must be thread-safe (`ConcurrentDictionary`, not plain fields).

**Next:**
- Open PR for `feature/defense-pipeline-skeleton`, `Closes #44`, confirm CI is green, squash merge.
- Next issue: lockout handler (first concrete handler), including the outcome-reporting decision above.

## 2026-11-29 — LockoutHandler: bounded lockout store, outcome sink, 423 on login (#45)

**Branch:** `feature/lockout-handler`  
**Issues/PRs:** #45/#67

**Work done:**
- `LockoutKey` (`sealed record`, `Create` factory): normalized (username, IP) pair — username upper-cased and truncated to 256 chars, IPv4-mapped IPv6 mapped to IPv4, IPv6 reduced to its /64 prefix, `null` IP in a shared `unknown` bucket
- `LockoutOptions` (`MaxFailedAttempts`, `LockoutDuration`, `FailureWindow`, `MaxTrackedKeys`, `SweepInterval`) with `Range` validation, bound from a new `Lockout` section in `appsettings.json` with `ValidateOnStart`
- `ILockoutStore` (async `ValueTask`) + `InMemoryLockoutStore`: Nth failure locks, failures while locked do not extend the lockout, lockout expires exactly at `LockedUntil` and the counter restarts, failures older than `FailureWindow` are forgotten; time comes from `TimeProvider`
- DoS resistance in the store: hard limit on tracked keys with an own `Interlocked` counter, eviction order (expired first, then oldest ~10% of unlocked entries, locked entries never), fail-open for tracking when nothing can be freed (`DroppedFailureCount`), 1 s back-off after an eviction pass that frees nothing, single-flight eviction
- `LockoutSweeper` (`BackgroundService`, `PeriodicTimer`) removes expired entries and logs how many failures were dropped while the store was full
- `IDefenseOutcomeSink` + `LockoutOutcomeSink`; `LockoutHandler` only reads the store (`GetStatusAsync`), the sink writes (`RegisterFailureAsync` / `ResetAsync`)
- `DefenseResult.RetryAfter`; `AuthController` maps a lockout block to `423 Locked` + `Retry-After`, every other block stays `429`
- `JustLocked` flag on `LockoutStatus`, so the sink logs the start of a lockout exactly once
- Tests: `LockoutKeyTests`, abstract `LockoutStoreContractTests` (N-1/N/N+1, expiry boundary, reset, key isolation, failure window, `JustLocked`) + `InMemoryLockoutStoreTests` (capacity, eviction order, fail-open, concurrency), `LockoutSweeperTests`, `LockoutHandlerTests`, `LockoutOutcomeSinkTests`, and six new `WebApplicationFactory` login tests (423 + `Retry-After`, reset after success, isolation, identical responses for real and unknown users)

**Why / decisions:**
- **(username, IP) pair instead of Identity's per-user lockout** (differs from the issue text): an attacker cannot lock someone's account from their own IP, and it also works for non-existent usernames, so lockout does not reveal which accounts exist. Weakness: a distributed attack on one account is not covered here — that is the rate limiting handler's job (per IP).
- **`sealed record` for `LockoutKey`, not `record struct`**: `default(LockoutKey)` bypasses the constructor, so a struct cannot guarantee normalization and validation. The saved allocation is negligible next to a full HTTP request and password hashing. `LockoutStatus` stays a `readonly record struct` — no invariants, `default` is a valid value.
- **IP normalization**: Kestrel reports IPv4 clients as `::ffff:a.b.c.d` on dual-stack sockets, so without mapping one client gets two keys; an IPv6 client controls a whole /64, so without the prefix every address would be a separate key (bypass + memory exhaustion).
- **No exceptions on attacker-controlled input**: `null` username becomes empty, over-long usernames are truncated (before upper-casing, so a huge string is never copied twice).
- **Async store interface from the start**: a persistent store is planned, and `ValueTask` costs nothing for the in-memory one. Handler, sink and controller will not change.
- **In-memory state for now**: the check runs on every login attempt, and SQLite has a single writer, so an attack would turn every failure into a write. Cost: a restart wipes all lockouts. Persistent store is a follow-up issue.
- **`FailureWindow`**: without it, entries below the limit would never expire and memory would grow forever. Side effect: someone failing once every <window minutes for a long time is eventually locked.
- **Fail-open when the store is saturated**: failing closed would let an attacker fill the table and block every new login — the defense would become the DoS.
- **Own counter instead of `ConcurrentDictionary.Count`**: `Count` takes all internal locks.
- **Retry loop (`TryGetValue`/`TryUpdate`/`TryAdd`) instead of `AddOrUpdate`**: slot accounting and the `JustLocked` transition need to know whether this exact writer changed the state.
- **Check before the password, record after**: the Nth failure locks the key, so the `423` appears on request N+1, not N. Requests in flight at the same time can overshoot N by at most the degree of parallelism.
- **Outcomes recorded with `CancellationToken.None`**: with `RequestAborted` an attacker could drop the connection right after sending a guess and the failure would never be counted.
- **Unknown users count as failures too**: otherwise lockout would reveal which usernames exist (covered by a test comparing status and body for locked real vs. unknown users).
- **`423` for lockout, `429` for rate limiting**, `Retry-After` in seconds (rounded up). `Retry-After` is standardized for 429/503, for 423 it is a convenience, not a requirement of the issue.
- **One singleton, two registrations**: `InMemoryLockoutStore` is registered as itself (for the sweeper, cleanup is an in-memory detail) and as `ILockoutStore` (for the handler and sink).
- **`JustLocked` instead of logging every locked status**: parallel requests can all see a locked entry; only the writer that flips it from unlocked to locked sets the flag, so there is one log line per lockout. The log contains the normalized key, not the raw input.
- **`TimeProvider` + `FakeTimeProvider`** instead of sleeping in tests; contract tests written once and run against every `ILockoutStore` implementation (same approach as `IScanJobStore`).

**Problems & solutions:**
- *Problem*: `LockoutOptions` clashed with `Microsoft.AspNetCore.Identity.LockoutOptions` in `Program.cs` (both namespaces imported), so the options registration did not compile.
  - *Solution*: a `using` alias for ours (renaming to `LoginLockoutOptions` is the permanent alternative).
- *Problem*: `ScanAsync_PortTimeout_ReturnFilteredState` failed once in a full test run (`Open` instead of `Filtered`) and passed on the next run without any code change.
  - *Solution*: not related to lockout, filed as a separate flaky-test issue instead of touching it in this PR.
- *Question that cost time*: why the `423` only shows up on the 6th request with `MaxFailedAttempts = 5` — check-before-record, see decisions above.

**Found, not fixed:**
- Behind a reverse proxy every client shares the proxy's IP, which turns the lockout into a per-username lockout (DoS risk) — forwarded headers need to be configured then. Not needed for the current setup.
- A distributed attack on one account from many IPs is not covered by the pair lockout (rate limiting handler, optionally a higher per-username threshold later).
- Not covered by tests: the 1 s eviction back-off, single-flight eviction, concurrent inserts of different keys near the capacity limit.
- Lockout state is lost on restart (in-memory store) — follow-up issue.

**Next:**
- Mark the PR ready for review, `Closes #45`, squash merge.
- Follow-up issue: persistent `ILockoutStore` (EF/SQLite vs Redis, what to persist, retention, hashing the key, cleanup replacing the sweeper); follow-up issue for the flaky TCP scanner test.
- Update the text of #45 ("using Identity's lockout data") and document `423` + `Retry-After` in the README.
- Then `RateLimitHandler`, `CaptchaHandler`, `#63` (ConsoleApp brute-force command) and the integration tests of simulator vs. defense.

---

## 2026-12-23 — ConsoleApp `brute-force` command (#63)

**Branch:** `feature/console-brute-force-command`  
**Issues/PRs:** #63/#71

**Work done:**
- First real content in `ConsoleApp` (it was an empty project): a `brute-force` subcommand built with `System.CommandLine` 2.0, with options `--url`, `--username`, `--passwords`, `--max-attempts`, `--delay-ms`
- `Cli.Build(httpClient, output, error)` creates the `RootCommand`; `Program.cs` only creates the `HttpClient` (`AllowAutoRedirect = false`, 10 s timeout) and invokes it
- `PasswordFileReader`: lazy `File.ReadLines`, skips blank/whitespace-only lines, stops after `MaxAttempts` usable lines
- `BruteForceCommand`: maps CLI args to `BruteForceOptions`, runs `BruteForceSimulator`, prints outcome/attempts/elapsed, returns an exit code (`0` for Found/Blocked/Exhausted, `1` for errors, `130` for Ctrl+C)
- Tests: `PasswordFileReaderTests`, `BruteForceCommandTests` (all three outcomes, guardrail, unexpected status, missing/empty file, invalid `MaxAttempts`, `MaxAttempts` limit, cancellation) and `CliTests` (parsing, missing required option, non-numeric value, non-http(s) URLs, Core defaults used when options are omitted)
- Extracted `StubHttpMessageHandler` (from `BruteForceSimulatorTests`) and `TempFile` into shared test helpers
- Verified manually against a running `WebApp`: all three outcomes with the `demo-weak` seed account, Ctrl+C, and guardrail rejection of a public target
- Added sample password files in `ConsoleApp/samples/` (`found.txt`, `exhausted.txt`, `blocked.txt`) for the demo against the seeded `demo-weak` account

**Why / decisions:**
- **HTTP to `/api/auth/login`, not directly through `IDefensePipeline`**: the only realistic "attack" is the one that goes through the whole stack (routing, controller, pipeline, lockout). A direct pipeline call would skip exactly the parts the demo is meant to show.
- **`System.CommandLine` instead of manual parsing**: parsing, `--help`, required options and type conversion come for free. The dependency lives in `ConsoleApp`, so `Core` stays free of it.
- **Logic separated from the parser**: `BruteForceCommand` takes already parsed args plus `TextWriter`s and a `CancellationToken`, so it is tested with a stub `HttpMessageHandler` and `StringWriter`s, with no real console and no parser. `Cli.Build` is tested separately for argument handling.
- **Exit codes**: `Found`, `Blocked` and `Exhausted` are all regular results of a simulation, not failures, so they return `0`. Errors (guardrail rejection, unexpected status, timeout, unreadable file, bad arguments) return `1`; Ctrl+C returns `130`.
- **Password file read lazily and capped at `MaxAttempts`**: wordlists like rockyou have millions of lines and we never use more than `MaxAttempts`. Passwords are not trimmed (a space is a valid password character); only blank lines are skipped.
- **Synchronous `PasswordFileReader`**: runs once at startup and reads a few KB, so async adds a state machine and nothing else (no UI or request thread waits on it).
- **CLI does not duplicate defaults**: `--max-attempts` and `--delay-ms` are applied only when given (`GetResult(option) is null` check), so `BruteForceOptions` stays the single source of truth for 100 attempts / 100 ms. A test with 150 passwords and no `--max-attempts` asserts exactly 100 requests.
- **`AllowAutoRedirect = false`**: a redirect must not be able to move the request to a target that the private-range check never saw.
- **10 s `HttpClient.Timeout`** instead of the 100 s default, so a hung server does not stall the demo for minutes; the simulator already turns it into a `TimeoutException` with a clear message.
- **URL must match the launch profile**: `UseHttpsRedirection` answers an `http://` request on the `https` profile with a redirect, which the client deliberately does not follow, so the simulator aborts with "Unexpected status 307". Use `http://localhost:5104` with the `http` profile and `https://localhost:7049` with the `https` profile.
- **CLI validates the scheme, not only "absolute"**: the simulator already enforces `http`/`https`, but checking it at the CLI edge gives the error message that names the actual option (`--url`) and fails before a password file is read or a request is built.

**Problems & solutions:**
- *Problem (CA2000 on `Program.cs`)*: `using var client = new HttpClient(...) { Timeout = ... }` warns that an exception in the object initializer would skip disposal.
  - *Solution*: set `Timeout` in a separate statement after construction.
- *Problem (CI red on an unrelated test)*: `TcpPortScannerTests.ScanAsync_PortTimeout_ReturnFilteredState` failed (`Expected: Filtered, Actual: Open`) and several re-runs did not help. It scans `192.0.2.1` and assumes nothing on the network path accepts the connection, which is a property of the network, not of the code.
  - *Solution*: kept out of this PR and fixed separately (#69/#70) by making the test deterministic (zero timeout against loopback, no real network), then merged `main` into this branch.
- *Problem (green locally, red on CI)*: `CliTests.BruteForce_RelativeUrl_ReturnsErrorWithoutSendingRequests` passed on Windows but failed on the Ubuntu runner: the error message came from the simulator ("TargetUrl must be an absolute http(s) URL") instead of the CLI's `--url` message.
  - *Analysis*: the CLI only checked `Uri.TryCreate(..., UriKind.Absolute, ...)`. A path like `/api/auth/login` is not an absolute URI on Windows, but on Linux it parses as `file:///api/auth/login`, so the check passed and the request only got rejected one layer deeper, by the simulator. Exit code was right (`1`), only the message differed.
  - *Solution*: the CLI now also requires the `http`/`https` scheme, same rule as `BruteForceSimulator`. Replaced the single test with a `[Theory]` (`/api/auth/login`, `ftp://...`, `file:///etc/passwd`) so the scheme check is covered on both OSes.

**Found, not fixed:**
- `BruteForceOptions.BlockedStatusCodes` (default 423/429) cannot be changed from the CLI; not needed for the project's own endpoint.

**Next:**
- Merge `feature/console-brute-force-command` (`Closes #63`), squash merge.
- Simulator-vs-defense integration tests (`Blocked` outcome with lockout, `Retry-After`, reset after a successful login).
- `RateLimitHandler`, then `CaptchaHandler`.

---

## 2026-12-30 — Migrate solution to .NET 10 (#72)

**Branch:** `chore/migrate-dotnet-10`  
**Issues/PRs:** #72

**Work done:**
- Changed all five projects to target `net10.0`; aligned the EF Core packages and global `dotnet-ef` tool at `10.0.16`, with the other migrated Microsoft packages on .NET 10 versions.
- Updated CI to use the .NET `10.0.x` SDK and revised README runtime and prerequisite guidance.
- Ran `dotnet ef migrations has-pending-model-changes --project Data --startup-project WebApp`; it reported no model changes, and no migration was created.
- `dotnet build` succeeded with 0 warnings and 0 errors; `dotnet test` passed with 170 passed, 1 pre-existing skipped, and 0 failed, matching the baseline.

**Why / decisions:**
- Selected `10.0.16` because the initial `10.0.12` check reported Identity advisories GHSA-47j5-f64q-w7xc and GHSA-fq9x-gv3c-8fxr; `10.0.16` is the fixed patch and keeps EF Core packages and `dotnet-ef` aligned.
- Pinned `Microsoft.Extensions.TimeProvider.Testing` to its published `10.0.0` release because that package has no `10.0.16` release; this avoided NuGet's fallback warning while keeping it on the requested .NET 10.0 line.
- Kept third-party dependencies, source behavior, test cases, and existing EF migrations unchanged.

**Problems & solutions:**
- The first EF validation emitted vulnerability warnings for Identity dependencies at `10.0.12`; updated the .NET 10 Microsoft packages and tool to `10.0.16`, after which the EF check completed without those warnings.
- A `10.0.16` request for `Microsoft.Extensions.TimeProvider.Testing` resolved forward with `NU1603`; pinning its available `10.0.0` release removed the warning.

**Next:**
- Integration tests for the brute-force simulator against the defense pipeline, then `RateLimitHandler`.

---
<!-- Add new entries above this line, newest on top -->