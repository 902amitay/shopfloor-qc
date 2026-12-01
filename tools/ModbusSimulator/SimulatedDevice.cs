using System.Net;
using System.Net.Sockets;
using FluentModbus;

namespace ShopFloorQc.ModbusSimulator;

/// <summary>Register table of the simulated device.</summary>
public enum SimulatedArea
{
    /// <summary>Holding registers (FC03).</summary>
    Holding,

    /// <summary>Input registers (FC04).</summary>
    Input,
}

/// <summary>
/// An in-process Modbus TCP slave backed by FluentModbus. Registers are stored big-endian, as on the Modbus wire.
/// Measurement values written with <see cref="SetValue(int, double)"/> are int16 scaled by <see cref="ScaleFactor"/>
/// (e.g. 12.34 mm is stored as 1234); <see cref="SetFloat32"/> writes IEEE 754 values over two registers.
/// The device can drop all client connections or go offline (<see cref="DropConnections"/>, <see cref="GoOffline"/>,
/// <see cref="GoOnline"/>) to exercise reconnect logic.
/// Binds to loopback by default; Modbus TCP has no authentication, so never expose it publicly.
/// <para>
/// Stopping the FluentModbus server blocks: each connection handler is disposed with a synchronous wait for its receive
/// loop, and that loop needs a thread-pool thread to finish. Called from a thread-pool thread (async test code, or the
/// gateway under test), this is sync-over-async and can starve the pool. In async code use <see cref="DisposeAsync"/>,
/// <see cref="GoOfflineAsync"/> and <see cref="DropConnectionsAsync"/>, which run the blocking stop on a dedicated thread.
/// </para>
/// </summary>
public sealed class SimulatedDevice : IDisposable, IAsyncDisposable
{
    /// <summary>Raw register value = round(value * ScaleFactor).</summary>
    public const double ScaleFactor = 100.0;

    private readonly object _gate = new();
    private ModbusTcpServer _server;
    private bool _online;
    private bool _disposed;
    private bool _stopInFlight;

    /// <summary>Start a simulated device listening on <paramref name="endpoint"/>.</summary>
    public SimulatedDevice(IPEndPoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        Endpoint = endpoint;
        _server = new ModbusTcpServer();
        _server.Start(endpoint);
        _online = true;
    }

    /// <summary>Endpoint the device is listening on.</summary>
    public IPEndPoint Endpoint { get; }

    /// <summary>True while the device accepts connections.</summary>
    public bool IsOnline
    {
        get
        {
            lock (_gate)
            {
                return _online;
            }
        }
    }

    /// <summary>Number of times the device dropped its connections or went offline.</summary>
    public int Disconnects { get; private set; }

    /// <summary>Current value of the update counter written by <see cref="PublishUpdate"/>.</summary>
    public ushort UpdateCounter { get; private set; }

    /// <summary>Start a device on a free loopback port.</summary>
    public static SimulatedDevice StartOnFreeLoopbackPort() => new(new IPEndPoint(IPAddress.Loopback, GetFreeTcpPort()));

    /// <summary>Write an engineering value into a holding register (scaled and clamped to int16).</summary>
    public void SetValue(int address, double value) => SetValue(SimulatedArea.Holding, address, value);

    /// <summary>Write an engineering value into a register (scaled by <see cref="ScaleFactor"/> and clamped to int16).</summary>
    public void SetValue(SimulatedArea area, int address, double value)
        => SetRaw(area, address, (short)Math.Clamp(Math.Round(value * ScaleFactor), short.MinValue, short.MaxValue));

    /// <summary>Write a raw holding register value.</summary>
    public void SetRaw(int address, short raw) => SetRaw(SimulatedArea.Holding, address, raw);

    /// <summary>Write a raw register value.</summary>
    public void SetRaw(SimulatedArea area, int address, short raw)
    {
        lock (_gate)
        {
            Registers(area).SetBigEndian(address, raw);
        }
    }

    /// <summary>Write a 32-bit float over registers <paramref name="address"/> and <paramref name="address"/> + 1.</summary>
    public void SetFloat32(SimulatedArea area, int address, float value, bool highWordFirst = true)
    {
        var bits = BitConverter.SingleToInt32Bits(value);
        var high = unchecked((short)(bits >> 16));
        var low = unchecked((short)bits);
        lock (_gate)
        {
            var registers = Registers(area);
            registers.SetBigEndian(address, highWordFirst ? high : low);
            registers.SetBigEndian(address + 1, highWordFirst ? low : high);
        }
    }

    /// <summary>Read back a raw register value (tests).</summary>
    public short GetRaw(SimulatedArea area, int address)
    {
        lock (_gate)
        {
            return Registers(area).GetBigEndian<short>(address);
        }
    }

