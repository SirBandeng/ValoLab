using System;
using System.IO;

namespace ValoLab.Audio;

public static class LofiSynth
{
    private const int SampleRate = 22050;
    private const int Channels = 2;
    private const double Bpm = 80.0;
    private const int Bars = 8;
    private const double BeatSec = 60.0 / Bpm;      // 0.75s
    private const double BarSec = BeatSec * 4.0;    // 3.00s
    private const double LoopSec = BarSec * Bars;   // 24.00s seamless loop
    private const int TotalFrames = (int)(SampleRate * LoopSec);

    // Progresi Lo-Fi hangat: Fmaj9 -> Em7 -> Dm9 -> Cmaj9 (2 bar per akor)
    private static readonly double[][] ChordsHz =
    {
        new[] { 174.61, 220.00, 261.63, 329.63, 392.00 }, // Fmaj9
        new[] { 164.81, 196.00, 246.94, 293.66, 392.00 }, // Em7
        new[] { 146.83, 174.61, 220.00, 261.63, 329.63 }, // Dm9
        new[] { 130.81, 164.81, 196.00, 246.94, 293.66 }  // Cmaj9
    };

    private static readonly double[] BassHz = { 87.31, 82.41, 73.42, 65.41 };

    // Melodi Rhodes lembut (waktu dalam beat, frekuensi Hz, durasi beat, level)
    private static readonly (double beat, double hz, double dur, double amp)[] MelodyNotes =
    {
        // Fmaj9 (bar 0-1, beat 0..8)
        (0.50, 523.25, 2.2, 0.22), // C5
        (2.75, 440.00, 1.4, 0.18), // A4
        (4.50, 392.00, 2.0, 0.20), // G4
        (6.75, 523.25, 1.1, 0.16), // C5
        // Em7 (bar 2-3, beat 8..16)
        (8.50, 493.88, 2.0, 0.21), // B4
        (10.50, 392.00, 1.5, 0.18), // G4
        (12.25, 329.63, 2.2, 0.19), // E4
        (14.75, 392.00, 1.2, 0.15), // G4
        // Dm9 (bar 4-5, beat 16..24)
        (16.50, 440.00, 2.0, 0.22), // A4
        (18.75, 523.25, 1.2, 0.17), // C5
        (20.50, 349.23, 2.0, 0.19), // F4
        (22.75, 392.00, 1.1, 0.16), // G4
        // Cmaj9 (bar 6-7, beat 24..32)
        (24.50, 392.00, 2.4, 0.21), // G4
        (27.00, 329.63, 1.5, 0.18), // E4
        (28.75, 293.66, 2.2, 0.19), // D4
        (31.00, 329.63, 1.2, 0.15)  // E4
    };

    public static void EnsureDefaultTrack(string outputPath)
    {
        if (File.Exists(outputPath))
        {
            var info = new FileInfo(outputPath);
            if (info.Length > 100_000) return;
        }

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        byte[] wav = GenerateWavBytes();
        File.WriteAllBytes(outputPath, wav);
    }

