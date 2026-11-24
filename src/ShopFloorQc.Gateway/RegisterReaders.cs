using System.Net;
using System.Net.Sockets;
using FluentModbus;

namespace ShopFloorQc.Gateway;

/// <summary>Reads raw registers from one device. Implementations are not thread-safe; use one per poller.</summary>
public interface IRegisterReader : IDisposable
{
    /// <summary>
    /// Read <paramref name="count"/> registers starting at <paramref name="startAddress"/> from <paramref name="area"/>
    /// (FC03 holding or FC04 input). Returns register values in host order (Modbus big-endian decoded).
    /// </summary>
    Task<ushort[]> ReadRegistersAsync(RegisterArea area, int startAddress, int count, CancellationToken cancellationToken);
}

/// <summary>Creates one reader per device.</summary>
public interface IRegisterReaderFactory
{
    /// <summary>Create a reader for <paramref name="device"/>.</summary>
    IRegisterReader Create(DeviceOptions device);
}

/// <summary>
/// FluentModbus-based Modbus TCP reader (FC03 / FC04). Connects asynchronously (DNS + TCP, all resolved addresses tried,
/// bounded by <see cref="DeviceOptions.TimeoutMs"/>), applies the same timeout to each read, and drops the
/// connection after any failure so the next call reconnects cleanly.
/// </summary>
public sealed class FluentModbusRegisterReader : IRegisterReader
{
    private readonly DeviceOptions _device;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly ModbusTcpClient _client = new();
    private TcpClient? _tcp;

    /// <summary>Create a reader for a device.</summary>
    public FluentModbusRegisterReader(DeviceOptions device)
        : this(device, Dns.GetHostAddressesAsync)
    {
    }

    /// <summary>Create a reader with a custom host resolver (tests).</summary>
    internal FluentModbusRegisterReader(DeviceOptions device, Func<string, CancellationToken, Task<IPAddress[]>> resolve)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    }

    /// <inheritdoc />
    public async Task<ushort[]> ReadRegistersAsync(RegisterArea area, int startAddress, int count, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_device.TimeoutMs);
        try
        {
            if (_tcp is null || !_client.IsConnected)
            {
                await ConnectAsync(timeout.Token).ConfigureAwait(false);
            }

            var unit = _device.UnitId;
            var data = area switch
            {
                RegisterArea.Holding => await _client.ReadHoldingRegistersAsync<ushort>(unit, startAddress, count, timeout.Token).ConfigureAwait(false),
                RegisterArea.Input => await _client.ReadInputRegistersAsync<ushort>(unit, startAddress, count, timeout.Token).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(area), area, "Unknown register area."),
            };
            return data.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            CloseConnection();
            throw new TimeoutException($"Device '{_device.Name}' ({_device.Host}:{_device.Port}) did not respond within {_device.TimeoutMs} ms.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CloseConnection();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CloseConnection();
        _client.Dispose();
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        CloseConnection();
        var addresses = await _resolve(_device.Host, cancellationToken).ConfigureAwait(false);
        if (addresses is null || addresses.Length == 0)
        {
            throw new IOException($"Host '{_device.Host}' for device '{_device.Name}' did not resolve to any address.");
        }

        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(addresses, _device.Port, cancellationToken).ConfigureAwait(false);
            tcp.ReceiveTimeout = _device.TimeoutMs;
            tcp.SendTimeout = _device.TimeoutMs;
            _client.Initialize(tcp, ModbusEndianness.BigEndian); // Modbus registers are big-endian on the wire
            _tcp = tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    private void CloseConnection()
    {
        if (_tcp is null)
        {
            return;
        }

        try
        {
            _client.Disconnect();
        }
        catch (ObjectDisposedException)
        {
            // already closed
        }

        _tcp.Dispose();
        _tcp = null;
    }
}

/// <summary>Default factory producing <see cref="FluentModbusRegisterReader"/> instances.</summary>
public sealed class FluentModbusRegisterReaderFactory : IRegisterReaderFactory
{
    /// <inheritdoc />
    public IRegisterReader Create(DeviceOptions device) => new FluentModbusRegisterReader(device);
}
