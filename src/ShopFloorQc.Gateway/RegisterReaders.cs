using System.Net;
using FluentModbus;

namespace ShopFloorQc.Gateway;

/// <summary>Reads raw holding registers from one device. Implementations are not thread-safe; use one per poller.</summary>
public interface IRegisterReader : IDisposable
{
    /// <summary>Read the configured holding registers.</summary>
    Task<short[]> ReadHoldingRegistersAsync(CancellationToken cancellationToken);
}

/// <summary>Creates one reader per device.</summary>
public interface IRegisterReaderFactory
{
    /// <summary>Create a reader for <paramref name="device"/>.</summary>
    IRegisterReader Create(DeviceOptions device);
}

/// <summary>FluentModbus-based Modbus TCP reader with lazy (re)connect.</summary>
public sealed class FluentModbusRegisterReader : IRegisterReader
{
    private readonly DeviceOptions _device;
    private readonly ModbusTcpClient _client = new() { ConnectTimeout = 2000, ReadTimeout = 2000, WriteTimeout = 2000 };

    /// <summary>Create a reader for a device.</summary>
    public FluentModbusRegisterReader(DeviceOptions device) => _device = device ?? throw new ArgumentNullException(nameof(device));

    /// <inheritdoc />
    public async Task<short[]> ReadHoldingRegistersAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!_client.IsConnected)
            {
                var addresses = await Dns.GetHostAddressesAsync(_device.Host, cancellationToken).ConfigureAwait(false);
                _client.Connect(new IPEndPoint(addresses[0], _device.Port));
            }

            var data = await _client
                .ReadHoldingRegistersAsync<short>(_device.UnitId, _device.StartAddress, _device.RegisterCount, cancellationToken)
                .ConfigureAwait(false);
            return data.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Force a clean reconnect on the next attempt.
            _client.Disconnect();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}

/// <summary>Default factory producing <see cref="FluentModbusRegisterReader"/> instances.</summary>
public sealed class FluentModbusRegisterReaderFactory : IRegisterReaderFactory
{
    /// <inheritdoc />
    public IRegisterReader Create(DeviceOptions device) => new FluentModbusRegisterReader(device);
}
