# WopiHost.CellBridge

> [!WARNING]
> **Experimental.** This package wires the open-source [cellbridge](https://github.com/PatrickMatthiesen/cellbridge) MS-FSSHTTP engine into WopiHost as an alternative to the proprietary [`WopiHost.Cobalt`](../WopiHost.Cobalt/README.md). It compiles and its unit tests drive real MS-FSSHTTPB requests through the WOPI seam, but it has **not** been exercised against Office Online Server — see [What is still unknown](#what-is-still-unknown). `WopiHost.Cobalt` remains the production path.

[cellbridge](https://github.com/PatrickMatthiesen/cellbridge) (MIT, .NET 11, by [Patrick Matthiesen](https://github.com/PatrickMatthiesen)) implements [MS-FSSHTTP](https://learn.microsoft.com/openspecs/sharepoint_protocols/ms-fsshttp/) (the SOAP/MTOM cell-storage envelope), [MS-FSSHTTPB](https://learn.microsoft.com/openspecs/sharepoint_protocols/ms-fsshttpb/) (the binary storage index / data-element / knowledge graph) and the chunking that shreds Office packages into reusable parts — the whole stack that `Microsoft.CobaltCore.dll` provides to `WopiHost.Cobalt`. It was written so desktop Word/Excel/PowerPoint can open, edit and save documents against a plain ASP.NET Core server the way they do against SharePoint; this package reuses its protocol engine behind WopiHost's existing `ICobaltProcessor` seam.

## How it fits

```
Office Online Server ──X-WOPI-Override: COBALT──▶ WopiHost.Core (POST /wopi/files/{id})
                                                       │  ICobaltProcessor.ProcessCobalt(file, principal, body)
                                                       ├── WopiHost.Cobalt     → Microsoft.CobaltCore (proprietary)
                                                       └── WopiHost.CellBridge → CellBridge + CellBridge.FssHttpB + CellBridge.Storage.InMemory (MIT)
```

* `ICobaltProcessor` (in `WopiHost.Abstractions`) is the only contract the WOPI endpoint depends on, so the two backends are drop-in alternatives and exactly one is registered per host.
* `CellBridgeProcessor` imports each WOPI file into cellbridge's document store on first use under a resource GUID derived from the WOPI file id (`CellBridgeDocumentService.ImportAsync(Guid, …)`), so there is no id map to keep and a durable state store would find the same document after a restart.
* A SOAP body goes to cellbridge's transport-agnostic `CellBridgeRequestProcessor` — every subrequest type cellbridge implements (Cell, locks, Coauth, EditorsTable, GetDocMetaInfo, Properties, …) is answered by cellbridge itself. Each file request is pinned to the WOPI route's document by resource id; the client's `Url` is only echoed back. A raw MS-FSSHTTPB body goes to `CellBridgeDocumentService.ExecuteAsync`. `GetVersions` answers `RequestNotSupported`: cellbridge serves version history only for a configured document library (`CellBridgeOptions.DocumentLibraryId`), and the history URLs it would hand out point at cellbridge's own endpoints, which a WOPI host does not map.
* Every save cellbridge accepts comes back as an `AcceptedSave` receipt; the newest one is copied out through `IWopiWritableFile.OpenWriteAsync()` so `GetFile` and non-Cobalt clients see it (older revisions finishing late never overwrite newer ones). This mirrors what `CobaltProcessor` does with `CobaltFile` + `GenericFda`.
* State lives in cellbridge's **in-memory** stores (`InMemoryDocumentRepository` / `InMemoryContentStore`), the same single-process posture as `WopiHost.Cobalt`'s `LocalHostBlobStore`. cellbridge also ships durable stores (`CellBridge.Storage.PostgreSql`, `.SqlServer`, `.FileSystem`); swapping one in is a constructor change.
* Authorization stays with WOPI. Documents are bound to `WopiCellBridgeAuthorizationPolicy` (an `ICellBridgeAuthorizationPolicy` that defers to the access token rather than stored grants), and each request's `CellBridgeActor.AccessLimit` scopes it to the one file the WOPI route resolved. The `COBALT` endpoint already requires the token's update permission, so that ceiling is read/write.

## Enable it

The adapter consumes cellbridge's prerelease NuGet packages — `CellBridge` (the protocol core: SOAP, document execution, storage contracts) and `CellBridge.Storage.InMemory`; versions in `Directory.Packages.props`, bump both together — and builds with the rest of the solution, with no checkout and no private feed. cellbridge's HTTP endpoints, sign-in and DI registration (`CellBridge.AspNetCore`) are not referenced: WopiHost owns the route and the access token. The tests additionally drive the adapter with cellbridge's own client (`CellBridge.Client`).

```sh
dotnet build WOPI.slnx
dotnet test --project test/WopiHost.CellBridge.Tests/WopiHost.CellBridge.Tests.csproj
```

Then in the sample host:

```jsonc
{
  "Sample": { "CoauthoringProvider": "CellBridge" },   // None | CobaltCore | CellBridge
  "Wopi": {
    "CellBridge": {
      "SerializationProfile": "SharePoint13_11",       // raw MS-FSSHTTPB responses; or "Current" (v12 framing)
      "WebOrigin": ""                                  // SOAP WebUrl origin; empty = the request's own origin
    }
  }
}
```

or in your own host:

```csharp
builder.Services.AddCellBridgeProcessor(builder.Configuration);
```

When `ICobaltProcessor` is registered, `WopiHost.Core` advertises `SupportsCobalt` / `SupportsCoauth` in `CheckFileInfo` and routes `X-WOPI-Override: COBALT` bodies to it.

## Try cellbridge itself

cellbridge's own demo (desktop Office editing against its document library) runs from the WopiHost AppHost with `AppHost:UseCellBridge=true`: a PostgreSQL container, schema init, a seeded `integration-writer` account (`AppHost:CellBridgeTestPassword`) and the library at `https://localhost:7292/library`. Windows desktop Office must trust the ASP.NET Core dev certificate; see [cellbridge's demo guide](https://github.com/PatrickMatthiesen/cellbridge/blob/main/docs/demo-library.md). This lane demonstrates cellbridge, not WopiHost + cellbridge: nothing Docker-distributable speaks Cobalt over WOPI.

The demo's host and tools (`CellBridge.WebDemo`, `CellBridge.Storage.Setup`, `CellBridge.Admin`) are not packaged, so the lane starts them from a source checkout:

```sh
# next to the WopiHost checkout, so the two trees are siblings
git clone https://github.com/PatrickMatthiesen/cellbridge ../cellbridge
git -C ../cellbridge checkout 481ddcf76ee9450e4817c10241638b4c8cb342ad   # CELLBRIDGE_PINNED_REF
dotnet run --project infra/WopiHost.AppHost -- --AppHost:UseCellBridge=true
```

The AppHost launches the three projects by path, and Aspire builds each one in place on first start, under cellbridge's own `nuget.config` and SDK settings; they are not part of `WOPI.slnx`, and the AppHost compiles the same with or without the checkout. `AppHost:CellBridgeRepoRoot` points at a checkout elsewhere (absolute, or relative to `infra/WopiHost.AppHost`); the AppHost fails at startup with the expected path when the lane is on and no checkout is found. The checkout must stay **outside** the WopiHost tree, otherwise it inherits WopiHost's central package management and fails to restore.

The lane's project paths, settings and `seed-test-user` command follow cellbridge at `CELLBRIDGE_PINNED_REF` — the commit the NuGet packages are built from — so check that commit out rather than `main`, and move the pin together with the package versions. `.github/workflows/cellbridge-integration.yml` builds the three projects weekly at the pin.

## What is still unknown

1. **The WOPI `COBALT` body framing.** `ICobaltProcessor` receives bytes without a Content-Type. cellbridge parses SOAP (what desktop Office posts to `cellstorage.svc`) and raw MS-FSSHTTPB cell requests; `Microsoft.CobaltCore` reads its own `RequestBatch` wire format, which carries lock/co-auth/editors subrequests *and* cell requests in one binary batch. `WopiCobaltFraming` sniffs for the two framings cellbridge understands and the processor throws `NotSupportedException` (logging the first bytes) for anything else. **The first milestone is capturing a real OOS `COBALT` request** — set the sample's logging to `Debug` and hit the endpoint from an OOS/OWA 2013 session — and teaching cellbridge (or this adapter) that framing. This was also the first step the [#321](https://github.com/petrsvihlik/WopiHost/issues/321) analysis called for.
   **Evidence so far points to SOAP.** Microsoft's MS-WOPI conformance suite ([OfficeDev/Interop-TestSuites](https://github.com/OfficeDev/Interop-TestSuites), `FileSyncandWOPI`), which tests a WOPI host by playing the client, posts `ExecuteCellStorageRequest` to the file URL as a plain-text SOAP cell storage envelope (`text/xml; charset=utf-8`, not MTOM) with `X-WOPI-Override: COBALT` and the proof and authorization headers; see [`MessageInspector.cs`](https://github.com/OfficeDev/Interop-TestSuites/blob/master/FileSyncandWOPI/Source/Common/SharedChannel/MessageInspector.cs) and [`WOPIMessageEncoder.cs`](https://github.com/OfficeDev/Interop-TestSuites/blob/master/FileSyncandWOPI/Source/Common/MessageEncoder/WOPIMessageEncoder.cs). That is the framing the SOAP path hands to `CellBridgeRequestProcessor`. It shows what Microsoft expects a host to accept, not the bytes a real OOS sends, so the capture is still the confirming step.
2. **MTOM over WOPI.** If OOS posts `multipart/related`, the boundary lives in the Content-Type header the current `ICobaltProcessor` signature drops; the contract would need to carry it.
3. **Eviction.** Imported documents stay in memory for the process lifetime; `CobaltProcessor` evicts idle sessions after 60 minutes. `CellBridgeDocumentService.DeleteDocumentAsync` deletes a document under lifecycle-generation and state-version checks, which fits WOPI `DELETE`; dropping an idle document from memory without deleting it is a different operation and still needs a policy here.
4. **Out-of-band changes.** A file changed through WOPI `PutFile` (or outside WopiHost) after its import is not re-imported; cellbridge keeps serving the imported revision. `CobaltProcessor` has the same blind spot. cellbridge's `SaveWholeFileAsync` is the entry point a `PutFile` would save through instead (see [Locks](#how-the-two-sets-of-abstractions-line-up)); nothing calls it yet.
5. **Live co-authoring.** cellbridge reports desktop Word/Excel/PowerPoint editing, saving and reopening as tested, two-desktop tests as bounded (saved changes propagate; startup reliability and character-by-character delivery are not established) and Office Online Server as unqualified. Here, two `CellBridge.Client` sessions on one file are covered by a test: the stale save is refused, nothing reaches the WOPI file, and the save succeeds after a sync. cellbridge's real-time channel is not exposed — the WOPI host maps none of its endpoints.

## How the two sets of abstractions line up

Side by side, with what the first integration showed about each seam:

| Concern | WopiHost | cellbridge | Fit |
|---|---|---|---|
| Published document bytes | `IWopiWritableFile.OpenReadAsync` / `OpenWriteAsync` — one mutable stream per file, committed on dispose | `IContentStore` — immutable, content-addressed blobs (`WriteAsync(stream) → ContentHandle{Sha256}`), used for the materialized package **and** every graph element payload | Half. The materialized package maps cleanly (this adapter writes it out per accepted save). Graph payloads are protocol state WopiHost has no slot for and should not grow one — `WopiHost.Cobalt` keeps CobaltCore's `HostBlobStore` private for the same reason. |
| Protocol state (storage index, knowledge, editors, leases, receipts) | none — `WopiHost.Cobalt` keeps `CobaltFile` sessions and the editors table in process memory | `IDocumentRepository` — prepared publications (`PublishAsync`) and control commands (`ExecuteControlAsync`) applied atomically per document, with revisions, save receipts and ordered delivery | No counterpart, and cellbridge's model is the stronger one: a durable, multi-instance co-authoring state store is something WopiHost gains by adopting it rather than wrapping it. |
| Locks | `IWopiLockProvider` — one lock id per file, 30-minute expiry, CAS (`TryUnlockAndRelockAsync`, `RefreshLockAsync(expected)`) | `CoordinationState` — a schema lock shared by co-authors, an exclusive lease, coauthor transitions — plus `SharedDocumentLocks`, a host lock (`ApplyAsync`: acquire / refresh / release / replace by token) under the same authority | Overlapping but disjoint in this adapter: WOPI `PutFile` honours `IWopiLockProvider` while FSSHTTP saves honour the lease — true with CobaltCore as well (`CobaltHostLockingStore` answers every lock request with an empty success). cellbridge supplies the bridge: `SharedDocumentLocks` runs a host's lock token through the authority that holds the FSSHTTP locks, and `SaveWholeFileAsync(…, hostLockToken)` saves a whole file under it. Adopting it takes an `IWopiLockProvider` that defers to cellbridge and a `PutFile` path that saves through it, so both save paths share one lock domain. The most valuable unification target, and not done yet. |
| Document identity | opaque string ids (`IWopiResource.Identifier`, SHA-256 of a canonical path) | `ResourceId` GUID plus URL `PathKey`; the `ImportAsync` / `CreateAsync` overloads accept a host-supplied GUID | Clean. The adapter derives the GUID from `IWopiResource.Identifier` (first 16 bytes of its SHA-256) and passes it in; no map. |
| Caller identity | `ClaimsPrincipal` from the WOPI access token (`NameIdentifier`, `Name`) | `CellBridgeActor.FromPrincipal` over `cellbridge:subject` / `cellbridge:display-name` claims | Clean. `ActorFor` maps `NameIdentifier` to `wopi:<id>`. |
| Permissions | capability-style: `wopi:fperms` baked into the token at mint time, read through `IWopiPermissionProvider.GetFilePermissionsAsync(principal, file)` (async) | ACL-style: `DocumentSecurity` grants stored on the document, evaluated by `ICellBridgeAccessEvaluator.Evaluate(actor, state)` (sync, inside transactions) | Different philosophies, one seam. The token is WOPI's source of truth: `WopiCellBridgeAuthorizationPolicy` (an `ICellBridgeAuthorizationPolicy`) binds every document to the host instead of stored grants, and `CellBridgeActor.AccessLimit` carries the per-request decision, scoped to one resource. The `COBALT` endpoint only runs for tokens with update permission, so the ceiling is read/write today; a read-only Cobalt session would only need a narrower limit. |
| Sign-in | WOPI access token + proof keys; Office Online Server never sees a login page | MS-OFBA forms sign-in and native Entra sign-in for desktop Office (`CellBridge.AspNetCore`) | Not applicable over WOPI; stays out. |

What a real unification needed from cellbridge, in priority order, and how the adapter uses what cellbridge now provides:

1. A transport-agnostic request processor (SOAP or binary request model in, response model out, no `HttpContext`), so `EditorsTable`, `GetDocMetaInfo`, `GetVersions` and the Coauth transitions are reachable from a host that owns its routes and sign-in. **Adopted:** the SOAP path delegates to `CellBridgeRequestProcessor.ExecuteAsync(CellStorageRequest, …)`; the adapter no longer dispatches subrequests itself.
2. Host-supplied document identity, or a documented deterministic derivation. **Adopted:** `ImportAsync(Guid resourceId, …)` with a GUID derived from the WOPI file id.
3. A per-request access decision, so the host's decision drives `QueryAccess` and write checks instead of stored grants. **Adopted:** `ICellBridgeAuthorizationPolicy` + `CellBridgeActor.AccessLimit`. `IDocumentAuthorizationProvider` (an async, per-request decision) is the closer match for `IWopiPermissionProvider` and is not used yet.
4. A publication hook (revision published → bytes) instead of comparing `ContentVersion` after each call. **Partly adopted:** the adapter writes back from the `AcceptedSave` receipts both execution paths return. `ExternalRevisionPublisher` is not used: its `IExternalRevisionDestination.CompareExchangeAsync` asks for an atomic compare-exchange on a revision token plus a durable, deduplicating receipt, which `IWopiWritableFile.OpenWriteAsync` cannot honestly provide — the concrete gap in WopiHost's storage contract this exercise surfaces.
5. Delete/evict on the state store, so idle documents can leave memory the way `CobaltProcessor` evicts sessions. **Available, not adopted:** `CellBridgeDocumentService.DeleteDocumentAsync` covers delete; idle eviction remains the adapter's (not done yet).
6. One lock domain for WOPI and FSSHTTP saves. **Available, not adopted:** `SharedDocumentLocks` and `SaveWholeFileAsync` (see the Locks row above).

What the exercise said about WopiHost's own contracts: `ICobaltProcessor` is the right seam (no `WopiHost.Core` change was needed) but drops the request Content-Type, which an MTOM body would need; `IWopiWritableFile.OpenWriteAsync` has no version precondition, so a host cannot ask for "write only if still at version N" the way cellbridge's publish does; and `IWopiPermissionProvider` is async and principal-based where cellbridge needs a synchronous answer inside a transaction, so an adapter has to resolve permissions up front and hand the result in.

## Versioning

`WopiHost.CellBridge` is published to NuGet.org as a prerelease on its own version line, starting at `0.1.0-beta.1`, rather than on the version of the other WopiHost packages. It stays a prerelease while it is experimental and while it depends on cellbridge's prerelease packages. Each WopiHost release publishes the version set by `<Version>` in `WopiHost.CellBridge.csproj` (NuGet skips it when that version is already published), so shipping a change to the adapter means bumping that value. It depends on the `WopiHost.Abstractions` of the release it ships with.

```sh
dotnet add package WopiHost.CellBridge --prerelease
```

## Distribution

cellbridge publishes its libraries to NuGet.org as `0.1.0-beta.*` prereleases, all on one version: the core (`CellBridge`, `CellBridge.FssHttpB`), the hosting layer (`CellBridge.AspNetCore`), storage providers (`CellBridge.Storage.InMemory`, `.FileSystem`, `.PostgreSql`, `.SqlServer`), a client (`CellBridge.Client`) and optional add-ons (lists, browser editors, MCP tools, a CLI). That is the channel WopiHost's own packages use, so `Directory.Packages.props` and Dependabot track them. `CellBridge.FssHttp`, `CellBridge.Storage`, `CellBridge.Storage.Abstractions` and `CellBridge.Storage.Conformance` stopped at `0.1.0-beta.4`; their types moved into `CellBridge`. A container image would suit cellbridge's *standalone* server, but WopiHost needs the engine in-process behind `ICobaltProcessor`, so NuGet is the channel that matters here. Only cellbridge's demo host and tools stay source-only; the AppHost lane pins a commit for those.

## License

[MIT](../../LICENSE.txt). cellbridge is MIT-licensed by Patrick Matthiesen; its vendored Microsoft protocol test code retains its own notice.
