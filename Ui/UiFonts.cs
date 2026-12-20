using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Raylib_cs;

namespace ValoLab.Ui;

public enum FontWeight
{
    Regular,
    SemiBold,
    Bold,
    Mono
}

public readonly record struct FontMetricsInfo(
    int BaseSize,
    int LineHeight,
    int Ascent,
    int Descent,
    int InternalLeading,
    bool IsGdiHinted,
    bool IsCustom);

public static class UiFonts
{
    private const int AtlasPadding = 2;
    private const int MaxGlyphHeightMargin = 2;

    private static readonly Dictionary<(FontWeight weight, int size), Font> Cache = new();
    private static readonly Dictionary<(FontWeight weight, int size), FontMetricsInfo> MetricsCache = new();
    private static readonly List<Font> CustomFontsToUnload = new();
    private static readonly Dictionary<FontWeight, string?> CustomFontPaths = new();
    private static readonly Dictionary<FontWeight, (string family, int gdiWeight)> GdiFamilies = new();
    private static readonly int[] Codepoints = BuildCodepoints();
    private static bool _initialized;

    public static bool HasCustomFonts => CustomFontPaths.Values.Any(p => !string.IsNullOrEmpty(p));
    public static string ActiveFontSummary { get; private set; } = "Raylib Default";

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;

        string baseDir = AppContext.BaseDirectory;
        string cwd = Directory.GetCurrentDirectory();

        // Font kustom opsional jika pengguna meletakkan Inter / JetBrains Mono di Assets/Fonts
        CustomFontPaths[FontWeight.Regular] = FindFirstExisting(
            Path.Combine(cwd, "Assets", "Fonts", "Inter-Regular.ttf"),
            Path.Combine(baseDir, "Assets", "Fonts", "Inter-Regular.ttf"));
        CustomFontPaths[FontWeight.SemiBold] = FindFirstExisting(
            Path.Combine(cwd, "Assets", "Fonts", "Inter-SemiBold.ttf"),
            Path.Combine(baseDir, "Assets", "Fonts", "Inter-SemiBold.ttf"),
            CustomFontPaths[FontWeight.Regular]);
        CustomFontPaths[FontWeight.Bold] = FindFirstExisting(
            Path.Combine(cwd, "Assets", "Fonts", "Inter-Bold.ttf"),
            Path.Combine(baseDir, "Assets", "Fonts", "Inter-Bold.ttf"),
            CustomFontPaths[FontWeight.SemiBold]);
        CustomFontPaths[FontWeight.Mono] = FindFirstExisting(
            Path.Combine(cwd, "Assets", "Fonts", "JetBrainsMono-Regular.ttf"),
            Path.Combine(baseDir, "Assets", "Fonts", "JetBrainsMono-Regular.ttf"));

        // Pilihan keluarga font sistem Windows modern (di-rasterisasi via GDI ClearType->Grayscale agar tajam & ber-hinting)
        GdiFamilies[FontWeight.Regular] = ResolveGdiFamily(
            ("Segoe UI Variable Text", Gdi32.FW_NORMAL),
            ("Segoe UI", Gdi32.FW_NORMAL),
            ("Arial", Gdi32.FW_NORMAL));

        GdiFamilies[FontWeight.SemiBold] = ResolveGdiFamily(
            ("Segoe UI Variable Text Semibold", Gdi32.FW_NORMAL),
            ("Segoe UI Semibold", Gdi32.FW_NORMAL),
            ("Segoe UI", Gdi32.FW_SEMIBOLD));

        GdiFamilies[FontWeight.Bold] = ResolveGdiFamily(
            ("Segoe UI Variable Text", Gdi32.FW_BOLD),
            ("Segoe UI", Gdi32.FW_BOLD),
            ("Arial", Gdi32.FW_BOLD));

        GdiFamilies[FontWeight.Mono] = ResolveGdiFamily(
            ("Cascadia Mono", Gdi32.FW_NORMAL),
            ("Consolas", Gdi32.FW_NORMAL),
            ("Lucida Console", Gdi32.FW_NORMAL));

