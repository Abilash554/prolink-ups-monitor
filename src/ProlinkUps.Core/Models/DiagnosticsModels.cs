namespace ProlinkUps.Core.Models;

public enum ProbeStatus
{
    Supported,
    UnsupportedEchoed,
    UnsupportedNak,
    NoResponse
}

public sealed record ProbeResult(
    string Command,
    string Description,
    ProbeStatus Status,
    string RawAscii,
    string RawHex,
    string Notes);

public sealed record HidDeviceInfo(
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    ushort VersionNumber,
    string Manufacturer,
    string Product,
    ushort UsagePage,
    ushort Usage,
    ushort InputReportLength,
    ushort OutputReportLength,
    ushort FeatureReportLength);

public sealed record PacketLogEntry(
    DateTimeOffset Timestamp,
    string Direction,
    string CommandOrContext,
    string AsciiPayload,
    string HexPayload,
    bool Success,
    string? Error = null);
