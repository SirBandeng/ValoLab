using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Raylib_cs;
using ValoLab.Calibration;
using ValoLab.Audio;
using ValoLab.Core;
using ValoLab.Data;
using ValoLab.Gamesense;
using ValoLab.Ui;

namespace ValoLab.Dashboard;

public enum DashboardTab
{
    Overview,
    LogMatch,
    History,
    Profile
}

public enum DashboardAction
{
    None,
    OpenReadiness,
    OpenCalibration,
    OpenAimDrill,
    OpenRulerTest,
    OpenMovement,
    OpenGamesense,
    ToggleFullscreen,
    ToggleFps,
    ToggleInput
}

public sealed class DashboardScreen
{
    private enum TextField { None, Kills, Deaths, Assists, HsPct, Note }
    private enum HistoryTab { Readiness, Movement, Quiz, Replay, Calibration }

    private static readonly Color ColMovement = new((byte)115, (byte)188, (byte)255, (byte)255);

    private readonly SessionConfig _config;
    private readonly ValoLabDb _db;
    private readonly MusicManager _music;

    private DashboardTab _activeTab = DashboardTab.Overview;
    private HistoryTab _historyTab = HistoryTab.Readiness;
    private int _scrollOffset;
    private string _toastText = "";
    private Color _toastColor = UiTheme.Teal;
    private float _toastTimer;

    // Cache SQLite
    private List<ReadinessRecord> _readiness = new();
    private List<MatchLogRecord> _matches = new();
    private List<MovementSessionRecord> _movements = new();
    private List<GamesenseQuizRecord> _quizSessions = new();
    private List<ReplayReviewRecord> _replayReviews = new();
    private List<CalibrationDayRecord> _calibrations = new();
    private List<AnchorAggregateRow> _anchorRows = new();
    private int _calDistinctDays;

    // Form Log Match
    private string _formResult = "WIN";
    private int _kills = 16;
    private int _deaths = 13;
    private int _assists = 5;
    private int _hsPct = 22;
    private int _formMood = 3;
    private string _formCause = DeathCauses.All[0];
    private string _formNote = "";
    private TextField _activeField = TextField.None;
    private bool _confirmDeleteLast;
    private float _confirmDeleteTimer;

    public bool IsTypingText => _activeTab == DashboardTab.LogMatch && _activeField != TextField.None;

    public DashboardScreen(SessionConfig config, ValoLabDb db, MusicManager music)
    {
        _config = config;
        _db = db;
        _music = music;
        RefreshData();
        if (_db.MigratedCalibrationCount > 0)
            ShowToast($"Migrasi otomatis: {_db.MigratedCalibrationCount} sesi M3 masuk valolab.db", UiTheme.Green);
    }

    public void RefreshData()
    {
        _readiness = _db.GetReadinessRecords(120);
        _matches = _db.GetMatchLogs(200);
        _movements = _db.GetMovementSessions(100);
        _quizSessions = _db.GetGamesenseQuizSessions(100);
        _replayReviews = _db.GetReplayReviews(150);
        _calibrations = _db.GetCalibrationSessions();
        _calDistinctDays = _db.GetCalibrationDistinctDays(_calibrations);
        _anchorRows = _db.BuildAnchorAggregates(_config.EffectiveDpi, _calibrations);
    }

    public void ShowToast(string msg, Color color)
    {
        _toastText = msg;
        _toastColor = color;
        _toastTimer = 3.2f;
    }

    public DashboardAction UpdateAndRender(
        int w, int h, int fps,
        bool isFullscreen, bool unlimitedFps,
        bool usingWin32Raw, bool rawAttached)
    {
        float dt = Raylib.GetFrameTime();
        if (_toastTimer > 0f) _toastTimer = MathF.Max(0f, _toastTimer - dt);
        if (_confirmDeleteTimer > 0f)
        {
            _confirmDeleteTimer -= dt;
            if (_confirmDeleteTimer <= 0f) _confirmDeleteLast = false;
        }

        if (_activeTab == DashboardTab.LogMatch)
            HandleFormTyping();

        if (_activeTab == DashboardTab.History || _activeTab == DashboardTab.LogMatch)
        {
            float wheel = Raylib.GetMouseWheelMove();
            if (MathF.Abs(wheel) > 0.01f)
                _scrollOffset = Math.Max(0, _scrollOffset - (int)MathF.Sign(wheel));
        }

        DashboardAction action = DashboardAction.None;
        Raylib.ClearBackground(UiTheme.Bg);

        const float sideW = 234f;
        action = Combine(action, DrawSidebar(sideW, h, fps, isFullscreen));

        float cx = sideW + 28f;
        float cw = MathF.Max(640f, w - sideW - 56f);

        action = _activeTab switch
        {
            DashboardTab.Overview => Combine(action, DrawOverview(cx, cw, h)),
            DashboardTab.LogMatch => Combine(action, DrawLogMatchTab(cx, cw, h)),
            DashboardTab.History => Combine(action, DrawHistoryTab(cx, cw, h)),
            DashboardTab.Profile => Combine(action, DrawProfileTab(cx, cw, h, isFullscreen, unlimitedFps, usingWin32Raw, rawAttached)),
            _ => action
        };

        if (_toastTimer > 0f && !string.IsNullOrEmpty(_toastText))
            UiKit.DrawToast(sideW + (w - sideW) * 0.5f, h - 18f, _toastText, _toastColor);

        return action;
    }

