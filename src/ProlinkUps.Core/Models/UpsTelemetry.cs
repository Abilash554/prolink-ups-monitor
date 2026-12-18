namespace ProlinkUps.Core.Models;

/// <summary>
/// Operating mode decoded from UPS status flags and connection state.
/// </summary>
public enum UpsPowerMode
{
    Disconnected,
    Online,
    AvrBoostBuck,
    OnBattery,
    Testing,
    Fault
}

/// <summary>
/// Live telemetry snapshot parsed from a Megatec/Voltronic QS or Q1 response
/// and enriched with estimated wattage, battery state-of-charge, and runtime.
/// </summary>
public sealed record UpsTelemetry
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public double InputVoltage { get; init; }
    public double FaultVoltage { get; init; }
    public double OutputVoltage { get; init; }
    public int LoadPercent { get; init; }
    public double InputFrequency { get; init; }
    public double BatteryVoltage { get; init; }
    public double? TemperatureCelsius { get; init; }

    public string RawStatusBits { get; init; } = "00000000";
    public string RawResponse { get; init; } = string.Empty;

    // 8 Megatec status bits (b7..b0)
    public bool IsUtilityFail { get; init; }        // b7
    public bool IsBatteryLow { get; init; }         // b6
    public bool IsAvrActive { get; init; }          // b5 (Bypass/Boost/Buck)
    public bool IsUpsFault { get; init; }           // b4
    public bool IsLineInteractive { get; init; }    // b3 (1 = Standby/Line-Interactive, 0 = On-Line)
    public bool IsTestInProgress { get; init; }     // b2
    public bool IsShutdownActive { get; init; }     // b1
    public bool IsBeeperOn { get; init; }           // b0

    // Derived values computed by PowerEstimator
    public double EstimatedWatts { get; init; }
    public double EstimatedInputWatts { get; init; }
    public double EstimatedVA { get; init; }
    public double BatteryPercent { get; init; }
    public double EstimatedRuntimeMinutes { get; init; }

    public UpsPowerMode PowerMode
    {
        get
        {
            if (IsUpsFault) return UpsPowerMode.Fault;
            if (IsTestInProgress) return UpsPowerMode.Testing;
            if (IsUtilityFail) return UpsPowerMode.OnBattery;
            if (IsAvrActive) return UpsPowerMode.AvrBoostBuck;
            return UpsPowerMode.Online;
        }
    }
}

/// <summary>
/// Parsed response from the Megatec 'F' (UPS Rating) command.
/// </summary>
public sealed record UpsRatingInfo(
    double NominalOutputVoltage,
    double NominalOutputCurrent,
    double NominalBatteryVoltage,
    double NominalFrequency,
    string RawResponse);

/// <summary>
/// Parsed response from the Megatec 'I' (UPS Information) command.
/// </summary>
public sealed record UpsDeviceIdentity(
    string Company,
    string Model,
    string FirmwareVersion,
    string RawResponse);
