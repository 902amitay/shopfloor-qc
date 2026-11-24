namespace ShopFloorQc.Gateway;

/// <summary>One Modbus read request.</summary>
public sealed record ReadBlock(RegisterArea Area, int Start, int Count);

/// <summary>
/// Turns a device's register map into the fewest read requests: registers of the same area that are adjacent
/// or overlapping are merged into one request of at most <see cref="MaxRegistersPerRead"/> registers. Gaps are
/// never bridged, because devices commonly reject reads of unmapped addresses. The block holding the update
/// counter (if any) is read first.
/// </summary>
public sealed class ReadPlan
{
    /// <summary>Modbus limit for FC03/FC04 (125 registers per request).</summary>
    public const int MaxRegistersPerRead = 125;

    private ReadPlan(IReadOnlyList<ReadBlock> blocks, IReadOnlyList<RegisterMapOptions> registers, IReadOnlyList<(int Block, int Offset)> locations, (int Block, int Offset)? counter)
    {
        Blocks = blocks;
        Registers = registers;
        Locations = locations;
        Counter = counter;
    }

    /// <summary>Read requests, counter block first.</summary>
    public IReadOnlyList<ReadBlock> Blocks { get; }

    /// <summary>Mapped values, in configuration order.</summary>
    public IReadOnlyList<RegisterMapOptions> Registers { get; }

    /// <summary>For each entry of <see cref="Registers"/>: block index and offset inside the block.</summary>
    public IReadOnlyList<(int Block, int Offset)> Locations { get; }

    /// <summary>Block index and offset of the update counter, or null.</summary>
    public (int Block, int Offset)? Counter { get; }

    /// <summary>
    /// Effective register map of a device: <see cref="DeviceOptions.Registers"/> when configured, otherwise the
    /// legacy block (<see cref="DeviceOptions.StartAddress"/>, <see cref="DeviceOptions.RegisterCount"/>, int16 holding
    /// registers, <see cref="DeviceOptions.Scale"/>) minus the update counter, named "HR{address}".
    /// </summary>
    public static IReadOnlyList<RegisterMapOptions> EffectiveRegisters(DeviceOptions device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device.Registers.Count > 0)
        {
            return device.Registers.ToList();
        }

        return Enumerable.Range(device.StartAddress, device.RegisterCount)
            .Where(a => a != device.UpdateCounterAddress)
            .Select(a => new RegisterMapOptions { Characteristic = $"HR{a}", Area = RegisterArea.Holding, Address = a, DataType = RegisterDataType.Int16, Scale = device.Scale })
            .ToList();
    }

    /// <summary>Build the plan for a (validated) device.</summary>
    public static ReadPlan Build(DeviceOptions device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var registers = EffectiveRegisters(device);
        var counterArea = device.Registers.Count > 0 ? device.UpdateCounterArea : RegisterArea.Holding;

        var spans = registers.Select(r => (r.Area, Start: r.Address, End: r.Address + r.Width)).ToList();
        if (device.UpdateCounterAddress is int c)
        {
            spans.Add((counterArea, c, c + 1));
        }

        var blocks = new List<ReadBlock>();
        foreach (var area in spans.GroupBy(s => s.Area))
        {
            int? start = null;
            var end = 0;
            foreach (var span in area.OrderBy(s => s.Start))
            {
                if (start is int s && span.Start <= end && Math.Max(end, span.End) - s <= MaxRegistersPerRead)
                {
                    end = Math.Max(end, span.End);
                    continue;
                }

                if (start is int done)
                {
                    blocks.Add(new ReadBlock(area.Key, done, end - done));
                }

                start = span.Start;
                end = span.End;
            }

            if (start is int last)
            {
                blocks.Add(new ReadBlock(area.Key, last, end - last));
            }
        }

        (int Block, int Offset) Locate(RegisterArea area, int address, int width)
        {
            var i = blocks.FindIndex(b => b.Area == area && address >= b.Start && address + width <= b.Start + b.Count);
            return (i, address - blocks[i].Start);
        }

        if (device.UpdateCounterAddress is int counterAddress)
        {
            var first = Locate(counterArea, counterAddress, 1).Block;
            var counterBlock = blocks[first];
            blocks.RemoveAt(first);
            blocks.Insert(0, counterBlock);
        }

        var locations = registers.Select(r => Locate(r.Area, r.Address, r.Width)).ToList();
        (int, int)? counter = device.UpdateCounterAddress is int ca ? Locate(counterArea, ca, 1) : null;
        return new ReadPlan(blocks, registers, locations, counter);
    }
}
