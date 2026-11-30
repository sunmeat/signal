using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Sunmeat.Signal;

BenchmarkSwitcher.FromAssembly(typeof(DeliveryBenchmarks).Assembly).Run(args);

[MemoryDiagnoser]
public class DeliveryBenchmarks
{
    private readonly SignalClient _signal = Signal.Create(options => options.AddChannel(new InMemoryChannel()));
    private MessageBuilder _message = null!;

    [GlobalSetup]
    public void Setup() => _message = _signal.Message("A synthetic notification.");

    [Benchmark]
    public Task<IReadOnlyList<DeliveryResult>> PreviewLocalMessage() => _message.PreviewAsync();
}
