using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Protocol;

/// <summary>
/// Computes derived wattage, VA, battery state-of-charge %, and Peukert-adjusted runtime
/// from raw UPS load % and battery voltage using user-configurable UPS calibration settings.
/// </summary>
public static class PowerEstimator
{
    public static double EstimateWatts(int loadPercent, UpsSettings settings)
    {
        var clampedLoad = Math.Clamp(loadPercent, 0, 200);
        return Math.Round(settings.RatedWatts * (clampedLoad / 100.0), 1);
    }

    /// <summary>
    /// Estimates AC wall input power draw (W). Returns 0 W when running on battery/self-test;
    /// when online/AVR accounts for line-interactive efficiency (~95% online, ~90% AVR) + charger/idle overhead.
    /// </summary>
    public static double EstimateInputWatts(
        double estimatedOutputWatts,
        bool isOnBattery,
        bool isAvrActive,
        double batteryPercent)
    {
        if (isOnBattery)
            return 0.0;

        var lineEfficiency = isAvrActive ? 0.90 : 0.95;
        // Idle/controller draw (~10W) + active battery charging draw when below 99% (~25W)
        var overheadWatts = batteryPercent < 99.0 ? 35.0 : 10.0;
        return Math.Round((estimatedOutputWatts / lineEfficiency) + overheadWatts, 1);
    }

    public static double EstimateVA(int loadPercent, UpsSettings settings)
    {
        var clampedLoad = Math.Clamp(loadPercent, 0, 200);
        return Math.Round(settings.RatedVA * (clampedLoad / 100.0), 1);
    }

    /// <summary>
    /// Estimates battery state of charge (0..100%) using a piecewise SLA voltage curve,
    /// accounting for float charging voltage on AC vs sag-compensated discharge voltage on battery.
    /// </summary>
    public static double EstimateBatteryPercent(
        double batteryVoltage,
        bool isOnBattery,
        int loadPercent,
        UpsSettings settings)
    {
        var emptyV = settings.BatteryEmptyVoltage;
        var fullV = isOnBattery ? settings.BatteryFullVoltage : settings.AcFloatFullVoltage;

        if (fullV <= emptyV)
            return 0.0;

        // Compensate for terminal voltage sag under heavy discharge load (~0.015V per % load on 24V pack)
        var effectiveVoltage = batteryVoltage;
        if (isOnBattery)
        {
            var scale = Math.Max(0.5, settings.NominalBatteryVoltage / 24.0);
            effectiveVoltage += Math.Clamp(loadPercent, 0, 100) * 0.015 * scale;
        }

        if (effectiveVoltage <= emptyV) return 0.0;
        if (effectiveVoltage >= fullV) return 100.0;

        var normalized = (effectiveVoltage - emptyV) / (fullV - emptyV);

        // Non-linear SLA voltage curve shaping (SLA stays higher longer in mid-discharge)
        double pct;
        if (isOnBattery)
        {
            // Slight S-curve compression for SLA discharge
            pct = Math.Pow(normalized, 0.85) * 100.0;
        }
        else
        {
            // On AC float: 24.0V..27.2V -> rapidly reaches ~85%+ once above resting full voltage
            var restingFull = Math.Max(emptyV + 0.5, settings.BatteryFullVoltage);
            if (effectiveVoltage >= restingFull)
            {
                var floatSpan = Math.Max(0.2, fullV - restingFull);
                pct = 90.0 + ((effectiveVoltage - restingFull) / floatSpan) * 10.0;
            }
            else
            {
                pct = ((effectiveVoltage - emptyV) / (restingFull - emptyV)) * 90.0;
            }
        }

        return Math.Round(Math.Clamp(pct, 0.0, 100.0), 1);
    }

    /// <summary>
    /// Estimates remaining battery runtime in minutes using Peukert's law and inverter efficiency.
    /// </summary>
    public static double EstimateRuntimeMinutes(
        double batteryPercent,
        double estimatedWatts,
        UpsSettings settings)
    {
        if (batteryPercent <= 0.5)
            return 0.0;

        var nominalV = Math.Max(12.0, settings.NominalBatteryVoltage);
        var capacityAh = Math.Max(1.0, settings.BatteryCapacityAh);
        var efficiency = Math.Clamp(settings.InverterEfficiency, 0.5, 0.98);
        var peukert = Math.Clamp(settings.PeukertExponent, 1.0, 1.5);

        // Include inverter idle draw (~25W) when load reads 0% so runtime isn't infinite
        var acDrawWatts = Math.Max(25.0, estimatedWatts);
        var dcWatts = acDrawWatts / efficiency;
        var dischargeAmps = dcWatts / nominalV;

        // Peukert effective hours at 20-hour rating (C20 = capacityAh / 20)
        var c20Amps = capacityAh / 20.0;
        var effectiveHoursAt100 = 20.0 * Math.Pow(c20Amps / dischargeAmps, peukert);

        var remainingHours = effectiveHoursAt100 * (Math.Clamp(batteryPercent, 0.0, 100.0) / 100.0);
        var minutes = remainingHours * 60.0;

        return Math.Round(Math.Clamp(minutes, 0.0, 600.0), 1);
    }

    public static UpsTelemetry Enrich(UpsTelemetry telemetry, UpsSettings settings)
    {
        var isOnBatt = telemetry.IsUtilityFail || telemetry.IsTestInProgress;
        var watts = EstimateWatts(telemetry.LoadPercent, settings);
        var va = EstimateVA(telemetry.LoadPercent, settings);
        var battPct = EstimateBatteryPercent(
            telemetry.BatteryVoltage,
            isOnBatt,
            telemetry.LoadPercent,
            settings);
        var inputWatts = EstimateInputWatts(watts, isOnBatt, telemetry.IsAvrActive, battPct);
        var runtime = EstimateRuntimeMinutes(battPct, watts, settings);

        return telemetry with
        {
            EstimatedWatts = watts,
            EstimatedInputWatts = inputWatts,
            EstimatedVA = va,
            BatteryPercent = battPct,
            EstimatedRuntimeMinutes = runtime
        };
    }
}