    private DashboardAction DrawSidebar(float sideW, int h, int fps, bool isFullscreen)
    {
        var action = DashboardAction.None;
        Raylib.DrawRectangle(0, 0, (int)sideW, h, UiTheme.Sidebar);
        Raylib.DrawLine((int)sideW, 0, (int)sideW, h, UiTheme.Divider);

        // Brand mark
        var logoMark = new Rectangle(18f, 20f, 36f, 36f);
        UiKit.DrawCard(logoMark, UiTheme.TealSoft, UiKit.WithAlpha(UiTheme.Teal, 190), 10f);
        UiKit.DrawTextCentered("V", logoMark, 20f, UiTheme.Teal, FontWeight.Bold);
        UiKit.DrawText("ValoLab", 64f, 18f, 20f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText("Aim & Readiness", 64f, 41f, 12f, UiTheme.Dim, FontWeight.Regular);

        float y = 80f;
        UiKit.DrawText("MENU", 20f, y, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.7f);
        y += 18f;
        if (UiKit.DrawNavButton(new Rectangle(14f, y, sideW - 28f, 36f), "Overview", NavIcon.Grid, _activeTab == DashboardTab.Overview))
            SwitchTab(DashboardTab.Overview);
        y += 40f;
        if (UiKit.DrawNavButton(new Rectangle(14f, y, sideW - 28f, 36f), "Log Match", NavIcon.Plus, _activeTab == DashboardTab.LogMatch))
            SwitchTab(DashboardTab.LogMatch);
        y += 40f;
        if (UiKit.DrawNavButton(new Rectangle(14f, y, sideW - 28f, 36f), "Riwayat", NavIcon.History, _activeTab == DashboardTab.History))
            SwitchTab(DashboardTab.History);
        y += 40f;
        if (UiKit.DrawNavButton(new Rectangle(14f, y, sideW - 28f, 36f), "Profil", NavIcon.Sliders, _activeTab == DashboardTab.Profile))
            SwitchTab(DashboardTab.Profile);

        y += 50f;
        UiKit.DrawDividerH(18f, y - 12f, sideW - 36f);
        UiKit.DrawText("MODE LATIHAN", 20f, y, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.7f);
        y += 18f;

        if (UiKit.DrawQuickModeButton(new Rectangle(14f, y, sideW - 28f, 34f), "Readiness Check", UiTheme.Teal, highlight: true))
            action = DashboardAction.OpenReadiness;
        y += 38f;
        if (UiKit.DrawQuickModeButton(new Rectangle(14f, y, sideW - 28f, 34f), "Movement Trainer", ColMovement))
            action = DashboardAction.OpenMovement;
        y += 38f;
        if (UiKit.DrawQuickModeButton(new Rectangle(14f, y, sideW - 28f, 34f), "Gamesense & Replay", GamesenseScreen.Accent))
            action = DashboardAction.OpenGamesense;
        y += 38f;
        if (UiKit.DrawQuickModeButton(new Rectangle(14f, y, sideW - 28f, 34f), "Blind Calib (M3)", UiTheme.Yellow))
            action = DashboardAction.OpenCalibration;
        y += 38f;
        if (UiKit.DrawQuickModeButton(new Rectangle(14f, y, sideW - 28f, 34f), "Aim Drill 3D", UiTheme.Green))
            action = DashboardAction.OpenAimDrill;
        y += 38f;
        if (UiKit.DrawQuickModeButton(new Rectangle(14f, y, sideW - 28f, 34f), "Ruler Test (DPI)", UiTheme.Muted))
            action = DashboardAction.OpenRulerTest;

        // Mini Music Bar di atas footer
        DrawSidebarMusicBar(sideW, h);

        // Footer status card
        var footCard = new Rectangle(14f, h - 72f, sideW - 28f, 56f);
        UiKit.DrawCard(footCard, UiTheme.Card, UiTheme.Divider, 10f);
        var topRow = new Rectangle(footCard.X, footCard.Y + 6f, footCard.Width, 22f);
        var botRow = new Rectangle(footCard.X, footCard.Y + 28f, footCard.Width, 20f);
        Raylib.DrawCircleV(new Vector2(footCard.X + 14f, topRow.Y + topRow.Height * 0.5f), 3.5f, UiTheme.Green);
        UiKit.DrawTextMiddleLeft("Standalone · Aman Vanguard", footCard.X + 24f, topRow, 11.5f, UiTheme.Muted, FontWeight.SemiBold);
        UiKit.DrawTextMiddleLeft($"{fps} FPS · {(isFullscreen ? "Fullscreen" : "Windowed")} [F11]", footCard.X + 14f, botRow, 11f, UiTheme.Dim, FontWeight.Mono);
        return action;
    }

    private DashboardAction DrawOverview(float x, float cw, int h)
    {
        var action = DashboardAction.None;
        double activeSens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
        double cm360 = AimMath.ComputeCmPer360(_config.EffectiveDpi, activeSens);
        string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // Header + status badge kanan
        UiKit.DrawText("Overview Performa", x, 18f, 24f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText($"{today}  ·  {_config.MouseModel}  ·  Eff DPI {_config.EffectiveDpi:0.0}  ·  M3 {_calDistinctDays}/3 hari", x, 50f, 13.5f, UiTheme.Muted, FontWeight.Regular);

        string badgeText = _config.AnchorValorantSens.HasValue ? "ANCHOR TERKUNCI" : $"KALIBRASI {_calDistinctDays}/3 HARI";
        Color badgeCol = _config.AnchorValorantSens.HasValue ? UiTheme.Green : UiTheme.Yellow;
        Color badgeSoft = _config.AnchorValorantSens.HasValue ? UiTheme.GreenSoft : UiTheme.YellowSoft;
        float bw = UiKit.MeasureBadgeWidth(badgeText, 11f, FontWeight.Bold);
        UiKit.DrawBadge(x + cw - bw, 28f, badgeText, badgeCol, badgeSoft, 11f, FontWeight.Bold, 24f);

        // Action Bar (muat rapi di lebar minimum 1120px / cw >= 830px)
        float ay = 82f;
        float ax = x;
        if (UiKit.DrawPrimaryButton(new Rectangle(ax, ay, 198f, 40f), "Mulai Readiness Check", 13.5f))
            action = DashboardAction.OpenReadiness;
        ax += 208f;
        if (UiKit.DrawButton(new Rectangle(ax, ay, 128f, 40f), "+ Log Match", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 13.5f))
            SwitchTab(DashboardTab.LogMatch);
        ax += 138f;
        if (UiKit.DrawButton(new Rectangle(ax, ay, 146f, 40f), "Movement Trainer", UiTheme.Card, UiTheme.Hover, UiKit.WithAlpha(ColMovement, 145), ColMovement, 13.5f))
            action = DashboardAction.OpenMovement;
        ax += 156f;
        if (UiKit.DrawButton(new Rectangle(ax, ay, 144f, 40f), "Blind Calib M3", UiTheme.Card, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 13.5f))
            action = DashboardAction.OpenCalibration;
        ax += 154f;
        if (UiKit.DrawButton(new Rectangle(ax, ay, 128f, 40f), "Aim Drill 3D", UiTheme.Card, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 13.5f))
            action = DashboardAction.OpenAimDrill;

        // 4 KPI Cards
        float gap = 14f;
        float kw = (cw - gap * 3f) / 4f;
        float ky = 138f;
        float kh = 106f;

        string sensSub = _config.AnchorValorantSens.HasValue
            ? $"Terkunci · {cm360:0.0} cm/360"
            : $"Belum lock · {cm360:0.0} cm/360";
        DrawKpiCard(
            new Rectangle(x, ky, kw, kh),
            "ANCHOR SENS",
            activeSens.ToString("0.000", CultureInfo.InvariantCulture),
            sensSub,
            _config.AnchorValorantSens.HasValue ? UiTheme.Teal : UiTheme.Yellow,
            FontWeight.Mono, 26f);

        var latestR = _readiness.FirstOrDefault();
        if (latestR != null)
        {
            Color rCol = StatusColor(latestR.StatusCode);
            string rText = latestR.StatusCode switch { "GREEN" => "SIAP", "YELLOW" => "WARMUP", _ => "ISTIRAHAT" };
            DrawKpiCard(new Rectangle(x + kw + gap, ky, kw, kh), "READINESS TERAKHIR", rText, $"Skor {latestR.CompositeScore:0.0} · {latestR.DateLocal}", rCol, FontWeight.Bold, 22f);
        }
        else
        {
            DrawKpiCard(new Rectangle(x + kw + gap, ky, kw, kh), "READINESS TERAKHIR", "—", "Belum ada tes harian", UiTheme.Muted, FontWeight.Mono, 26f);
        }

        if (_matches.Count > 0)
        {
            double totalK = _matches.Sum(m => m.Kills);
            double totalD = _matches.Sum(m => m.Deaths);
            double kd = totalD > 0 ? totalK / totalD : totalK;
            double hs = _matches.Average(m => m.HsPct);
            int wins = _matches.Count(m => m.Result == "WIN");
            DrawKpiCard(new Rectangle(x + (kw + gap) * 2f, ky, kw, kh), $"RATA-RATA K/D ({_matches.Count}G)", $"{kd:0.00}", $"HS {hs:0.0}% · Win {wins * 100.0 / _matches.Count:0}%", UiTheme.Green, FontWeight.Mono, 26f);

            var topCause = _matches.GroupBy(m => m.DeathCause).OrderByDescending(g => g.Count()).First();
            DrawKpiCard(new Rectangle(x + (kw + gap) * 3f, ky, kw, kh), "PENYEBAB MATI #1", UiKit.TruncateToWidth(topCause.Key, 18f, kw - 34f, FontWeight.Bold), $"{topCause.Count()}× ({topCause.Count() * 100.0 / _matches.Count:0}%)", UiTheme.Red, FontWeight.Bold, 18f);
        }
        else
        {
            DrawKpiCard(new Rectangle(x + (kw + gap) * 2f, ky, kw, kh), "RATA-RATA K/D", "—", "Belum ada log match", UiTheme.Muted, FontWeight.Mono, 26f);
            DrawKpiCard(new Rectangle(x + (kw + gap) * 3f, ky, kw, kh), "PENYEBAB MATI #1", "—", "Catat pasca-match", UiTheme.Muted, FontWeight.Mono, 26f);
        }

        // Banner Insight / Resep Hari Ini
        float by = 258f;
        float bh = 82f;
        string bannerTitle;
        string bannerText;
        Color bCol;
        Color bBg;

        var todayR = _readiness.FirstOrDefault(r => r.DateLocal == today);
        if (todayR != null)
        {
            bCol = StatusColor(todayR.StatusCode);
            bBg = StatusSoftColor(todayR.StatusCode);
            bannerTitle = $"RESEP HARI INI ({todayR.StatusCode})  ·  {todayR.DiagnosisText}";
            bannerText = todayR.WarmupRecipe;
        }
        else
        {
            bCol = UiTheme.Teal;
            bBg = UiTheme.Card;
            bannerTitle = "INSIGHT & FOKUS HARI INI";
            bannerText = BuildSmartInsight();
        }
        var bannerRect = new Rectangle(x, by, cw, bh);
        UiKit.DrawCardElevated(bannerRect, bBg, UiKit.WithAlpha(bCol, 145), 12f);
        UiKit.DrawRoundedRectPx(new Rectangle(x + 12f, by + 16f, 3.5f, bh - 32f), 2f, bCol);
        UiKit.DrawText(UiKit.TruncateToWidth(bannerTitle, 11.5f, cw - 48f, FontWeight.SemiBold, 0.4f), x + 28f, by + 14f, 11.5f, bCol, FontWeight.SemiBold, 0.4f);
        UiKit.DrawWrappedText(bannerText, x + 28f, by + 35f, cw - 48f, 13.5f, 19f, UiTheme.Text, FontWeight.Regular, 2);

        // Dual Charts
        float chartY = 354f;
        float chartH = MathF.Max(240f, h - chartY - 24f);
        float leftW = cw * 0.57f;
        float rightW = cw - leftW - 14f;

        DrawReadinessTrendChart(new Rectangle(x, chartY, leftW, chartH));
        DrawDeathCauseChart(new Rectangle(x + leftW + 14f, chartY, rightW, chartH));

        return action;
    }

    private string BuildSmartInsight()
    {
        if (_matches.Count >= 2)
        {
            var highMood = _matches.Where(m => m.MoodScore >= 4).ToList();
            var lowMood = _matches.Where(m => m.MoodScore <= 2).ToList();
            if (highMood.Count >= 1 && lowMood.Count >= 1)
            {
                double kdHigh = highMood.Average(m => m.KdRatio);
                double kdLow = lowMood.Average(m => m.KdRatio);
                return $"K/D saat mood ≥ 4 rata-rata {kdHigh:0.00}, sedangkan saat mood ≤ 2 rata-rata {kdLow:0.00}. Cek Readiness sebelum queue hari ini.";
            }

            int moveDeaths = _matches.Count(m => m.DeathCause == "Gerak Saat Nembak");
            if (moveDeaths * 100.0 / _matches.Count >= 25.0)
            {
                string extra = _movements.Count > 0
                    ? $" Sesi Movement terakhir: Clean {_movements[0].CleanPct:0}% ({FormatDrillShort(_movements[0].DrillMode)})."
                    : " Mulai latihan di tombol Movement Trainer di atas.";
                return $"Gerak Saat Nembak menyumbang {moveDeaths * 100.0 / _matches.Count:0}% kematian — prioritaskan Deadzoning Trainer.{extra}";
            }
        }

        if (_movements.Count > 0)
        {
            var latestM = _movements[0];
            double earlyPct = latestM.TotalShots > 0 ? latestM.EarlyShots * 100.0 / latestM.TotalShots : 0.0;
            if (earlyPct >= 25.0)
                return $"Movement terakhir ({FormatDrillShort(latestM.DrillMode)}): {earlyPct:0}% tembakan Early (masih bergerak). Tunggu bar masuk zona hijau sebelum menembak.";
            if (latestM.CleanPct >= 75.0 && latestM.AccuracyPct >= 65.0)
                return $"Movement terakhir ({FormatDrillShort(latestM.DrillMode)}) rapi: Clean {latestM.CleanPct:0}% · Akurasi {latestM.AccuracyPct:0}%. Lanjut naik jarak atau mode Peek & Clear.";
        }

        if (_quizSessions.Count > 0)
        {
            var weak = _quizSessions
                .Where(q => !string.IsNullOrWhiteSpace(q.WeakestCategory) && q.WeakestCategory != "Tidak Ada")
                .GroupBy(q => q.WeakestCategory)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();
            if (weak != null)
                return $"Fokus Gamesense paling sering meleset: {GamesenseCatalog.FormatCategoryFromCode(weak.Key)}. Ulangi Micro-Quiz atau tandai di Checklist Replay.";
        }

        if (_replayReviews.Count > 0)
        {
            double avgChk = _replayReviews.Average(r => r.ChecksPassed);
            return $"Rata-rata disiplin Replay kamu {avgChk:0.0}/6 dari {_replayReviews.Count} ronde tersimpan. Tonton 2–3 kematian terbesar pasca-match untuk konsistensi.";
        }

        if (!_config.AnchorValorantSens.HasValue)
            return $"Progres Blind Calibration M3: {_calDistinctDays}/3 hari kalender berbeda. Kerjakan Hari 2 & 3 di mode Fullscreen [F11] sebelum mengunci Anchor Sensitivity.";

        return "Belum ada Readiness Check hari ini. Luangkan ~75 detik sebelum queue untuk membaca kondisi tangan dan mendapat resep warmup paling pas.";
    }

    private void DrawReadinessTrendChart(Rectangle rect)
    {
        UiKit.DrawCardElevated(rect, UiTheme.Card, UiTheme.Border, 12f);
        UiKit.DrawText("Tren Readiness Score", rect.X + 20f, rect.Y + 16f, 15.5f, UiTheme.Text, FontWeight.SemiBold);
        UiKit.DrawTextRight("14 sesi terakhir", rect.X + rect.Width - 20f, rect.Y + 19f, 12f, UiTheme.Dim, FontWeight.Regular);

        var pts = _readiness.Take(14).Reverse().ToList();
        if (pts.Count == 0)
        {
            UiKit.DrawTextCentered("Belum ada data Readiness Check. Mulai tes ~75 detik dari tombol di atas.", rect, 13.5f, UiTheme.Dim, FontWeight.Regular);
            return;
        }

        float gx = rect.X + 46f;
        float gy = rect.Y + 56f;
        float gw = rect.Width - 68f;
        float gh = rect.Height - 98f;
        float bottomY = gy + gh;

        // Horizontal grid
        for (int i = 0; i <= 4; i++)
        {
            float val = i * 25f;
            float py = bottomY - (val / 100f) * gh;
            Raylib.DrawLineEx(new Vector2(gx, py), new Vector2(gx + gw, py), 1f, i == 0 ? UiTheme.BorderBright : UiTheme.Divider);
            if (i % 2 == 0)
            {
                var lr = new Rectangle(rect.X, py - 10f, gx - rect.X - 10f, 20f);
                UiKit.DrawTextMiddleRight($"{val:0}", gx - 10f, lr, 11.5f, UiTheme.Dim, FontWeight.Mono);
            }
        }

        var screenPts = new Vector2[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            float px = pts.Count == 1 ? gx + gw * 0.5f : gx + (i / (float)(pts.Count - 1)) * gw;
            float py = bottomY - (float)(Math.Clamp(pts[i].CompositeScore, 0, 100) / 100.0) * gh;
            screenPts[i] = new Vector2(px, py);
        }

        // Gradient area fill halus di bawah garis
        if (screenPts.Length >= 2)
        {
            Color fillTop = UiKit.WithAlpha(UiTheme.Teal, 46);
            Color fillBot = UiKit.WithAlpha(UiTheme.Teal, 0);
            for (int i = 0; i < screenPts.Length - 1; i++)
            {
                Vector2 a = screenPts[i];
                Vector2 b = screenPts[i + 1];
                float dx = MathF.Max(1f, b.X - a.X);
                int steps = Math.Max(1, (int)(dx / 3f));
                for (int s = 0; s < steps; s++)
                {
                    float t = s / (float)steps;
                    float sx = a.X + dx * t;
                    float sy = a.Y + (b.Y - a.Y) * t;
                    int segW = (int)MathF.Ceiling(dx / steps) + 1;
                    int segH = Math.Max(0, (int)(bottomY - sy));
                    if (segH > 0)
                        Raylib.DrawRectangleGradientV((int)sx, (int)sy, segW, segH, fillTop, fillBot);
                }
            }
        }

        // Baseline dashed
        double avgScore = pts.Average(p => p.CompositeScore);
        float baseY = bottomY - (float)(Math.Clamp(avgScore, 0, 100) / 100.0) * gh;
        UiKit.DrawDashedLineH(gx, gx + gw, baseY, 1.3f, UiKit.WithAlpha(UiTheme.Teal, 150));
        string avgBadge = $"Avg {avgScore:0.0}";
        float avgW = UiKit.MeasureBadgeWidth(avgBadge, 11f, FontWeight.Mono);
        UiKit.DrawBadge(gx + gw - avgW, MathF.Max(gy, baseY - 24f), avgBadge, UiTheme.Teal, UiTheme.TealSoft, 11f, FontWeight.Mono, 20f);

        // Hover hit-test
        int hoverIdx = -1;
        Vector2 mp = Raylib.GetMousePosition();
        if (mp.X >= gx - 10f && mp.X <= gx + gw + 10f && mp.Y >= gy - 10f && mp.Y <= bottomY + 10f)
        {
            float bestDist = 28f;
            for (int i = 0; i < screenPts.Length; i++)
            {
                float d = MathF.Abs(mp.X - screenPts[i].X);
                if (d < bestDist) { bestDist = d; hoverIdx = i; }
            }
        }

        if (hoverIdx >= 0)
        {
            Vector2 hp = screenPts[hoverIdx];
            Raylib.DrawLineEx(new Vector2(hp.X, gy), new Vector2(hp.X, bottomY), 1f, UiKit.WithAlpha(UiTheme.Muted, 95));
        }

        for (int i = 1; i < screenPts.Length; i++)
            Raylib.DrawLineEx(screenPts[i - 1], screenPts[i], 2.4f, UiTheme.Teal);

        for (int i = 0; i < screenPts.Length; i++)
        {
            Color dotCol = StatusColor(pts[i].StatusCode);
            bool isHov = i == hoverIdx;
            if (isHov)
                Raylib.DrawCircleV(screenPts[i], 10f, UiKit.WithAlpha(dotCol, 55));

            Raylib.DrawCircleV(screenPts[i], isHov ? 6.5f : 5f, dotCol);
            Raylib.DrawCircleV(screenPts[i], 2.2f, UiTheme.Card);

            if (pts.Count <= 7 || i == 0 || i == pts.Count - 1 || i % 3 == 0)
            {
                string shortDate = pts[i].DateLocal.Length >= 10 ? pts[i].DateLocal[5..] : pts[i].DateLocal;
                Vector2 dm = UiKit.MeasureText(shortDate, 11f, FontWeight.Mono);
                UiKit.DrawText(shortDate, screenPts[i].X - dm.X * 0.5f, bottomY + 10f, 11f, isHov ? UiTheme.Text : UiTheme.Dim, FontWeight.Mono);
            }
        }

        if (hoverIdx >= 0)
        {
            var r = pts[hoverIdx];
            Color sc = StatusColor(r.StatusCode);
            float tw = 204f, th = 72f;
            float tx = screenPts[hoverIdx].X + 14f;
            if (tx + tw > rect.X + rect.Width - 10f) tx = screenPts[hoverIdx].X - tw - 14f;
            float ty = Math.Clamp(screenPts[hoverIdx].Y - th * 0.5f, rect.Y + 48f, bottomY - th);

            var tip = new Rectangle(tx, ty, tw, th);
            UiKit.DrawCardElevated(tip, UiTheme.CardAlt, sc, 9f);
            UiKit.DrawText($"{r.DateLocal} · {r.StatusCode}", tip.X + 12f, tip.Y + 9f, 12f, sc, FontWeight.SemiBold);
            UiKit.DrawText($"Skor {r.CompositeScore:0.0} · Ov {r.AvgOvershoot:0.00}", tip.X + 12f, tip.Y + 28f, 12.5f, UiTheme.Text, FontWeight.Mono);
            UiKit.DrawText($"Mood {r.MoodScore}/5 · Tidur {r.SleepHours:0.0}h", tip.X + 12f, tip.Y + 48f, 11.5f, UiTheme.Muted, FontWeight.Mono);
        }
    }

    private void DrawDeathCauseChart(Rectangle rect)
    {
        UiKit.DrawCardElevated(rect, UiTheme.Card, UiTheme.Border, 12f);
        UiKit.DrawText("Penyebab Mati Terbesar", rect.X + 20f, rect.Y + 16f, 15.5f, UiTheme.Text, FontWeight.SemiBold);

        if (_matches.Count == 0)
        {
            UiKit.DrawTextCentered("Belum ada data match. Isi di tab 'Log Match'.", rect, 13.5f, UiTheme.Dim, FontWeight.Regular);
            return;
        }

        int total = _matches.Count;
        var ranked = DeathCauses.All
            .Select(c => new { Cause = c, Count = _matches.Count(m => m.DeathCause == c) })
            .OrderByDescending(x => x.Count)
            .ToList();

        float y = rect.Y + 56f;
        float barMaxW = rect.Width - 40f;
        for (int i = 0; i < ranked.Count; i++)
        {
            var item = ranked[i];
            float ratio = total > 0 ? (float)item.Count / total : 0f;
            bool isTop = i == 0 && item.Count > 0;
            UiKit.DrawText(item.Cause, rect.X + 20f, y, 13f, isTop ? UiTheme.Text : UiTheme.Muted, isTop ? FontWeight.SemiBold : FontWeight.Regular);
            UiKit.DrawTextRight($"{item.Count}×  ({ratio * 100f:0}%)", rect.X + rect.Width - 20f, y + 1f, 12f, isTop ? UiTheme.Red : UiTheme.Muted, FontWeight.Mono);

            var bgBar = new Rectangle(rect.X + 20f, y + 21f, barMaxW, 8f);
            UiKit.DrawProgressBar(bgBar, ratio, isTop ? UiTheme.Red : UiTheme.Teal, UiTheme.InputBg);
            y += 42f;
            if (y > rect.Y + rect.Height - 54f) break;
        }

        var strip = new Rectangle(rect.X + 16f, rect.Y + rect.Height - 44f, rect.Width - 32f, 30f);
        UiKit.DrawCard(strip, UiTheme.InputBg, UiTheme.Divider, 8f);
        var moodLow = _matches.Where(m => m.MoodScore <= 2).ToList();
        var moodMid = _matches.Where(m => m.MoodScore == 3).ToList();
        var moodHi = _matches.Where(m => m.MoodScore >= 4).ToList();
        string sLow = moodLow.Count > 0 ? $"{moodLow.Average(m => m.KdRatio):0.00}" : "—";
        string sMid = moodMid.Count > 0 ? $"{moodMid.Average(m => m.KdRatio):0.00}" : "—";
        string sHi = moodHi.Count > 0 ? $"{moodHi.Average(m => m.KdRatio):0.00}" : "—";
        UiKit.DrawTextCentered($"K/D Mood  ·  1-2: {sLow}  |  3: {sMid}  |  4-5: {sHi}", strip, 11.5f, UiTheme.Muted, FontWeight.Mono);
    }

    private DashboardAction DrawLogMatchTab(float x, float cw, int h)
    {
        UiKit.DrawText("Log Pasca-Match", x, 18f, 24f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText("Cukup di bawah 30 detik — melacak korelasi antara mood, disiplin movement, dan hasil ranked.", x, 50f, 13.5f, UiTheme.Muted, FontWeight.Regular);

        float formW = MathF.Min(450f, cw * 0.44f);
        float formY = 82f;
        float formH = MathF.Max(580f, h - formY - 24f);
        var f = new Rectangle(x, formY, formW, formH);
        UiKit.DrawCardElevated(f, UiTheme.Card, UiTheme.Border, 12f);

        float fx = f.X + 20f;
        float fw = f.Width - 40f;
        float y = f.Y + 18f;

        // Form header + live K/D preview badge
        UiKit.DrawText("Input Cepat", fx, y + 1f, 15.5f, UiTheme.Text, FontWeight.SemiBold);
        double liveKd = _deaths > 0 ? (double)_kills / _deaths : _kills;
        Color kdCol = liveKd >= 1.0 ? UiTheme.Green : UiTheme.Yellow;
        Color kdSoft = liveKd >= 1.0 ? UiTheme.GreenSoft : UiTheme.YellowSoft;
        string kdLabel = $"K/D {liveKd:0.00}";
        UiKit.DrawBadge(fx + fw - UiKit.MeasureBadgeWidth(kdLabel, 11.5f, FontWeight.Mono), y, kdLabel, kdCol, kdSoft, 11.5f, FontWeight.Mono, 22f);
        y += 36f;

        // Result
        UiKit.DrawText("Hasil Match", fx, y, 12f, UiTheme.Muted, FontWeight.SemiBold);
        y += 20f;
        float rw = (fw - 16f) / 3f;
        if (UiKit.DrawPill(new Rectangle(fx, y, rw, 36f), "WIN", _formResult == "WIN", UiTheme.Green, UiTheme.GreenSoft)) _formResult = "WIN";
        if (UiKit.DrawPill(new Rectangle(fx + rw + 8f, y, rw, 36f), "LOSS", _formResult == "LOSS", UiTheme.Red, UiTheme.RedSoft)) _formResult = "LOSS";
        if (UiKit.DrawPill(new Rectangle(fx + (rw + 8f) * 2f, y, rw, 36f), "DRAW", _formResult == "DRAW", UiTheme.Yellow, UiTheme.YellowSoft)) _formResult = "DRAW";
        y += 49f;

        // K / D / A
        float sw = (fw - 16f) / 3f;
        _kills = DrawStepper(new Rectangle(fx, y, sw, 56f), "Kills", _kills, 0, 60, TextField.Kills);
        _deaths = DrawStepper(new Rectangle(fx + sw + 8f, y, sw, 56f), "Deaths", _deaths, 0, 40, TextField.Deaths);
        _assists = DrawStepper(new Rectangle(fx + (sw + 8f) * 2f, y, sw, 56f), "Assists", _assists, 0, 40, TextField.Assists);
        y += 70f;

        // HS%
        _hsPct = DrawStepper(new Rectangle(fx, y, 138f, 56f), "HS %", _hsPct, 0, 100, TextField.HsPct);
        UiKit.DrawText("Preset cepat", fx + 150f, y, 12f, UiTheme.Muted, FontWeight.SemiBold);
        int[] hsPresets = { 15, 20, 25, 30, 35 };
        float pw = (fw - 150f - 24f) / 5f;
        for (int i = 0; i < hsPresets.Length; i++)
        {
            if (UiKit.DrawPill(new Rectangle(fx + 150f + i * (pw + 6f), y + 20f, pw, 36f), $"{hsPresets[i]}", _hsPct == hsPresets[i], UiTheme.Teal, UiTheme.TealSoft, 12.5f))
            {
                _hsPct = hsPresets[i];
                _activeField = TextField.None;
            }
        }
        y += 70f;

        // Mood
        UiKit.DrawText("Mood selama match (1–5)", fx, y, 12f, UiTheme.Muted, FontWeight.SemiBold);
        y += 20f;
        float mw = (fw - 24f) / 5f;
        for (int i = 1; i <= 5; i++)
        {
            Color acc = i <= 2 ? UiTheme.Red : (i == 3 ? UiTheme.Yellow : UiTheme.Green);
            Color soft = i <= 2 ? UiTheme.RedSoft : (i == 3 ? UiTheme.YellowSoft : UiTheme.GreenSoft);
            if (UiKit.DrawPill(new Rectangle(fx + (i - 1) * (mw + 6f), y, mw, 34f), $"{i}", _formMood == i, acc, soft))
                _formMood = i;
        }
        y += 47f;

        // Death Causes
        UiKit.DrawText("Penyebab mati terbesar", fx, y, 12f, UiTheme.Muted, FontWeight.SemiBold);
        y += 20f;
        float cw3 = (fw - 12f) / 3f;
        for (int i = 0; i < 3; i++)
        {
            if (UiKit.DrawPill(new Rectangle(fx + i * (cw3 + 6f), y, cw3, 34f), DeathCauses.All[i], _formCause == DeathCauses.All[i], UiTheme.Red, UiTheme.RedSoft, 11.5f))
                _formCause = DeathCauses.All[i];
        }
        y += 41f;
        float cw2 = (fw - 6f) / 2f;
        for (int i = 3; i < 5; i++)
        {
            if (UiKit.DrawPill(new Rectangle(fx + (i - 3) * (cw2 + 6f), y, cw2, 34f), DeathCauses.All[i], _formCause == DeathCauses.All[i], UiTheme.Red, UiTheme.RedSoft, 12f))
                _formCause = DeathCauses.All[i];
        }
        y += 47f;

        // Note
        UiKit.DrawText("Catatan singkat (opsional)", fx, y, 12f, UiTheme.Muted, FontWeight.SemiBold);
        y += 20f;
        var noteRect = new Rectangle(fx, y, fw, 38f);
        bool noteActive = _activeField == TextField.Note;
        bool noteHov = UiKit.IsHovered(noteRect);
        if (noteHov) UiKit.RequestCursor(MouseCursor.IBeam);
        UiKit.DrawCard(noteRect, UiTheme.InputBg, noteActive ? UiTheme.Teal : (noteHov ? UiTheme.BorderBright : UiTheme.Border), 8f);
        if (noteHov && Raylib.IsMouseButtonPressed(MouseButton.Left))
            _activeField = TextField.Note;
        string shownNote = string.IsNullOrEmpty(_formNote) && !noteActive
            ? "misal: overheat setelah unggul 10-2"
            : _formNote + (noteActive ? "|" : "");
        UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(shownNote, 13f, fw - 24f), noteRect.X + 12f, noteRect, 13f, string.IsNullOrEmpty(_formNote) && !noteActive ? UiTheme.Dim : UiTheme.Text);
        y += 50f;

        // Save CTA
        if (UiKit.DrawPrimaryButton(new Rectangle(fx, y, fw, 42f), "Simpan Match ke Database", 14f))
        {
            var rec = new MatchLogRecord
            {
                DateLocal = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Result = _formResult,
                Kills = _kills,
                Deaths = _deaths,
                Assists = _assists,
                HsPct = _hsPct,
                MoodScore = _formMood,
                SensUsed = _config.AnchorValorantSens ?? _config.CurrentValorantSens,
                DeathCause = _formCause,
                Note = _formNote.Trim()
            };
            _db.InsertMatchLog(rec);
            _formNote = "";
            _activeField = TextField.None;
            _scrollOffset = 0;
            RefreshData();
            ShowToast($"Tersimpan: {rec.Result} {rec.Kills}/{rec.Deaths}/{rec.Assists} · HS {rec.HsPct:0}%", UiTheme.Green);
        }

        // Right panel: Recent matches
        float rx = f.X + formW + 16f;
        float rwList = cw - formW - 16f;
        var listRect = new Rectangle(rx, formY, rwList, formH);
        UiKit.DrawCardElevated(listRect, UiTheme.Card, UiTheme.Border, 12f);

        const string histTitle = "Riwayat Match";
        UiKit.DrawText(histTitle, rx + 20f, formY + 18f, 15.5f, UiTheme.Text, FontWeight.SemiBold);
        float titleW = UiKit.MeasureText(histTitle, 15.5f, FontWeight.SemiBold).X;
        UiKit.DrawBadge(rx + 20f + titleW + 10f, formY + 17f, $"{_matches.Count}", UiTheme.Teal, UiTheme.TealSoft, 11f, FontWeight.Mono, 22f);

        if (_matches.Count > 0)
        {
            string delLabel = _confirmDeleteLast ? "Klik lagi utk Hapus" : "Hapus Terbaru";
            Color delCol = _confirmDeleteLast ? UiTheme.Red : UiTheme.Muted;
            if (UiKit.DrawButton(new Rectangle(rx + rwList - 160f, formY + 14f, 140f, 30f), delLabel, UiTheme.InputBg, UiTheme.RedSoft, _confirmDeleteLast ? UiTheme.Red : UiTheme.Border, delCol, 12f))
            {
                if (_confirmDeleteLast)
                {
                    _db.DeleteMatchLog(_matches[0].Id);
                    _confirmDeleteLast = false;
                    RefreshData();
                    ShowToast("Log match terbaru dihapus.", UiTheme.Yellow);
                }
                else
                {
                    _confirmDeleteLast = true;
                    _confirmDeleteTimer = 4.0f;
                }
            }
        }

        if (_matches.Count == 0)
        {
            UiKit.DrawTextCentered("Belum ada match tercatat.", listRect, 14f, UiTheme.Dim, FontWeight.Regular);
            return DashboardAction.None;
        }

        float rowY = formY + 58f;
        float availH = formH - 76f;
        int visibleRows = Math.Max(1, (int)(availH / 54f));
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _matches.Count - visibleRows));
        float rowW = rwList - (_matches.Count > visibleRows ? 46f : 32f);

        for (int i = _scrollOffset; i < Math.Min(_matches.Count, _scrollOffset + visibleRows); i++)
        {
            var m = _matches[i];
            var rowRect = new Rectangle(rx + 16f, rowY, rowW, 47f);
            bool hov = UiKit.IsHovered(rowRect);
            UiKit.DrawCard(rowRect, hov ? UiTheme.CardAlt : UiTheme.InputBg, hov ? UiTheme.BorderBright : UiTheme.Divider, 9f);

            Color resCol = m.Result == "WIN" ? UiTheme.Green : (m.Result == "LOSS" ? UiTheme.Red : UiTheme.Yellow);
            Color resSoft = m.Result == "WIN" ? UiTheme.GreenSoft : (m.Result == "LOSS" ? UiTheme.RedSoft : UiTheme.YellowSoft);
            UiKit.DrawBadge(rowRect.X + 10f, rowRect.Y + 12.5f, m.Result, resCol, resSoft, 10.5f, FontWeight.Bold, 22f);

            float colStart = rowRect.X + 76f;
            UiKit.DrawText($"{m.Kills}/{m.Deaths}/{m.Assists}", colStart, rowRect.Y + 7f, 13.5f, UiTheme.Text, FontWeight.Mono);
            UiKit.DrawText($"({m.KdRatio:0.00})", colStart + 76f, rowRect.Y + 8f, 12f, m.KdRatio >= 1.0 ? UiTheme.Green : UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawText($"HS {m.HsPct:0}% · Mood {m.MoodScore}", colStart + 134f, rowRect.Y + 8f, 12f, UiTheme.Muted, FontWeight.Mono);

            string causeTxt = UiKit.TruncateToWidth(m.DeathCause, 12f, MathF.Max(80f, rowRect.Width - 355f), FontWeight.SemiBold);
            UiKit.DrawTextRight(causeTxt, rowRect.X + rowRect.Width - 12f, rowRect.Y + 8f, 12f, UiTheme.Red, FontWeight.SemiBold);

            string sub = string.IsNullOrEmpty(m.Note) ? m.TimestampLocal : $"{m.TimestampLocal} · {m.Note}";
            UiKit.DrawText(UiKit.TruncateToWidth(sub, 11.5f, rowRect.Width - 92f), colStart, rowRect.Y + 26f, 11.5f, UiTheme.Dim);

            rowY += 54f;
        }

        DrawMiniScrollbar(rx + rwList - 14f, formY + 58f, availH - 6f, _scrollOffset, visibleRows, _matches.Count);
        return DashboardAction.None;
    }

    private DashboardAction DrawHistoryTab(float x, float cw, int h)
    {
        UiKit.DrawText("Riwayat & Agregasi Data", x, 18f, 24f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText("Seluruh data tersimpan lokal di SQLite (valolab.db).", x, 50f, 13.5f, UiTheme.Muted, FontWeight.Regular);

        float px = x;
        if (UiKit.DrawPill(new Rectangle(px, 82f, 150f, 36f), $"Readiness ({_readiness.Count})", _historyTab == HistoryTab.Readiness, UiTheme.Teal, UiTheme.TealSoft, 12.5f))
        {
            _historyTab = HistoryTab.Readiness;
            _scrollOffset = 0;
        }
        px += 158f;
        if (UiKit.DrawPill(new Rectangle(px, 82f, 150f, 36f), $"Movement ({_movements.Count})", _historyTab == HistoryTab.Movement, ColMovement, UiTheme.CardAlt, 12.5f))
        {
            _historyTab = HistoryTab.Movement;
            _scrollOffset = 0;
        }
        px += 158f;
        if (UiKit.DrawPill(new Rectangle(px, 82f, 134f, 36f), $"Quiz ({_quizSessions.Count})", _historyTab == HistoryTab.Quiz, GamesenseScreen.Accent, GamesenseScreen.AccentSoft, 12.5f))
        {
            _historyTab = HistoryTab.Quiz;
            _scrollOffset = 0;
        }
        px += 142f;
        if (UiKit.DrawPill(new Rectangle(px, 82f, 140f, 36f), $"Replay ({_replayReviews.Count})", _historyTab == HistoryTab.Replay, UiTheme.Green, UiTheme.GreenSoft, 12.5f))
        {
            _historyTab = HistoryTab.Replay;
            _scrollOffset = 0;
        }
        px += 148f;
        if (UiKit.DrawPill(new Rectangle(px, 82f, 166f, 36f), $"Kalibrasi M3 ({_calibrations.Count})", _historyTab == HistoryTab.Calibration, UiTheme.Teal, UiTheme.TealSoft, 12.5f))
        {
            _historyTab = HistoryTab.Calibration;
            _scrollOffset = 0;
        }

        var box = new Rectangle(x, 132f, cw, h - 156f);
        UiKit.DrawCardElevated(box, UiTheme.Card, UiTheme.Border, 12f);

        float tx = box.X + 22f;
        float tw = box.Width - 44f;

        if (_historyTab == HistoryTab.Movement)
            return DrawMovementHistoryView(box, tx, tw);

        if (_historyTab == HistoryTab.Quiz)
            return DrawQuizHistoryView(box, tx, tw);

        if (_historyTab == HistoryTab.Replay)
            return DrawReplayHistoryView(box, tx, tw);

        if (_historyTab == HistoryTab.Readiness)
        {
            if (_readiness.Count == 0)
            {
                UiKit.DrawTextCentered("Belum ada riwayat Readiness Check.", box, 14f, UiTheme.Dim, FontWeight.Regular);
                return DashboardAction.None;
            }

            float cTime = tx + tw * 0.00f;
            float cStatus = tx + tw * 0.17f;
            float cSens = tx + tw * 0.28f;
            float cMood = tx + tw * 0.36f;
            float cScore = tx + tw * 0.46f;
            float cOv = tx + tw * 0.54f;
            float cDiag = tx + tw * 0.62f;

            var hdr = new Rectangle(tx, box.Y + 14f, tw, 24f);
            UiKit.DrawTextMiddleLeft("WAKTU", cTime, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
            UiKit.DrawTextMiddleLeft("STATUS", cStatus, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
            UiKit.DrawTextMiddleLeft("SENS", cSens, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
            UiKit.DrawTextMiddleLeft("M / TIDUR", cMood, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
            UiKit.DrawTextMiddleLeft("SKOR", cScore, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
            UiKit.DrawTextMiddleLeft("OV/T", cOv, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
            UiKit.DrawTextMiddleLeft("DIAGNOSA", cDiag, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
            UiKit.DrawDividerH(box.X + 18f, box.Y + 44f, box.Width - 36f);

            float y = box.Y + 52f;
            float availH = box.Height - 66f;
            int maxRows = Math.Max(1, (int)(availH / 38f));
            _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _readiness.Count - maxRows));

            for (int i = _scrollOffset; i < Math.Min(_readiness.Count, _scrollOffset + maxRows); i++)
            {
                var r = _readiness[i];
                var rowRect = new Rectangle(box.X + 12f, y, box.Width - 32f, 34f);
                bool hov = UiKit.IsHovered(rowRect);
                if (hov || (i - _scrollOffset) % 2 == 1)
                    UiKit.DrawRoundedRectPx(rowRect, 6f, hov ? UiTheme.CardAlt : UiTheme.InputBg);

                Color sc = StatusColor(r.StatusCode);
                Color ss = StatusSoftColor(r.StatusCode);
                UiKit.DrawTextMiddleLeft(r.TimestampLocal, cTime, rowRect, 12f, UiTheme.Muted, FontWeight.Mono);
                UiKit.DrawBadge(cStatus, rowRect.Y + 6f, r.StatusCode, sc, ss, 10.5f, FontWeight.Bold, 22f);
                UiKit.DrawTextMiddleLeft(r.SensUsed.ToString("0.000", CultureInfo.InvariantCulture), cSens, rowRect, 12.5f, UiTheme.Text, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.MoodScore} / {r.SleepHours:0.0}h", cMood, rowRect, 12f, UiTheme.Muted, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.CompositeScore:0.0}", cScore, rowRect, 12.5f, sc, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.AvgOvershoot:0.00}", cOv, rowRect, 12f, UiTheme.Text, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(r.DiagnosisText, 12.5f, box.X + box.Width - 36f - cDiag), cDiag, rowRect, 12.5f, UiTheme.Muted);
                y += 38f;
            }
            DrawMiniScrollbar(box.X + box.Width - 13f, box.Y + 52f, availH - 4f, _scrollOffset, maxRows, _readiness.Count);
            return DashboardAction.None;
        }

        // Sub-tab: Kalibrasi M3
        const string calTitle = "Agregasi Blind Calibration";
        UiKit.DrawText(calTitle, tx, box.Y + 20f, 16f, UiTheme.Teal, FontWeight.SemiBold);
        float calTitleW = UiKit.MeasureText(calTitle, 16f, FontWeight.SemiBold).X;
        UiKit.DrawBadge(tx + calTitleW + 12f, box.Y + 19f, $"{_calDistinctDays}/3 HARI", _calDistinctDays >= 3 ? UiTheme.Green : UiTheme.Yellow, _calDistinctDays >= 3 ? UiTheme.GreenSoft : UiTheme.YellowSoft, 10.5f, FontWeight.Mono, 22f);

        if (_anchorRows.Count > 0)
        {
            var top = _anchorRows[0];
            bool readyToLock = _calDistinctDays >= 3;
            string lockLbl = readyToLock
                ? $"Kunci Anchor {top.Sensitivity.ToString("0.000", CultureInfo.InvariantCulture)}"
                : $"Kunci Awal ({_calDistinctDays}/3 hari)";
            Color btnCol = readyToLock ? UiTheme.Green : UiTheme.Yellow;
            Color btnSoft = readyToLock ? UiTheme.GreenSoft : UiTheme.YellowSoft;

            if (UiKit.DrawButton(new Rectangle(box.X + box.Width - 230f, box.Y + 14f, 208f, 34f), lockLbl, btnSoft, UiTheme.Hover, btnCol, btnCol, 13f))
            {
                _config.AnchorValorantSens = top.Sensitivity;
                _config.CurrentValorantSens = top.Sensitivity;
                _config.AnchorLockedAt = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                _config.Save();
                RefreshData();
                ShowToast(readyToLock
                    ? $"Anchor Sensitivity dikunci: {top.Sensitivity:0.000}"
                    : $"Anchor dikunci lebih awal ({_calDistinctDays}/3 hari): {top.Sensitivity:0.000}", btnCol);
            }

            float y = box.Y + 62f;
            var hdr = new Rectangle(tx, y, tw, 22f);
            UiKit.DrawTextMiddleLeft("RANK / SENS", tx + tw * 0.00f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
            UiKit.DrawTextMiddleLeft("cm/360", tx + tw * 0.16f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
            UiKit.DrawTextMiddleLeft("SESI", tx + tw * 0.30f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
            UiKit.DrawTextMiddleLeft("MEAN", tx + tw * 0.40f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
            UiKit.DrawTextMiddleLeft("STDDEV", tx + tw * 0.52f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
            UiKit.DrawTextMiddleLeft("OV/TGT", tx + tw * 0.64f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
            UiKit.DrawTextMiddleLeft("ADJ SKOR", tx + tw * 0.76f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
            UiKit.DrawDividerH(tx, y + 26f, tw);
            y += 34f;

            for (int i = 0; i < Math.Min(_anchorRows.Count, 5); i++)
            {
                var a = _anchorRows[i];
                var rowRect = new Rectangle(tx - 6f, y, tw + 12f, 30f);
                if (i == 0)
                    UiKit.DrawRoundedRectPx(rowRect, 6f, UiTheme.TealSoft);

                Color col = i == 0 ? UiTheme.Green : UiTheme.Text;
                UiKit.DrawTextMiddleLeft($"#{i + 1}  {a.Sensitivity.ToString("0.000", CultureInfo.InvariantCulture)}", tx + tw * 0.00f, rowRect, 13f, col, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{a.CmPer360:0.0} cm", tx + tw * 0.16f, rowRect, 13f, col, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{a.SessionCount}", tx + tw * 0.30f, rowRect, 13f, col, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{a.MeanScore:0.0}", tx + tw * 0.40f, rowRect, 13f, col, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{a.StdDev:0.00}", tx + tw * 0.52f, rowRect, 13f, col, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{a.AvgOvershoot:0.00}", tx + tw * 0.64f, rowRect, 13f, col, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{a.ConsistencyAdjustedScore:0.0}", tx + tw * 0.76f, rowRect, 13f, col, FontWeight.Mono);
                y += 34f;
            }

            UiKit.DrawDividerH(tx, y + 10f, tw);
            y += 24f;
            UiKit.DrawText("Sesi Tersimpan", tx, y, 14.5f, UiTheme.Text, FontWeight.SemiBold);
            y += 26f;
            foreach (var s in _calibrations.AsEnumerable().Reverse().Take(8))
            {
                var best = s.CandidateSummaries.FirstOrDefault();
                string bestTxt = best != null
                    ? $"{best.Sensitivity.ToString("0.000", CultureInfo.InvariantCulture)} ({best.CompositeScore:0.0})"
                    : "-";
                UiKit.DrawText($"#{s.SessionIndex} · {s.TimestampLocal} · Mood {s.MoodScore}/5 · {s.DisplayMode} · Terbaik: {bestTxt}", tx + 6f, y, 12.5f, UiTheme.Muted, FontWeight.Mono);
                y += 24f;
                if (y > box.Y + box.Height - 28f) break;
            }
        }
        else
        {
            UiKit.DrawTextCentered("Belum ada data Kalibrasi M3. Jalankan Blind Calib (M3) di sidebar.", box, 14f, UiTheme.Dim, FontWeight.Regular);
        }

        return DashboardAction.None;
    }

    private DashboardAction DrawProfileTab(
        float x, float cw, int h,
        bool isFullscreen, bool unlimitedFps,
        bool usingWin32Raw, bool rawAttached)
    {
        var action = DashboardAction.None;
        UiKit.DrawText("Profil, Hardware & Pengaturan", x, 18f, 24f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText("Konfigurasi fisik disimpan di config.json · riwayat tersimpan lokal di valolab.db.", x, 50f, 13.5f, UiTheme.Muted, FontWeight.Regular);

        float gap = 16f;
        float lw = (cw - gap) * 0.54f;
        float rw = cw - gap - lw;
        float y = 84f;
        float ch = MathF.Min(572f, h - y - 24f);

        var left = new Rectangle(x, y, lw, ch);
        UiKit.DrawCardElevated(left, UiTheme.Card, UiTheme.Border, 12f);
        UiKit.DrawAccentStripTop(left, UiTheme.Teal);
        UiKit.DrawText("Mouse & Sensitivitas", left.X + 22f, left.Y + 22f, 16f, UiTheme.Text, FontWeight.SemiBold);

        double sens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
        double edpi = AimMath.ComputeEdpi(_config.EffectiveDpi, sens);
        double cm360 = AimMath.ComputeCmPer360(_config.EffectiveDpi, sens);
        double cm180 = AimMath.ComputeCmPer180(_config.EffectiveDpi, sens);

        float ry = left.Y + 60f;
        DrawKv(left, ref ry, "Mouse", _config.MouseModel, FontWeight.Regular);
        DrawKv(left, ref ry, "Gaya Aim", _config.AimStyle, FontWeight.Regular);
        DrawKv(left, ref ry, "Nominal / Effective DPI", $"{_config.NominalDpi:0} / {_config.EffectiveDpi:0.0} DPI", FontWeight.Mono);
        DrawKv(left, ref ry, "Sens Aktif / eDPI Asli", $"{sens.ToString("0.000", CultureInfo.InvariantCulture)} / {edpi:0}", FontWeight.Mono);
        DrawKv(left, ref ry, "cm/360 / cm/180", $"{cm360:0.00} cm / {cm180:0.00} cm", FontWeight.Mono);
        DrawKv(left, ref ry, "Status Anchor", _config.AnchorValorantSens.HasValue ? $"Terkunci ({_config.AnchorLockedAt})" : $"Belum lock ({_calDistinctDays}/3 hari)", FontWeight.SemiBold);
        DrawKv(left, ref ry, "Font Aktif", UiFonts.ActiveFontSummary, FontWeight.Regular);

        float bx = left.X + 22f;
        float bw = (left.Width - 54f) * 0.5f;
        float by = ry + 8f;
        string inputLbl = usingWin32Raw && rawAttached ? "Input: WM_INPUT" : "Input: Raylib Delta";
        if (UiKit.DrawButton(new Rectangle(bx, by, bw, 36f), inputLbl, UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 12.5f))
            action = DashboardAction.ToggleInput;
        if (UiKit.DrawButton(new Rectangle(bx + bw + 10f, by, bw, 36f), isFullscreen ? "Mode: Fullscreen" : "Mode: Windowed", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 12.5f))
            action = DashboardAction.ToggleFullscreen;

        by += 44f;
        if (UiKit.DrawButton(new Rectangle(bx, by, bw, 36f), unlimitedFps ? "FPS: Unlimited" : "FPS: 300 Cap", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 12.5f))
            action = DashboardAction.ToggleFps;
        if (UiKit.DrawButton(new Rectangle(bx + bw + 10f, by, bw, 36f), "Kalibrasi Ulang DPI", UiTheme.TealSoft, UiTheme.Hover, UiTheme.Teal, UiTheme.Teal, 12.5f))
            action = DashboardAction.OpenRulerTest;

        // Bagian Musik Latar & Upload di bawah pengaturan hardware
        float musicTop = by + 50f;
        UiKit.DrawDividerH(left.X + 22f, musicTop, left.Width - 44f);
        DrawProfileMusicSection(left.X + 22f, musicTop + 14f, left.Width - 44f);

        var right = new Rectangle(x + lw + gap, y, rw, ch);
        UiKit.DrawCardElevated(right, UiTheme.Card, UiTheme.Border, 12f);
        UiKit.DrawAccentStripTop(right, UiTheme.Green);
        UiKit.DrawText("Database & Guardrails", right.X + 22f, right.Y + 22f, 16f, UiTheme.Text, FontWeight.SemiBold);

        float r2y = right.Y + 60f;
        DrawKv(right, ref r2y, "File Database", _db.DbPath, FontWeight.Mono);
        DrawKv(right, ref r2y, "Sesi Kalibrasi M3", $"{_calibrations.Count} ({_calDistinctDays}/3 hari)", FontWeight.Mono);
        DrawKv(right, ref r2y, "Readiness Checks", $"{_readiness.Count}", FontWeight.Mono);
        DrawKv(right, ref r2y, "Sesi Movement", $"{_movements.Count}", FontWeight.Mono);
        DrawKv(right, ref r2y, "Quiz Gamesense", $"{_quizSessions.Count}", FontWeight.Mono);
        DrawKv(right, ref r2y, "Evaluasi Replay", $"{_replayReviews.Count}", FontWeight.Mono);
        DrawKv(right, ref r2y, "Match Logs", $"{_matches.Count}", FontWeight.Mono);

        var guardBox = new Rectangle(right.X + 22f, right.Y + 292f, right.Width - 44f, right.Height - 314f);
        UiKit.DrawCard(guardBox, UiTheme.InputBg, UiTheme.Divider, 10f);
        UiKit.DrawText("BATASAN WAJIB (PROJECT_SPEC)", guardBox.X + 18f, guardBox.Y + 16f, 11f, UiTheme.Green, FontWeight.SemiBold, 0.5f);

        float gy = guardBox.Y + 44f;
        DrawGuardItem(guardBox.X + 18f, ref gy, "100% Standalone (aman Vanguard)", UiTheme.Green);
        DrawGuardItem(guardBox.X + 18f, ref gy, "Tanpa baca memori, overlay, atau auto-input", UiTheme.Green);
        DrawGuardItem(guardBox.X + 18f, ref gy, "1 Baseline Sens terkunci (tanpa ubah harian)", UiTheme.Green);
        DrawGuardItem(guardBox.X + 18f, ref gy, "Tutup app saat queue untuk ekstra RAM", UiTheme.Muted);

        UiKit.DrawText("Font kustom opsional: Assets/Fonts/Inter-*.ttf", guardBox.X + 18f, guardBox.Y + guardBox.Height - 48f, 11.5f, UiTheme.Dim);
        UiKit.DrawText("Fase 1–3 aktif · Fokus evaluasi data konsisten", guardBox.X + 18f, guardBox.Y + guardBox.Height - 28f, 12.5f, UiTheme.Green, FontWeight.SemiBold);

        return action;
    }

    private int DrawStepper(Rectangle rect, string label, int value, int min, int max, TextField field)
    {
        UiKit.DrawText(label, rect.X, rect.Y, 12f, UiTheme.Muted, FontWeight.SemiBold);
        float y = rect.Y + 20f;
        float btnW = 30f;
        float boxW = rect.Width - btnW * 2f - 6f;

        if (UiKit.DrawButton(new Rectangle(rect.X, y, btnW, 36f), "-", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 16f, 7f, FontWeight.Bold))
        {
            value = Math.Max(min, value - 1);
            _activeField = TextField.None;
        }

        var valRect = new Rectangle(rect.X + btnW + 3f, y, boxW, 36f);
        bool focused = _activeField == field;
        bool hovered = UiKit.IsHovered(valRect);
        if (hovered) UiKit.RequestCursor(MouseCursor.IBeam);
        UiKit.DrawCard(valRect, UiTheme.InputBg, focused ? UiTheme.Teal : (hovered ? UiTheme.BorderBright : UiTheme.Border), 7f);
        if (hovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
            _activeField = field;
        UiKit.DrawTextCentered($"{value}{(focused ? "|" : "")}", valRect, 14f, UiTheme.Text, FontWeight.Mono);

        if (UiKit.DrawButton(new Rectangle(rect.X + btnW + 6f + boxW, y, btnW, 36f), "+", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 16f, 7f, FontWeight.Bold))
        {
            value = Math.Min(max, value + 1);
            _activeField = TextField.None;
        }
        return value;
    }

    private static void DrawMiniScrollbar(float x, float y, float trackH, int offset, int visible, int total)
    {
        if (total <= visible || trackH <= 10f) return;
        UiKit.DrawRoundedRectPx(new Rectangle(x, y, 4f, trackH), 2f, UiTheme.InputBg);
        float thumbH = MathF.Max(24f, trackH * (visible / (float)total));
        float maxScroll = Math.Max(1, total - visible);
        float thumbY = y + (trackH - thumbH) * (offset / maxScroll);
        UiKit.DrawRoundedRectPx(new Rectangle(x, thumbY, 4f, thumbH), 2f, UiTheme.Dim);
    }

    private void HandleFormTyping()
    {
        if (_activeField == TextField.None) return;

        if (Raylib.IsKeyPressed(KeyboardKey.Escape) || Raylib.IsKeyPressed(KeyboardKey.Enter))
        {
            _activeField = TextField.None;
            return;
        }

        if (_activeField == TextField.Note)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Backspace) && _formNote.Length > 0)
                _formNote = _formNote[..^1];

            int ch = Raylib.GetCharPressed();
            while (ch > 0)
            {
                if (ch >= 32 && ch <= 126 && _formNote.Length < 56)
                    _formNote += (char)ch;
                ch = Raylib.GetCharPressed();
            }
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Backspace))
            SetActiveNumeric(GetActiveNumeric() / 10);

        int digitCh = Raylib.GetCharPressed();
        while (digitCh > 0)
        {
            if (digitCh >= '0' && digitCh <= '9')
            {
                int digit = digitCh - '0';
                int next = GetActiveNumeric() * 10 + digit;
                int max = _activeField switch
                {
                    TextField.Kills => 60,
                    TextField.HsPct => 100,
                    _ => 40
                };
                SetActiveNumeric(Math.Clamp(next, 0, max));
            }
            digitCh = Raylib.GetCharPressed();
        }
    }

    private int GetActiveNumeric() => _activeField switch
    {
        TextField.Kills => _kills,
        TextField.Deaths => _deaths,
        TextField.Assists => _assists,
        TextField.HsPct => _hsPct,
        _ => 0
    };

    private void SetActiveNumeric(int v)
    {
        switch (_activeField)
        {
            case TextField.Kills: _kills = v; break;
            case TextField.Deaths: _deaths = v; break;
            case TextField.Assists: _assists = v; break;
            case TextField.HsPct: _hsPct = v; break;
        }
    }

    private void SwitchTab(DashboardTab tab)
    {
        _activeTab = tab;
        _activeField = TextField.None;
        _scrollOffset = 0;
        _confirmDeleteLast = false;
    }

    private static void DrawKpiCard(
        Rectangle rect, string label, string value, string sub,
        Color valueCol, FontWeight valWeight, float valSize)
    {
        UiKit.DrawCardElevated(rect, UiTheme.Card, UiTheme.Border, 12f);
        UiKit.DrawAccentStripTop(rect, UiKit.WithAlpha(valueCol, 190), 2.5f, 16f);
        UiKit.DrawText(label, rect.X + 16f, rect.Y + 14f, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawText(value, rect.X + 16f, rect.Y + 37f, valSize, valueCol, valWeight);
        UiKit.DrawText(UiKit.TruncateToWidth(sub, 12f, rect.Width - 32f), rect.X + 16f, rect.Y + 76f, 12f, UiTheme.Muted);
    }

    private static void DrawKv(Rectangle card, ref float y, string key, string val, FontWeight valWeight)
    {
        var row = new Rectangle(card.X + 22f, y - 4f, card.Width - 44f, 26f);
        UiKit.DrawTextMiddleLeft(key, card.X + 22f, row, 13f, UiTheme.Muted);
        UiKit.DrawTextMiddleRight(UiKit.TruncateToWidth(val, 13f, card.Width * 0.56f, valWeight), card.X + card.Width - 22f, row, 13f, UiTheme.Text, valWeight);
        UiKit.DrawDividerH(card.X + 22f, y + 25f, card.Width - 44f);
        y += 32f;
    }

    private static void DrawGuardItem(float x, ref float y, string text, Color dotCol)
    {
        var row = new Rectangle(x, y, 300f, 20f);
        Raylib.DrawCircleV(new Vector2(x + 4f, row.Y + row.Height * 0.5f), 3.5f, dotCol);
        UiKit.DrawTextMiddleLeft(text, x + 16f, row, 13f, dotCol == UiTheme.Muted ? UiTheme.Muted : UiTheme.Text);
        y += 26f;
    }

    private DashboardAction DrawMovementHistoryView(Rectangle box, float tx, float tw)
    {
        if (_movements.Count == 0)
        {
            var centerTxt = new Rectangle(box.X, box.Y, box.Width, box.Height - 44f);
            UiKit.DrawTextCentered("Belum ada riwayat Movement Trainer (Fase 2).", centerTxt, 14f, UiTheme.Dim, FontWeight.Regular);
            var btn = new Rectangle(box.X + (box.Width - 220f) * 0.5f, box.Y + box.Height * 0.5f + 8f, 220f, 38f);
            if (UiKit.DrawPrimaryButton(btn, "Mulai Movement Trainer", 13.5f))
                return DashboardAction.OpenMovement;
            return DashboardAction.None;
        }

        // Strip ringkasan rata-rata (maks. 10 sesi terbaru)
        var recent = _movements.Take(10).ToList();
        double avgScore = recent.Average(m => m.CompositeScore);
        double avgClean = recent.Average(m => m.CleanPct);
        double avgAcc = recent.Average(m => m.AccuracyPct);
        var flipSamples = recent.Where(m => m.AvgFlipDeadzoneMs > 0.0).ToList();
        string flipVal = flipSamples.Count > 0 ? $"{flipSamples.Average(m => m.AvgFlipDeadzoneMs):0} ms" : "—";

        float tileGap = 12f;
        float tileW = (tw - tileGap * 3f) / 4f;
        float tileY = box.Y + 14f;
        DrawMiniStatTile(new Rectangle(tx, tileY, tileW, 54f), $"AVG SKOR ({recent.Count}G)", $"{avgScore:0.0}", UiTheme.Teal);
        DrawMiniStatTile(new Rectangle(tx + (tileW + tileGap), tileY, tileW, 54f), "CLEAN DEADZONE", $"{avgClean:0.0}%", CleanPctColor(avgClean));
        DrawMiniStatTile(new Rectangle(tx + (tileW + tileGap) * 2f, tileY, tileW, 54f), "AKURASI HEAD", $"{avgAcc:0.0}%", UiTheme.Text);
        DrawMiniStatTile(new Rectangle(tx + (tileW + tileGap) * 3f, tileY, tileW, 54f), "AVG FLIP -> DZ", flipVal, ColMovement);

        // Header tabel
        float cTime = tx + tw * 0.00f;
        float cDrill = tx + tw * 0.175f;
        float cDur = tx + tw * 0.37f;
        float cClean = tx + tw * 0.435f;
        float cAcc = tx + tw * 0.515f;
        float cSpeed = tx + tw * 0.595f;
        float cCounts = tx + tw * 0.705f;
        float cFlip = tx + tw * 0.835f;
        float cScoreRight = box.X + box.Width - 30f;

        var hdr = new Rectangle(tx, box.Y + 80f, tw, 24f);
        UiKit.DrawTextMiddleLeft("WAKTU", cTime, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("DRILL", cDrill, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("DUR", cDur, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("CLEAN", cClean, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("ACC", cAcc, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("SPEED", cSpeed, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("E / L / OB", cCounts, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("FLIP", cFlip, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleRight("SKOR", cScoreRight, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawDividerH(box.X + 18f, box.Y + 108f, box.Width - 36f);

        float y = box.Y + 116f;
        float availH = box.Height - 130f;
        int maxRows = Math.Max(1, (int)(availH / 38f));
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _movements.Count - maxRows));

        for (int i = _scrollOffset; i < Math.Min(_movements.Count, _scrollOffset + maxRows); i++)
        {
            var m = _movements[i];
            var rowRect = new Rectangle(box.X + 12f, y, box.Width - 32f, 34f);
            bool hov = UiKit.IsHovered(rowRect);
            if (hov || (i - _scrollOffset) % 2 == 1)
                UiKit.DrawRoundedRectPx(rowRect, 6f, hov ? UiTheme.CardAlt : UiTheme.InputBg);

            string drillTxt = UiKit.TruncateToWidth($"{FormatDrillShort(m.DrillMode)} · {m.DistanceM:0}m", 12f, cDur - cDrill - 10f);
            Color cleanCol = CleanPctColor(m.CleanPct);
            Color scoreCol = m.CompositeScore >= 75.0 ? UiTheme.Green : (m.CompositeScore >= 55.0 ? UiTheme.Yellow : UiTheme.Red);

            UiKit.DrawTextMiddleLeft(m.TimestampLocal, cTime, rowRect, 11.5f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft(drillTxt, cDrill, rowRect, 12f, UiTheme.Text);
            UiKit.DrawTextMiddleLeft($"{m.DurationSec:0}s", cDur, rowRect, 12f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{m.CleanPct:0.0}%", cClean, rowRect, 12f, cleanCol, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{m.AccuracyPct:0.0}%", cAcc, rowRect, 12f, UiTheme.Text, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{m.AvgSpeedMps:0.00} m/s", cSpeed, rowRect, 12f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{m.EarlyShots} / {m.LateShots} / {m.OverBurstShots}", cCounts, rowRect, 12f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft(m.AvgFlipDeadzoneMs > 0 ? $"{m.AvgFlipDeadzoneMs:0}ms" : "—", cFlip, rowRect, 12f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleRight($"{m.CompositeScore:0.0}", cScoreRight, rowRect, 12.5f, scoreCol, FontWeight.Mono);
            y += 38f;
        }

        DrawMiniScrollbar(box.X + box.Width - 13f, box.Y + 116f, availH - 4f, _scrollOffset, maxRows, _movements.Count);
        return DashboardAction.None;
    }

    private static void DrawMiniStatTile(Rectangle rect, string label, string value, Color valueCol)
    {
        UiKit.DrawCard(rect, UiTheme.InputBg, UiTheme.Divider, 8f);
        UiKit.DrawText(label, rect.X + 12f, rect.Y + 8f, 10f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
        UiKit.DrawText(value, rect.X + 12f, rect.Y + 25f, 19f, valueCol, FontWeight.Mono);
    }

    private DashboardAction DrawQuizHistoryView(Rectangle box, float tx, float tw)
    {
        if (_quizSessions.Count == 0)
        {
            var centerTxt = new Rectangle(box.X, box.Y, box.Width, box.Height - 44f);
            UiKit.DrawTextCentered("Belum ada riwayat Micro-Quiz Gamesense (Fase 3).", centerTxt, 14f, UiTheme.Dim, FontWeight.Regular);
            var btn = new Rectangle(box.X + (box.Width - 220f) * 0.5f, box.Y + box.Height * 0.5f + 8f, 220f, 38f);
            if (UiKit.DrawPrimaryButton(btn, "Mulai Gamesense Quiz", 13.5f))
                return DashboardAction.OpenGamesense;
            return DashboardAction.None;
        }

        var recent = _quizSessions.Take(10).ToList();
        double avgAcc = recent.Average(q => q.AccuracyPct);
        double avgSec = recent.Average(q => q.AvgDecisionMs) / 1000.0;
        string topWeak = recent
            .Where(q => !string.IsNullOrWhiteSpace(q.WeakestCategory) && q.WeakestCategory != "Tidak Ada")
            .GroupBy(q => q.WeakestCategory)
            .OrderByDescending(g => g.Count())
            .Select(g => GamesenseCatalog.FormatCategoryFromCode(g.Key))
            .FirstOrDefault() ?? "—";

        float tileGap = 12f;
        float tileW = (tw - tileGap * 3f) / 4f;
        float tileY = box.Y + 14f;
        DrawMiniStatTile(new Rectangle(tx, tileY, tileW, 54f), $"SESI ({recent.Count}G)", $"{_quizSessions.Count}", GamesenseScreen.Accent);
        DrawMiniStatTile(new Rectangle(tx + (tileW + tileGap), tileY, tileW, 54f), "AVG AKURASI", $"{avgAcc:0.0}%", avgAcc >= 75.0 ? UiTheme.Green : UiTheme.Yellow);
        DrawMiniStatTile(new Rectangle(tx + (tileW + tileGap) * 2f, tileY, tileW, 54f), "AVG KEPUTUSAN", $"{avgSec:0.1}s", UiTheme.Teal);
        DrawMiniStatTile(new Rectangle(tx + (tileW + tileGap) * 3f, tileY, tileW, 54f), "PERLU FOKUS", UiKit.TruncateToWidth(topWeak, 14f, tileW - 24f, FontWeight.Bold), UiTheme.Yellow);

        float cTime = tx + tw * 0.00f;
        float cFocus = tx + tw * 0.19f;
        float cScore = tx + tw * 0.40f;
        float cAcc = tx + tw * 0.50f;
        float cDec = tx + tw * 0.61f;
        float cWeak = tx + tw * 0.72f;

        var hdr = new Rectangle(tx, box.Y + 80f, tw, 24f);
        UiKit.DrawTextMiddleLeft("WAKTU", cTime, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("FOKUS", cFocus, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("SKOR", cScore, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("AKURASI", cAcc, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("AVG WAKTU", cDec, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("KATEGORI TERLEMAH", cWeak, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawDividerH(box.X + 18f, box.Y + 108f, box.Width - 36f);

        float y = box.Y + 116f;
        float availH = box.Height - 130f;
        int maxRows = Math.Max(1, (int)(availH / 38f));
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _quizSessions.Count - maxRows));

        for (int i = _scrollOffset; i < Math.Min(_quizSessions.Count, _scrollOffset + maxRows); i++)
        {
            var q = _quizSessions[i];
            var rowRect = new Rectangle(box.X + 12f, y, box.Width - 32f, 34f);
            bool hov = UiKit.IsHovered(rowRect);
            if (hov || (i - _scrollOffset) % 2 == 1)
                UiKit.DrawRoundedRectPx(rowRect, 6f, hov ? UiTheme.CardAlt : UiTheme.InputBg);

            Color accCol = q.AccuracyPct >= 75.0 ? UiTheme.Green : (q.AccuracyPct >= 50.0 ? UiTheme.Yellow : UiTheme.Red);
            string weakTxt = q.WeakestCategory == "Tidak Ada" ? "Tidak Ada" : GamesenseCatalog.FormatCategoryFromCode(q.WeakestCategory);

            UiKit.DrawTextMiddleLeft(q.TimestampLocal, cTime, rowRect, 11.5f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(GamesenseCatalog.FormatCategoryFromCode(q.CategoryFilter), 12f, cScore - cFocus - 8f), cFocus, rowRect, 12f, UiTheme.Text);
            UiKit.DrawTextMiddleLeft($"{q.CorrectCount}/{q.TotalQuestions}", cScore, rowRect, 12f, UiTheme.Text, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{q.AccuracyPct:0.0}%", cAcc, rowRect, 12f, accCol, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{q.AvgDecisionMs / 1000.0:0.1}s", cDec, rowRect, 12f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(weakTxt, 12f, box.X + box.Width - 36f - cWeak), cWeak, rowRect, 12f, q.WeakestCategory == "Tidak Ada" ? UiTheme.Green : UiTheme.Yellow);
            y += 38f;
        }

        DrawMiniScrollbar(box.X + box.Width - 13f, box.Y + 116f, availH - 4f, _scrollOffset, maxRows, _quizSessions.Count);
        return DashboardAction.None;
    }

    private DashboardAction DrawReplayHistoryView(Rectangle box, float tx, float tw)
    {
        if (_replayReviews.Count == 0)
        {
            var centerTxt = new Rectangle(box.X, box.Y, box.Width, box.Height - 44f);
            UiKit.DrawTextCentered("Belum ada catatan evaluasi Replay Valorant (Fase 3).", centerTxt, 14f, UiTheme.Dim, FontWeight.Regular);
            var btn = new Rectangle(box.X + (box.Width - 220f) * 0.5f, box.Y + box.Height * 0.5f + 8f, 220f, 38f);
            if (UiKit.DrawPrimaryButton(btn, "Buka Checklist Replay", 13.5f))
                return DashboardAction.OpenGamesense;
            return DashboardAction.None;
        }

        float cTime = tx + tw * 0.00f;
        float cMap = tx + tw * 0.17f;
        float cScore = tx + tw * 0.32f;
        float cCause = tx + tw * 0.42f;
        float cNote = tx + tw * 0.59f;

        var hdr = new Rectangle(tx, box.Y + 14f, tw, 24f);
        UiKit.DrawTextMiddleLeft("WAKTU", cTime, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("MAP / RONDE", cMap, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("CHECKLIST", cScore, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("PENYEBAB", cCause, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextMiddleLeft("CATATAN PERBAIKAN", cNote, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawDividerH(box.X + 18f, box.Y + 44f, box.Width - 36f);

        float y = box.Y + 52f;
        float availH = box.Height - 66f;
        int maxRows = Math.Max(1, (int)(availH / 38f));
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _replayReviews.Count - maxRows));

        for (int i = _scrollOffset; i < Math.Min(_replayReviews.Count, _scrollOffset + maxRows); i++)
        {
            var r = _replayReviews[i];
            var rowRect = new Rectangle(box.X + 12f, y, box.Width - 32f, 34f);
            bool hov = UiKit.IsHovered(rowRect);
            if (hov || (i - _scrollOffset) % 2 == 1)
                UiKit.DrawRoundedRectPx(rowRect, 6f, hov ? UiTheme.CardAlt : UiTheme.InputBg);

            Color sCol = r.ChecksPassed >= 5 ? UiTheme.Green : (r.ChecksPassed >= 3 ? UiTheme.Yellow : UiTheme.Red);
            Color sSoft = r.ChecksPassed >= 5 ? UiTheme.GreenSoft : (r.ChecksPassed >= 3 ? UiTheme.YellowSoft : UiTheme.RedSoft);

            UiKit.DrawTextMiddleLeft(r.TimestampLocal, cTime, rowRect, 11.5f, UiTheme.Muted, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{r.MapName} {r.RoundLabel}", cMap, rowRect, 12f, UiTheme.Text, FontWeight.SemiBold);
            UiKit.DrawBadge(cScore, rowRect.Y + 6f, $"{r.ChecksPassed}/{r.ChecksTotal}", sCol, sSoft, 10.5f, FontWeight.Mono, 22f);
            UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(r.DeathCause, 12f, cNote - cCause - 10f), cCause, rowRect, 12f, UiTheme.Red);
            UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(string.IsNullOrEmpty(r.LessonNote) ? "—" : r.LessonNote, 12f, box.X + box.Width - 36f - cNote), cNote, rowRect, 12f, UiTheme.Muted);
            y += 38f;
        }

        DrawMiniScrollbar(box.X + box.Width - 13f, box.Y + 52f, availH - 4f, _scrollOffset, maxRows, _replayReviews.Count);
        return DashboardAction.None;
    }

    private static string FormatDrillShort(string code) => code switch
    {
        "DeadzoneRhythm" => "Deadzone",
        "StrafeBurst" => "Strafe-Burst",
        "PeekAndClear" => "Peek & Clear",
        _ => code
    };

    private static Color CleanPctColor(double cleanPct)
        => cleanPct >= 75.0 ? UiTheme.Green : (cleanPct >= 50.0 ? UiTheme.Yellow : UiTheme.Red);

    private static Color StatusColor(string code) => code switch
    {
        "GREEN" => UiTheme.Green,
        "YELLOW" => UiTheme.Yellow,
        _ => UiTheme.Red
    };

    private static Color StatusSoftColor(string code) => code switch
    {
        "GREEN" => UiTheme.GreenSoft,
        "YELLOW" => UiTheme.YellowSoft,
        _ => UiTheme.RedSoft
    };

    private void DrawSidebarMusicBar(float sideW, int h)
    {
        var card = new Rectangle(14f, h - 154f, sideW - 28f, 74f);
        UiKit.DrawCard(card, UiTheme.Card, UiTheme.Divider, 10f);

        bool playing = _music.IsPlaying;
        Raylib.DrawCircleV(new Vector2(card.X + 14f, card.Y + 15f), 3.5f, playing ? UiTheme.Teal : UiTheme.Dim);

        string idxTxt = _music.TrackCount > 0 ? $"{_music.CurrentTrackNumber}/{_music.TrackCount}" : "0/0";
        float idxW = UiKit.MeasureText(idxTxt, 10.5f, FontWeight.Mono).X;
        string name = UiKit.TruncateToWidth(_music.CurrentTrackName, 11f, card.Width - 34f - idxW, FontWeight.SemiBold);
        UiKit.DrawText(name, card.X + 24f, card.Y + 9f, 11f, playing ? UiTheme.Text : UiTheme.Muted, FontWeight.SemiBold);
        UiKit.DrawTextRight(idxTxt, card.X + card.Width - 10f, card.Y + 9f, 10.5f, UiTheme.Dim, FontWeight.Mono);

        // Tombol ringkas: <  Play/Pause  >  Upload
        float bx = card.X + 10f;
        float by = card.Y + 30f;
        float bh = 25f;
        if (UiKit.DrawButton(new Rectangle(bx, by, 26f, bh), "<", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 11.5f, 6f))
            _music.PrevTrack();
        bx += 30f;
        string ppLbl = playing ? "Pause" : "Play";
        if (UiKit.DrawButton(new Rectangle(bx, by, 68f, bh), ppLbl, playing ? UiTheme.TealSoft : UiTheme.InputBg, UiTheme.Hover, playing ? UiTheme.Teal : UiTheme.Border, playing ? UiTheme.Teal : UiTheme.Text, 11f, 6f))
            _music.TogglePlay();
        bx += 72f;
        if (UiKit.DrawButton(new Rectangle(bx, by, 26f, bh), ">", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 11.5f, 6f))
            _music.NextTrack();
        bx += 30f;
        if (UiKit.DrawButton(new Rectangle(bx, by, card.X + card.Width - 10f - bx, bh), "+Lagu", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Teal, 10.5f, 6f))
        {
            var (ok, msg) = _music.UploadTrackWithDialog();
            if (!string.IsNullOrEmpty(msg))
                ShowToast(msg, ok ? UiTheme.Green : UiTheme.Yellow);
        }

        // Slider volume tipis interaktif
        var volRect = new Rectangle(card.X + 10f, card.Y + 62f, card.Width - 20f, 5f);
        HandleVolumeSliderInput(volRect);
        UiKit.DrawProgressBar(volRect, _music.Volume, playing ? UiTheme.Teal : UiTheme.Dim, UiTheme.InputBg);
    }

    private void DrawProfileMusicSection(float x, float y, float w)
    {
        bool playing = _music.IsPlaying;
        UiKit.DrawText("Musik Latar & Upload", x, y + 1f, 15.5f, UiTheme.Text, FontWeight.SemiBold);
        string statusTxt = !_music.IsAudioReady ? "NO AUDIO" : (playing ? "PLAYING [M]" : "PAUSED [M]");
        Color stCol = !_music.IsAudioReady ? UiTheme.Red : (playing ? UiTheme.Teal : UiTheme.Muted);
        Color stSoft = !_music.IsAudioReady ? UiTheme.RedSoft : (playing ? UiTheme.TealSoft : UiTheme.InputBg);
        UiKit.DrawBadge(x + w - UiKit.MeasureBadgeWidth(statusTxt, 10.5f, FontWeight.Bold), y, statusTxt, stCol, stSoft, 10.5f, FontWeight.Bold, 22f);

        y += 30f;
        string trackInfo = _music.TrackCount > 0
            ? $"{_music.CurrentTrackNumber}/{_music.TrackCount} · {_music.CurrentTrackName}"
            : "Belum ada lagu (cek Assets/Music)";
        UiKit.DrawText(UiKit.TruncateToWidth(trackInfo, 12.5f, w - 58f, FontWeight.SemiBold), x, y, 12.5f, UiTheme.Text, FontWeight.SemiBold);
        UiKit.DrawTextRight($"{_music.Volume * 100f:0}%", x + w, y, 12f, UiTheme.Teal, FontWeight.Mono);

        y += 22f;
        var slider = new Rectangle(x, y + 4f, w, 8f);
        HandleVolumeSliderInput(slider);
        UiKit.DrawProgressBar(slider, _music.Volume, playing ? UiTheme.Teal : UiTheme.Dim, UiTheme.InputBg);

        y += 22f;
        float btnW = (w - 16f) / 3f;
        if (UiKit.DrawButton(new Rectangle(x, y, btnW, 32f), "< Prev", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 12f))
            _music.PrevTrack();
        if (UiKit.DrawButton(new Rectangle(x + btnW + 8f, y, btnW, 32f), playing ? "Pause [M]" : "Play [M]", playing ? UiTheme.TealSoft : UiTheme.InputBg, UiTheme.Hover, playing ? UiTheme.Teal : UiTheme.Border, playing ? UiTheme.Teal : UiTheme.Text, 12f))
            _music.TogglePlay();
        if (UiKit.DrawButton(new Rectangle(x + (btnW + 8f) * 2f, y, btnW, 32f), "Next >", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 12f))
            _music.NextTrack();

        y += 40f;
        float upW = w * 0.46f;
        float fldW = w * 0.30f;
        float refW = w - upW - fldW - 12f;
        if (UiKit.DrawPrimaryButton(new Rectangle(x, y, upW, 34f), "+ Upload Lagu", 12.5f))
        {
            var (ok, msg) = _music.UploadTrackWithDialog();
            if (!string.IsNullOrEmpty(msg))
                ShowToast(msg, ok ? UiTheme.Green : UiTheme.Yellow);
        }
        if (UiKit.DrawButton(new Rectangle(x + upW + 6f, y, fldW, 34f), "Buka Folder", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 12f))
            _music.OpenMusicFolder();
        if (UiKit.DrawButton(new Rectangle(x + upW + fldW + 12f, y, refW, 34f), "Refresh", UiTheme.InputBg, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 12f))
            ShowToast(_music.RefreshPlaylist(), UiTheme.Teal);
    }

    private void HandleVolumeSliderInput(Rectangle barRect)
    {
        var hit = new Rectangle(barRect.X, barRect.Y - 6f, barRect.Width, barRect.Height + 12f);
        if (!UiKit.IsHovered(hit)) return;
        UiKit.RequestCursor(MouseCursor.PointingHand);
        if (Raylib.IsMouseButtonDown(MouseButton.Left))
        {
            float mx = Raylib.GetMousePosition().X;
            float ratio = Math.Clamp((mx - barRect.X) / MathF.Max(1f, barRect.Width), 0f, 1f);
            if (MathF.Abs(ratio - _music.Volume) >= 0.01f)
                _music.SetVolume(ratio, save: false);
        }
        else if (Raylib.IsMouseButtonReleased(MouseButton.Left))
        {
            _music.SetVolume(_music.Volume, save: true);
        }
    }

    private static DashboardAction Combine(DashboardAction current, DashboardAction next)
        => current != DashboardAction.None ? current : next;
}
