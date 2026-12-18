using System.Text;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Protocol;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Safely probes standard read-only Megatec/Voltronic query commands against the connected UPS
/// to discover firmware capabilities (rating, identity, voltage/temp fields, etc.).
/// </summary>
public sealed class UpsCommandProber
{
    private static readonly (string Command, string Description)[] ReadOnlyCommands =
    [
        ("QS", "Voltronic/PMV Status Query"),
        ("Q1", "Standard Megatec Status Query"),
        ("F", "UPS Nominal Rating Query"),
        ("I", "UPS Vendor / Model / Firmware Info"),
        ("QID", "UPS Serial / ID Query"),
        ("GM", "Manufacturer / Model Query"),
        ("QMOD", "Operating Mode Query"),
        ("QGS", "General Status Query (Voltronic PI30)"),
        ("QBV", "Battery Voltage & Capacity Query"),
        ("QVFW", "Main CPU Firmware Version"),
        ("QPI", "Protocol ID Query"),
        ("M", "Beeper / Status Test Command Check")
    ];

    private readonly UpsMonitorService _monitor;

    public UpsCommandProber(UpsMonitorService monitor)
    {
        _monitor = monitor;
    }

    public async Task<IReadOnlyList<ProbeResult>> ProbeAllAsync(CancellationToken ct = default)
    {
        var results = new List<ProbeResult>();

        foreach (var (cmd, desc) in ReadOnlyCommands)
        {
            ct.ThrowIfCancellationRequested();

            // 'M' in some protocols can act as test/mode toggle on ancient models; only query safe Q/F/I/GM commands
            if (cmd == "M")
            {
                results.Add(new ProbeResult(cmd, desc, ProbeStatus.NoResponse, "-", "-", "Skipped M (not read-only on all firmware)."));
                continue;
            }

            try
            {
                var raw = await _monitor.SendRawCommandAsync(cmd, expectReply: true, ct).ConfigureAwait(false);
                var hex = string.IsNullOrEmpty(raw)
                    ? "-"
                    : BitConverter.ToString(Encoding.ASCII.GetBytes(raw)).Replace("-", " ");

                if (string.IsNullOrWhiteSpace(raw))
                {
                    results.Add(new ProbeResult(cmd, desc, ProbeStatus.NoResponse, "<empty>", "-", "Timed out / no response."));
                }
                else if (string.Equals(raw.Trim(), "NAK", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(raw.Trim(), "(NAK", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new ProbeResult(cmd, desc, ProbeStatus.UnsupportedNak, raw, hex, "Firmware rejected command (NAK)."));
                }
                else if (MegatecParser.IsEchoedUnsupported(cmd, raw))
                {
                    results.Add(new ProbeResult(cmd, desc, ProbeStatus.UnsupportedEchoed, raw, hex, "Firmware echoed command back (unsupported)."));
                }
                else
                {
                    var notes = BuildNotes(cmd, raw);
                    results.Add(new ProbeResult(cmd, desc, ProbeStatus.Supported, raw, hex, notes));
                }
            }
            catch (Exception ex)
            {
                results.Add(new ProbeResult(cmd, desc, ProbeStatus.NoResponse, "<error>", "-", ex.Message));
            }

            await Task.Delay(120, ct).ConfigureAwait(false);
        }

        return results;
    }

    private static string BuildNotes(string cmd, string raw)
    {
        if (cmd is "QS" or "Q1")
        {
            var parsed = MegatecParser.TryParseStatusResponse(raw);
            if (parsed != null)
            {
                var tempNote = parsed.TemperatureCelsius.HasValue
                    ? $"Temp={parsed.TemperatureCelsius:F1}°C"
                    : "Temp=--.- (no hardware sensor)";
                return $"In={parsed.InputVoltage}V, Out={parsed.OutputVoltage}V, Load={parsed.LoadPercent}%, Batt={parsed.BatteryVoltage}V, {tempNote}";
            }
        }
        else if (cmd == "F")
        {
            var f = MegatecParser.TryParseRatingResponse(raw);
            if (f != null)
                return $"Nominal: {f.NominalOutputVoltage}V, {f.NominalOutputCurrent}A, Batt {f.NominalBatteryVoltage}V, {f.NominalFrequency}Hz";
        }
        else if (cmd == "I")
        {
            var info = MegatecParser.TryParseInfoResponse(raw);
            if (info != null)
                return $"Company={info.Company}, Model={info.Model}, FW={info.FirmwareVersion}";
        }

        return "Supported response received.";
    }
}
