using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ValoLab.Core;

public sealed class SessionConfig
{
    public string MouseModel { get; set; } = "Shaga X (Wired)";
    public double NominalDpi { get; set; } = 1200.0;
    public double EffectiveDpi { get; set; } = 1200.0;
    public double CurrentValorantSens { get; set; } = 0.35;
    public string AimStyle { get; set; } = "Wrist + Claw Grip";
    public bool UseWin32RawInput { get; set; } = true;

    // Diisi setelah M3 selesai (minimal 3 hari kalender berbeda)
    public double? AnchorValorantSens { get; set; }
    public string? AnchorLockedAt { get; set; }

    // Pengaturan musik latar (100% lokal / Assets/Music)
    public bool MusicEnabled { get; set; } = true;
    public float MusicVolume { get; set; } = 0.35f;
    public string SelectedMusicTrack { get; set; } = "";

    // Tetap dipertahankan agar config.json lama tetap terbaca utuh
    public double[] BlindCandidateEdpis { get; set; } = { 240, 300, 360, 420, 480 };

    /// <summary>
    /// Membuat 5 kandidat sensitivitas Valorant di sekitar CurrentValorantSens.
    /// Pada 0.35 menghasilkan: 0.210, 0.263, 0.308, 0.350, 0.403.
    /// </summary>
    public double[] BuildBlindCandidates()
    {
        double baseSens = CurrentValorantSens > 0.01 ? CurrentValorantSens : 0.35;
        double[] multipliers = { 0.60, 0.75, 0.88, 1.00, 1.15 };

        return multipliers
            .Select(m => Math.Round(Math.Clamp(baseSens * m, 0.05, 2.0), 3))
            .Distinct()
            .OrderBy(v => v)
            .ToArray();
    }

    public static SessionConfig Load(string path = "config.json")
    {
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<SessionConfig>(json);
                if (loaded != null) return loaded;
            }
        }
        catch
        {
            // Fallback ke default bila file rusak
        }

        return new SessionConfig();
    }

    public void Save(string path = "config.json")
    {
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(path, JsonSerializer.Serialize(this, opts));
    }
}