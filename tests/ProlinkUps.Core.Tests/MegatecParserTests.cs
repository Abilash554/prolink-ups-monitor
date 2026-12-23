using ProlinkUps.Core.Models;
using ProlinkUps.Core.Protocol;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class MegatecParserTests
{
    [Fact]
    public void TryParseStatusResponse_ParsesRealProlinkPayloadWithMissingTemp()
    {
        const string raw = "(224.1 224.1 224.1 022 50.2 27.2 --.- 00001001\r";

        var result = MegatecParser.TryParseStatusResponse(raw);

        Assert.NotNull(result);
        Assert.Equal(224.1, result.InputVoltage);
        Assert.Equal(224.1, result.FaultVoltage);
        Assert.Equal(224.1, result.OutputVoltage);
        Assert.Equal(22, result.LoadPercent);
        Assert.Equal(50.2, result.InputFrequency);
        Assert.Equal(27.2, result.BatteryVoltage);
        Assert.Null(result.TemperatureCelsius);
        Assert.Equal("00001001", result.RawStatusBits);
        Assert.False(result.IsUtilityFail);
        Assert.False(result.IsBatteryLow);
        Assert.False(result.IsAvrActive);
        Assert.False(result.IsUpsFault);
        Assert.True(result.IsLineInteractive);
        Assert.False(result.IsTestInProgress);
        Assert.False(result.IsShutdownActive);
        Assert.True(result.IsBeeperOn);
        Assert.Equal(UpsPowerMode.Online, result.PowerMode);
    }

    [Fact]
    public void TryParseStatusResponse_ParsesNumericTemperatureAndAllFlags()
    {
        const string raw = "(195.5 220.0 230.0 065 49.9 23.8 34.5 11101100";

        var result = MegatecParser.TryParseStatusResponse(raw);

        Assert.NotNull(result);
        Assert.Equal(34.5, result.TemperatureCelsius);
        Assert.True(result.IsUtilityFail);
        Assert.True(result.IsBatteryLow);
        Assert.True(result.IsAvrActive);
        Assert.False(result.IsUpsFault);
        Assert.True(result.IsLineInteractive);
        Assert.True(result.IsTestInProgress);
        Assert.False(result.IsShutdownActive);
        Assert.False(result.IsBeeperOn);
        Assert.Equal(UpsPowerMode.Testing, result.PowerMode);
    }

    [Fact]
    public void TryParseStatusResponse_DecodesAvrAndOnBatteryModes()
    {
        var avr = MegatecParser.TryParseStatusResponse("(201.0 201.0 225.0 030 50.0 27.2 --.- 00101001");
        Assert.Equal(UpsPowerMode.AvrBoostBuck, avr!.PowerMode);

        var onBatt = MegatecParser.TryParseStatusResponse("(000.0 224.0 225.0 030 50.0 24.5 --.- 10001001");
        Assert.Equal(UpsPowerMode.OnBattery, onBatt!.PowerMode);

        var fault = MegatecParser.TryParseStatusResponse("(224.0 224.0 000.0 000 50.0 24.5 --.- 00011001");
        Assert.Equal(UpsPowerMode.Fault, fault!.PowerMode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("QID")]
    [InlineData("(224.1 224.1 224.1")]
    [InlineData("(abc 224.1 224.1 022 50.2 27.2 --.- 00001001")]
    [InlineData("(NaN 224.1 224.1 022 50.2 27.2 --.- 00001001")]
    [InlineData("(Infinity 224.1 224.1 022 50.2 27.2 --.- 00001001")]
    [InlineData("(224.1 224.1 224.1 022 50.2 27.2 --.- 1010")]
    public void TryParseStatusResponse_ReturnsNullOnMalformedInput(string raw)
    {
        Assert.Null(MegatecParser.TryParseStatusResponse(raw));
    }

    [Fact]
    public void TryParseStatusResponse_IgnoresTrailingCharactersAfter8StatusBits()
    {
        var result = MegatecParser.TryParseStatusResponse("(224.1 224.1 224.1 022 50.2 27.2 --.- 00001001XYZ");
        Assert.NotNull(result);
        Assert.Equal("00001001", result.RawStatusBits);
    }

    [Fact]
    public void TryParseRatingAndInfo_ParsesValidPayloads()
    {
        var rating = MegatecParser.TryParseRatingResponse("#230.0 005 24.00 50.0");
        Assert.NotNull(rating);
        Assert.Equal(230.0, rating.NominalOutputVoltage);
        Assert.Equal(5.0, rating.NominalOutputCurrent);
        Assert.Equal(24.0, rating.NominalBatteryVoltage);
        Assert.Equal(50.0, rating.NominalFrequency);

        var info = MegatecParser.TryParseInfoResponse("#PROLINK  PRO1201SFCU V1.02");
        Assert.NotNull(info);
        Assert.Equal("PROLINK", info.Company);
        Assert.Equal("PRO1201SFCU", info.Model);
        Assert.Equal("V1.02", info.FirmwareVersion);
    }

    [Fact]
    public void IsEchoedUnsupported_DetectsEchoAndNak()
    {
        Assert.True(MegatecParser.IsEchoedUnsupported("QID", "QID\r"));
        Assert.True(MegatecParser.IsEchoedUnsupported("GM", "GM"));
        Assert.True(MegatecParser.IsEchoedUnsupported("QGS", "NAK"));
        Assert.False(MegatecParser.IsEchoedUnsupported("QS", "(224.1 224.1 224.1 022 50.2 27.2 --.- 00001001"));
    }
}
