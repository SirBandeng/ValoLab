using System;
using System.Numerics;
using Raylib_cs;
using ValoLab.Core;

namespace ValoLab.Arena;

public static class ArenaVisuals
{
    // Palet arena low-glare (memisahkan latar belakang tenang vs target kontras tinggi)
    public static readonly Color Bg = new((byte)11, (byte)15, (byte)22, (byte)255);
    public static readonly Color Floor = new((byte)19, (byte)25, (byte)36, (byte)255);
    public static readonly Color GridMinor = new((byte)28, (byte)36, (byte)50, (byte)255);
    public static readonly Color GridMajor = new((byte)40, (byte)52, (byte)71, (byte)255);
    public static readonly Color Wall = new((byte)25, (byte)32, (byte)45, (byte)255);
    public static readonly Color WallTrim = new((byte)17, (byte)22, (byte)31, (byte)255);
    public static readonly Color Pillar = new((byte)33, (byte)42, (byte)58, (byte)255);
    public static readonly Color HeadLevelLine = new((byte)56, (byte)74, (byte)98, (byte)255);

    // Palet target (berlawanan dengan warna crosshair agar kepala selalu langsung terbaca)
    public static readonly Color BotShadow = new((byte)7, (byte)10, (byte)15, (byte)170);
    public static readonly Color BotBaseRing = new((byte)42, (byte)53, (byte)72, (byte)255);
    public static readonly Color BotBody = new((byte)54, (byte)64, (byte)84, (byte)255);
    public static readonly Color BotNeck = new((byte)34, (byte)41, (byte)56, (byte)255);
    public static readonly Color TargetHead = new((byte)242, (byte)92, (byte)102, (byte)255);      // Coral-Red ala enemy highlight
    public static readonly Color TargetTrackOff = new((byte)244, (byte)158, (byte)72, (byte)255);  // Amber hangat
    public static readonly Color TargetTrackOn = new((byte)252, (byte)216, (byte)96, (byte)255);   // Emas terang
    public static readonly Color HitRingColor = new((byte)255, (byte)224, (byte)120, (byte)255);

    public static readonly (string Name, Color Color)[] CrosshairPresets =
    {
        ("Cyan", new Color((byte)50, (byte)245, (byte)232, (byte)255)),
        ("Putih", new Color((byte)248, (byte)251, (byte)255, (byte)255)),
        ("Hijau", new Color((byte)82, (byte)255, (byte)138, (byte)255)),
        ("Kuning", new Color((byte)255, (byte)226, (byte)74, (byte)255))
    };

    private static readonly Color CrosshairOutline = new((byte)0, (byte)0, (byte)0, (byte)225);
    private static readonly Color HitmarkerColor = new((byte)255, (byte)240, (byte)175, (byte)255);

    public static int ActiveCrosshairPreset { get; set; }

    public static Color ActiveCrosshairColor => GetCrosshairColor(ActiveCrosshairPreset);
    public static string ActiveCrosshairName => GetCrosshairName(ActiveCrosshairPreset);

    public static void CycleCrosshairPreset()
        => ActiveCrosshairPreset = (ActiveCrosshairPreset + 1) % CrosshairPresets.Length;

    public static Color GetCrosshairColor(int presetIndex)
    {
        int idx = ((presetIndex % CrosshairPresets.Length) + CrosshairPresets.Length) % CrosshairPresets.Length;
        return CrosshairPresets[idx].Color;
    }

    public static string GetCrosshairName(int presetIndex)
    {
        int idx = ((presetIndex % CrosshairPresets.Length) + CrosshairPresets.Length) % CrosshairPresets.Length;
        return CrosshairPresets[idx].Name;
    }

