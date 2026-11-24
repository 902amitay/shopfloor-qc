using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.Tests;

public class PollingServiceTests
{
    private sealed class TrackingReader : IRegisterReader
    {
        public bool Disposed { get; private set; }

        public Task<ushort[]> ReadRegistersAsync(RegisterArea area, int startAddress, int count, CancellationToken cancellationToken) => Task.FromResult(new ushort[count]);

        public void Dispose() => Disposed = true;
    }

    private sealed class FailingSecondFactory : IRegisterReaderFactory
    {
        public List<TrackingReader> Created { get; } = new();

        public IRegisterReader Create(DeviceOptions device)
        {
            if (Created.Count == 1)
            {
                throw new InvalidOperationException("factory failure");
            }

            var reader = new TrackingReader();
            Created.Add(reader);
            return reader;
        }
    }

    [Fact]
    public async Task FactoryFailure_DisposesReadersAlreadyCreated()
    {
        var options = new GatewayOptions();
        options.Devices.Add(new DeviceOptions { Name = "a" });
        options.Devices.Add(new DeviceOptions { Name = "b" });
        var factory = new FailingSecondFactory();
        using var service = new PollingService(Options.Create(options), factory, new MeasurementChannel(10), TimeProvider.System, NullLoggerFactory.Instance);

        await service.StartAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteTask!);

        Assert.Single(factory.Created);
        Assert.True(factory.Created[0].Disposed);
    }
}
