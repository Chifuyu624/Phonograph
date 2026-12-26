// SPDX-License-Identifier: GPL-3.0-only
using Phonograph.Audio.Dsd;

internal static class DsdPcmTests
{
    public static void Run(Action<bool, string> check)
    {
        const int outputRate = 176400;
        foreach (int multiplier in new[] { 64, 128, 256, 512 })
        {
            int rate = 44100 * multiplier;
            var decimator = new DsdDecimator(rate, outputRate);
            var input = new double[rate / 20];
            var output = new float[outputRate / 20];
            // Test the entire path. An isolated FIR response will not detect a
            // stage that throws away input samples before applying its filter.
            foreach (int hz in new[] { 1000, 20000, 40000, 175400, 351800 })
            {
                for (int i = 0; i < input.Length; i++)
                    input[i] = 0.5 * Math.Sin(2 * Math.PI * hz * i / rate);
                decimator.Reset();
                int n = decimator.Process(input, input.Length, output);
                double err = 0;
                for (int i = outputRate / 100; i < n; i++)
                {
                    double expected = hz <= 20000 ? input[(i - decimator.DelayFrames) * decimator.Ratio] : 0;
                    err = Math.Max(err, Math.Abs(output[i] - expected));
                }
                check(n == output.Length && err < 1e-5, $"DSD{multiplier} {hz} Hz max error {err:E2}");
            }
            for (int i = 0; i < input.Length; i++) input[i] = ((i * 113 + i / 43) & 8) == 0 ? 1 : -1;
            decimator.Reset();
            decimator.Process(input, input.Length, output);
            decimator.Reset();
            var split = new List<float>();
            foreach (double[] chunk in input.Chunk(8207))
            {
                var part = new float[1 + chunk.Length / decimator.Ratio];
                int n = decimator.Process(chunk, chunk.Length, part);
                split.AddRange(part.Take(n));
            }
            check(split.SequenceEqual(output), $"DSD{multiplier} unaligned blocks and reset");
        }
    }
}
