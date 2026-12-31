# Ingestion and idempotency

The pipeline aims for exactly-once effects under at-least-once delivery.

## Data

`Competition` has many `Match` rows. Each `Match` has `MatchEvent` and `PlayerMatchLoad` rows, and refers to a home and an away `Team`.

- `MatchEvent.UpstreamEventId` has a unique index. It is the natural key that makes ingestion idempotent.
- `ProcessedMessage` is the ledger of messages that were already handled (the "inbox" table).
- `PlayerMatchLoad` holds distance, sprints and high-intensity minutes. Matchday Hub owns this data. Today it is demo data; a tracking feed could fill it later.

## Steps

1. `MatchPoller` reconciles the fixtures on start, then again every 60 seconds by default (`Ingestion:FixtureSyncIntervalSeconds`; zero or less turns the repeat off). It polls the aggregator for live events, every 5 seconds by default, and puts each one in the queue. It does not write events to the database. A failed fixture sync is logged and retried on the next interval; live-event polling keeps going.
2. `IngestionConsumer` reads the queue and hands each message to a scoped `IngestionProcessor`.
3. `IngestionProcessor` makes a repeated delivery a no-op with two independent guards, inside one transaction:
   - a check against the `ProcessedMessage` ledger;
   - a unique index on `MatchEvent.UpstreamEventId`. If two deliveries race, the second insert fails on that unique index (or on the ledger primary key) and is treated as already done. Any other database error is raised, not skipped.
4. For a new event it updates the score and the status, then broadcasts `matchEvent` and `scoreUpdate` to the `match:{id}` SignalR group.

In demo mode each poll sends again every event revealed so far, so the guards run all the time.

## Fixture sync

Fixtures are matched on their upstream ids, so running the sync again is safe. A sync can move a match status forward, but not back. With the same status it accepts a score only if neither side goes down. A stale poll therefore cannot undo a live event.

## Queue

The queue is the `IEventQueue` interface. The local version is a bounded `System.Threading.Channels` channel that holds 1000 messages and makes the producer wait when it is full. It lives inside one process and does not survive a restart. Azure Service Bus can replace it with a new implementation of that interface (see the [roadmap](roadmap.md)).
