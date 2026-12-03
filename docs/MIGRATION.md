# Migration guide

Review [CHANGELOG](../CHANGELOG.md) and [NuGet](https://www.nuget.org/packages/Sunmeat.Signal). Pin the previous version, upgrade on a branch, build and run application tests, focusing on channel failures, routing, cancellation, retry behavior and persistence. Validate persisted data and external contracts where applicable. No specific breaking change is asserted; future breaking releases should include old/new API examples and rollback guidance.
