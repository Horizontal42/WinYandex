namespace YMusic.WinUI.Services;

internal static class AudioGain
{
    public static double Normalize(double? integratedLufs, double? truePeakDb, double targetLufs = -14.0)
    {
        if (integratedLufs is not double loudness || !double.IsFinite(loudness)) return 1;
        double target = double.IsFinite(targetLufs) ? Math.Clamp(targetLufs, -24.0, -6.0) : -14.0;
        double requested = Math.Clamp(Math.Pow(10, (target - loudness) / 20), 0.1, 2.5);
        // Without peak data, allow attenuation only.
        double ceiling = truePeakDb is double peak && double.IsFinite(peak)
            ? Math.Pow(10, -peak / 20) : 1;
        return Math.Min(requested, ceiling);
    }

    public static (double Outgoing, double Incoming) Crossfade(double progress)
    {
        // Complementary envelopes keep correlated signals from summing above unity.
        double incoming = 0.5 - 0.5 * Math.Cos(Math.PI * Math.Clamp(progress, 0, 1));
        return (1 - incoming, incoming);
    }
}