    public static byte[] GenerateWavBytes()
    {
        var rng = new Random(20261220);
        var bufL = new float[TotalFrames];
        var bufR = new float[TotalFrames];

        const double twoPi = Math.PI * 2.0;

        // Precompute pink-ish vinyl warmth buffer
        double pinkState = 0.0;

        // Pre-bake state untuk filter low-pass 1-pole agar halus & hangat
        double lpL = 0.0, lpR = 0.0;
        const double lpAlpha = 0.34; // ~1600-1900 Hz lembut pada 22.05 kHz

        for (int i = 0; i < TotalFrames; i++)
        {
            double t = i / (double)SampleRate;
            double beatPos = t / BeatSec;
            int chordIdx = (int)(beatPos / 8.0) % ChordsHz.Length;
            double localChordSec = t - (chordIdx * 8.0 * BeatSec);
            double chordDurSec = 8.0 * BeatSec;

            // 1) Electric-piano pad hangat dengan crossfade halus antar akor
            double chordEnv = SmoothWindow(localChordSec, chordDurSec, 0.28, 0.45);
            double tremL = 0.88 + 0.12 * Math.Sin(twoPi * 0.42 * t);
            double tremR = 0.88 + 0.12 * Math.Sin(twoPi * 0.42 * t + 1.15);

            double padL = 0.0, padR = 0.0;
            double[] chord = ChordsHz[chordIdx];
            for (int n = 0; n < chord.Length; n++)
            {
                double f = chord[n];
                double detune = (n - 2) * 0.0022;
                double phL = twoPi * f * (1.0 - detune) * t;
                double phR = twoPi * f * (1.0 + detune) * t;
                double sL = Math.Sin(phL) + 0.16 * Math.Sin(phL * 2.0);
                double sR = Math.Sin(phR) + 0.16 * Math.Sin(phR * 2.0);
                double pan = n / (double)(chord.Length - 1);
                padL += sL * (0.72 + 0.28 * (1.0 - pan));
                padR += sR * (0.72 + 0.28 * pan);
            }
            padL = (padL / chord.Length) * chordEnv * tremL * 0.36;
            padR = (padR / chord.Length) * chordEnv * tremR * 0.36;

            // 2) Sub-bass bulat mengikuti root akor
            double bassEnv = SmoothWindow(localChordSec, chordDurSec, 0.14, 0.35);
            double bassFreq = BassHz[chordIdx];
            double bass = Math.Sin(twoPi * bassFreq * t) * bassEnv * 0.24;

            // 3) Melodi Rhodes pluck (modulo loop agar transisi 24s -> 0s mulus)
            double melL = 0.0, melR = 0.0;
            for (int m = 0; m < MelodyNotes.Length; m++)
            {
                var (startBeat, hz, durBeat, amp) = MelodyNotes[m];
                double dtSec = t - (startBeat * BeatSec);
                if (dtSec < 0.0) dtSec += LoopSec;
                double durSec = durBeat * BeatSec;
                if (dtSec >= 0.0 && dtSec < durSec)
                {
                    double attack = Math.Min(1.0, dtSec / 0.024);
                    double decay = Math.Exp(-dtSec * 2.25);
                    double tail = dtSec > durSec - 0.18 ? Math.Max(0.0, (durSec - dtSec) / 0.18) : 1.0;
                    double env = attack * decay * tail;
                    double tone = Math.Sin(twoPi * hz * dtSec)
                                + 0.24 * Math.Sin(twoPi * hz * 2.0 * dtSec) * Math.Exp(-dtSec * 4.5);
                    double pan = (m % 2 == 0) ? 0.36 : 0.64;
                    melL += tone * env * amp * (1.0 - pan * 0.5);
                    melR += tone * env * amp * (0.5 + pan * 0.5);
                }
            }

            // 4) Pulse perkusi super lembut (kick halus di beat 0 & 2, brushed hat/snare lembut)
            double beatInBar = beatPos % 4.0;
            double kick = 0.0;
            double dtKick = beatInBar < 2.0 ? beatInBar * BeatSec : (beatInBar - 2.0) * BeatSec;
            if (dtKick < 0.24)
            {
                double kFreq = 52.0 + 78.0 * Math.Exp(-dtKick * 28.0);
                kick = Math.Sin(twoPi * kFreq * dtKick) * Math.Exp(-dtKick * 14.0) * 0.18;
            }

            // Noise vinyl sangat halus & brushed snare tipis di beat 1 dan 3
            double white = rng.NextDouble() * 2.0 - 1.0;
            pinkState = 0.982 * pinkState + 0.018 * white;
            double vinyl = pinkState * 0.032;

            double snare = 0.0;
            if (Math.Abs(beatInBar - 1.0) < 0.18 || Math.Abs(beatInBar - 3.0) < 0.18)
            {
                double dS = beatInBar < 2.0 ? (beatInBar - 1.0) * BeatSec : (beatInBar - 3.0) * BeatSec;
                if (dS >= 0.0 && dS < 0.11)
                    snare = white * Math.Exp(-dS * 34.0) * 0.045;
            }

            double rawL = padL + bass + melL + kick + snare + vinyl;
            double rawR = padR + bass + melR + kick + snare + vinyl;

            // Low-pass hangat & soft limiter tanh
            lpL += lpAlpha * (rawL - lpL);
            lpR += lpAlpha * (rawR - lpR);

            bufL[i] = MathF.Tanh((float)(lpL * 1.15));
            bufR[i] = MathF.Tanh((float)(lpR * 1.15));
        }

        // Crossfade 40ms sangat tipis di ujung untuk jaminan zero-click
        int xf = (int)(SampleRate * 0.04);
        for (int i = 0; i < xf; i++)
        {
            float a = i / (float)xf;
            int tailIdx = TotalFrames - xf + i;
            bufL[i] = bufL[i] * a + bufL[tailIdx] * (1f - a);
            bufR[i] = bufR[i] * a + bufR[tailIdx] * (1f - a);
        }

        return EncodeStereoWav16(bufL, bufR, SampleRate);
    }

    private static double SmoothWindow(double t, double total, double fadeIn, double fadeOut)
    {
        if (t < 0.0 || t >= total) return 0.0;
        double a = t < fadeIn ? t / fadeIn : 1.0;
        double b = t > total - fadeOut ? (total - t) / fadeOut : 1.0;
        double w = Math.Min(a, b);
        return w * w * (3.0 - 2.0 * w); // smoothstep
    }

    private static byte[] EncodeStereoWav16(float[] left, float[] right, int sampleRate)
    {
        int frames = left.Length;
        int dataBytes = frames * Channels * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        // RIFF header
        bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));

        // fmt chunk
        bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)Channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * Channels * 2);
        bw.Write((short)(Channels * 2));
        bw.Write((short)16);

        // data chunk
        bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);

        for (int i = 0; i < frames; i++)
        {
            short sL = (short)Math.Clamp((int)MathF.Round(left[i] * 32000f), -32767, 32767);
            short sR = (short)Math.Clamp((int)MathF.Round(right[i] * 32000f), -32767, 32767);
            bw.Write(sL);
            bw.Write(sR);
        }

        return ms.ToArray();
    }
}
