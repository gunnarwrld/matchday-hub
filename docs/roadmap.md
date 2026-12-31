# Roadmap

## Azure deployment

Planned, not built.

Infrastructure as code with Bicep:

- App Service on Linux with a staging slot, deployed from GitHub Actions with OIDC and a slot swap.
- Azure Functions for scheduled fixture reconciliation.
- Azure Service Bus in place of the local queue, as a new implementation of `IEventQueue`.
- Azure SignalR Service and PostgreSQL Flexible Server.
- Key Vault and managed identity for secrets and passwordless data access.

## Observability and load

OpenTelemetry traces, metrics and logs are in the API and the Worker. They stay off until `OpenTelemetry:Enabled` is true. When `OpenTelemetry:OtlpEndpoint` is set, export uses OTLP. This works without Azure.

Azure Monitor is not wired. A later change could add the Azure Monitor exporter and point it at an Application Insights connection string from configuration. That exporter is not in the project today.

k6 scripts for the read API and the ingestion path live in `load/k6/`. A load run is pending. No throughput or latency numbers are published.
