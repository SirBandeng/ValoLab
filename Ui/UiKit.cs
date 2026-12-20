using System;
using System.Numerics;
using Raylib_cs;

namespace ValoLab.Ui;

public enum NavIcon
{
    Grid,
    Plus,
    History,
    Sliders
}

public static class UiTheme
{
    // Palet gelap low-glare modern slate (kontras nyaman, tanpa silau)
    public static readonly Color Bg = new((byte)12, (byte)16, (byte)23, (byte)255);
    public static readonly Color Sidebar = new((byte)9, (byte)12, (byte)18, (byte)255);
    public static readonly Color Card = new((byte)19, (byte)24, (byte)35, (byte)255);
    public static readonly Color CardAlt = new((byte)26, (byte)34, (byte)49, (byte)255);
    public static readonly Color Hover = new((byte)34, (byte)44, (byte)64, (byte)255);
    public static readonly Color Border = new((byte)37, (byte)48, (byte)68, (byte)255);
    public static readonly Color BorderBright = new((byte)56, (byte)72, (byte)100, (byte)255);
    public static readonly Color Divider = new((byte)29, (byte)38, (byte)55, (byte)255);
    public static readonly Color InputBg = new((byte)15, (byte)20, (byte)30, (byte)255);

    public static readonly Color Teal = new((byte)79, (byte)216, (byte)201, (byte)255);
    public static readonly Color TealHover = new((byte)106, (byte)228, (byte)215, (byte)255);
    public static readonly Color TealPressed = new((byte)62, (byte)194, (byte)180, (byte)255);
    public static readonly Color TealSoft = new((byte)19, (byte)44, (byte)49, (byte)255);
    public static readonly Color PrimaryText = new((byte)8, (byte)24, (byte)26, (byte)255);

    public static readonly Color Green = new((byte)88, (byte)224, (byte)163, (byte)255);
    public static readonly Color GreenSoft = new((byte)17, (byte)46, (byte)38, (byte)255);
    public static readonly Color Yellow = new((byte)240, (byte)185, (byte)99, (byte)255);
    public static readonly Color YellowSoft = new((byte)49, (byte)37, (byte)20, (byte)255);
    public static readonly Color Red = new((byte)242, (byte)134, (byte)138, (byte)255);
    public static readonly Color RedSoft = new((byte)52, (byte)25, (byte)30, (byte)255);

    public static readonly Color Text = new((byte)234, (byte)240, (byte)248, (byte)255);
    public static readonly Color Muted = new((byte)156, (byte)172, (byte)196, (byte)255);
    public static readonly Color Dim = new((byte)112, (byte)131, (byte)158, (byte)255);

    public static readonly Color Backdrop = new((byte)7, (byte)10, (byte)16, (byte)210);
    public static readonly Color HudBg = new((byte)13, (byte)18, (byte)27, (byte)228);
}

public static class UiKit
{
    private static MouseCursor _requestedCursor = MouseCursor.Default;

    public static void BeginUiFrame()
        => _requestedCursor = MouseCursor.Default;

    public static void RequestCursor(MouseCursor cursor)
    {
        if (cursor == MouseCursor.IBeam)
            _requestedCursor = MouseCursor.IBeam;
        else if (_requestedCursor != MouseCursor.IBeam && cursor == MouseCursor.PointingHand)
            _requestedCursor = MouseCursor.PointingHand;
    }

    public static void ApplyUiCursor()
        => Raylib.SetMouseCursor(_requestedCursor);

    public static Color WithAlpha(Color c, byte alpha) => new(c.R, c.G, c.B, alpha);

    // -------------------------------------------------------------------------
    // Primitif kartu, bayangan, progress bar & garis
    // -------------------------------------------------------------------------

    public static void DrawRoundedRectPx(Rectangle rect, float radiusPx, Color color, int segments = 12)
    {
        if (rect.Width <= 0f || rect.Height <= 0f) return;
        float minSide = MathF.Min(rect.Width, rect.Height);
        if (minSide <= 1f) return;
        float roundness = Math.Clamp((radiusPx * 2f) / minSide, 0f, 1f);
        Raylib.DrawRectangleRounded(rect, roundness, segments, color);
    }

