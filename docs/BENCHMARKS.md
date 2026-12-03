# Benchmarks

Benchmark project: `benchmarks/Signal.Benchmarks`. Run `dotnet run -c Release --project benchmarks/Signal.Benchmarks` with the required SDK. Use fixed workloads representing notification routing, immediate delivery and durable SQLite scheduling, measuring latency and allocations and separating I/O from computation where possible. Report commit, hardware, runtime, input size and variability. No measured results are asserted here.
