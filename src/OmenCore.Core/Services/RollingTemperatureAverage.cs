using System;
using System.Collections.Generic;

namespace OmenCore.Services
{
    /// <summary>
    /// Time-windowed average of a temperature, for an opt-in calmer fan-curve input
    /// (<see cref="FanService.CurveTemperatureAverageSeconds"/>). A one-second CPU package spike of +15 °C moves a
    /// 5-second average by only ~3 °C, while a sustained rise reaches the curve within the window.
    /// Missing readings (0 or below, NaN) are not recorded.
    /// </summary>
    public sealed class RollingTemperatureAverage
    {
        private readonly Queue<(DateTime atUtc, double value)> _samples = new();
        private double _sum;

        /// <summary>
        /// Records <paramref name="value"/> at <paramref name="nowUtc"/>, drops samples older than <paramref name="window"/>,
        /// and returns the average. An invalid reading is returned unchanged (so callers' missing-sensor handling still runs).
        /// </summary>
        public double AddAndAverage(DateTime nowUtc, double value, TimeSpan window)
        {
            if (value <= 0 || double.IsNaN(value) || double.IsInfinity(value))
            {
                return value;
            }

            _samples.Enqueue((nowUtc, value));
            _sum += value;

            var cutoff = nowUtc - window;
            while (_samples.Count > 1 && _samples.Peek().atUtc < cutoff)
            {
                _sum -= _samples.Dequeue().value;
            }

            return _sum / _samples.Count;
        }

        public void Clear()
        {
            _samples.Clear();
            _sum = 0;
        }
    }
}