    public static void DrawSoftShadow(Rectangle rect, float radiusPx = 12f, byte alpha = 70)
    {
        var far = new Rectangle(rect.X - 4f, rect.Y + 6f, rect.Width + 8f, rect.Height + 8f);
        DrawRoundedRectPx(far, radiusPx + 4f, new Color((byte)0, (byte)0, (byte)0, (byte)(alpha / 3)));
        var mid = new Rectangle(rect.X - 1f, rect.Y + 3f, rect.Width + 2f, rect.Height + 3f);
        DrawRoundedRectPx(mid, radiusPx + 1f, new Color((byte)0, (byte)0, (byte)0, (byte)(alpha * 2 / 3)));
    }

    public static void DrawCard(Rectangle rect, Color fill, Color border, float radiusPx = 12f, float borderPx = 1f)
    {
        DrawRoundedRectPx(rect, radiusPx, border);
        var inner = new Rectangle(
            rect.X + borderPx,
            rect.Y + borderPx,
            rect.Width - borderPx * 2f,
            rect.Height - borderPx * 2f);
        DrawRoundedRectPx(inner, MathF.Max(1f, radiusPx - borderPx), fill);
    }

    public static void DrawCardElevated(Rectangle rect, Color fill, Color border, float radiusPx = 12f)
    {
        DrawSoftShadow(rect, radiusPx, 65);
        DrawCard(rect, fill, border, radiusPx);
        // Highlight hairline tipis di tepi atas untuk kedalaman halus
        float inset = MathF.Max(radiusPx, 10f);
        if (rect.Width > inset * 2f)
        {
            Raylib.DrawLineEx(
                new Vector2(rect.X + inset, rect.Y + 1.2f),
                new Vector2(rect.X + rect.Width - inset, rect.Y + 1.2f),
                1f,
                new Color((byte)255, (byte)255, (byte)255, (byte)16));
        }
    }

    public static void DrawAccentStripTop(Rectangle rect, Color accent, float heightPx = 3f, float insetPx = 16f)
    {
        if (rect.Width <= insetPx * 2f) return;
        DrawRoundedRectPx(new Rectangle(rect.X + insetPx, rect.Y + 1f, rect.Width - insetPx * 2f, heightPx), heightPx * 0.5f, accent);
    }

    public static void DrawDividerH(float x, float y, float width, Color? color = null)
        => Raylib.DrawLineEx(new Vector2(MathF.Round(x), MathF.Round(y)), new Vector2(MathF.Round(x + width), MathF.Round(y)), 1f, color ?? UiTheme.Divider);

    public static void DrawProgressBar(Rectangle rect, float ratio, Color fillCol, Color trackCol)
    {
        float clamped = Math.Clamp(ratio, 0f, 1f);
        float radius = rect.Height * 0.5f;
        DrawRoundedRectPx(rect, radius, trackCol);
        if (clamped > 0.005f)
        {
            float w = MathF.Max(rect.Height, rect.Width * clamped);
            w = MathF.Min(w, rect.Width);
            DrawRoundedRectPx(new Rectangle(rect.X, rect.Y, w, rect.Height), radius, fillCol);
        }
    }

    public static void DrawDashedLineH(float x1, float x2, float y, float thick, Color color, float dash = 6f, float gap = 5f)
    {
        float x = x1;
        while (x < x2)
        {
            float segEnd = MathF.Min(x + dash, x2);
            Raylib.DrawLineEx(new Vector2(x, y), new Vector2(segEnd, y), thick, color);
            x += dash + gap;
        }
    }

    // -------------------------------------------------------------------------
    // Tipografi tajam (UiFonts + alignment optikal)
    // -------------------------------------------------------------------------

    public static void DrawText(
        string text,
        float x,
        float y,
        float size,
        Color color,
        FontWeight weight = FontWeight.Regular,
        float spacing = 0f)
    {
        if (string.IsNullOrEmpty(text)) return;
        Font font = UiFonts.Get(weight, size, out bool isCustom);
        float drawSize = MathF.Round(size);
        float useSpacing = isCustom ? spacing : MathF.Max(1f, drawSize * 0.08f);
        Raylib.DrawTextEx(font, text, new Vector2(MathF.Round(x), MathF.Round(y)), drawSize, useSpacing, color);
    }

    public static Vector2 MeasureText(
        string text,
        float size,
        FontWeight weight = FontWeight.Regular,
        float spacing = 0f)
    {
        if (string.IsNullOrEmpty(text)) return Vector2.Zero;
        Font font = UiFonts.Get(weight, size, out bool isCustom);
        float drawSize = MathF.Round(size);
        float useSpacing = isCustom ? spacing : MathF.Max(1f, drawSize * 0.08f);
        return Raylib.MeasureTextEx(font, text, drawSize, useSpacing);
    }

