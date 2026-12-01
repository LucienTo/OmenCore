using System;
using FluentAssertions;
using OmenCore.Services;
using Xunit;

namespace OmenCoreApp.Tests.Services
{
    /// <summary>
    /// The averaged fan-curve input (FanService.CurveTemperatureAverageSeconds, used by OmenCore Lite): a one-second
    /// CPU package spike must barely move it, a sustained rise must reach it within the window.
    /// </summary>
    public class RollingTemperatureAverageTests
    {
        private static readonly DateTime T0 = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

        [Fact]
        public void OneSecondSpike_MovesTheAverageOnlySlightly()
        {
            var avg = new RollingTemperatureAverage();
            for (int s = 0; s < 5; s++) avg.AddAndAverage(T0.AddSeconds(s), 60, Window);

            var withSpike = avg.AddAndAverage(T0.AddSeconds(5), 78, Window);

            withSpike.Should().BeLessThan(64, "an 18 °C one-second spike should move a 5 s average by about 3 °C");
        }

        [Fact]
        public void SustainedRise_ReachesTheAverageWithinTheWindow()
        {
            var avg = new RollingTemperatureAverage();
            for (int s = 0; s < 5; s++) avg.AddAndAverage(T0.AddSeconds(s), 60, Window);

            double last = 0;
            for (int s = 5; s <= 11; s++) last = avg.AddAndAverage(T0.AddSeconds(s), 80, Window);

            last.Should().Be(80);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-1.0)]
        [InlineData(double.NaN)]
        public void InvalidReading_IsReturnedUnchangedAndNotRecorded(double reading)
        {
            var avg = new RollingTemperatureAverage();
            avg.AddAndAverage(T0, 70, Window);

            var result = avg.AddAndAverage(T0.AddSeconds(1), reading, Window);
            var next = avg.AddAndAverage(T0.AddSeconds(2), 70, Window);

            (double.IsNaN(reading) ? double.IsNaN(result) : result == reading).Should().BeTrue();
            next.Should().Be(70, "the invalid reading must not drag the average down");
        }
    }
}
