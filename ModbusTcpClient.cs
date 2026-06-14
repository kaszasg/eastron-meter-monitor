using System.Buffers.Binary;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Power;

/// <summary>
/// Minimal Modbus TCP client used to read the SDM630 energy meter through a
/// Modbus TCP-to-RTU gateway. It only implements function code 0x04
/// (Read Input Registers), which is all the meter requires.
///
/// The connection is kept open between reads and transparently re-established
/// after any failure. Access is serialized and spaced out (see CommandDelayMs)
/// so the RTU side of the gateway is not overrun.
/// </summary>
public sealed class ModbusTcpClient(IOptions<PowerOptions> options, ILogger<ModbusTcpClient> logger) : IDisposable
{
    private const byte ReadInputRegisters = 0x04;
    private const int MbapHeaderLength = 7;

    private readonly PowerOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _transactionId;
    private DateTime _lastAccess = DateTime.MinValue;

    /// <summary>
    /// Reads a 32-bit IEEE-754 float spanning two consecutive input registers.
    /// The SDM630 transmits floats most-significant word first, so the four
    /// register bytes are already in big-endian order as received over Modbus.
    /// </summary>
    public async Task<float?> ReadFloatAsync(ushort address, CancellationToken ct = default)
    {
        var data = await ReadInputRegistersAsync(address, 2, ct);
        if (data == null || data.Length < 4)
            return null;

        return BinaryPrimitives.ReadSingleBigEndian(data);
    }

    /// <summary>
    /// Reads <paramref name="count"/> input registers starting at <paramref name="address"/>.
    /// Returns the raw register bytes (big-endian) or null on any failure.
    /// </summary>
    public async Task<byte[]?> ReadInputRegistersAsync(ushort address, ushort count, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            // Space out transactions so the gateway's RTU side keeps up.
            var elapsed = DateTime.UtcNow - _lastAccess;
            var minDelay = TimeSpan.FromMilliseconds(_options.CommandDelayMs);
            if (elapsed < minDelay)
                await Task.Delay(minDelay - elapsed, ct);

            return await ReadInputRegistersCoreAsync(address, count, ct);
        }
        finally
        {
            _lastAccess = DateTime.UtcNow;
            _gate.Release();
        }
    }

    private async Task<byte[]?> ReadInputRegistersCoreAsync(ushort address, ushort count, CancellationToken ct)
    {
        using var opCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        opCts.CancelAfter(TimeSpan.FromSeconds(_options.ReadTimeoutSeconds));
        var token = opCts.Token;

        try
        {
            var stream = await EnsureConnectedAsync(ct);
            ushort transactionId = unchecked(++_transactionId);

            // MBAP header (7 bytes) + PDU (5 bytes) = 12-byte request frame.
            var request = new byte[12];
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(0), transactionId); // transaction id
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), 0);             // protocol id (0 = Modbus)
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4), 6);             // length of the following bytes
            request[6] = _options.UnitId;                                           // unit id
            request[7] = ReadInputRegisters;                                        // function code 0x04
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(8), address);      // starting address
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(10), count);       // register quantity

            await stream.WriteAsync(request, token);
            await stream.FlushAsync(token);

            // Response MBAP header.
            var header = await ReadExactAsync(stream, MbapHeaderLength, token);
            if (header == null)
            {
                logger.LogWarning("Connection closed while reading register {Address}", address);
                Reset();
                return null;
            }

            ushort responseTransaction = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0));
            ushort frameLength = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));

            // frameLength counts the unit id (already read) plus the PDU. The
            // smallest valid PDU is a 2-byte exception response, so the smallest
            // valid frameLength is 3 (1 unit id + 2 PDU); the largest is 254.
            if (frameLength < 3 || frameLength > 254)
            {
                logger.LogWarning("Invalid Modbus frame length {Length} for register {Address}", frameLength, address);
                Reset();
                return null;
            }

            var pdu = await ReadExactAsync(stream, frameLength - 1, token);
            if (pdu == null)
            {
                logger.LogWarning("Connection closed while reading PDU for register {Address}", address);
                Reset();
                return null;
            }

            if (responseTransaction != transactionId)
            {
                // Stale/desynced frame - drop the connection to resynchronize.
                logger.LogWarning("Modbus transaction mismatch (expected {Expected}, got {Actual})",
                    transactionId, responseTransaction);
                Reset();
                return null;
            }

            byte functionCode = pdu[0];
            if ((functionCode & 0x80) != 0)
            {
                byte exceptionCode = pdu.Length > 1 ? pdu[1] : (byte)0;
                logger.LogWarning("Modbus exception {Code} for register {Address}", exceptionCode, address);
                return null;
            }

            if (functionCode != ReadInputRegisters)
            {
                // Echoed function code must match the request; otherwise the frame is bogus.
                logger.LogWarning("Unexpected Modbus function code 0x{Code:X2} for register {Address}",
                    functionCode, address);
                Reset();
                return null;
            }

            byte byteCount = pdu[1];
            if (byteCount != count * 2 || pdu.Length < 2 + byteCount)
            {
                logger.LogWarning("Unexpected Modbus byte count {Count} for register {Address}", byteCount, address);
                Reset();
                return null;
            }

            return pdu[2..(2 + byteCount)];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // genuine shutdown
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Modbus read timeout for register {Address}", address);
            Reset();
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError("Modbus read error for register {Address}: {Error}", address, ex.Message);
            Reset();
            return null;
        }
    }

    private async Task<NetworkStream> EnsureConnectedAsync(CancellationToken ct)
    {
        if (_client is { Connected: true } && _stream != null)
            return _stream;

        Reset();

        var client = new TcpClient { NoDelay = true };
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(TimeSpan.FromSeconds(_options.ConnectTimeoutSeconds));
        await client.ConnectAsync(_options.MeterHost, _options.MeterPort, connectCts.Token);

        _client = client;
        _stream = client.GetStream();
        logger.LogInformation("Connected to Modbus gateway {Host}:{Port}", _options.MeterHost, _options.MeterPort);
        return _stream;
    }

    private static async Task<byte[]?> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
            if (read == 0)
                return null; // peer closed the connection
            offset += read;
        }
        return buffer;
    }

    private void Reset()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }

    public void Dispose()
    {
        Reset();
        _gate.Dispose();
    }
}
