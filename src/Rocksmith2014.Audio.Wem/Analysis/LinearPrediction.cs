namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>
/// Continues a signal from its past samples (lpc.c of libvorbis). Used for the space before the first and after the
/// last sample.
/// </summary>
internal static class LinearPrediction
{
    public static float[] Coefficients(ReadOnlySpan<float> data, int order)
    {
        var correlation = new double[order + 1];
        for (int lag = 0; lag <= order; lag++)
        {
            double sum = 0;
            for (int i = lag; i < data.Length; i++)
                sum += (double)data[i] * data[i - lag];

            correlation[lag] = sum;
        }

        var lpc = new double[order];
        double error = correlation[0] * (1.0 + 1e-10);
        double epsilon = 1e-9 * correlation[0] + 1e-10;
        for (int i = 0; i < order && error >= epsilon; i++)
        {
            double r = -correlation[i + 1];
            for (int j = 0; j < i; j++)
                r -= lpc[j] * correlation[i - j];
            r /= error;

            lpc[i] = r;
            for (int j = 0; j < i / 2; j++)
            {
                double saved = lpc[j];
                lpc[j] += r * lpc[i - 1 - j];
                lpc[i - 1 - j] += r * saved;
            }

            if ((i & 1) != 0)
                lpc[i / 2] += lpc[i / 2] * r;

            error *= 1.0 - r * r;
        }

        // Slightly damped, so the prediction fades out.
        const double Damping = 0.99;
        double damp = Damping;
        var result = new float[order];
        for (int i = 0; i < order; i++)
        {
            result[i] = (float)(lpc[i] * damp);
            damp *= Damping;
        }

        return result;
    }

    /// <summary>Fills the buffer from <paramref name="start"/> on, using the samples right before it.</summary>
    public static void Predict(ReadOnlySpan<float> coefficients, Span<float> buffer, int start)
    {
        int order = coefficients.Length;
        for (int i = start; i < buffer.Length; i++)
        {
            float y = 0;
            for (int j = 0; j < order; j++)
                y -= buffer[i - order + j] * coefficients[order - 1 - j];

            buffer[i] = y;
        }
    }
}
