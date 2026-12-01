using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsThermalBatterySamplerTests
{
    [Fact]
    public void ComputeBatteryStatus_OmitsWhenAbsentOrUnknown()
    {
        (int? pctNoBatt, bool chgNoBatt) = WindowsThermalBatterySampler.ComputeBatteryStatus(
            ok: true, acLineStatus: 1, batteryFlag: 128, batteryLifePercent: 255);
        Assert.Null(pctNoBatt);
        Assert.False(chgNoBatt);

        (int? pctUnknown, bool chgUnknown) = WindowsThermalBatterySampler.ComputeBatteryStatus(
            ok: true, acLineStatus: 1, batteryFlag: 255, batteryLifePercent: 80);
        Assert.Null(pctUnknown);
        Assert.False(chgUnknown);

        (int? pctFail, bool chgFail) = WindowsThermalBatterySampler.ComputeBatteryStatus(
            ok: false, acLineStatus: 1, batteryFlag: 1, batteryLifePercent: 50);
        Assert.Null(pctFail);
        Assert.False(chgFail);
    }

    [Fact]
    public void ComputeBatteryStatus_ClampsPercentAndDetectsActiveChargingFlag()
    {
        (int? pctCharging, bool isCharging) = WindowsThermalBatterySampler.ComputeBatteryStatus(
            ok: true, acLineStatus: 1, batteryFlag: 9, batteryLifePercent: 105);
        Assert.Equal(100, pctCharging);
        Assert.True(isCharging);

        (int? pctDischarging, bool notCharging) = WindowsThermalBatterySampler.ComputeBatteryStatus(
            ok: true, acLineStatus: 0, batteryFlag: 1, batteryLifePercent: 42);
        Assert.Equal(42, pctDischarging);
        Assert.False(notCharging);
    }

    [Theory]
    [InlineData(3132.0, 40.0)]
    [InlineData(3382.0, 65.0)]
    [InlineData(3682.0, 95.0)]
    public void ConvertAcpiTenthsKelvinToCelsius_ConvertsValidReadings(double rawKelvinTenths, double expectedCelsius)
    {
        double? actual = WindowsThermalBatterySampler.ConvertAcpiTenthsKelvinToCelsius(rawKelvinTenths);
        Assert.NotNull(actual);
        Assert.Equal(expectedCelsius, actual!.Value, precision: 6);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0.0)]
    [InlineData(5000.0)]
    public void ConvertAcpiTenthsKelvinToCelsius_RejectsOutOfRangeReadings(double rawKelvinTenths)
    {
        Assert.Null(WindowsThermalBatterySampler.ConvertAcpiTenthsKelvinToCelsius(rawKelvinTenths));
    }

    [Fact]
    public void LiveWindowsThermalBatterySampler_SmokeTest_DegradesSafelyWithoutPhysicalSensors()
    {
        using var sampler = new WindowsThermalBatterySampler();

        PowerThermalSample sample = sampler.Sample();

        Assert.True(Enum.IsDefined(sample.ThermalState));
        if (sample.BatteryPercent.HasValue)
        {
            Assert.InRange(sample.BatteryPercent.Value, 0, 100);
        }

        if (sample.CpuTemperatureCelsius.HasValue)
        {
            Assert.True(double.IsFinite(sample.CpuTemperatureCelsius.Value));
        }

        if (sample.GpuTemperatureCelsius.HasValue)
        {
            Assert.True(double.IsFinite(sample.GpuTemperatureCelsius.Value));
        }
    }
}