    public static void DrawTextCentered(
        string text,
        Rectangle rect,
        float size,
        Color color,
        FontWeight weight = FontWeight.SemiBold,
        float spacing = 0f)
    {
        if (string.IsNullOrEmpty(text)) return;
        Vector2 m = MeasureText(text, size, weight, spacing);
        float tx = MathF.Round(rect.X + (rect.Width - m.X) * 0.5f);
        float ty = UiFonts.GetVerticalCenterOffset(rect, weight, size);
        DrawText(text, tx, ty, size, color, weight, spacing);
    }

    public static void DrawTextRight(
        string text,
        float rightX,
        float y,
        float size,
        Color color,
        FontWeight weight = FontWeight.Regular,
        float spacing = 0f)
    {
        Vector2 m = MeasureText(text, size, weight, spacing);
        DrawText(text, MathF.Round(rightX - m.X), MathF.Round(y), size, color, weight, spacing);
    }

    public static void DrawTextMiddleLeft(
        string text,
        float x,
        Rectangle rowRect,
        float size,
        Color color,
        FontWeight weight = FontWeight.Regular,
        float spacing = 0f)
    {
        float ty = UiFonts.GetVerticalCenterOffset(rowRect, weight, size);
        DrawText(text, x, ty, size, color, weight, spacing);
    }

    public static void DrawTextMiddleRight(
        string text,
        float rightX,
        Rectangle rowRect,
        float size,
        Color color,
        FontWeight weight = FontWeight.Regular,
        float spacing = 0f)
    {
        float ty = UiFonts.GetVerticalCenterOffset(rowRect, weight, size);
        DrawTextRight(text, rightX, ty, size, color, weight, spacing);
    }

    public static string TruncateToWidth(
        string text,
        float size,
        float maxWidth,
        FontWeight weight = FontWeight.Regular,
        float spacing = 0f)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (MeasureText(text, size, weight, spacing).X <= maxWidth) return text;