    /// <summary>
    /// Lantai grid halus low-glare (menggantikan Raylib.DrawGrid bawaan yang terlalu terang).
    /// </summary>
    public static void DrawFloorGrid(float halfSize = 42f, float minorStep = 2f, float majorStep = 10f)
    {
        Raylib.DrawPlane(new Vector3(0f, -0.01f, 0f), new Vector2(halfSize * 2f, halfSize * 2f), Floor);

        for (float p = -halfSize; p <= halfSize + 0.01f; p += minorStep)
        {
            bool isMajor = MathF.Abs(p % majorStep) < 0.01f || MathF.Abs(MathF.Abs(p % majorStep) - majorStep) < 0.01f;
            Color col = isMajor ? GridMajor : GridMinor;
            Raylib.DrawLine3D(new Vector3(p, 0f, -halfSize), new Vector3(p, 0f, halfSize), col);
            Raylib.DrawLine3D(new Vector3(-halfSize, 0f, p), new Vector3(halfSize, 0f, p), col);
        }
    }

    /// <summary>
    /// Dinding arena latihan rapi lengkap dengan baseboard, garis referensi head-level, dan pilar kedalaman jarak.
    /// </summary>
    public static void DrawRangeWalls()
    {
        // Dinding belakang & samping
        Raylib.DrawCube(new Vector3(0f, 4.5f, -42f), 64f, 9f, 0.5f, Wall);
        Raylib.DrawCube(new Vector3(-32f, 4.5f, -15f), 0.5f, 9f, 54f, Wall);
        Raylib.DrawCube(new Vector3(32f, 4.5f, -15f), 0.5f, 9f, 54f, Wall);

        // Trim bawah (baseboard) agar kontras lantai–dinding bersih
        Raylib.DrawCube(new Vector3(0f, 0.16f, -41.72f), 64f, 0.32f, 0.12f, WallTrim);
        Raylib.DrawCube(new Vector3(-31.72f, 0.16f, -15f), 0.12f, 0.32f, 54f, WallTrim);
        Raylib.DrawCube(new Vector3(31.72f, 0.16f, -15f), 0.12f, 0.32f, 54f, WallTrim);

        // Garis tipis referensi tinggi kepala (headshot-level) di seluruh dinding
        float eyeY = AimMath.EyeHeightMeters;
        Raylib.DrawCube(new Vector3(0f, eyeY, -41.73f), 64f, 0.045f, 0.06f, HeadLevelLine);
        Raylib.DrawCube(new Vector3(-31.73f, eyeY, -15f), 0.06f, 0.045f, 54f, HeadLevelLine);
        Raylib.DrawCube(new Vector3(31.73f, eyeY, -15f), 0.06f, 0.045f, 54f, HeadLevelLine);

        // Pilar vertikal untuk referensi kedalaman (10m, 15m, 25m, 35m)
        float[] markerZ = { -10f, -15f, -25f, -35f };
        foreach (float z in markerZ)
        {
            Raylib.DrawCube(new Vector3(-31.55f, 4.5f, z), 0.36f, 9f, 0.42f, Pillar);
            Raylib.DrawCube(new Vector3(31.55f, 4.5f, z), 0.36f, 9f, 0.42f, Pillar);
            // Garis lantai tipis sebagai penanda jarak
            Raylib.DrawLine3D(new Vector3(-31.4f, 0.004f, z), new Vector3(31.4f, 0.004f, z), GridMajor);
        }

        // Garis bantu vertikal di panel belakang (tiap 12m) untuk persepsi sudut yaw
        float[] backX = { -24f, -12f, 0f, 12f, 24f };
        foreach (float x in backX)
            Raylib.DrawCube(new Vector3(x, 4.5f, -41.68f), 0.24f, 9f, 0.14f, Pillar);
    }