        string uiLabel = CustomFontPaths[FontWeight.Regular] != null
            ? Path.GetFileNameWithoutExtension(CustomFontPaths[FontWeight.Regular]!)
            : $"{GdiFamilies[FontWeight.Regular].family} (Hinted)";
        string monoLabel = CustomFontPaths[FontWeight.Mono] != null
            ? Path.GetFileNameWithoutExtension(CustomFontPaths[FontWeight.Mono]!)
            : GdiFamilies[FontWeight.Mono].family;
        ActiveFontSummary = $"{uiLabel} + {monoLabel}";

        // Pre-warm ukuran umum agar perpindahan tab & layar mulus tanpa jeda
        int[] regularSizes = { 11, 12, 13, 14, 15, 16 };
        int[] semiSizes = { 11, 12, 13, 14, 15, 16, 18 };
        int[] boldSizes = { 11, 12, 13, 14, 16, 18, 20, 22, 24, 26 };
        int[] monoSizes = { 11, 12, 13, 14, 15, 18, 22, 24, 26, 28 };

        foreach (int s in regularSizes) _ = Get(FontWeight.Regular, s, out bool _);
        foreach (int s in semiSizes) _ = Get(FontWeight.SemiBold, s, out bool _);
        foreach (int s in boldSizes) _ = Get(FontWeight.Bold, s, out bool _);
        foreach (int s in monoSizes) _ = Get(FontWeight.Mono, s, out bool _);
    }

    public static Font Get(FontWeight weight, float sizePx, out bool isCustom)
    {
        var font = Get(weight, sizePx, out FontMetricsInfo metrics);
        isCustom = metrics.IsCustom;
        return font;
    }

    public static Font Get(FontWeight weight, float sizePx, out FontMetricsInfo metrics)
    {
        if (!_initialized) Init();

        int size = Math.Clamp((int)MathF.Round(sizePx), 11, 48);
        var key = (weight, size);

        if (Cache.TryGetValue(key, out Font cached))
        {
            metrics = MetricsCache[key];
            return cached;
        }

        // 1) Custom TTF lokal jika tersedia (pakai 2x supersampling + mipmaps agar halus)
        string? customPath = CustomFontPaths.GetValueOrDefault(weight);
        if (!string.IsNullOrEmpty(customPath) && File.Exists(customPath))
        {
            Font custom = LoadCustomSupersampled(customPath, size, out FontMetricsInfo cm);
            if (custom.GlyphCount > 0 && custom.Texture.Id != 0)
            {
                Cache[key] = custom;
                MetricsCache[key] = cm;
                CustomFontsToUnload.Add(custom);
                metrics = cm;
                return custom;
            }
        }

        // 2) Native Windows GDI hinted atlas (tajam seperti aplikasi desktop modern)
        if (OperatingSystem.IsWindows() && GdiFamilies.TryGetValue(weight, out var gdiSpec))
        {
            string family = gdiSpec.family;
            int gdiWeight = gdiSpec.gdiWeight;
            if (weight == FontWeight.Bold && size >= 20 && family.StartsWith("Segoe UI Variable Text", StringComparison.Ordinal))
                family = "Segoe UI Variable Display";

            if (TryBuildGdiHintedFont(family, gdiWeight, size, out Font gdiFont, out FontMetricsInfo gm))
            {
                Cache[key] = gdiFont;
                MetricsCache[key] = gm;
                CustomFontsToUnload.Add(gdiFont);
                metrics = gm;
                return gdiFont;
            }
        }

        // 3) Fallback default Raylib
        Font fallback = Raylib.GetFontDefault();
        var fm = new FontMetricsInfo(size, size, (int)(size * 0.8f), (int)(size * 0.2f), 0, false, false);
        Cache[key] = fallback;
        MetricsCache[key] = fm;
        metrics = fm;
        return fallback;
    }

    public static FontMetricsInfo GetMetrics(FontWeight weight, float sizePx)
    {
        _ = Get(weight, sizePx, out FontMetricsInfo metrics);
        return metrics;
    }

    public static float GetOpticalBoxHeight(FontWeight weight, float sizePx)
    {
        var m = GetMetrics(weight, sizePx);
        return m.IsGdiHinted ? m.LineHeight : MathF.Round(sizePx);
    }

    /// <summary>
    /// Mengembalikan offset Y dari top kotak rect ke posisi gambar teks agar cap-height benar-benar di tengah vertikal.
    /// </summary>
    public static float GetVerticalCenterOffset(Rectangle rect, FontWeight weight, float sizePx)
    {
        var m = GetMetrics(weight, sizePx);
        if (m.IsGdiHinted)
        {
            // Area visual utama (cap-height s.d. baseline) berada di antara InternalLeading..Ascent
            float inkMid = (m.InternalLeading + m.Ascent) * 0.5f;
            return MathF.Round(rect.Y + rect.Height * 0.5f - inkMid);
        }
        return MathF.Round(rect.Y + (rect.Height - sizePx) * 0.5f);
    }

    public static void Unload()
    {
        foreach (Font f in CustomFontsToUnload)
            Raylib.UnloadFont(f);

        CustomFontsToUnload.Clear();
        Cache.Clear();
        MetricsCache.Clear();
        _initialized = false;
    }

    private static Font LoadCustomSupersampled(string path, int targetSize, out FontMetricsInfo metrics)
    {
        int loadSize = Math.Min(targetSize * 2, 72);
        string normalized = path.Replace('\\', '/');
        Font loaded = Raylib.LoadFontEx(normalized, loadSize, Codepoints, Codepoints.Length);
        if (loaded.GlyphCount > 0 && loaded.Texture.Id != 0)
        {
            Texture2D tex = loaded.Texture;
            Raylib.GenTextureMipmaps(ref tex);
            Raylib.SetTextureFilter(tex, TextureFilter.Trilinear);
            loaded.Texture = tex;
        }
        metrics = new FontMetricsInfo(
            loaded.BaseSize,
            (int)MathF.Round(targetSize * 1.25f),
            (int)MathF.Round(targetSize * 0.85f),
            (int)MathF.Round(targetSize * 0.2f),
            0,
            false,
            true);
        return loaded;
    }

    private static unsafe bool TryBuildGdiHintedFont(
        string familyName,
        int weight,
        int pixelHeight,
        out Font font,
        out FontMetricsInfo metrics)
    {
        font = default;
        metrics = default;

        IntPtr hdc = Gdi32.CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return false;

        IntPtr hFont = IntPtr.Zero;
        IntPtr oldFont = IntPtr.Zero;
        IntPtr hDib = IntPtr.Zero;
        IntPtr oldBmp = IntPtr.Zero;

        try
        {
            hFont = Gdi32.CreateFontW(
                -pixelHeight, // Nilai negatif = em-height tepat sesuai standar UI modern (CSS px)
                0, 0, 0,
                weight,
                0, 0, 0,
                Gdi32.DEFAULT_CHARSET,
                Gdi32.OUT_TT_PRECIS,
                Gdi32.CLIP_DEFAULT_PRECIS,
                Gdi32.CLEARTYPE_QUALITY,
                Gdi32.DEFAULT_PITCH | Gdi32.FF_DONTCARE,
                familyName);
            if (hFont == IntPtr.Zero) return false;

            oldFont = Gdi32.SelectObject(hdc, hFont);
            if (!Gdi32.GetTextMetricsW(hdc, out Gdi32.TEXTMETRICW tm)) return false;

            int lineHeight = tm.tmHeight;
            int cellH = lineHeight + MaxGlyphHeightMargin;
            int scratchW = Math.Max(pixelHeight * 3, 64);
            int scratchH = cellH + 4;

            var bmi = new Gdi32.BITMAPINFO
            {
                bmiHeader = new Gdi32.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Gdi32.BITMAPINFOHEADER>(),
                    biWidth = scratchW,
                    biHeight = -scratchH, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            hDib = Gdi32.CreateDIBSection(hdc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hDib == IntPtr.Zero || bitsPtr == IntPtr.Zero) return false;

            oldBmp = Gdi32.SelectObject(hdc, hDib);
            Gdi32.SetBkMode(hdc, Gdi32.TRANSPARENT);
            Gdi32.SetTextColor(hdc, 0x00FFFFFF); // Putih murni di atas hitam

            int count = Codepoints.Length;
            var glyphsTemp = new (int cp, int w, int h, int offsetX, int advanceX, byte[] alpha)[count];

            // 1) Rasterisasi setiap glyph via GDI & ekstrak grayscale alpha dari ClearType RGB
            int maxRowH = lineHeight;
            int totalArea = 0;

            for (int i = 0; i < count; i++)
            {
                int cp = Codepoints[i];
                char ch = (char)cp;

                int advX;
                int offX;
                int drawX;
                int gw;

                if (Gdi32.GetCharABCWidthsW(hdc, (uint)cp, (uint)cp, out Gdi32.ABC abc))
                {
                    advX = abc.abcA + (int)abc.abcB + abc.abcC;
                    if (cp == ' ' || abc.abcB == 0)
                    {
                        glyphsTemp[i] = (cp, 1, 1, 0, Math.Max(1, advX), Array.Empty<byte>());
                        continue;
                    }
                    // drawX = 1 - abcA membuat tepi kiri tinta selalu di piksel x=1 (baik abcA negatif, nol, maupun positif)
                    drawX = 1 - abc.abcA;
                    // +4 = 1px margin kiri + 3px margin kanan untuk pelebaran subpixel ClearType
                    gw = Math.Clamp((int)abc.abcB + 4, 1, scratchW - 2);
                    offX = abc.abcA - 1;
                }
                else
                {
                    string s = ch.ToString();
                    if (!Gdi32.GetTextExtentPoint32W(hdc, s, 1, out Gdi32.SIZE sz))
                    {
                        glyphsTemp[i] = (cp, 1, 1, 0, Math.Max(1, pixelHeight / 2), Array.Empty<byte>());
                        continue;
                    }
                    advX = Math.Max(1, sz.cx);
                    if (cp == ' ')
                    {
                        glyphsTemp[i] = (cp, 1, 1, 0, advX, Array.Empty<byte>());
                        continue;
                    }
                    drawX = 2;
                    gw = Math.Clamp(sz.cx + 4, 1, scratchW - 2);
                    offX = -2;
                }

                // Bersihkan buffer DIB ke hitam (0)
                int clearBytes = scratchW * scratchH * 4;
                new Span<byte>((void*)bitsPtr, clearBytes).Clear();

                Gdi32.TextOutW(hdc, drawX, 1, &ch, 1);
                Gdi32.GdiFlush();

                int gh = Math.Min(lineHeight + 2, scratchH - 1);
                var alpha = new byte[gw * gh];
                byte* src = (byte*)bitsPtr;

                for (int y = 0; y < gh; y++)
                {
                    byte* row = src + y * scratchW * 4;
                    int dstRow = y * gw;
                    for (int x = 0; x < gw; x++)
                    {
                        byte b = row[x * 4 + 0];
                        byte g = row[x * 4 + 1];
                        byte r = row[x * 4 + 2];
                        if (r == 0 && g == 0 && b == 0)
                        {
                            alpha[dstRow + x] = 0;
                            continue;
                        }
                        // Gabungkan 3 subpixel ClearType menjadi alpha grayscale super halus + sedikit gamma boost untuk tema gelap
                        float luma = (0.2126f * r + 0.7152f * g + 0.0722f * b) / 255f;
                        float boosted = MathF.Pow(Math.Clamp(luma, 0f, 1f), 0.86f);
                        alpha[dstRow + x] = (byte)Math.Clamp((int)MathF.Round(boosted * 255f), 0, 255);
                    }
                }

                glyphsTemp[i] = (cp, gw, gh, offX, Math.Max(1, advX), alpha);
                if (gh > maxRowH) maxRowH = gh;
                totalArea += (gw + AtlasPadding) * (gh + AtlasPadding);
            }

            // 2) Packing ke atlas RGBA putih+alpha
            int atlasW = pixelHeight >= 26 ? 1024 : 512;
            int packX = AtlasPadding;
            int packY = AtlasPadding;
            int rowH = 0;
            var rects = new Rectangle[count];

            for (int i = 0; i < count; i++)
            {
                int gw = glyphsTemp[i].w;
                int gh = glyphsTemp[i].h;
                if (packX + gw + AtlasPadding > atlasW)
                {
                    packX = AtlasPadding;
                    packY += rowH + AtlasPadding;
                    rowH = 0;
                }
                rects[i] = new Rectangle(packX, packY, gw, gh);
                packX += gw + AtlasPadding;
                if (gh > rowH) rowH = gh;
            }

            int rawAtlasH = packY + rowH + AtlasPadding;
            int atlasH = Math.Max(64, ((rawAtlasH + 15) / 16) * 16);
            int totalBytes = atlasW * atlasH * 4;
            byte[] atlasPixels = new byte[totalBytes];

            for (int i = 0; i < count; i++)
            {
                var g = glyphsTemp[i];
                if (g.alpha.Length == 0) continue;

                int rx = (int)rects[i].X;
                int ry = (int)rects[i].Y;
                for (int y = 0; y < g.h; y++)
                {
                    int srcIdx = y * g.w;
                    int dstIdx = ((ry + y) * atlasW + rx) * 4;
                    for (int x = 0; x < g.w; x++)
                    {
                        byte a = g.alpha[srcIdx + x];
                        if (a == 0) continue;
                        atlasPixels[dstIdx + x * 4 + 0] = 255;
                        atlasPixels[dstIdx + x * 4 + 1] = 255;
                        atlasPixels[dstIdx + x * 4 + 2] = 255;
                        atlasPixels[dstIdx + x * 4 + 3] = a;
                    }
                }
            }

            // 3) Upload ke GPU sebagai Texture2D + bangun struct Font Raylib
            Texture2D texture;
            fixed (byte* pxPtr = atlasPixels)
            {
                var img = new Image
                {
                    Data = pxPtr,
                    Width = atlasW,
                    Height = atlasH,
                    Mipmaps = 1,
                    Format = PixelFormat.UncompressedR8G8B8A8
                };
                texture = Raylib.LoadTextureFromImage(img);
            }

            if (texture.Id == 0) return false;
            // Point filter pada koordinat integer = teks 1:1 tajam bebas blur!
            Raylib.SetTextureFilter(texture, TextureFilter.Point);

            Rectangle* recsPtr = (Rectangle*)Raylib.MemAlloc((uint)(count * sizeof(Rectangle)));
            GlyphInfo* glyphsPtr = (GlyphInfo*)Raylib.MemAlloc((uint)(count * sizeof(GlyphInfo)));

            for (int i = 0; i < count; i++)
            {
                recsPtr[i] = rects[i];
                glyphsPtr[i] = new GlyphInfo
                {
                    Value = glyphsTemp[i].cp,
                    OffsetX = glyphsTemp[i].offsetX,
                    OffsetY = -1, // Kompensasi margin 1px atas saat rasterisasi
                    AdvanceX = glyphsTemp[i].advanceX,
                    Image = default
                };
            }

            font = new Font
            {
                BaseSize = pixelHeight,
                GlyphCount = count,
                GlyphPadding = AtlasPadding,
                Texture = texture,
                Recs = recsPtr,
                Glyphs = glyphsPtr
            };

            metrics = new FontMetricsInfo(
                pixelHeight,
                tm.tmHeight,
                tm.tmAscent,
                tm.tmDescent,
                tm.tmInternalLeading,
                true,
                true);
            return true;
        }
        finally
        {
            if (oldBmp != IntPtr.Zero) Gdi32.SelectObject(hdc, oldBmp);
            if (hDib != IntPtr.Zero) Gdi32.DeleteObject(hDib);
            if (oldFont != IntPtr.Zero) Gdi32.SelectObject(hdc, oldFont);
            if (hFont != IntPtr.Zero) Gdi32.DeleteObject(hFont);
            Gdi32.DeleteDC(hdc);
        }
    }

    private static (string family, int weight) ResolveGdiFamily(params (string family, int weight)[] candidates)
    {
        if (!OperatingSystem.IsWindows()) return candidates[0];

        IntPtr hdc = Gdi32.CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return candidates[0];

        try
        {
            char[] faceBuf = new char[64];
            foreach (var c in candidates)
            {
                IntPtr hFont = Gdi32.CreateFontW(
                    -16, 0, 0, 0, c.weight, 0, 0, 0,
                    Gdi32.DEFAULT_CHARSET, Gdi32.OUT_TT_PRECIS, Gdi32.CLIP_DEFAULT_PRECIS,
                    Gdi32.CLEARTYPE_QUALITY, Gdi32.DEFAULT_PITCH | Gdi32.FF_DONTCARE, c.family);
                if (hFont == IntPtr.Zero) continue;

                IntPtr old = Gdi32.SelectObject(hdc, hFont);
                int len = Gdi32.GetTextFaceW(hdc, faceBuf.Length, faceBuf);
                Gdi32.SelectObject(hdc, old);
                Gdi32.DeleteObject(hFont);

                if (len > 0)
                {
                    string resolved = new string(faceBuf, 0, len).TrimEnd('\0');
                    if (resolved.Equals(c.family, StringComparison.OrdinalIgnoreCase))
                        return c;
                }
            }
        }
        finally
        {
            Gdi32.DeleteDC(hdc);
        }
        return candidates[^1];
    }

    private static string? FindFirstExisting(params string?[] candidates)
    {
        foreach (string? p in candidates)
        {
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                return p;
        }
        return null;
    }

    private static int[] BuildCodepoints()
    {
        var list = new List<int>(112);
        for (int cp = 32; cp <= 126; cp++)
            list.Add(cp);

        list.Add(176);  // °
        list.Add(177);  // ±
        list.Add(183);  // ·
        list.Add(215);  // ×
        list.Add(8211); // –
        list.Add(8212); // —
        list.Add(8226); // •
        list.Add(8592); // ←
        list.Add(8593); // ↑
        list.Add(8594); // →
        list.Add(8595); // ↓
        list.Add(8804); // ≤
        list.Add(8805); // ≥
        return list.ToArray();
    }

    private static class Gdi32
    {
        public const int FW_NORMAL = 400;
        public const int FW_SEMIBOLD = 600;
        public const int FW_BOLD = 700;
        public const uint DEFAULT_CHARSET = 1;
        public const uint OUT_TT_PRECIS = 4;
        public const uint CLIP_DEFAULT_PRECIS = 0;
        public const uint CLEARTYPE_QUALITY = 5;
        public const uint DEFAULT_PITCH = 0;
        public const uint FF_DONTCARE = 0;
        public const int TRANSPARENT = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct TEXTMETRICW
        {
            public int tmHeight;
            public int tmAscent;
            public int tmDescent;
            public int tmInternalLeading;
            public int tmExternalLeading;
            public int tmAveCharWidth;
            public int tmMaxCharWidth;
            public int tmWeight;
            public int tmOverhang;
            public int tmDigitizedAspectX;
            public int tmDigitizedAspectY;
            public char tmFirstChar;
            public char tmLastChar;
            public char tmDefaultChar;
            public char tmBreakChar;
            public byte tmItalic;
            public byte tmUnderlined;
            public byte tmStruckOut;
            public byte tmPitchAndFamily;
            public byte tmCharSet;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ABC
        {
            public int abcA;
            public uint abcB;
            public int abcC;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFontW(
            int cHeight, int cWidth, int cEscapement, int cOrientation,
            int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut,
            uint iCharSet, uint iOutPrecision, uint iClipPrecision,
            uint iQuality, uint iPitchAndFamily, string pszFaceName);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr ho);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetTextMetricsW(IntPtr hdc, out TEXTMETRICW lptm);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetTextFaceW(IntPtr hdc, int c, [Out] char[] lpName);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(
            IntPtr hdc, ref BITMAPINFO pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        [DllImport("gdi32.dll")]
        public static extern int SetBkMode(IntPtr hdc, int mode);

        [DllImport("gdi32.dll")]
        public static extern uint SetTextColor(IntPtr hdc, uint color);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetCharABCWidthsW(IntPtr hdc, uint wFirst, uint wLast, out ABC lpABC);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetTextExtentPoint32W(IntPtr hdc, string lpString, int c, out SIZE psizl);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern unsafe bool TextOutW(IntPtr hdc, int x, int y, char* lpString, int c);

        [DllImport("gdi32.dll")]
        public static extern bool GdiFlush();
    }
}
