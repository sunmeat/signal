# Testing

Test projects: Signal.Tests. Run `dotnet test -c Release` from the solution root. Review [CI](../.github/workflows/ci.yml) for the actual matrix. Regression priorities: channel failures, routing, cancellation, retry behavior and persistence. Use deterministic fixtures, isolated temporary resources and sanitized data. Record environment, commands and failures; keep performance tests separate in `Signal.Benchmarks`.
