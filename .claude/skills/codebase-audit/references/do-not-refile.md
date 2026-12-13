# Do not re-file — verified false-positives & intentional design

Every entry here was investigated by a past audit (or a focused fix) and **deliberately rejected**
as a finding: it's either a false positive or an intentional design decision with a documented
reason. A new audit run must treat these as out-of-bounds and must not re-file them — unless the
surrounding code has materially changed, in which case re-verify before resurfacing.

Keep this file current: when a run investigates a new candidate and concludes it's intentional,
add it here with the reason. This ledger is what keeps repeat audits quiet and fast.

## Concurrency / async

- **`CobaltSession.cs` `.Result` access is not a sync-over-async deadlock.** Both call sites guard
  on `task.Status == TaskStatus.RanToCompletion` before touching `.Result` — correct sync-unwrap of
  an already-completed task.
- **`HashingBlobWriteStream` sync `SetMetadata` in `Dispose` is intentional.** `Stream.Dispose`
  can't be async (documented inline); the `DisposeAsync` path uses `SetMetadataAsync`. This is the
  one necessary sync-over-async boundary.

## Spec / wire format

- **`UtfString` keeps `#pragma warning disable SYSLIB0001` (UTF-7).** UTF-7 is mandated by the WOPI
  spec for `X-WOPI-SuggestedTarget` / `X-WOPI-RelativeTarget`; the framework deprecation can't be
  honored. The suppression carries a spec-linked rationale.

## Abstractions / API surface

- **`using Microsoft.AspNetCore.Mvc;` in `*Endpoints.cs` is required.** `[FromHeader]` /
  `[FromRoute]` / `[FromBody]` / `[FromServices]` live there and bind the `[AsParameters]`
  record-struct properties. Removing it breaks the build.
- **`ICheckFolderInfoBuilder.Build` staying synchronous is intentional.** Documented on the
  interface; making it async would regress an Infer# null-deref false positive.
- **`WopiSecurityOptions.SigningKey` stays `byte[]?` (CA1819 suppressed).** The `IConfiguration`
  `BinaryConverter` only targets `byte[]`, and `SymmetricSecurityKey(byte[])` consumes it directly.
  The suppression has a documented rationale next to the field.