        const string ellipsis = "...";
        int len = text.Length;
        while (len > 0)
        {
            string candidate = text[..len] + ellipsis;
            if (MeasureText(candidate, size, weight, spacing).X <= maxWidth)
                return candidate;
            len--;
        }
        return "";
    }

    /// <summary>
    /// Membungkus teks panjang secara rapi mengikuti lebar maksimum dan mengembalikan posisi Y akhir.
    /// </summary>
    public static float DrawWrappedText(
        string text,
        float x,
        float y,
        float maxWidth,
        float size,
        float lineHeight,
        Color color,
        FontWeight weight = FontWeight.Regular,
        int maxLines = 4)
    {
        if (string.IsNullOrWhiteSpace(text)) return y;

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string line = "";
        int lineCount = 0;

        for (int i = 0; i < words.Length; i++)
        {
            string word = words[i];
            string candidate = line.Length == 0 ? word : $"{line} {word}";
            if (MeasureText(candidate, size, weight).X <= maxWidth || line.Length == 0)
            {
                line = candidate;
            }
            else
            {
                DrawText(line, x, y, size, color, weight);
                y += lineHeight;
                lineCount++;
                if (lineCount >= maxLines - 1)
                {
                    string rest = string.Join(' ', words[i..]);
                    DrawText(TruncateToWidth(rest, size, maxWidth, weight), x, y, size, color, weight);
                    return y + lineHeight;
                }
                line = word;
            }
        }

        if (line.Length > 0)
        {
            DrawText(line, x, y, size, color, weight);
            y += lineHeight;
        }

        return y;
    }

    // -------------------------------------------------------------------------
    // Kontrol interaktif
    // -------------------------------------------------------------------------

    public static bool IsHovered(Rectangle rect)
        => Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), rect);

    public static bool DrawButton(
        Rectangle rect,
        string label,
        Color bg,
        Color hoverBg,
        Color border,
        Color textCol,
        float fontSize = 14f,
        float radiusPx = 9f,
        FontWeight weight = FontWeight.SemiBold)
    {
        bool hovered = IsHovered(rect);
        bool down = hovered && Raylib.IsMouseButtonDown(MouseButton.Left);
        if (hovered) RequestCursor(MouseCursor.PointingHand);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        Color fill = down ? bg : (hovered ? hoverBg : bg);
        Color bdr = hovered ? WithAlpha(textCol, 165) : border;
        DrawCard(rect, fill, bdr, radiusPx);
        DrawTextCentered(label, down ? new Rectangle(rect.X, rect.Y + 1f, rect.Width, rect.Height) : rect, fontSize, textCol, weight);
        return clicked;
    }

    public static bool DrawPrimaryButton(Rectangle rect, string label, float fontSize = 14f, float radiusPx = 9f)
    {
        bool hovered = IsHovered(rect);
        bool down = hovered && Raylib.IsMouseButtonDown(MouseButton.Left);
        if (hovered) RequestCursor(MouseCursor.PointingHand);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        Color fill = down ? UiTheme.TealPressed : (hovered ? UiTheme.TealHover : UiTheme.Teal);
        DrawRoundedRectPx(rect, radiusPx, fill);
        if (!down)
        {
            float inset = MathF.Max(radiusPx, 8f);
            if (rect.Width > inset * 2f)
                Raylib.DrawLineEx(
                    new Vector2(rect.X + inset, rect.Y + 1.2f),
                    new Vector2(rect.X + rect.Width - inset, rect.Y + 1.2f),
                    1f,
                    new Color((byte)255, (byte)255, (byte)255, (byte)75));
        }
        DrawTextCentered(label, down ? new Rectangle(rect.X, rect.Y + 1f, rect.Width, rect.Height) : rect, fontSize, UiTheme.PrimaryText, FontWeight.Bold);
        return clicked;
    }

    public static bool DrawNavButton(Rectangle rect, string label, NavIcon icon, bool active)
    {
        bool hovered = IsHovered(rect);
        if (hovered) RequestCursor(MouseCursor.PointingHand);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        Color bg = active ? UiTheme.TealSoft : (hovered ? UiTheme.CardAlt : UiTheme.Sidebar);
        Color border = active ? WithAlpha(UiTheme.Teal, 105) : (hovered ? UiTheme.Border : UiTheme.Sidebar);
        Color textCol = active ? UiTheme.Teal : (hovered ? UiTheme.Text : UiTheme.Muted);

        DrawCard(rect, bg, border, 9f);
        if (active)
            DrawRoundedRectPx(new Rectangle(rect.X + 4f, rect.Y + 10f, 3f, rect.Height - 20f), 1.5f, UiTheme.Teal);

        DrawNavIcon(icon, rect.X + 18f, rect.Y + (rect.Height - 14f) * 0.5f, textCol);
        DrawTextMiddleLeft(label, rect.X + 42f, rect, 14f, textCol, active ? FontWeight.SemiBold : FontWeight.Regular);
        return clicked;
    }

    public static bool DrawQuickModeButton(Rectangle rect, string label, Color dotColor, bool highlight = false)
    {
        bool hovered = IsHovered(rect);
        if (hovered) RequestCursor(MouseCursor.PointingHand);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        Color bg = highlight
            ? (hovered ? new Color((byte)27, (byte)58, (byte)64, (byte)255) : UiTheme.TealSoft)
            : (hovered ? UiTheme.CardAlt : UiTheme.Card);
        Color border = highlight ? WithAlpha(UiTheme.Teal, 180) : (hovered ? UiTheme.BorderBright : UiTheme.Border);
        Color txt = highlight ? UiTheme.Teal : (hovered ? UiTheme.Text : UiTheme.Muted);

        DrawCard(rect, bg, border, 9f);
        Raylib.DrawCircleV(new Vector2(rect.X + 16f, rect.Y + rect.Height * 0.5f), 4f, dotColor);
        DrawTextMiddleLeft(label, rect.X + 30f, rect, 13.5f, txt, FontWeight.SemiBold);
        return clicked;
    }

    public static bool DrawPill(
        Rectangle rect,
        string label,
        bool selected,
        Color accent,
        Color softBg,
        float fontSize = 13f)
    {
        bool hovered = IsHovered(rect);
        if (hovered) RequestCursor(MouseCursor.PointingHand);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        Color bg = selected ? softBg : (hovered ? UiTheme.Hover : UiTheme.InputBg);
        Color border = selected ? accent : (hovered ? UiTheme.BorderBright : UiTheme.Border);
        Color txt = selected ? accent : (hovered ? UiTheme.Text : UiTheme.Muted);

        DrawCard(rect, bg, border, 8f);
        DrawTextCentered(label, rect, fontSize, txt, selected ? FontWeight.SemiBold : FontWeight.Regular);
        return clicked;
    }

    public static void DrawBadge(
        float x,
        float y,
        string label,
        Color textCol,
        Color bgCol,
        float fontSize = 11f,
        FontWeight weight = FontWeight.SemiBold,
        float heightPx = 22f)
    {
        Vector2 m = MeasureText(label, fontSize, weight, 0.3f);
        var rect = new Rectangle(MathF.Round(x), MathF.Round(y), MathF.Round(m.X + 18f), MathF.Round(heightPx));
        DrawRoundedRectPx(rect, heightPx * 0.5f, bgCol);
        DrawTextCentered(label, rect, fontSize, textCol, weight, 0.3f);
    }

    public static float MeasureBadgeWidth(string label, float fontSize = 11f, FontWeight weight = FontWeight.SemiBold)
        => MathF.Round(MeasureText(label, fontSize, weight, 0.3f).X + 18f);

    public static float DrawKeyHint(float x, float y, string keyLabel, string actionLabel)
    {
        Vector2 km = MeasureText(keyLabel, 11.5f, FontWeight.Mono);
        float kw = MathF.Round(km.X + 14f);
        var kRect = new Rectangle(MathF.Round(x), MathF.Round(y), kw, 22f);
        DrawCard(kRect, UiTheme.CardAlt, UiTheme.BorderBright, 5f);
        DrawTextCentered(keyLabel, kRect, 11.5f, UiTheme.Text, FontWeight.Mono);

        Vector2 am = MeasureText(actionLabel, 12.5f, FontWeight.Regular);
        float ty = UiFonts.GetVerticalCenterOffset(kRect, FontWeight.Regular, 12.5f);
        DrawText(actionLabel, x + kw + 7f, ty, 12.5f, UiTheme.Muted, FontWeight.Regular);
        return x + kw + 7f + am.X + 18f;
    }

    public static void DrawKeyHintBar(float startX, float y, params (string key, string label)[] hints)
    {
        float x = startX;
        foreach (var (k, l) in hints)
            x = DrawKeyHint(x, y, k, l);
    }

    public static void DrawToast(float centerX, float bottomY, string text, Color accent)
    {
        if (string.IsNullOrEmpty(text)) return;
        Vector2 tm = MeasureText(text, 13.5f, FontWeight.SemiBold);
        float tw = tm.X + 40f;
        var tr = new Rectangle(MathF.Round(centerX - tw * 0.5f), MathF.Round(bottomY - 40f), MathF.Round(tw), 40f);
        DrawSoftShadow(tr, 10f, 90);
        DrawCard(tr, UiTheme.CardAlt, accent, 10f);
        DrawTextCentered(text, tr, 13.5f, accent, FontWeight.SemiBold);
    }

    private static void DrawNavIcon(NavIcon icon, float x, float y, Color col)
    {
        switch (icon)
        {
            case NavIcon.Grid:
                DrawRoundedRectPx(new Rectangle(x, y, 6f, 6f), 1.5f, col);
                DrawRoundedRectPx(new Rectangle(x + 8f, y, 6f, 6f), 1.5f, col);
                DrawRoundedRectPx(new Rectangle(x, y + 8f, 6f, 6f), 1.5f, col);
                DrawRoundedRectPx(new Rectangle(x + 8f, y + 8f, 6f, 6f), 1.5f, col);
                break;
            case NavIcon.Plus:
                DrawRoundedRectPx(new Rectangle(x + 6f, y + 1f, 2f, 12f), 1f, col);
                DrawRoundedRectPx(new Rectangle(x + 1f, y + 6f, 12f, 2f), 1f, col);
                break;
            case NavIcon.History:
                DrawRoundedRectPx(new Rectangle(x + 1f, y + 7f, 3f, 7f), 1f, col);
                DrawRoundedRectPx(new Rectangle(x + 6f, y + 2f, 3f, 12f), 1f, col);
                DrawRoundedRectPx(new Rectangle(x + 11f, y + 5f, 3f, 9f), 1f, col);
                break;
            case NavIcon.Sliders:
                Raylib.DrawLineEx(new Vector2(x, y + 3f), new Vector2(x + 14f, y + 3f), 1.6f, col);
                Raylib.DrawCircleV(new Vector2(x + 5f, y + 3f), 2.5f, col);
                Raylib.DrawLineEx(new Vector2(x, y + 11f), new Vector2(x + 14f, y + 11f), 1.6f, col);
                Raylib.DrawCircleV(new Vector2(x + 10f, y + 11f), 2.5f, col);
                break;
        }
    }
}
