# Architecture

Sunmeat.Signal addresses notification routing, immediate delivery and durable SQLite scheduling. Source project boundaries: Sunmeat.Signal, Sunmeat.Signal.Extensions.DependencyInjection, Sunmeat.Signal.Persistence.Sqlite. Verification: Signal.Tests. This is a project-level overview, not an audited dependency graph.

Keep public contracts stable and optional integrations separate from core behavior. Review channel failures, routing, cancellation, retry behavior and persistence when changing boundaries. See [README](../README.md) and [delivery](./delivery.md) · [specification-status](./specification-status.md).