    /// <summary>
    /// Siluet target bot dengan hitbox kepala tepat HeadRadiusMeters / radius tracking,
    /// dilengkapi shadow disc lantai & collar leher agar kepala menonjol jelas.
    /// </summary>
    public static void DrawTargetBot(Vector3 headPos, float headRadius, Color headColor, bool drawTrackHalo = false, bool trackOnTarget = false)
    {
        float bodyHeight = MathF.Max(0.1f, AimMath.EyeHeightMeters - headRadius - 0.06f);
        var basePos = new Vector3(headPos.X, 0f, headPos.Z);

        // Bayangan & cincin tumpuan lantai agar target terasa menapak
        Raylib.DrawCylinder(new Vector3(headPos.X, 0.004f, headPos.Z), 0.34f, 0.34f, 0.008f, 20, BotShadow);
        Raylib.DrawCylinderWires(new Vector3(headPos.X, 0.01f, headPos.Z), 0.24f, 0.24f, 0.012f, 20, BotBaseRing);

        // Badan & leher pemisah
        Raylib.DrawCylinder(basePos, 0.19f, 0.21f, bodyHeight, 16, BotBody);
        Raylib.DrawCylinder(new Vector3(headPos.X, bodyHeight, headPos.Z), 0.11f, 0.13f, 0.08f, 12, BotNeck);

        // Kepala kontras tinggi
        Raylib.DrawSphere(headPos, headRadius, headColor);

        // Halo halus khusus tracking untuk menandakan status lock-on tanpa menyamarkan crosshair
        if (drawTrackHalo && trackOnTarget)
        {
            Raylib.DrawSphereWires(headPos, headRadius + 0.055f, 8, 12, new Color((byte)255, (byte)238, (byte)150, (byte)120));
        }
    }

    /// <summary>
    /// Efek cincin singkat saat target kepala berhasil kena tembak.
    /// </summary>
    public static void DrawHitPulse(Vector3 pos, float elapsedRatio)
    {
        float t = Math.Clamp(elapsedRatio, 0f, 1f);
        float radius = AimMath.HeadRadiusMeters + t * 0.42f;
        byte alpha = (byte)Math.Clamp((int)((1f - t) * 200f), 0, 200);
        Raylib.DrawSphereWires(pos, radius, 6, 10, new Color(HitRingColor.R, HitRingColor.G, HitRingColor.B, alpha));
    }

    /// <summary>
    /// Crosshair Valorant-style super tajam dengan outline gelap 1px + hitmarker diagonal opsional.
    /// </summary>
    public static void DrawCrosshair(int w, int h, Color mainColor, float hitmarkerAlpha01 = 0f, int gap = 3, int len = 5, bool centerDot = true)
    {
        int cx = w / 2;
        int cy = h / 2;

        // Outline hitam tipis di sekeliling lengan crosshair agar selalu terbaca di warna apa pun
        Raylib.DrawRectangle(cx - gap - len - 1, cy - 1, len + 2, 3, CrosshairOutline);
        Raylib.DrawRectangle(cx + gap - 1, cy - 1, len + 2, 3, CrosshairOutline);
        Raylib.DrawRectangle(cx - 1, cy - gap - len - 1, 3, len + 2, CrosshairOutline);
        Raylib.DrawRectangle(cx - 1, cy + gap - 1, 3, len + 2, CrosshairOutline);
        if (centerDot)
            Raylib.DrawRectangle(cx - 1, cy - 1, 3, 3, CrosshairOutline);

        // Isi crosshair 1px tajam
        Raylib.DrawRectangle(cx - gap - len, cy, len, 1, mainColor);
        Raylib.DrawRectangle(cx + gap, cy, len, 1, mainColor);
        Raylib.DrawRectangle(cx, cy - gap - len, 1, len, mainColor);
        Raylib.DrawRectangle(cx, cy + gap, 1, len, mainColor);
        if (centerDot)
            Raylib.DrawRectangle(cx, cy, 1, 1, mainColor);

        // Hitmarker diagonal tipis saat kena hit (tidak menumpuk lengan crosshair)
        if (hitmarkerAlpha01 > 0.02f)
        {
            byte a = (byte)Math.Clamp((int)(hitmarkerAlpha01 * 230f), 0, 230);
            var hm = new Color(HitmarkerColor.R, HitmarkerColor.G, HitmarkerColor.B, a);
            const int inner = 7;
            const int outer = 12;
            Raylib.DrawLine(cx - outer, cy - outer, cx - inner, cy - inner, hm);
            Raylib.DrawLine(cx + inner, cy - inner, cx + outer, cy - outer, hm);
            Raylib.DrawLine(cx - outer, cy + outer, cx - inner, cy + inner, hm);
            Raylib.DrawLine(cx + inner, cy + inner, cx + outer, cy + outer, hm);
        }
    }
}
