namespace Power;

/// <summary>
/// Describes one SDM630 measurement: which Modbus input register holds it,
/// the OpenHAB item and SQLite column that receive it, and how it is
/// displayed/logged. Every value is a 32-bit float spanning two registers.
/// </summary>
/// <param name="Item">OpenHAB item name.</param>
/// <param name="Column">SQLite column name.</param>
/// <param name="Label">Human-readable label for logs.</param>
/// <param name="Address">Zero-based Modbus input register address (high word).</param>
/// <param name="Unit">Engineering unit for log output.</param>
/// <param name="Format">.NET numeric format string, e.g. "F1".</param>
public readonly record struct MeterRegister(
    string Item,
    string Column,
    string Label,
    ushort Address,
    string Unit,
    string Format);
