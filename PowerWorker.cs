using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Power;

public sealed class PowerWorker(
    ModbusTcpClient meter,
    OpenHabClient openHab,
    MeterDatabase database,
    IOptions<PowerOptions> options,
    ILogger<PowerWorker> logger) : BackgroundService
{
    private readonly PowerOptions _options = options.Value;

    // SDM630 input register map (function code 0x04, each value is a big-endian
    // float over two registers). Addresses match the values read by the existing
    // Node-RED flow and the EASTRON SDM630 Modbus protocol.
    private static readonly MeterRegister[] Registers =
    [
        new("p_voltage_l1",   "voltage_l1",   "Voltage L1",    0x0000, "V",   "F1"),
        new("p_voltage_l2",   "voltage_l2",   "Voltage L2",    0x0002, "V",   "F1"),
        new("p_voltage_l3",   "voltage_l3",   "Voltage L3",    0x0004, "V",   "F1"),
        new("p_current_l1",   "current_l1",   "Current L1",    0x0006, "A",   "F2"),
        new("p_current_l2",   "current_l2",   "Current L2",    0x0008, "A",   "F2"),
        new("p_current_l3",   "current_l3",   "Current L3",    0x000A, "A",   "F2"),
        new("p_power_l1",     "power_l1",     "Power L1",      0x000C, "W",   "F1"),
        new("p_power_l2",     "power_l2",     "Power L2",      0x000E, "W",   "F1"),
        new("p_power_l3",     "power_l3",     "Power L3",      0x0010, "W",   "F1"),
        new("p_power_total",  "power_total",  "Total Power",   0x0034, "W",   "F1"),
        new("p_energy_import","energy_import","Import Energy",  0x0048, "kWh", "F2"),
        new("p_energy_export","energy_export","Export Energy",  0x004A, "kWh", "F2"),
        new("p_energy_total", "energy_total", "Total Energy",   0x0156, "kWh", "F2"),
    ];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("START - reading SDM630 every {Interval}s", _options.PollIntervalSeconds);

        try
        {
            database.Initialize(Registers.Select(r => r.Column));
        }
        catch (Exception ex)
        {
            // Keep running in degraded mode (OpenHAB only) if the DB cannot be opened.
            logger.LogError("Database initialization failed: {Error}", ex.Message);
        }

        var interval = TimeSpan.FromSeconds(_options.PollIntervalSeconds);

        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            await PollAsync(ct);
            sw.Stop();

            // Keep a steady cadence regardless of how long the poll took.
            var remaining = interval - sw.Elapsed;
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining, ct);
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        var readings = new List<(MeterRegister Register, double Value)>(Registers.Length);

        foreach (var register in Registers)
        {
            var raw = await meter.ReadFloatAsync(register.Address, ct);
            if (raw is null)
            {
                logger.LogWarning("Failed to read {Label} (register 0x{Address:X4})", register.Label, register.Address);
                continue;
            }

            double value = register.Item switch
            {
                "p_energy_import" => raw.Value - _options.ImportEnergyOffset,
                "p_energy_export" => raw.Value - _options.ExportEnergyOffset,
                _ => raw.Value,
            };

            readings.Add((register, value));
        }

        if (readings.Count == 0)
        {
            logger.LogWarning("Poll failed - no values read from the meter");
            return;
        }

        var summary = string.Join("  ", readings.Select(r =>
            $"{r.Register.Label}={r.Value.ToString(r.Register.Format, CultureInfo.InvariantCulture)}{r.Register.Unit}"));
        logger.LogInformation("METER {Summary}", summary);

        // Persist locally (SQLite) and push to OpenHAB.
        var valuesByColumn = readings.ToDictionary(r => r.Register.Column, r => r.Value);
        await database.SaveAsync(DateTimeOffset.Now, valuesByColumn, ct);

        var posts = readings.Select(r => openHab.PostStateAsync(r.Register.Item, r.Value, ct));
        await Task.WhenAll(posts);
    }
}
