using ProlinkUps.Core.Models;
using ProlinkUps.Core.Protocol;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class PowerEstimatorTests
{
    [Fact]
    public void EstimateWattsAndVA_ScaleFromSettings()
    {
        var settings = new UpsSettings { RatedVA = 1200, RatedWatts = 960 };

        Assert.Equal(240.0, PowerEstimator.EstimateWatts(25, settings));
        Assert.Equal(300.0, PowerEstimator.EstimateVA(25, settings));
        Assert.Equal(0.0, PowerEstimator.EstimateInputWatts(240.0, isOnBattery: true, isAvrActive: false, batteryPercent: 90));
        Assert.True(PowerEstimator.EstimateInputWatts(240.0, isOnBattery: false, isAvrActive: false, batteryPercent: 100) > 240.0);
    }

    [Fact]
    public void EstimateBatteryPercent_HandlesAcFloatAndOnBatteryCurves()
    {
        var settings = new UpsSettings();

        var acFull = PowerEstimator.EstimateBatteryPercent(27.2, isOnBattery: false, loadPercent: 20, settings);
        Assert.Equal(100.0, acFull);

        var onBattFull = PowerEstimator.EstimateBatteryPercent(25.4, isOnBattery: true, loadPercent: 20, settings);
        Assert.Equal(100.0, onBattFull);

        var onBattMid = PowerEstimator.EstimateBatteryPercent(23.2, isOnBattery: true, loadPercent: 20, settings);
        Assert.InRange(onBattMid, 40.0, 75.0);

        var onBattEmpty = PowerEstimator.EstimateBatteryPercent(20.5, isOnBattery: true, loadPercent: 0, settings);
        Assert.Equal(0.0, onBattEmpty);
    }

    [Fact]
    public void EstimateRuntimeMinutes_DecreasesMonotonicallyWithHigherLoad()
    {
        var settings = new UpsSettings();

        var lowLoad = PowerEstimator.EstimateRuntimeMinutes(100.0, 100.0, settings);
        var midLoad = PowerEstimator.EstimateRuntimeMinutes(100.0, 250.0, settings);
        var highLoad = PowerEstimator.EstimateRuntimeMinutes(100.0, 500.0, settings);

        Assert.True(lowLoad > midLoad);
        Assert.True(midLoad > highLoad);
        Assert.True(highLoad > 0);
    }

    [Fact]
    public void EstimateRuntimeMinutes_HandlesZeroLoadIdleFloor()
    {
        var settings = new UpsSettings();
        var runtime = PowerEstimator.EstimateRuntimeMinutes(100.0, 0.0, settings);
        Assert.InRange(runtime, 30.0, 600.0);
    }
}
