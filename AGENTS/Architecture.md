# Architecture Guidance

Read this before adding projects, dependencies, storage, or new integration boundaries.

## Implemented solution layers

- `LyrionVoiceMcp.Api`: ASP.NET composition root, HTTP endpoints, MCP transport, and built Vue hosting.
- `LyrionVoiceMcp.Contracts`: public HTTP and MCP input/output DTOs.
- `LyrionVoiceMcp.Abstractions`: domain-facing interfaces and transport-neutral models.
- `LyrionVoiceMcp.Services`: application orchestration and policy.
- `LyrionVoiceMcp.Lms`: LMS JSON-RPC infrastructure behind abstractions.
- `LyrionVoiceMcp.Ef.Abstractions`: EF-facing scope, entity, and repository contracts, kept separate from transport-neutral application abstractions.
- `LyrionVoiceMcp.Ef`: the EF Core application database, context/scoping infrastructure, repository base, entity configurations, and generated migrations.
- `LyrionVoiceMcp.Search`: the production catalogue-backed resolver, internal provider-owned search-text equivalences, production-neutral resolver and diagnostic contracts, bounded index construction, scoring, diagnostics and safe artifact publication. It depends only on storage-neutral abstractions.
- `LyrionVoiceMcp.Evaluation`: the executable private-corpus validator, LMS baseline, and resolver-neutral benchmark runner. It consumes production-neutral Search contracts and is never a deployed runtime dependency.
- `LyrionVoiceMcp.Web`: Vue administration and review UI.
- `LyrionVoiceMcp.Dev`: local API/Vite process supervisor only.

## Dependency rules

- Contracts and general Abstractions have no project references. `LyrionVoiceMcp.Ef.Abstractions` references EF Core because its scope and repository contracts are explicitly persistence-facing.
- Services and Lms may depend on Abstractions. Services may additionally depend on `LyrionVoiceMcp.Ef.Abstractions` for repository contracts and persistence entities, but not on the EF implementation.
- `LyrionVoiceMcp.Ef` depends only on `LyrionVoiceMcp.Ef.Abstractions`. Application services may depend on `LyrionVoiceMcp.Ef.Abstractions` as entities are migrated, but must not reference the EF implementation or a concrete DbContext.
- Search depends only on Abstractions. Evaluation depends on Abstractions, Lms, and Search. Api composes Contracts, Abstractions, Services, Lms, EF, and Search; it must not reference the executable Evaluation project.
- Api alone owns ASP.NET, MCP SDK transport wiring, and the deployed production-search diagnostic service. Evaluation remains transport-neutral; do not add HTTP or MCP dependencies to it or move deployed runtime services into it.
- Implementation projects own cohesive service-registration extensions for their runtime adapters. Api binds environment configuration and calls those extensions from the composition root; keep ASP.NET- and transport-specific registrations in Api.
- Endpoint and MCP handlers stay thin and delegate behaviour to Services.
- Services must not depend on ASP.NET, MCP SDK types, Vue, or a concrete future search engine.
- MCP tools must not call raw LMS JSON-RPC directly.
- Application services own EF scopes, repository coordination, and the unit-of-work save. EF repositories own only entity queries and persistence operations.

## Runtime shape

- One ASP.NET process serves `/api`, including the search-evaluation diagnostics, `/mcp`, and the compiled Vue SPA.
- Public MCP calls flow through the official SDK, the central tool-call history filter, a thin Api handler, Services policy, and an LMS, search, or persistence adapter before returning a structured result. Expected validation and business rejection remain tool errors; unexpected failures are linked to the durable error log.
- A deployment targets one configured LMS server. Do not build cross-server routing into the initial runtime.
- Health is process liveness and must not depend on LMS availability.
- LMS connectivity is reported separately by `/api/lms`; an unavailable LMS must not make `/api/health` fail.
- Operational search observations use the EF application database through `ISearchObservationStore`. Services owns the unit of work and maps transport-neutral observation models to EF entities; repository queries remain behind `ISearchObservationRepository`. Do not expose EF types through the application or HTTP contracts.
- The canonical catalogue uses focused EF repositories in the application database. `ICatalogueLifecycleService` owns readiness and reconciliation policy, `ICatalogueImportWriter` is the bounded ingestion boundary, and `ICatalogueSearchDocumentSource` is the bounded production-index read boundary. The search index remains a separate derived artifact.
- Durable jobs, schedules, application errors, and MCP tool-call history use focused EF repositories in the application database. Services owns scopes, lifecycle coordination, job execution, scheduling policy, retention, and entity-to-domain mapping; Api owns their REST/UI and MCP filter integration. Do not move background workflows back into bespoke in-memory queues.
- Jobs are the standard boundary for inspectable or scheduled background work. Handlers are typed, cancellation-aware application services; the runner alone owns lifecycle transitions and unexpected-exception logging.
- Production search-index builds are typed durable jobs. Services owns enqueue policy and catalogue validation through `ISearchIndexService`; Search implements bounded construction, validation, atomic publication, opening, and diagnostics. MCP and diagnostic HTTP search read only the published compatible generation.
- MCP media and browse references use a bounded singleton in-memory handle registry in Services. The registry deliberately remains process-local because the runtime is one application server and handle invalidation on restart is part of the contract; do not move these ephemeral hand-off values into operational persistence. Tool-call history may persist bounded display metadata captured from a live handle when a call starts, but that diagnostic snapshot never restores or replaces the handle.
- The EF application database is authoritative for catalogue, search-observation, and operational data. Legacy database paths are not configured or read; old files are left untouched for manual disposal.

## Planned boundaries

Canonical ID reconciliation, additional provider/plugin catalogues, managed corrections, broader compound filtering, last-played capability work, and virtual-library-aware search remain planned. Basic exact/minimum rating search, floor-bucket rating browse, and bounded application-owned acronym and Roman-cardinal equivalences are implemented. Keep future dimensions independent of operational history and the selected index adapter.

## Optional media providers

- Provider implementation lives in matching feature folders under `Providers` across the existing layers. Registration is feature-owned. Shared catalogue orchestration, search, browse, reference handling and playback batching depend on the narrow provider interfaces in Abstractions. Provider menu names, audio schemes and account details belong in feature-owned code.
- Playback and queue management prepare media in provider batches after selecting the player. Preserve input order, duplicate references and search correlations. Each provider returns a verified target and queue size per usable item. Keep prepared targets within the current request and submit them through the original provider.
- Register an explicit online catalogue as `IExplicitSearchSource`, which supplies its ID, display name and configuration check. Register other online integrations as `IOnlineProvider`. `OnlineProviderDirectory` reads both for administration and only explicit search sources for MCP discovery. The startup or manual discovery job updates a process-local snapshot per provider. Administration, MCP discovery and provider eligibility read that snapshot. An inconclusive check affects only that provider.
- BBC-specific public search naming is confined to Contracts and its dedicated API mapper. Tool-log provider schema and labelled result mapping for subscriptions and stations live in a feature-owned provider module; shared renderers consume those groups.
- BBC subscription and station persistence is canonical EF data; each has its own immutable, separately published disposable search snapshot. Provider availability never gates local catalogue or index readiness. No runtime plugin loader or new projects are required.
