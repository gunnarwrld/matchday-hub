# Matchday Hub

Matchday Hub is a .NET service that ingests football fixtures and live match events, stores them in PostgreSQL, streams live events to browsers over SignalR, and serves team-form and player-load analytics through a versioned Web API. It is for developers who want a small, complete example of a real-time ingestion pipeline in ASP.NET Core. It reads from the [Futbol Data Aggregator](https://github.com/gunnarwrld/futbol_data_aggregator_api) and has a built-in demo mode, so it runs without it.

<p align="center">
  <img src="docs/img/hero.png" width="820" alt="The sample page connected to the live demo match, with cards, goals, a substitution and score updates arriving over SignalR">
</p>

**C# · ASP.NET Core 10 · EF Core · PostgreSQL · SignalR · Redis · Testcontainers**

[![CI](https://github.com/gunnarwrld/matchday-hub/actions/workflows/ci.yml/badge.svg)](https://github.com/gunnarwrld/matchday-hub/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

> **Status:** Runs locally with demo data. There is no hosted demo. OpenTelemetry can export traces, metrics and logs over OTLP when enabled. Azure deployment is planned and not built. A k6 load run is pending ([roadmap](docs/roadmap.md)).

## Highlights

- **A repeated event has no effect.** Each event passes two guards in one transaction: a processed-message ledger and a unique index on the upstream event id. `IngestionProcessorTests` covers first delivery, redelivery, distinct events and an unknown match.
- **A stale poll cannot undo a live score.** Fixture sync never moves a match status back, and it never lowers a score while the status stays the same. `FixtureSyncServiceTests` covers this case.
- **Clients get only the match they watch.** Each match has its own SignalR group, and the hub pushes `matchEvent` and `scoreUpdate` to it.
- **Errors use one standard format.** Validation errors and unknown ids return RFC 9457 problem details. `MatchEndpointsTests` checks both.
- **Integration tests use a real database.** They boot the API with `WebApplicationFactory` against a PostgreSQL container started by Testcontainers.

## Architecture

```mermaid
flowchart LR
    AGG["Futbol Data Aggregator<br/>or demo mode"]
    subgraph Hub["Matchday Hub"]
        POLL["MatchPoller"]
        QUEUE[["IEventQueue<br/>in-memory channel"]]
        CONS["IngestionConsumer"]
        PROC["IngestionProcessor<br/>idempotent write"]
        API["Web API /v1"]
        HUB["SignalR hub<br/>/hubs/matches"]
    end
    DB[("PostgreSQL")]
    REDIS[("Redis<br/>output cache and backplane")]
    CLIENT["Browser or sample page"]

    AGG -->|fixtures and live events| POLL
    POLL -->|enqueue| QUEUE
    QUEUE -->|dequeue| CONS
    CONS --> PROC
    PROC -->|insert event, update score| DB
    PROC -->|broadcast| HUB
    API -->|read| DB
    API -->|team-form cache| REDIS
    HUB -->|matchEvent, scoreUpdate| CLIENT
    API -->|JSON| CLIENT
```

| Project | Role |
|---|---|
| `MatchdayHub.Domain` | Entities, enums and the pure analytics: `TeamFormCalculator` and `PlayerLoadAggregator`. No dependencies. |
| `MatchdayHub.Infrastructure` | EF Core context and migrations, the aggregator client and its demo fake, the ingestion pipeline, the SignalR hub and the read services. |
| `MatchdayHub.Api` | Minimal-API host: versioning, OpenAPI, problem details, validation, rate limiting, output caching, health checks and the SignalR endpoint. It also runs the ingestion pipeline by default (`Ingestion:RunInApi`). |
| `MatchdayHub.Worker` | A separate host that runs the same pipeline and broadcasts through the Redis backplane. The local demo does not need it. |

More detail: [ingestion and idempotency](docs/ingestion.md) and [Node to .NET mapping](docs/node-to-dotnet.md).

## Quick start

You need the .NET 10 SDK (version pinned in `global.json`), Docker, and Python 3 or another static file server. The sample page loads the SignalR client from a CDN, so it needs internet access.

```bash
git clone https://github.com/gunnarwrld/matchday-hub.git
cd matchday-hub
docker compose up -d                       # PostgreSQL 16 and Redis 7
dotnet run --project src/MatchdayHub.Api   # http://localhost:5189
```

The API listens on `http://localhost:5189`, and `/` redirects to the Scalar API reference. On start it applies the migrations and loads the demo season: six Primeira Liga teams, eight finished matches with goals and player load, and one live match.

To follow the live match, find its id and serve the sample page over HTTP:

```bash
curl "http://localhost:5189/v1/matches?status=Live"
cd samples/signalr-client && python3 -m http.server 8080 --bind 127.0.0.1   # or: npx serve -l 8080
```

Open `http://localhost:8080`, paste the match id and select connect. A new event arrives about every 8 seconds. The script has nine events, so the match ends about 70 seconds after the API starts. To play it again, run `docker compose down -v` and start over. Do not open the page as a file; the [CORS note](docs/cors.md) explains why.

To use the real aggregator, set `Aggregator__UseFake=false` and `Aggregator__BaseUrl`.

OpenTelemetry is off by default. Set `OpenTelemetry__Enabled=true` and, if you have a collector, `OpenTelemetry__OtlpEndpoint`. k6 scripts are in `load/k6/`. A load run is pending.

## API

| Method | Route | Description |
|---|---|---|
| `GET` | `/v1/matches` | Paged list (`page`, `pageSize` 1 to 100, default 20). Filters: `status`, `competitionId`, `teamId`, `fromUtc`, `toUtc`. |
| `GET` | `/v1/matches/{id}` | One match with its event timeline. |
| `GET` | `/v1/matches/{id}/events` | The event timeline of a match. |
| `GET` | `/v1/matches/{id}/players/load` | Player load report: distance, sprints, high-intensity minutes. |
| `GET` | `/v1/teams/{id}/form` | Recent form. `window` 1 to 20, default 5. Cached for 30 seconds. |
| `GET` | `/health` | Liveness. Checks no dependency. |
| `GET` | `/health/ready` | Readiness. Checks PostgreSQL and Redis, returns 503 if one is down. |
| `GET` | `/openapi/v1.json`, `/scalar/v1` | OpenAPI document and Scalar reference. |
| WebSocket | `/hubs/matches` | SignalR hub. Call `SubscribeToMatch(matchId)` and receive `matchEvent` and `scoreUpdate`. |

Every route except the two health routes has a limit of 100 requests a minute per client IP and returns 429 above it. Errors return `application/problem+json`.

## Tests and CI

CI runs on every push and pull request to `main`, on `ubuntu-latest`:

```bash
dotnet restore
dotnet build --configuration Release --no-restore
dotnet format --verify-no-changes --no-restore
dotnet test --configuration Release --no-build --collect:"XPlat Code Coverage"
```

The test projects run 97 test cases:

- 79 unit tests in `MatchdayHub.UnitTests`: team form, player load, ingestion on SQLite, aggregator client paging, fixture sync, upstream status mapping, match poller sync, and an ingest trace. They need no Docker.
- 18 integration tests in `MatchdayHub.IntegrationTests`: the match and team endpoints, CORS preflight, liveness and the rate-limit bypass for health, and an HTTP trace when OpenTelemetry is enabled. They need Docker.

## Limits

- Player load is demo data from a seeded random generator. No tracking feed exists.
- The event queue is an in-memory channel inside one process. It does not survive a restart and is not shared between processes.
- Broadcasts are not replayed. A client that connects late sees only new events; it can read the timeline from `/v1/matches/{id}/events`.
- There is no authentication or authorization. CORS only limits which browser origins may call the API.
- The demo live match plays once per fresh database.
- The container profile (`docker compose --profile full up --build`) publishes the API on port 8080, the port the sample page uses, and runs without the development CORS origins, so the sample page cannot connect to it as shipped.

## License

MIT. See [LICENSE](LICENSE).
