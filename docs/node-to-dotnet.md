# Node to .NET

This table maps common Node and Express tools to the .NET choices in Matchday Hub, with the reason for each.

| Node / aggregator | Matchday Hub (.NET) | Notes & design decision |
|---|---|---|
| Express 5 routes + middleware | **Minimal APIs** + middleware pipeline | `TypedResults` gives compile-checked status codes and response shapes — the typed version of `res.status().json()`. |
| `express-validator` / Zod on requests | Manual guards → `TypedResults.ValidationProblem` | Validation errors come back as RFC 9457 problem details with a field-keyed `errors` map. |
| Custom error envelope | `AddProblemDetails()` (RFC 9457) | Standard `application/problem+json` instead of a bespoke `{ success, error }` shape. |
| Prisma Client + `schema.prisma` | **EF Core 10** + fluent `IEntityTypeConfiguration` + migrations | `DbSet<T>` ≈ Prisma model accessors; LINQ ≈ the query builder; reads are `AsNoTracking` (like a plain `findMany`). Migrations are code-first and checked in. |
| `ioredis` response cache middleware | **ASP.NET Output Caching** on Redis | Declarative `.CacheOutput("team-form")` per endpoint; Redis store with in-memory fallback. |
| BullMQ queue + worker | **`IEventQueue` + `BackgroundService`** | A `Channel<T>` locally behind an interface, so Azure Service Bus drops in later. The processed-message table is the `jobId`-dedupe guarantee, owned by our transaction. |
| Socket.io rooms | **SignalR groups** (`match:{id}`) | Same mental model; a Redis **backplane** lets the API and the standalone Worker share client groups. |
| `node-cron` repeatable jobs | `BackgroundService` poll loop | Hosted services are first-class in the generic host and shut down gracefully with the app. |
| One process (HTTP + workers) | API hosts ingestion **or** a separate `Worker` | Toggle `Ingestion:RunInApi`. The split + Redis backplane is the production topology; single-process is the local demo. |
| `pino` structured logs | `Microsoft.Extensions.Logging` | Category-based logging. OpenTelemetry traces, metrics and logs can export over OTLP when enabled (see the [roadmap](roadmap.md)). |
| `vitest` + Supertest | **xUnit** + `WebApplicationFactory` + **Testcontainers** | Real Postgres in a throwaway container for integration tests. |
