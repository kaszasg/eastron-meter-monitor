namespace Power;

public class PowerOptions
{
    public const string Section = "Power";

    /// <summary>Hostname or IP of the Modbus TCP-to-RTU gateway in front of the SDM630.</summary>
    public string MeterHost { get; set; } = "192.168.17.23";

    /// <summary>TCP port of the Modbus gateway.</summary>
    public int MeterPort { get; set; } = 4196;

    /// <summary>Modbus unit (slave) id of the SDM630 behind the gateway.</summary>
    public byte UnitId { get; set; } = 1;

    /// <summary>OpenHAB REST items endpoint, e.g. http://user:pass@host:8080/rest/items.</summary>
    public string OpenHabBaseUrl { get; set; } = "http://192.168.17.220:8888/rest/items";

    /// <summary>Path/filename of the local SQLite database that stores every reading.
    /// Relative paths resolve against the process working directory.</summary>
    public string DatabasePath { get; set; } = "power.db";

    /// <summary>Seconds between two full meter readings.</summary>
    public int PollIntervalSeconds { get; set; } = 10;

    /// <summary>TCP connect timeout in seconds.</summary>
    public int ConnectTimeoutSeconds { get; set; } = 3;

    /// <summary>Per-transaction read timeout in seconds.</summary>
    public int ReadTimeoutSeconds { get; set; } = 2;

    /// <summary>Minimum spacing between two Modbus transactions, in milliseconds
    /// (gives the RTU side of the gateway time to answer).</summary>
    public int CommandDelayMs { get; set; } = 100;

    /// <summary>Site-specific baseline subtracted from the meter's import energy register
    /// so the reported value starts from a chosen reference point. 0 = report raw meter value.</summary>
    public double ImportEnergyOffset { get; set; } = 0;

    /// <summary>Site-specific baseline subtracted from the meter's export energy register.
    /// 0 = report raw meter value.</summary>
    public double ExportEnergyOffset { get; set; } = 0;
}
