using System.Collections.Generic;
using FluentAssertions;
using OmenCore.Hardware;
using OmenCore.Models;
using Xunit;

namespace OmenCoreApp.Tests.Hardware
{
    /// <summary>
    /// OmenCore Lite on 8BAC: a 0 RPM point in the Custom curve stops the fans while Lite keeps control (its curve and
    /// thermal protection keep re-evaluating). By default a 0 % request is mapped to a BIOS hand-back; the opt-in
    /// (ModelCapabilities.AllowManualZeroFanLevel) writes fan level 0 instead. The explicit Auto hand-back is unchanged.
    /// </summary>
    public class WmiFanControllerManualZeroTests
    {
        private sealed class Bios : IHpWmiBios
        {
            public List<(byte, byte)> LevelCalls { get; } = new();
            public bool IsAvailable => true;
            public string Status => "fake";
            public HpWmiBios.ThermalPolicyVersion ThermalPolicy => HpWmiBios.ThermalPolicyVersion.V1;
            public int FanCount => 2;
            public int MaxFanLevel => 60;
            public (int fan1Rpm, int fan2Rpm)? GetFanRpmDirect() => null;
            public (byte fan1, byte fan2)? GetFanLevel() => ((byte)0, (byte)0);
            public bool SetFanMax(bool enabled) => true;
            public bool SetFanLevel(byte fan1, byte fan2) { LevelCalls.Add((fan1, fan2)); return true; }
            public bool SetFanMode(HpWmiBios.FanMode mode) => true;
            public double? GetTemperature() => 45.0;
            public double? GetGpuTemperature() => 45.0;
            public void ExtendFanCountdown() { }
            public (bool customTgp, bool ppab, int dState)? GetGpuPower() => null;
            public bool SetGpuPower(HpWmiBios.GpuPowerLevel level) => true;
            public HpWmiBios.GpuMode? GetGpuMode() => null;
            public void Dispose() { }
        }

        private static WmiFanController Controller(Bios bios, bool allowManualZero) =>
            new(null, null, 0, injectedWmiBios: bios, strictFanModeReadback: false,
                allowV1AutoModeFloorClear: false, allowManualZeroLevel: allowManualZero);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Default_ZeroPercent_IsAHandBackNotLevelZero(bool dual)
        {
            var bios = new Bios();
            using var controller = Controller(bios, allowManualZero: false);

            if (dual) controller.SetFanSpeeds(0, 0); else controller.SetFanSpeed(0);

            controller.IsManualControlActive.Should().BeFalse("the default hands a 0 % request back to the BIOS");
            bios.LevelCalls.Should().NotContain(((byte)0, (byte)0));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OptIn_ZeroPercent_WritesLevelZeroAndKeepsManualControl(bool dual)
        {
            var bios = new Bios();
            using var controller = Controller(bios, allowManualZero: true);

            var ok = dual ? controller.SetFanSpeeds(0, 0) : controller.SetFanSpeed(0);

            ok.Should().BeTrue();
            bios.LevelCalls.Should().Contain(((byte)0, (byte)0));
            controller.IsManualControlActive.Should().BeTrue("Lite keeps control so its curve can raise the fans again");
        }

        [Fact]
        public void OptIn_AutoPreset_StillHandsBackToTheBios()
        {
            var bios = new Bios();
            using var controller = Controller(bios, allowManualZero: true);
            controller.SetFanSpeed(0);

            controller.ApplyPreset(new FanPreset { Name = "Auto", Mode = FanMode.Auto });

            controller.IsManualControlActive.Should().BeFalse("Auto is an explicit BIOS hand-back, not a 0 % request");
        }
    }
}