- **The committed `CS1591` `<NoWarn>` is intentional (dimension 13 lead, but justified).** The
  root `Directory.Build.targets` silences missing-XML-doc warnings on non-packable projects
  (samples/infra/tests don't ship docs), documented inline. Don't file it as a suppressed-rule
  finding unless a *packaged* library starts carrying a broad `<NoWarn>`.
- **Typed id/token value types (`WopiResourceId`, `WopiLockToken`) were considered and decided
  against.** Bare `string` resource ids and lock tokens are the intended state. The two design
  issues (#514, #515) were closed as *not planned*: the payoff is purely preventive (no known
  fileId/lockId mix-up bug), the move generalizes to every string in the codebase, and the proposed
  `implicit operator string` wouldn't even stop the mix-up it targeted. Don't re-file "primitive
  obsession: string ids" as a fresh smell. Only revisit if a concrete mix-up bug actually surfaces.

## DI / provider model

- **`MemoryLockProvider` deliberately has no options class.** It has no configurable settings — the
  lock expiry is the spec-fixed 30 minutes. Don't add an empty marker options class for symmetry.
- **`DefaultCheckFileInfoBuilder` (and the other CheckInfo builders) are registered `Scoped` on
  purpose.** They capture the writable storage provider, which may be scoped; promoting to singleton
  would risk a captive dependency. The registration site documents this.

## Validation framework

- **`Microsoft.Extensions.Validation` (`AddValidation()`) was evaluated and rejected for the WOPI
  surface.** Three structural mismatches (501-vs-400 status branching, override-conditional header
  requirements, spec-mandated empty-body + failure headers). Header mutual-exclusivity is handled
  the lightweight way via `EndpointHelpers.EnsureExactlyOneOf`.

## Samples / frontends

- **Server-rendered views in the `WopiHost.Web` frontends are appropriate.** It's a view-heavy
  sample; Minimal APIs aren't designed to serve views, so "migrate to minimal-API-served views" is
  not an improvement.
- **`Wopi:Security:DisableProofValidation` is a dev-only flag, by design.** It swaps in a no-op
  proof validator for clients (Collabora) that don't sign callbacks, and throws on startup outside
  Development. Not a security hole.
- **`AppHost:UseCollabora` defaulting `true` (code default in `infra/WopiHost.AppHost/Program.cs`)
  is intentional.** Collabora is the owner-chosen out-of-box VS "Play" / `dotnet run` experience —
  it joins Redis locks as a Docker-backed AppHost default. A *code* default is deliberately used (not
  a committed `appsettings.Development.json` flag, nor a `launchSettings.json` env var) precisely
  because it's the lowest-precedence config source: `appsettings.*` / env var / cmdline all override
  it off, so a Docker-less contributor can opt out locally. Don't re-file as "forces a Docker
  dependency on every contributor" — that was the old *committed-flag* finding (#517), resolved.

## Intentionally-kept duplication

- **`AzuriteFixture` / `PlaywrightFixture` duplication across test projects is accepted.** Sharing
  would force heavier test dependencies (`Aspire.Hosting.Testing`) onto lighter projects; the
  duplication is small and the consumers pin versions in lockstep. (Revisit only if it starts
  drifting.)
- **Sample `Program.cs` initialization overlap is accepted.** The only genuinely shared middleware
  (`MapDefaultEndpoints`) already lives in `ServiceDefaults`; folding logging setup into
  `AddServiceDefaults` would change logging for every consumer, including the Serilog backend and
  test hosts.

## Spec / provider behavior (added 2026-06-05)

- **`RenameContainer` returns 400 on an invalid name without `RenameFile`'s sanitise-retry — and
  that's spec-correct.** The RenameContainer spec omits the "host should try to generate a different
  name" language that RenameFile carries, so the divergence is intentional, not drift.
- **Redis lock options chain only `.ValidateOnStart()` (no `.Validate` for `ConnectionString`).**
  The connection string is optional on the DI-supplied `IConnectionMultiplexer` / Aspire path; a
  `.Validate` requiring it would break that path.
- **`CollectionExtensions.Merge` (`WopiHost.Url`) being unused in production is not a removal
  candidate.** It's `public` API in a NuGet-packaged library (package-validation baseline) — deletion
  is a breaking change.
- **`WopiHost.ServiceDefaults` OTel meters/sources for `WopiHost.Web` / `Discovery` / `FileSystem`
  that nothing emits to are harmless aspirational placeholders.** Registering a non-existent
  meter/source is a no-op; removing them is consistency-for-its-own-sake.
- **`ProcessLock` assigning `X-WOPI-ItemVersion = file.Version` unconditionally is fine.** Assigning
  a null string to `Headers[...]` yields `StringValues.Empty`, which suppresses the header — no need
  to null-guard it the way `GetFile` does.

## Verified this run (added 2026-06-15)

- **CA2007 / CA1707 / CA1056 disabled in the root `.editorconfig` are deliberately re-enabled at
  `warning` for `src/` via `src/.editorconfig`.** The root disables them so sample/test/infra stay
  quiet; `src/.editorconfig` turns them back on so packaged libraries ARE held to
  `ConfigureAwait(false)`, underscore-free public names, and `Uri`-typed URL properties. Don't
  re-file "CA2007 disabled globally → library code missing ConfigureAwait" — the split is intentional
  and the analyzer enforces it in `src/` (warnings-as-errors makes a genuine miss a build break).
- **`CobaltSession.cs` `catch (Exception)` in the faulted-session-cache path is correct.** It evicts
  the faulted `Lazy<Task<>>` entry (race-safe KeyValuePair overload), logs, and `throw;` — a fail-safe
  rethrow that prevents a permanently-cached faulted task, not a swallow. The mechanical scan flags
  it; interpret, don't file.
- **Azure provider scans lazily (`EnsureInitializedAsync`) where the FS provider scans in its
  constructor.** Acceptable design difference — the Azure scan is async network I/O that can't run in
  a ctor. Not sibling drift.

## Test-suite audit — cleared not-findings (added 2026-08-31, #677)

Dimension-15 candidates a full test-quality sweep investigated and cleared. Don't re-flag:

- **`Task.Delay(100)` in `AsyncExpiringLazyTests.Value_ConcurrentFirstTimeCallers_InvokeProviderExactlyOnce`
  is not a Sleepy Test.** A correct implementation holds the semaphore across check+fetch, so
  `calls == 1` holds regardless of timing; the delay only widens the detection window for a broken
  impl and cannot flake a correct one. No awaitable condition exists for "16 callers parked".
- **The 22 `Handle*_DoesNotThrow` facts in `CobaltHostLockingStoreTests` are not coverage-touching.**
  Each asserts `NotNull`, and the handlers' documented protocol contract is "return a default
  OutputType, don't throw".
- **Assertion-free-looking `Dispose_IsIdempotent` / `Flush_DoesNotThrow` tests are legitimate.**
  "No throw on second call" is the entire contract, and the guarded regression (e.g.
  `GetCurrentHash()` on a disposed `IncrementalHash`) genuinely throws without the production guard.
- **`DateTime.UtcNow` in `ProofValidationIntegrationTests` and the 1–2h stale-lock seeds are fine.**
  Proof timestamps are wall-clock by protocol contract, and the margins (±20-min window vs seconds
  of latency; 1–2h vs 30-min expiry) cannot flip a verdict. Contrast the *unit* proof-validator
  tests, where a wall-clock default against a fixed validator clock DID mask branches — margin
  analysis decides, not the pattern.
- **`Assert.ThrowsAny<SecurityTokenException>` / `ThrowsAny<IOException>` are not broad-exception
  smells.** The concrete subtype legitimately varies with the JWT stack / which path segment is
  missing. Only `ThrowsAny<Exception>` on a deterministic guard is the finding.
- **Dependence on the checked-in `sample/wopi-docs` tree is not Mystery Guest in practice.**
  Versioned in-repo, robustly resolved via `TestPaths`, copied to temp dirs by mutating suites,
  byte-restored by the E2E fixture.
- **`try { Directory.Delete(...) } catch { }` in fixture `Dispose` teardown** is best-effort temp
  cleanup and cannot hide a test failure.
- **`MapGroupEmptyTemplateTests` asserting ASP.NET Core framework behavior** is a deliberate canary
  for the quirk `EcosystemEndpoints`/`BootstrapEndpoints` depend on.
- **Core.Tests staying wholesale on Moq while `test/Directory.Build.props` ships FakeItEasy.**
  Consistent within the project and `Verify` is a real assertion; a ~300-test mechanical rewrite is
  churn, not a win. (Single-stub Moq imports in otherwise-FakeItEasy projects WERE fixed — that's
  the flaggable shape.)
- **`new Random(DateTime.Now.Millisecond)` in `WopiUrlGeneratorTests`** cannot flip a verdict (the
  int↔string round-trip holds for every value); literals would be marginally cleaner, not a finding.
- **Unit-style test classes living inside `WopiHost.IntegrationTests`** (`WopiAccessTokenMinterTests`,
  `OidcRolePermissionMapperTests`) are deliberate placement next to the flows they support; each
  declares "pure-unit, no Docker" in its doc header.

## CodeQL code-scanning — dismissed alerts (added 2026-12-13)

Alerts from the `security-and-quality` CodeQL suite that were investigated and dismissed in the
Security tab. Don't re-file them from an audit, and don't restructure the code to silence them.

- **`cs/useless-assignment-to-local` on `requestedName` and `newName` in
  `ContainerMutatingEndpoints.cs` is a false positive.** Both values are read: `requestedName`
  feeds `ResolveNewChildContainer(...)` and `newName` feeds `CreateWopiChildContainer(...)` on the
  next line. The alerts appeared with the C# 15 adoption that introduced
  `private union NewChildContainerOutcome(...)` and the target-typed `return new(...)` into it, so
  the likely cause is CodeQL's C# extractor not yet modelling union types. If CodeQL gains C# 15
  support and the alerts stop, nothing needs doing; if they recur on unrelated code, re-verify.
- **`cs/catch-of-all-exceptions` in `test/WopiHost.E2ETests/Fixtures/DockerCheck.cs` is
  intentional.** The Docker preflight maps every failure (missing CLI, ACL error, hung daemon) to
  "Docker not usable" so the suite skips instead of crashing; narrowing it would make the probe
  itself a source of test failures. The same rule on the fixture `Dispose` temp-folder cleanup
  (`MutatingEndpointsFixture`, `PutRelativeFileOverwrite501Tests`) is covered by the best-effort
  teardown entry above.

`cs/local-not-disposed` on inline `HttpRequestMessage` in tests is a **real** finding, not a
ledger item: tests create requests with `using var`, and only helpers that return the request
(`LockOp`, `BuildSignedRequest`) leave disposal to the caller.
