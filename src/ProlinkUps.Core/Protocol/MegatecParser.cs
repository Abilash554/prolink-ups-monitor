using System.Globalization;
using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Protocol;

/// <summary>
/// Parses Megatec / Voltronic ASCII responses (QS, Q1, F, I) and detects echoed/NAK replies.
/// </summary>
public static class MegatecParser
{
    /// <summary>
    /// Parses a QS or Q1 status line such as:
    /// (224.1 224.1 224.1 022 50.2 27.2 --.- 00001001
    /// </summary>
    public static UpsTelemetry? TryParseStatusResponse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim('\r', '\n', '\0', ' ');
        var openIdx = trimmed.IndexOf('(');
        if (openIdx < 0)
            return null;

        var payload = trimmed[(openIdx + 1)..].Trim();
        var parts = payload.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 8)
            return null;

        if (!TryParseDouble(parts[0], out var inputV) ||
            !TryParseDouble(parts[1], out var faultV) ||
            !TryParseDouble(parts[2], out var outputV) ||
            !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var loadPct) ||
            !TryParseDouble(parts[4], out var freq) ||
            !TryParseDouble(parts[5], out var battV))
        {
            return null;
        }

        double? tempC = TryParseDouble(parts[6], out var parsedTemp) ? parsedTemp : null;

        var bits = parts[7].Trim();
        if (bits.Length < 8)
            return null;

        // Keep first 8 bits in case trailing characters exist
        bits = bits[..8];
        if (bits.Any(c => c != '0' && c != '1'))
            return null;

        return new UpsTelemetry
        {
            Timestamp = DateTimeOffset.UtcNow,
            InputVoltage = inputV,
            FaultVoltage = faultV,
            OutputVoltage = outputV,
            LoadPercent = Math.Clamp(loadPct, 0, 200),
            InputFrequency = freq,
            BatteryVoltage = battV,
            TemperatureCelsius = tempC,
            RawStatusBits = bits,
            RawResponse = trimmed,
            IsUtilityFail = bits[0] == '1',     // b7
            IsBatteryLow = bits[1] == '1',      // b6
            IsAvrActive = bits[2] == '1',       // b5
            IsUpsFault = bits[3] == '1',        // b4
            IsLineInteractive = bits[4] == '1', // b3
            IsTestInProgress = bits[5] == '1',  // b2
            IsShutdownActive = bits[6] == '1',  // b1
            IsBeeperOn = bits[7] == '1'         // b0
        };
    }

    /// <summary>
    /// Parses a Megatec 'F' rating response: #MMM.M QQQ SS.SS RR.R
    /// </summary>
    public static UpsRatingInfo? TryParseRatingResponse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim('\r', '\n', '\0', ' ');
        if (!trimmed.StartsWith('#'))
            return null;

        var parts = trimmed[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
            return null;

        if (!TryParseDouble(parts[0], out var nominalV) ||
            !TryParseDouble(parts[1], out var nominalA) ||
            !TryParseDouble(parts[2], out var battV) ||
            !TryParseDouble(parts[3], out var freq))
        {
            return null;
        }

        return new UpsRatingInfo(nominalV, nominalA, battV, freq, trimmed);
    }

    /// <summary>
    /// Parses a Megatec 'I' information response: #Company         Model      Version
    /// </summary>
    public static UpsDeviceIdentity? TryParseInfoResponse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim('\r', '\n', '\0', ' ');
        if (!trimmed.StartsWith('#'))
            return null;

        var body = trimmed[1..].Trim();
        if (string.IsNullOrEmpty(body))
            return null;

        // Standard Megatec I response has fixed-width or space-delimited fields
        var parts = body.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var company = parts.Length > 0 ? parts[0] : string.Empty;
        var model = parts.Length > 1 ? parts[1] : string.Empty;
        var version = parts.Length > 2 ? string.Join(" ", parts.Skip(2)) : string.Empty;

        return new UpsDeviceIdentity(company, model, version, trimmed);
    }

    /// <summary>
    /// Many Voltronic/INNO TECH firmware builds echo unsupported commands (e.g. QID -> QID, GM -> GM)
    /// or return NAK.
    /// </summary>
    public static bool IsEchoedUnsupported(string command, string? rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            return false;

        var cleanCmd = command.Trim('\r', '\n', '\0', ' ');
        var cleanResp = rawResponse.Trim('\r', '\n', '\0', ' ');

        return string.Equals(cleanCmd, cleanResp, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(cleanResp, "NAK", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(cleanResp, "(NAK", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseDouble(string token, out double value) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
}
