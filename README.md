# Clean Architecture + DDD Template (.NET 10)

A base for new .NET 10 APIs: Clean Architecture layers, tactical DDD, CQRS without MediatR, the Notification
pattern, one repository per aggregate root with a unit of work, a transactional outbox for domain events, automatic auditing,
Hangfire jobs, JWT authentication with refresh-token rotation and permission-based authorization, and observability
with Serilog + OpenTelemetry (Grafana, Loki, Tempo).

## Layers

Dependencies point inward: `Web.Api → Infrastructure, Jobs → Application → Domain → SharedKernel`.

| Project | Contains |
|---|---|
| **SharedKernel** | Building blocks with no dependencies: `Primitives` (`Entity`, `AggregateRoot`, `ValueObject` — UUID v7 ids — and `IAuditable`), `Notifications` (`Notification`, `Notifiable`), `Results` (`CommandResult`), `Pagination` (`PagedList`), `Events`, `DependencyInjection` (`IInjectScoped` / `IInjectTransient` / `IInjectSingleton`). Time comes from .NET's `TimeProvider` (`FakeTimeProvider` in tests). |
| **Domain** | Aggregates with behavior and private setters, value objects (`Email`), error catalogs, domain events, repository interfaces (`I{Aggregates}Repository`, one per aggregate root), domain services (`UserRegistrationService`). |
| **Application** | One folder per use case (command/query, handler, validator, response). Pipeline decorators: instrumentation (log, span, metric) → validation → transaction. `IUnitOfWork`, `IJobScheduler`, `IIdempotencyStore`, auth abstractions. No EF Core, Hangfire or Serilog. |
| **Infrastructure** | EF Core + PostgreSQL (snake_case), repository implementations, `UnitOfWork`, migrations, optimistic concurrency, transactional outbox, auditing interceptor, JWT + refresh tokens, versioned password hashing, permissions, FusionCache (as `HybridCache`) with Redis, idempotency keys. |
| **Jobs** | Hangfire: PostgreSQL storage (schema `hangfire`), server, dashboard (off outside Development unless enabled) with Basic auth and antiforgery tokens, `JobBase` + auto-scheduled recurring jobs, `CommandJob<T>` behind `IJobScheduler`. |
| **Web.Api** | Minimal-API endpoints under `/api/v1`, Swagger, Serilog, OpenTelemetry, forwarded headers, rate limiting, idempotency, security headers, health checks, global exception handling. |

## Conventions

### Notification pattern

Use cases return `CommandResult` / `CommandResult<T>` and never throw for expected failures. Aggregates collect
notifications instead of throwing; handlers check `IsValid` before persisting:

```csharp
var todoItem = TodoItem.Create(userId, command.Description, command.Priority, command.DueDate, command.Labels);

if (!todoItem.IsValid)
{
    return CommandResult.Fail<Guid>(todoItem);
}

todoItems.Add(todoItem);
await unitOfWork.SaveChangesAsync(cancellationToken);

return CommandResult.Ok(todoItem.Id);
```

Every response — success, notification, framework error (401/403/404/405/429) or unhandled exception — has the same
envelope. For a use case, the notification type decides the status code (`Validation`/`BusinessRule` 400,
`Unauthorized` 401, `Forbidden` 403, `NotFound` 404, `Conflict` 409, `Failure` 500). Responses produced outside a use
case — the rate limiter (429), idempotency (409, 422), the framework (400, 405, 413, 415) — carry the closest type,
so clients act on the HTTP status code; the notification's key and type describe the problem:

```json
{
  "success": false,
  "data": null,
  "notifications": [{ "key": "Description", "message": "'Description' deve ser informado.", "type": "Validation" }],
  "traceId": "0af7651916cd43dd8448eb211c80319c"
}
```

