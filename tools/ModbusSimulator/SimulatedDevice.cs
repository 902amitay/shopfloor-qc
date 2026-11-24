using System.Net;
using System.Net.Sockets;
using FluentModbus;

namespace ShopFloorQc.ModbusSimulator;

/// <summary>
/// An in-process Modbus TCP slave backed by FluentModbus. Holding registers carry measurement
/// values scaled by <see cref="ScaleFactor"/> (e.g. 12.34 mm is stored as 1234).
/// Binds to loopback by default; Modbus TCP has no authentication, so never expose it publicly.
/// </summary>
public sealed class SimulatedDevice : IDisposable
{
    /// <summary>Raw register value = round(value * ScaleFactor).</summary>
    public const double ScaleFactor = 100.0;

    private readonly ModbusTcpServer _server;

    /// <summary>Start a simulated device listening on <paramref name="endpoint"/>.</summary>
    public SimulatedDevice(IPEndPoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        Endpoint = endpoint;
        _server = new ModbusTcpServer();
        _server.Start(endpoint);
    }

    /// <summary>Endpoint the device is listening on.</summary>
    public IPEndPoint Endpoint { get; }

    /// <summary>Start a device on a free loopback port.</summary>
    public static SimulatedDevice StartOnFreeLoopbackPort() => new(new IPEndPoint(IPAddress.Loopback, GetFreeTcpPort()));

    /// <summary>Write an engineering value into a holding register (scaled and clamped to int16).</summary>
    public void SetValue(int address, double value)
    {
        var raw = (short)Math.Clamp(Math.Round(value * ScaleFactor), short.MinValue, short.MaxValue);
        lock (_server.Lock)
        {
            _server.GetHoldingRegisters()[address] = raw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _server.Stop();
        _server.Dispose();
    }

    /// <summary>Reserve and release a free loopback TCP port.</summary>
    public static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