    /// <summary>
    /// Publish one device update: write <paramref name="values"/> to consecutive holding registers starting at
    /// <paramref name="firstValueAddress"/>, then increment the update counter at <paramref name="counterAddress"/>
    /// (modulo 65536). The counter is written last, so a poll that sees the new counter normally also sees the new
    /// values. The in-process FluentModbus server answers asynchronously without a snapshot lock, so a read that
    /// races an update can in rare cases be torn; real devices usually serve a request from one register image.
    /// </summary>
    public void PublishUpdate(int counterAddress, int firstValueAddress, IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        for (var i = 0; i < values.Count; i++)
        {
            SetValue(firstValueAddress + i, values[i]);
        }

        UpdateCounter = unchecked((ushort)(UpdateCounter + 1));
        SetRaw(counterAddress, unchecked((short)UpdateCounter));
    }

    /// <summary>Close every client connection; the device keeps listening so clients can reconnect at once. Register values are kept.</summary>
    public void DropConnections()
    {
        GoOffline();
        GoOnline();
    }

    /// <summary><see cref="DropConnections"/> without blocking a thread-pool thread.</summary>
    public async Task DropConnectionsAsync()
    {
        await GoOfflineAsync().ConfigureAwait(false);
        GoOnline();
    }

    /// <summary>Stop listening and close all connections (device powered off / cable pulled). Register values are kept.</summary>
    public void GoOffline()
    {
        if (TakeOffline() is { } stopped)
        {
            try
            {
                Stop(stopped);
            }
            finally
            {
                MarkStopCompleted();
            }
        }
    }

    /// <summary>
    /// <see cref="GoOffline"/> without blocking a thread-pool thread: the server is stopped on a dedicated thread.
    /// When the returned task completes, the old listener and its connections are closed.
    /// </summary>
    public Task GoOfflineAsync()
        => TakeOffline() is { } stopped ? StopThenCompleteAsync(stopped) : Task.CompletedTask;

    /// <summary>
    /// Listen again on the same endpoint. The previous <see cref="GoOfflineAsync"/> (or <see cref="GoOffline"/>)
    /// must have completed; otherwise the old listener may still own the port.
    /// </summary>
    /// <exception cref="InvalidOperationException">A previous go-offline stop is still running.</exception>
    public void GoOnline()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_online)
            {
                return;
            }

            if (_stopInFlight)
            {
                throw new InvalidOperationException("GoOnline cannot run until the previous GoOfflineAsync has completed.");
            }

            _server.Start(Endpoint);
            _online = true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var (server, online) = TakeForDispose();
        if (server is not null)
        {
            Stop(server, online);
        }
    }

    /// <summary>Dispose without blocking a thread-pool thread (see the class remarks).</summary>
    public ValueTask DisposeAsync()
    {
        var (server, online) = TakeForDispose();
        return server is null ? ValueTask.CompletedTask : new ValueTask(StopOnDedicatedThreadAsync(server, online));
    }

    /// <summary>Reserve and release a free loopback TCP port.</summary>
    public static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    // Swap in a fresh (not started) server that keeps the register values; return the running one for stopping.
    private ModbusTcpServer? TakeOffline()
    {
        lock (_gate)
        {
            if (!_online)
            {
                return null;
            }

            var holding = Registers(SimulatedArea.Holding).ToArray();
            var input = Registers(SimulatedArea.Input).ToArray();
            var running = _server;
            _server = new ModbusTcpServer();
            holding.CopyTo(Registers(SimulatedArea.Holding));
            input.CopyTo(Registers(SimulatedArea.Input));
            _online = false;
            _stopInFlight = true;
            Disconnects++;
            return running;
        }
    }

    private (ModbusTcpServer? Server, bool Online) TakeForDispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return (null, false);
            }

            _disposed = true;
            var online = _online;
            _online = false;
            return (_server, online);
        }
    }

    private void MarkStopCompleted()
    {
        lock (_gate)
        {
            _stopInFlight = false;
        }
    }

    private async Task StopThenCompleteAsync(ModbusTcpServer server)
    {
        try
        {
            await StopOnDedicatedThreadAsync(server).ConfigureAwait(false);
        }
        finally
        {
            MarkStopCompleted();
        }
    }

    // Test hook: the previous stop is still running, so GoOnline must refuse.
    internal void SetStopInFlightForTests()
    {
        lock (_gate)
        {
            _stopInFlight = true;
        }
    }

    private static void Stop(ModbusTcpServer server, bool started = true)
    {
        if (started)
        {
            server.Stop();
        }

        server.Dispose();
    }

    private static Task StopOnDedicatedThreadAsync(ModbusTcpServer server, bool started = true) =>
        Task.Factory.StartNew(() => Stop(server, started), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private Span<short> Registers(SimulatedArea area) => area == SimulatedArea.Input ? _server.GetInputRegisters() : _server.GetHoldingRegisters();
}