`traceId` is the W3C trace id of the request: the `trace_id` of all its logs in Loki and of its trace in Tempo
(see [Observability](#observability)). Saving an aggregate that is not valid throws, as a safety net, whichever
`SaveChanges` overload is called.

Messages are in Portuguese (pt-BR): the domain's error catalogs and FluentValidation, whose culture is set once in
`Application.DependencyInjection.ValidationCulture`. Change that constant to switch the validation language.

A creation answers `201 Created` with the usual envelope (`data` is the new id) and a `Location` header with the URL
of the new resource, built from the name of its GET route — rename the route and the header follows:

```http
HTTP/1.1 201 Created
Location: /api/v1/todos/0193b5d2-7c4e-7a51-9f3e-2b8d4c6a1e90

{ "success": true, "data": "0193b5d2-7c4e-7a51-9f3e-2b8d4c6a1e90", "notifications": [], "traceId": "…" }
```

### Optimistic concurrency

Every aggregate root is versioned with PostgreSQL's `xmin` (no column to maintain). When two requests load the same
aggregate and both save, the second one fails instead of silently overwriting the first: `409 Request.Conflict`,
"reload and try again". A handler that can resolve the conflict itself catches `DataConflictException` — the login
does, for the password-hash upgrade, so concurrent logins never fail because of it. After a conflict, do not save
again in the same request: the failed changes and their domain events are still tracked and would go with it.

### Dates

Dates travel as ISO 8601 and are stored as UTC instants (`timestamptz`): a `dueDate` sent with an offset
(`2030-12-24T10:00:00-03:00`) is stored at that instant (13:00 UTC); one without an offset is taken as UTC.

### Repositories and unit of work

One repository per aggregate root — `ITodoItemsRepository`, `IUsersRepository`, `IRefreshTokensRepository` —
declared in Domain and implemented in Infrastructure. No generic repository: each offers only what the use cases of
its aggregate need. Commands and queries use the same repositories.

- **Loading** (`GetByIdAsync`, `GetByEmailAsync`…) returns the aggregate tracked: the handler calls its methods and
  `IUnitOfWork.SaveChangesAsync` saves what changed, checking its `xmin` version and writing its domain events to the
  outbox.
- **Listing** (`SearchAsync`) returns untracked items, for reading only: changes made to them are not saved. To
  change an item, load it.
- **Saving** is never a repository's job: `IUnitOfWork.SaveChangesAsync` commits everything the use case changed,
  and only commands have it — a query never commits. One `SaveChangesAsync` is already atomic: mark a command
  `ITransactionalCommand` only when it saves more than once, so that it runs in one transaction, committed only when
  it succeeds. Its handler then holds a database connection from start to end — keep CPU-heavy or remote work
  (password hashing, HTTP calls) out of it. No command of the template needs one.
- **Connection retries** (`EnableRetryOnFailure`) are off, and the unit of work is not written for them: a retry
  would replay the use case on the same `DbContext`, with the failed attempt's changes still tracked.

Architecture tests enforce the shape — one non-generic repository per aggregate root, declared in Domain and
implemented once in Infrastructure; queries never get the unit of work. The tracking contract is tested per
repository (see `TodoItemsRepositoryTests`).

### Domain services

Business rules that no single aggregate can enforce (see `UserRegistrationService`: e-mail uniqueness). They
decide; handlers persist.

### Domain events and the transactional outbox

Aggregates raise events (`Raise(new TodoItemCompletedDomainEvent(Id))`). On save, the `DbContext` writes them to
`outbox_messages` **in the same transaction** as the change: both are committed or neither is, so an event is never
lost and never published for a change that was rolled back. A background processor then delivers them to every
`IDomainEventHandler<T>` (discovered automatically):

- **Polling with `FOR UPDATE SKIP LOCKED`** — each instance claims a different batch; full batches are drained back
  to back, an empty outbox is polled every second (`Outbox:PollingIntervalInMilliseconds`). A partial index on the
  deliverable messages keeps the query cheap however large the table grows.
- **At least once, idempotent per handler** — `outbox_message_consumers` records the handlers that succeeded; a
  retry runs only the ones that failed. A graceful shutdown keeps what the batch completed (the message being
  delivered stays pending, without counting an attempt), but a crash in the middle of a batch can still deliver a
  message twice, so handlers must tolerate repeats.
- **Retries and dead letters** — a failing handler is retried with exponential backoff (2 s, 4 s, 8 s…, at most
  5 minutes apart); after `Outbox:MaxAttempts` (10, about 13 minutes of retries) the message becomes a dead letter
  (`dead_lettered_on_utc`) and the queue keeps moving. Content that cannot be read back (invalid JSON, a missing
  required value, a type System.Text.Json cannot build) becomes a dead letter at once, with the exception in `error`.
  To replay one after fixing the cause:

  ```sql
  UPDATE public.outbox_messages
  SET dead_lettered_on_utc = NULL, attempts = 0, next_attempt_on_utc = NULL, error = NULL
  WHERE id = '<message id>';
  ```

- **Same trace as the request** — the message stores the request's `traceparent`; delivery is a span of the same
  trace in Tempo and the handlers' logs share its `trace_id`.
- **Housekeeping and monitoring** — processed messages are deleted after `Outbox:RetentionInDays`; `/health` reports
  the outbox as *Degraded* when there are dead letters or delivery is more than five minutes behind.
- **Handlers must be quick** — the batch keeps its rows locked while they run. Slow work (e-mail, HTTP calls) is
  enqueued as a background job (`IJobScheduler`), which has its own retries. After
  `Outbox:HandlerTimeoutInSeconds` (30) a handler's cancellation token is cancelled and the attempt counts as failed —
  but only a handler that passes its token on to every I/O call actually stops: one that ignores it holds the batch
  until it returns.
- **Isolated handlers** — each handler runs in its own DI scope (its own `DbContext`), so one that fails cannot leave
  tracked changes behind for the next. A failing handler never stops the processor or the host.

Events are serialized as JSON: keep them small, with simple values — ids, strings, numbers, dates, enums; an
architecture test refuses anything else, such as a value object — and no personal data: handlers load what they need
by id. Reading is strict, so a property added to an existing event must be optional, with a default, for the messages
already pending to stay deliverable. Each event has a stable name, stored with the message and independent of the CLR
type, so classes can be renamed or moved freely:

```csharp
[DomainEventName("todos.item-completed")]
public sealed record TodoItemCompletedDomainEvent(Guid TodoItemId) : IDomainEvent;
```

Never reuse or change a name already in production (an architecture test requires the attribute and unique names).
During a rolling deploy an instance on the old version does not know a new event: if it claims one, it leaves it
for an instance that does — retried every minute, without counting an attempt — and makes it a dead letter only once
the message is older than `Outbox:UnknownEventTypeGracePeriodInMinutes` (60). The same holds the first time a service
upgrades to these names from a version that stored CLR type names: the new version reads both, the old one only its
own. There is no ordering guarantee: events raised in the same save share a timestamp, instances
deliver batches in parallel and retries reorder them — a handler that depends on order must check the aggregate's
current state. `Outbox:Enabled=false` stops delivery in that process (events are still written), e.g. to deliver
from workers only.

### Auditing

An entity that implements `IAuditable` (`CreatedOnUtc`, `CreatedBy`, `ModifiedOnUtc`, `ModifiedBy`, all get-only)
is stamped on every save by `AuditingInterceptor`: the time and the authenticated user (`null` for anonymous requests
and background work). Creation values can never be overwritten. No configuration per entity is needed — the
properties are mapped for every `IAuditable`. Bulk `ExecuteUpdate`/`ExecuteDelete` bypass it.

```csharp
public sealed class TodoItem : AggregateRoot, IAuditable
{
    public DateTime CreatedOnUtc { get; }
    public Guid? CreatedBy { get; }
    public DateTime? ModifiedOnUtc { get; }
    public Guid? ModifiedBy { get; }
    // ...
}
```

### Dependency injection

Handlers, validators, endpoints and event handlers are discovered by convention. Each command and query gets
exactly one handler, wrapped by the pipeline decorators (applied with Scrutor's `Decorate`, never scanned as
handlers); a test checks that chain for every one. Any other class, in any project, implements `IInjectScoped`,
`IInjectTransient` or `IInjectSingleton` and is registered as itself and its interfaces.

### Caching

Code depends only on .NET's `HybridCache`; the implementation is [FusionCache](https://github.com/ZiggyCreatures/FusionCache).
With `ConnectionStrings:Cache` set, Redis is the second level shared by every instance **and the backplane**: when one
instance changes or removes an entry, the copy every other instance keeps in memory is evicted too, moments later
(the eviction travels through Redis pub/sub). The cache is eventually consistent: a read that started before a change
can store the old value again after it was evicted, until the entry expires — keep expirations short for data that
changes often. Without Redis, each instance caches in memory only — fine for one instance, stale reads for up to the
entry's lifetime with several.

- **Invalidate on change** — the handler that changes the data removes the key (`cache.RemoveAsync`) after the
  commit, with `CancellationToken.None` (a client that disconnects must not cancel the eviction of data that did
  change), or the handler of the domain event does (see `UserRoleAssignedDomainEventHandler`). Every cached value has
  an expiration.
- **Redis is optional at run time** — at startup the app waits up to 5 s for the connection, then starts without it
  if needed and keeps reconnecting in the background. No request ever waits for the connection to open; a read from
  Redis is abandoned after 1 s, and a failing Redis is skipped for 5 s (circuit breaker): requests are served from
  memory and the database, and `/health` reports *Degraded* (its PING gives up after 500 ms). Every Redis command —
  writes and removals included — times out after 1 s unless the connection string sets `asyncTimeout`/`syncTimeout`;
  the client checks timeouts once a second, so a Redis that stops answering costs a request 1–2 s at most.
- **One cache per service** — the cache is named after the service (`OTEL_SERVICE_NAME`, or the application name):
  the name prefixes its Redis keys and its backplane channel, so services that share a Redis never read or evict
  each other's entries, and all instances of one service must use the same name. A new name starts an empty cache:
  while a deploy changes it, old and new instances share neither entries nor invalidations.
- **Factories** — use the `GetOrCreateAsync` overload with a state and a `static` lambda on hot paths, so your code
  allocates no closure per call. Concurrent misses of the same key run the factory once (stampede protection).

### Idempotency

Creation endpoints marked `.WithIdempotency()` honor an optional `Idempotency-Key` header (up to 128 characters), so
a client can safely retry a request whose response it never got:

| The same key… | Response |
|---|---|
| for the first time | The request runs; a success (2xx/3xx) is stored |
| again, same request, after it completed | The stored response again — same status, body and `Location` — with `Idempotent-Replayed: true`, without running it twice |
| again while the first is still running | `409 Request.InProgress` — retry later |
| for a different request (another body or query) | `422` — a key belongs to one request |

A request that fails (4xx/5xx) releases its key, so it can be fixed and sent again with the same key; a key whose
operation succeeded is never released, even if storing its response fails. Keys are scoped per user, method and
path, and kept in PostgreSQL (`idempotency_keys`), so every instance sees them; `INSERT … ON CONFLICT DO NOTHING`
guarantees that of concurrent copies exactly one runs. A key whose request never completed (its process died) is
handed over to a repeat of the same request after `Idempotency:InProgressTimeoutInSeconds` (60) — keep that above
your slowest idempotent request. Each claim carries a token, so a request that ran past that timeout and lost its key
can neither overwrite the new holder's response nor release its claim. Keys are deleted after
`Idempotency:RetentionInHours` (24) by an hourly job.

### Background jobs

`IJobScheduler.Enqueue(command)` runs a command later, through its regular decorated handler, in a Hangfire worker.

- **No HTTP request** — `IUserContext.UserId` is not available to a handler run by a job: a command meant for the
  background carries the ids it needs, and never personal data — Hangfire stores the arguments, shows them on the
  dashboard and keeps them with failed jobs. The welcome e-mail carries the user id and loads the address; if the user
  no longer exists it fails at once (`Users.NotFound`).
- **Enqueue from domain event handlers** — Hangfire writes a job on its own connection, outside the unit of work's
  transaction: enqueued from a command handler, a job could run for a change that was rolled back, or be lost if the
  process stops right after the commit. Raise a domain event and enqueue from its handler instead, so the outbox
  makes it reliable; an architecture test allows `IJobScheduler` only there.
- **Retries** — a failure that may pass (`Failure`, `Conflict`) and an exception thrown by the handler are retried
  with Hangfire's backoff; invalid input, a broken rule or a missing resource fails at once
  (`PermanentJobFailureException`), since every retry would fail the same way.
- **Stored by type** — the command's type and values are serialized into Hangfire's storage: renaming or reshaping a
  command breaks the jobs still queued with the old one. The same goes for recurring job ids.
- **Schema** — Hangfire creates and upgrades its own schema (`Jobs:Schema`) on startup, which needs DDL rights. Where
  the application's database role may not change the schema, set `Jobs:PrepareSchemaIfNecessary=false` and run one
  instance with it on (with a role that has those rights) as a deploy step. Services sharing a database each use
  their own schema. With it on and the database down, Hangfire's own startup retries delay the start (about 45 s)
  and the stop of the process.
- **Recurring jobs** are scheduled in the background at startup, retried until the database answers, so the process
  starts without it. `JobBase` keeps two runs of a job from overlapping as long as a run takes less than 10 minutes
  (the distributed-lock timeout, after which a lock counts as abandoned): keep recurring work shorter, or split it.
- **Long jobs** — a fetched job stays invisible to the other workers while its worker is alive (a sliding 5-minute
  timeout), however long it runs; the job of a crashed worker runs again about 5 minutes later.
- **Queues** — with PostgreSQL storage, workers take jobs in the alphabetical order of their queue names (`default`
  before `maintenance`), whatever order the server lists them in: name a priority queue accordingly.
- **Failures** — a job that fails for good is logged at Error with its `JobId`, `JobType` and trace; Hangfire logs the
  retries itself, with the job id in the message text.

## Security

- **Access tokens** live 15 minutes (`Jwt:ExpirationInMinutes`): revoking a session revokes its refresh tokens, but
  an access token already issued stays valid until it expires, so keep it short. They carry the user id (`sub`) and
  a token id, no e-mail or other personal data, and are accepted with `Jwt:ClockSkewInSeconds` (30) of clock
  difference between instances. Permissions are not in the token:
  they are read on each request from a cache that a role change evicts on every instance once the outbox delivers
  its event (about a second later). If that delivery fails, the previous permissions stay cached until they expire
  (10 minutes) — when revoking access must be immediate, also evict them in the command handler after the commit.
- **Refresh tokens** are stored hashed and rotated on every use. Presenting a rotated token again — later than a
  grace period for concurrent refreshes of the same client (`Jwt:RefreshTokenReuseGracePeriodInSeconds`, 30) — is
  treated as theft and revokes every session of the user; a token revoked by a logout is just rejected (401). The row
  is versioned with PostgreSQL's `xmin`: two concurrent refreshes with the same token cannot both succeed (the loser
  gets `409 Users.RefreshTokenConflict`). Token responses are sent with `Cache-Control: no-store`.
- **Passwords** use PBKDF2-HMAC-SHA512 stored as `v1$iterations$salt$hash`. The cost is configurable
  (`PasswordHasher:Iterations`, default 210,000 — OWASP) and changing it does not invalidate anything: a hash with a
  different cost, or in the legacy format, is upgraded on the next successful login.
- **Behind a reverse proxy** the client IP and scheme come from `X-Forwarded-For` / `X-Forwarded-Proto`, but only
  when sent by a trusted proxy (loopback by default). Add your proxy to `ForwardedHeaders:KnownProxies` or
  `ForwardedHeaders:KnownNetworks`; otherwise every client shares the proxy's IP and its rate limit.
- **Rate limits** — a global limit per user (per client IP when anonymous) and a stricter one for login, register
  and refresh-token, always per client IP: an access token sent along does not open a bucket of its own. Both are
  checked at startup (at least 1). `/health` counts against the global limit; `/health/live` never does.
- **Rate limits are per instance** (kept in memory): with three instances a client gets up to three times the
  configured limit. For a strict global limit, enforce it at the gateway or with a distributed limiter.
- **Request bodies** are limited to 1 MB (`Kestrel:Limits:MaxRequestBodySize`): a larger body gets `413` before the
  endpoint reads it. Raise the limit in configuration if an endpoint needs more.
- **Headers** — the security headers (`X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`…) go on every
  response, error responses included. CORS allows the origins in `Cors:AllowedOrigins` and exposes `Location`,
  `Retry-After`, `Idempotent-Replayed` and `Correlation-Id` to them.
- **Authorization is declared on every endpoint** (`.RequireAuthorization()`, `.HasPermission(...)` or
  `.AllowAnonymous()`): there is no fallback policy, and a test fails if an endpoint declares none, so a forgotten one
  cannot go out anonymous.
- **Jobs dashboard** — off outside Development unless `Jobs:Dashboard:Enabled=true`, with `Username` and `Password`
  (8+ characters); serve it over HTTPS. Browsers resend Basic credentials by themselves, so every dashboard action
  also needs the antiforgery token of its page. With several instances, share the Data Protection key ring
  (`AddDataProtection().PersistKeysTo…` and `SetApplicationName`) or route the dashboard to a single instance, or an
  action may be refused with 403.

## Performance

- **Indexes follow the queries.** A user's to-do list in the default order (newest first) is read straight from the
  `(user_id, created_on_utc, id)` index, with no sort: in a test with a user owning 200,000 items, the page query took
  0.04 ms instead of 67–85 ms (a full page also counts the user's items, which walks that index range). Sorting by another field (`description`, `dueDate`, `priority`) sorts the user's items
  in memory, which is negligible for hundreds of items; give it an index of its own only if large lists are often
  sorted that way, since every index slows every write a little. On a large table in production, create indexes
  with `IsCreatedConcurrently()` (Npgsql) so that writes are not blocked while they build.
- **Paging.** The page is read first and the total is counted only when the page is full or past the end; a partial
  last page already tells it. Offset paging still reads every row before the page (page 2,000 of that list: ~30 ms):
  for very large lists or infinite scroll, use keyset paging — `WHERE (created_on_utc, id) < (@lastCreatedOn,
  @lastId)`, served by the same index — and drop the total.
- **Text search.** `search` is an `ILIKE '%term%'` within the user's own items, which the user filter keeps small.
  If searching a large set gets slow, a trigram index serves it: `CREATE EXTENSION pg_trgm;` and a GIN index on
  `description` with `gin_trgm_ops`.
- **Database connections.** Npgsql pools up to 100 connections by default (`Maximum Pool Size`), and the API,
  Hangfire and the health check all open connections. With several instances their sum can exceed PostgreSQL's
  `max_connections` (100 by default): set `Maximum Pool Size` in the connection string to fit, or put PgBouncer in
  front of the database when scaling out.
- **Login and registration** are CPU-heavy by design (PBKDF2, 210,000 iterations). Registration hashes before it
  touches the database, so no connection is held meanwhile, and the authentication rate limit — per client IP —
  bounds how much CPU a client can make them spend.

## Starting a new service from this template

1. **Rename** the solution, the projects and their root namespaces (`Web.Api` → `Orders.Api`, …). The architecture
   tests read the names from the assemblies, so they keep checking the layers after a rename.
2. **Give the service its own identity** — every copy of the template starts with the same values:
   - `OTEL_SERVICE_NAME`: the name of its traces, metrics and logs, and the prefix of its cache keys and backplane
     channel in a shared Redis;
   - a new `UserSecretsId` in `src/Web.Api/Web.Api.csproj` (otherwise two services read each other's user secrets);
   - its database name, `Jwt:Issuer`, `Jwt:Audience` and a new `Jwt:Secret`; its own `Jobs:Schema` if it shares a
     database.
3. **Remove the Todo sample** — the `Todos` folders in Domain, Application, Infrastructure and `Web.Api/Endpoints`,
   the `TodoItems` `DbSet`, `Tags.Todos` and their tests. Some infrastructure tests use the sample (unit of work,
   auditing, caching, idempotency): move them to your first aggregate instead of deleting them.
4. **Start a fresh migration history** — delete `src/Infrastructure/Database/Migrations` and create an initial
   migration of your model (see below): the template's history means nothing to a new database.

## Getting started

```bash
cp .env.example .env                                 # then set GRAFANA_ADMIN_PASSWORD (never committed)
docker compose up -d postgres redis observability    # PostgreSQL + Redis + Grafana/Loki/Tempo

# Migrations are never applied on startup — apply them yourself (dotnet-ef is pinned in .config/dotnet-tools.json):
dotnet tool restore
dotnet ef database update --project src/Infrastructure --startup-project src/Web.Api

dotnet run --project src/Web.Api                     # Swagger at http://localhost:5000/swagger
```

Or run everything in containers with `docker compose up -d` (apply the migrations from the host as above;
PostgreSQL is published on `localhost:5432`). Ports are published on 127.0.0.1 only, and containers are named
`<project>-<service>-1`: use `docker compose exec <service> …` to reach one. The API listens on HTTP only (`http://localhost:5000`), so no
certificate is needed. For HTTPS on port 5001, export the development certificate once, set `DEV_CERT_PASSWORD` in
`.env` and add `docker-compose.https.yml`:

```bash
dotnet dev-certs https -ep ~/.aspnet/https/aspnetapp.pfx -p <password>
dotnet dev-certs https --trust
docker compose -f docker-compose.yml -f docker-compose.override.yml -f docker-compose.https.yml up -d
```

The observability container publishes the OTLP ports 4317/4318 on 127.0.0.1 (only needed to export from
`dotnet run`); if another stack already uses them, remove those two port mappings — the API container reaches the
collector inside the compose network.

| URL | What |
|---|---|
| `/swagger` | API documentation (Development only) |
| `/hangfire` | Jobs dashboard — Development only unless `Jobs:Dashboard:Enabled=true`; Basic auth (`Jobs:Dashboard`), actions protected by an antiforgery token |
| `/health`, `/health/live` | Readiness — database, outbox and Redis, each with a time limit (Redis 1 s, the others 3 s); the outbox and Redis report *Degraded*, not down; counted by the rate limiter — and liveness (no checks, never rate-limited) |
| http://localhost:3000 | Grafana (logs, traces, metrics) — login with `GRAFANA_ADMIN_USER` / `GRAFANA_ADMIN_PASSWORD` from `.env` |

New migration (generated by you, never at runtime):

```bash
dotnet ef migrations add {Name} --project src/Infrastructure --startup-project src/Web.Api -o Database/Migrations
```

## Observability

- **Logs** — Serilog. Console: readable text with the trace id in Development, JSON elsewhere, written from a
  background queue so that requests never wait for it. When `OTEL_EXPORTER_OTLP_ENDPOINT` is set (docker compose
  sets it), logs are also exported over OTLP to **Loki**. Levels are configured in the `Serilog` section of
  `appsettings*.json`. A request logs one line at Information; the success of its command or query is logged at
  Debug (rejections and failures at Warning and Error). The outbox polling query is left out of the SQL log, which
  would otherwise get a line every second in Development.
- **Traces and metrics** — OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, FusionCache, runtime, one trace per
  job, outbox deliveries) exported over OTLP to **Tempo** and **Prometheus**. Every command and query is a span of
  its own and is measured by the `application.request.duration` histogram (tags `request.name`, `request.kind`
  — command or query — and `request.outcome`: `success`; `rejected` for expected notifications such as validation,
  rules or not found, and for data conflicts (409); `failure` when a `Failure` notification is among them;
  `exception`; `cancelled`
  when the caller gave up, which is not an error). Notifications are logged structured (`Key`, `Message`, `Type`),
  so they can be queried in Loki.
- **Sampling** — every trace is kept by default. Under heavy traffic set `OTEL_TRACES_SAMPLER_ARG` (0–1, e.g. `0.1`)
  to keep that share of the traces that start here; a request that arrives with a sampling decision (`traceparent`)
  keeps it. Metrics are not sampled, and logs keep the trace id of every request. Sampling at the start drops failed
  requests in the same proportion: to keep every failed trace, sample in the OpenTelemetry Collector (tail
  sampling) instead.
- **Service name** — logs, traces and metrics share `service.name` and `service.version`. The name is
  `OTEL_SERVICE_NAME`, or the application name (`Web.Api`) when it is not set: set it for every service.
- **Finding a request** — take the `traceId` from the response and, in Grafana → Explore:
  - Loki: `{service_name="<service name>"} | trace_id="<traceId>"` — every log of that request, including the
    delivery of its domain events;
  - Tempo: search by trace id — the request with its database calls and the `outbox <Event>` spans.

  Logs written during a request carry `CorrelationId` (the `Correlation-Id` request header, or the trace id), and
  its completion line also `UserId` and `ClientIp`; logs written by a job carry `JobId` and `JobType`.

## Configuration

`appsettings.Development.json` has working local values. In any other environment provide (environment variables
or a secret store; the app refuses to start without them):

- `ConnectionStrings__Database`
- `Jwt__Secret` — a random key of 32+ characters, e.g. `openssl rand -base64 48`; never a word or passphrase: tokens
  are signed with HMAC-SHA256, and anyone who guesses the key can mint tokens for any user
- `Jwt__Issuer`, `Jwt__Audience`

To open the jobs dashboard outside Development, also set `Jobs__Dashboard__Enabled=true` with
`Jobs__Dashboard__Username` and `Jobs__Dashboard__Password` (8+ characters).

Optional, with defaults in `appsettings.json`:

| Section | Settings |
|---|---|
| `ConnectionStrings` | `Cache` — Redis (`host:port`); empty: memory-only cache |
| `Outbox` | `Enabled`, `PollingIntervalInMilliseconds` (1000), `BatchSize` (50), `MaxAttempts` (10), `RetentionInDays` (7), `HandlerTimeoutInSeconds` (30), `UnknownEventTypeGracePeriodInMinutes` (60) |
| `Idempotency` | `RetentionInHours` (24), `InProgressTimeoutInSeconds` (60) |
| `Jwt` | `ExpirationInMinutes` (15), `RefreshTokenExpirationInDays` (7), `RefreshTokenReuseGracePeriodInSeconds` (30), `ClockSkewInSeconds` (30) |
| `Jobs` | `Schema` (`hangfire`), `PrepareSchemaIfNecessary` (true), `Server:Enabled`, `Server:WorkerCount` (5), `Server:QueuePollIntervalInSeconds` (15), `Dashboard:Enabled` (false; true in Development), `Dashboard:Path` (`/hangfire`) |
| `PasswordHasher` | `Iterations` (210000) |
| `ForwardedHeaders` | `KnownProxies`, `KnownNetworks` (e.g. `10.0.0.0/8`), `ForwardLimit` (1) |
| `RateLimiting` | `Global` (100 per 60 s) / `Authentication` (10 per 60 s): `PermitLimit`, `WindowInSeconds` — at least 1, checked at startup |
| `Kestrel` | `Limits:MaxRequestBodySize` (1048576) |
| `Cors` | `AllowedOrigins` (none) |
| Environment | `OTEL_SERVICE_NAME` (the application name), `OTEL_EXPORTER_OTLP_ENDPOINT` (none: no export), `OTEL_TRACES_SAMPLER_ARG` (1) |

The same image runs in two roles, so API and background work scale separately: `Jobs__Server__Enabled=false` and
`Outbox__Enabled=false` give an API that only enqueues jobs and writes events; a second deployment with both on
executes the jobs and delivers the events (it still serves HTTP, e.g. `/health`, so do not route API traffic to it).

## Tests

```bash
dotnet test --solution CleanArchitecture.slnx    # Docker must be running (Testcontainers)
```

- `Domain.UnitTests` — aggregates, value objects (equality included), domain services, `CommandResult`, `PagedList`.
- `Application.UnitTests` — handlers (repositories and unit of work substituted), validators, decorators.
- `IntegrationTests` — the real API over HTTP against PostgreSQL and Redis:
  - envelope, authentication (rate limits per client IP, refresh-token reuse and logout, access-token contents and
    clock skew), permissions, authorization declared on every endpoint, security headers, CORS, the body-size limit
    on a real Kestrel server;
  - caching (two instances sharing Redis, a Redis that stops answering, command timeouts, the service name),
    idempotency (replay, concurrent claims, takeover, retention);
  - jobs (retries, permanent failures logged, the dashboard's antiforgery and opt-in, startup without the database,
    queue priority, storage options);
  - handler registration (one decorated handler per command and query), unit of work and optimistic concurrency,
    outbox (delivery, retries, timeouts, dead letters, unknown and unreadable content, graceful shutdown, concurrent
    processors, cleanup, no personal data in events or job arguments), auditing, refresh-token concurrency and purge,
    password hashing outside any transaction, due dates sent with an offset (one collection switches the process time
    zone and runs alone), dependency-injection markers.

  The outbox processor is off in tests; they deliver it explicitly.
- `ArchitectureTests` — layer dependencies, with the names taken from the assemblies, so the rules survive a rename
  and fail when they select nothing (Web.Api never uses repositories or the unit of work); conventions: handlers,
  domain events (stable names, simple payloads), jobs (`IJobScheduler` only in domain event handlers), one
  non-generic repository per aggregate root, queries never use the unit of work.

The tests use xUnit v3 on Microsoft.Testing.Platform (`global.json` selects it for `dotnet test`); each test
project is also an executable that can be run directly. Tests pass `TestContext.Current.CancellationToken` to
async calls, so a cancelled or timed-out run stops at once. Time-dependent unit tests use `FakeTimeProvider`.
