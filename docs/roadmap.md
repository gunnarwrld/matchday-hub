# Roadmap

Planned, not built.

## Azure deployment

Infrastructure as code with Bicep:

- App Service on Linux with a staging slot, deployed from GitHub Actions with OIDC and a slot swap.
- Azure Functions for scheduled fixture reconciliation.
- Azure Service Bus in place of the local queue, as a new implementation of `IEventQueue`.
- Azure SignalR Service and PostgreSQL Flexible Server.
- Key Vault and managed identity for secrets and passwordless data access.

## Observability and load

- OpenTelemetry traces, metrics and logs exported to Application Insights.
- A k6 load test of the read API and the ingestion path.
