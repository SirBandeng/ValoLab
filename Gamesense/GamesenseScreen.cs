using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Raylib_cs;
using ValoLab.Data;
using ValoLab.Ui;

namespace ValoLab.Gamesense;

public enum GamesenseTab
{
    Quiz,
    Replay
}

public sealed class GamesenseScreen
{
    private enum QuizStage { Setup, Active, Summary }
    private enum ReplayField { None, Round, Lesson }

    public static readonly Color Accent = new((byte)184, (byte)156, (byte)255, (byte)255);
    public static readonly Color AccentSoft = new((byte)39, (byte)32, (byte)62, (byte)255);

    private static readonly int[] SessionLengths = { 5, 8, 10 };

    private readonly ValoLabDb _db;
    private readonly Random _rng = new();

    private GamesenseTab _tab = GamesenseTab.Quiz;
    private QuizStage _quizStage = QuizStage.Setup;
    private GamesenseCategory? _selectedFilter;
    private int _lengthIdx = 0; // default 5 soal (cepat <2 menit)

    // Cache SQLite
    private List<GamesenseQuizRecord> _quizHistory = new();
    private List<ReplayReviewRecord> _replayHistory = new();

    // Active quiz session
    private List<PreparedQuizQuestion> _questions = new();
    private List<QuizAnswerSummary> _answers = new();
    private int _currentIdx;
    private int _selectedOption = -1;
    private float _questionTimerSec;
    private bool _savedThisQuiz;
    private string _lastWeakestCategory = "";

    // Replay checklist form
    private string _formMap = GamesenseCatalog.CommonMaps[0];
    private string _formRound = "R07";
    private string _formResult = "LOSS";
    private string _formCause = DeathCauses.All[2]; // Ego Peek
    private int _checksMask = 0b001100;
    private string _formLesson = "";
    private ReplayField _activeField = ReplayField.None;
    private int _scrollOffset;
    private bool _confirmDeleteLast;
    private float _confirmDeleteTimer;

    // Toast
    private string _toastText = "";
    private Color _toastColor = UiTheme.Teal;
    private float _toastTimer;

    public bool RequestExitToDashboard { get; set; }
    public bool IsTypingText => _tab == GamesenseTab.Replay && _activeField != ReplayField.None;

    public GamesenseScreen(ValoLabDb db)
    {
        _db = db;
        RefreshData();
    }

    public void Enter(GamesenseTab initialTab = GamesenseTab.Quiz)
    {
        _tab = initialTab;
        _quizStage = QuizStage.Setup;
        _activeField = ReplayField.None;
        _scrollOffset = 0;
        _confirmDeleteLast = false;
        RequestExitToDashboard = false;
        RefreshData();
    }

    public void RefreshData()
    {
        _quizHistory = _db.GetGamesenseQuizSessions(100);
        _replayHistory = _db.GetReplayReviews(150);
    }

    public void UpdateAndRender(float dt, int w, int h)
    {
        if (_toastTimer > 0f) _toastTimer = MathF.Max(0f, _toastTimer - dt);
        if (_confirmDeleteTimer > 0f)
        {
            _confirmDeleteTimer -= dt;
            if (_confirmDeleteTimer <= 0f) _confirmDeleteLast = false;
        }

        HandleInput(dt);

        Raylib.ClearBackground(UiTheme.Bg);

        float x = 28f;
        float cw = MathF.Max(680f, w - 56f);

        // Header
        UiKit.DrawText("Gamesense & Review Companion", x, 18f, 24f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText("Micro-quiz keputusan taktis + checklist evaluasi untuk fitur Replay Valorant (100% standalone).", x, 49f, 13f, UiTheme.Muted);

        float dashW = 148f;
        if (UiKit.DrawButton(new Rectangle(x + cw - dashW, 20f, dashW, 34f), "Dashboard [F1]", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 12.5f))
            RequestExitToDashboard = true;

        float badgeW = UiKit.MeasureBadgeWidth("FASE 3 · OFFLINE", 10.5f, FontWeight.Bold);
        UiKit.DrawBadge(x + cw - dashW - badgeW - 12f, 25f, "FASE 3 · OFFLINE", Accent, AccentSoft, 10.5f, FontWeight.Bold, 24f);

        // Sub-tab switcher
        if (UiKit.DrawPill(new Rectangle(x, 82f, 210f, 36f), "Micro-Quiz Skenario", _tab == GamesenseTab.Quiz, Accent, AccentSoft, 13f))
        {
            _tab = GamesenseTab.Quiz;
            _activeField = ReplayField.None;
        }
        if (UiKit.DrawPill(new Rectangle(x + 220f, 82f, 210f, 36f), $"Checklist Replay ({_replayHistory.Count})", _tab == GamesenseTab.Replay, UiTheme.Teal, UiTheme.TealSoft, 13f))
        {
            _tab = GamesenseTab.Replay;
            _scrollOffset = 0;
        }

        float contentY = 132f;
        float contentH = MathF.Max(480f, h - contentY - 22f);

        if (_tab == GamesenseTab.Quiz)
            DrawQuizTab(x, contentY, cw, contentH);
        else
            DrawReplayTab(x, contentY, cw, contentH);

        if (_toastTimer > 0f && !string.IsNullOrEmpty(_toastText))
            UiKit.DrawToast(w * 0.5f, h - 18f, _toastText, _toastColor);
    }

    private void HandleInput(float dt)
    {
        if (_tab == GamesenseTab.Replay)
        {
            HandleReplayTyping();
            float wheel = Raylib.GetMouseWheelMove();
            if (MathF.Abs(wheel) > 0.01f)
                _scrollOffset = Math.Max(0, _scrollOffset - (int)MathF.Sign(wheel));
            return;
        }

        if (_quizStage == QuizStage.Setup)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Enter))
                StartQuizSession();
            return;
        }

        if (_quizStage == QuizStage.Summary)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.R))
                StartQuizSession();
            return;
        }

        // QuizStage.Active
        if (_selectedOption < 0)
        {
            _questionTimerSec += dt;
            if (Raylib.IsKeyPressed(KeyboardKey.One)) SelectAnswer(0);
            else if (Raylib.IsKeyPressed(KeyboardKey.Two)) SelectAnswer(1);
            else if (Raylib.IsKeyPressed(KeyboardKey.Three)) SelectAnswer(2);
            else if (Raylib.IsKeyPressed(KeyboardKey.Four)) SelectAnswer(3);
        }
        else
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.Space))
                AdvanceQuiz();
        }
    }

    // -------------------------------------------------------------------------
    // Sub-Tab 1: Micro-Quiz Skenario
    // -------------------------------------------------------------------------

    private void DrawQuizTab(float x, float y, float cw, float ch)
    {
        switch (_quizStage)
        {
            case QuizStage.Setup:
                DrawQuizSetup(x, y, cw, ch);
                break;
            case QuizStage.Active:
                DrawQuizActive(x, y, cw, ch);
                break;
            case QuizStage.Summary:
                DrawQuizSummary(x, y, cw, ch);
                break;
        }
    }

    private void DrawQuizSetup(float x, float y, float cw, float ch)
    {
        float cardW = MathF.Min(820f, cw);
        float cardH = MathF.Min(452f, ch - 34f);
        var card = new Rectangle(x + (cw - cardW) * 0.5f, y + MathF.Max(0f, (ch - cardH - 36f) * 0.5f), cardW, cardH);

        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 14f);
        UiKit.DrawAccentStripTop(card, Accent, 3f, 24f);

        float cx = card.X + 28f;
        float iw = card.Width - 56f;
        float cy = card.Y + 22f;

        UiKit.DrawText("LATIHAN KEPUTUSAN TAKTIS (GOLD–PLAT)", cx, cy, 11f, Accent, FontWeight.SemiBold, 0.55f);
        UiKit.DrawText("Micro-Quiz Skenario Valorant", cx, cy + 18f, 22f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText("Pilih keputusan paling disiplin berdasarkan kondisi ronde, jumlah pemain, dan info tersedia.", cx, cy + 50f, 13f, UiTheme.Muted);
        UiKit.DrawDividerH(cx, cy + 78f, iw);

        // Filter fokus
        cy += 94f;
        UiKit.DrawText("FOKUS SKENARIO", cx, cy, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        cy += 20f;

        float pillW4 = (iw - 24f) / 4f;
        if (UiKit.DrawPill(new Rectangle(cx, cy, pillW4, 34f), "Semua Fokus", !_selectedFilter.HasValue, Accent, AccentSoft, 12.5f))
            _selectedFilter = null;
        for (int i = 0; i < 3; i++)
        {
            var cat = GamesenseCatalog.AllCategories[i];
            if (UiKit.DrawPill(new Rectangle(cx + (i + 1) * (pillW4 + 8f), cy, pillW4, 34f), GamesenseCatalog.CategoryLabel(cat), _selectedFilter == cat, Accent, AccentSoft, 12.5f))
                _selectedFilter = cat;
        }
        cy += 42f;
        float pillW3 = (iw - 16f) / 3f;
        for (int i = 3; i < 6; i++)
        {
            var cat = GamesenseCatalog.AllCategories[i];
            if (UiKit.DrawPill(new Rectangle(cx + (i - 3) * (pillW3 + 8f), cy, pillW3, 34f), GamesenseCatalog.CategoryLabel(cat), _selectedFilter == cat, Accent, AccentSoft, 12.5f))
                _selectedFilter = cat;
        }

        // Jumlah soal
        cy += 54f;
        int available = _selectedFilter.HasValue
            ? GamesenseCatalog.Scenarios.Count(s => s.Category == _selectedFilter.Value)
            : GamesenseCatalog.Scenarios.Count;

        UiKit.DrawText("JUMLAH SOAL", cx, cy, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextRight($"Bank skenario aktif: {available} soal (opsi diacak tiap sesi)", cx + iw, cy, 11.5f, UiTheme.Muted, FontWeight.Mono);
        cy += 20f;
        float lw = 112f;
        for (int i = 0; i < SessionLengths.Length; i++)
        {
            int target = SessionLengths[i];
            string lbl = $"{target} Soal";
            if (UiKit.DrawPill(new Rectangle(cx + i * (lw + 8f), cy, lw, 34f), lbl, _lengthIdx == i, UiTheme.Teal, UiTheme.TealSoft, 12.5f))
                _lengthIdx = i;
        }

        // Recent stats box
        cy += 54f;
        var infoRect = new Rectangle(cx, cy, iw, 68f);
        UiKit.DrawCard(infoRect, UiTheme.InputBg, UiTheme.Divider, 10f);
        if (_quizHistory.Count > 0)
        {
            double avgAcc = _quizHistory.Take(10).Average(q => q.AccuracyPct);
            double avgSec = _quizHistory.Take(10).Average(q => q.AvgDecisionMs) / 1000.0;
            string weak = _quizHistory
                .Where(q => !string.IsNullOrWhiteSpace(q.WeakestCategory) && q.WeakestCategory != "Tidak Ada")
                .GroupBy(q => q.WeakestCategory)
                .OrderByDescending(g => g.Count())
                .Select(g => GamesenseCatalog.FormatCategoryFromCode(g.Key))
                .FirstOrDefault() ?? "—";
            UiKit.DrawText($"Statistik Terakhir ({_quizHistory.Count} sesi)", infoRect.X + 16f, infoRect.Y + 12f, 11.5f, UiTheme.Dim, FontWeight.SemiBold);
            UiKit.DrawText($"Avg Akurasi: {avgAcc:0.0}%   ·   Avg Keputusan: {avgSec:0.1}s   ·   Paling Sering Salah: {weak}", infoRect.X + 16f, infoRect.Y + 35f, 13f, UiTheme.Text, FontWeight.Mono);
        }
        else
        {
            UiKit.DrawText("Tips Penggunaan", infoRect.X + 16f, infoRect.Y + 12f, 11.5f, Accent, FontWeight.SemiBold);
            UiKit.DrawText("Kerjakan 1 sesi (5 soal, ~90 detik) sebelum ranked untuk mengaktifkan disiplin keputusan.", infoRect.X + 16f, infoRect.Y + 35f, 12.5f, UiTheme.Muted);
        }

        // CTA
        cy = card.Y + card.Height - 64f;
        if (UiKit.DrawPrimaryButton(new Rectangle(cx, cy, iw - 216f, 44f), "Mulai Micro-Quiz  [ENTER]", 14f))
            StartQuizSession();
        if (UiKit.DrawButton(new Rectangle(cx + iw - 204f, cy, 204f, 44f), "Buka Checklist Replay", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Teal, 13f))
            _tab = GamesenseTab.Replay;

        UiKit.DrawKeyHintBar(card.X + 160f, card.Y + card.Height + 14f, ("1–4", "Pilih Jawaban"), ("ENTER", "Mulai / Lanjut"), ("F1", "Dashboard"));
    }

    private void DrawQuizActive(float x, float y, float cw, float ch)
    {
        if (_currentIdx >= _questions.Count)
        {
            FinishQuizSession();
            return;
        }

        var q = _questions[_currentIdx];
        var s = q.Scenario;

        float cardW = MathF.Min(920f, cw);
        float cardH = MathF.Min(512f, ch);
        var card = new Rectangle(x + (cw - cardW) * 0.5f, y + MathF.Max(0f, (ch - cardH) * 0.5f), cardW, cardH);
        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 14f);
        UiKit.DrawAccentStripTop(card, Accent, 3f, 24f);

        float cx = card.X + 26f;
        float iw = card.Width - 52f;
        float cy = card.Y + 18f;

        // Top metadata row
        string progTxt = $"SOAL {_currentIdx + 1} / {_questions.Count}";
        UiKit.DrawText(progTxt, cx, cy + 3f, 11.5f, Accent, FontWeight.Bold, 0.5f);
        float badgeX = cx + UiKit.MeasureText(progTxt, 11.5f, FontWeight.Bold, 0.5f).X + 14f;
        string catTxt = GamesenseCatalog.CategoryLabel(s.Category).ToUpperInvariant();
        UiKit.DrawBadge(badgeX, cy, catTxt, UiTheme.Teal, UiTheme.TealSoft, 10.5f, FontWeight.Bold, 22f);
        float ctxX = badgeX + UiKit.MeasureBadgeWidth(catTxt, 10.5f, FontWeight.Bold) + 10f;
        UiKit.DrawText(s.ContextTag, ctxX, cy + 3f, 12.5f, UiTheme.Muted);

        string timeTxt = $"{_questionTimerSec:0.0}s";
        UiKit.DrawTextRight(timeTxt, cx + iw, cy + 3f, 12.5f, _questionTimerSec > 15f ? UiTheme.Yellow : UiTheme.Muted, FontWeight.Mono);

        // Situation badge + progress bar
        cy += 30f;
        float prog = (_currentIdx + (_selectedOption >= 0 ? 1 : 0)) / (float)Math.Max(1, _questions.Count);
        UiKit.DrawProgressBar(new Rectangle(cx, cy, iw, 5f), prog, Accent, UiTheme.InputBg);

        cy += 16f;
        UiKit.DrawBadge(cx, cy, s.SituationBadge, UiTheme.Yellow, UiTheme.YellowSoft, 11f, FontWeight.Mono, 22f);
        cy += 30f;

        // Prompt
        float nextY = UiKit.DrawWrappedText(s.Prompt, cx, cy, iw, 15.5f, 22f, UiTheme.Text, FontWeight.SemiBold, 3);
        cy = MathF.Max(cy + 48f, nextY + 12f);

        // Options (1..4)
        float optH = 44f;
        float optGap = 8f;
        for (int i = 0; i < q.ShuffledOptions.Length; i++)
        {
            var optRect = new Rectangle(cx, cy, iw, optH);
            bool answered = _selectedOption >= 0;
            bool isSelected = i == _selectedOption;
            bool isCorrect = i == q.CorrectIndex;
            bool hovered = !answered && UiKit.IsHovered(optRect);
            if (hovered) UiKit.RequestCursor(MouseCursor.PointingHand);
            if (hovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
                SelectAnswer(i);

            Color bg = UiTheme.InputBg;
            Color bdr = UiTheme.Border;
            Color keyBg = UiTheme.CardAlt;
            Color keyCol = UiTheme.Text;
            Color txtCol = UiTheme.Text;

            if (answered)
            {
                if (isCorrect)
                {
                    bg = UiTheme.GreenSoft;
                    bdr = UiTheme.Green;
                    keyBg = UiTheme.Green;
                    keyCol = UiTheme.PrimaryText;
                }
                else if (isSelected)
                {
                    bg = UiTheme.RedSoft;
                    bdr = UiTheme.Red;
                    keyBg = UiTheme.Red;
                    keyCol = UiTheme.PrimaryText;
                }
                else
                {
                    txtCol = UiTheme.Dim;
                }
            }
            else if (hovered)
            {
                bg = UiTheme.CardAlt;
                bdr = Accent;
                keyBg = AccentSoft;
                keyCol = Accent;
            }

            UiKit.DrawCard(optRect, bg, bdr, 9f);
            var keyBox = new Rectangle(optRect.X + 10f, optRect.Y + 9f, 26f, 26f);
            UiKit.DrawRoundedRectPx(keyBox, 6f, keyBg);
            UiKit.DrawTextCentered($"{i + 1}", keyBox, 12f, keyCol, FontWeight.Mono);

            string optText = UiKit.TruncateToWidth(q.ShuffledOptions[i], 13.5f, optRect.Width - 62f);
            UiKit.DrawTextMiddleLeft(optText, optRect.X + 48f, optRect, 13.5f, txtCol, isCorrect && answered ? FontWeight.SemiBold : FontWeight.Regular);

            cy += optH + optGap;
        }

        // Bottom explanation / callout bar
        float fbH = 104f;
        float fbY = card.Y + card.Height - fbH - 18f;
        var fbRect = new Rectangle(cx, fbY, iw, fbH);

        if (_selectedOption < 0)
        {
            UiKit.DrawCard(fbRect, UiTheme.InputBg, UiTheme.Divider, 10f);
            UiKit.DrawTextCentered("Tekan tombol [1–4] atau klik pilihan paling tepat menurutmu.", fbRect, 13f, UiTheme.Dim, FontWeight.Regular);
        }
        else
        {
            bool ok = _selectedOption == q.CorrectIndex;
            Color fc = ok ? UiTheme.Green : UiTheme.Red;
            Color fbg = ok ? UiTheme.GreenSoft : UiTheme.RedSoft;
            UiKit.DrawCard(fbRect, fbg, UiKit.WithAlpha(fc, 150), 10f);

            float textW = iw - 208f;
            string head = ok ? "KEPUTUSAN TEPAT" : $"KURANG TEPAT  ·  JAWABAN #{q.CorrectIndex + 1}";
            UiKit.DrawText(head, fbRect.X + 16f, fbRect.Y + 12f, 11.5f, fc, FontWeight.Bold, 0.4f);
            UiKit.DrawWrappedText(s.Explanation, fbRect.X + 16f, fbRect.Y + 32f, textW, 12.5f, 17f, UiTheme.Text, FontWeight.Regular, 2);
            UiKit.DrawText(UiKit.TruncateToWidth($"Jebakan umum: {s.CommonTrap}", 11.5f, textW), fbRect.X + 16f, fbRect.Y + 75f, 11.5f, UiTheme.Yellow);

            bool isLast = _currentIdx == _questions.Count - 1;
            string nextLbl = isLast ? "Lihat Hasil [ENTER]" : "Lanjut [ENTER]";
            if (UiKit.DrawPrimaryButton(new Rectangle(fbRect.X + fbRect.Width - 178f, fbRect.Y + 31f, 162f, 42f), nextLbl, 13f))
                AdvanceQuiz();
        }
    }

    private void DrawQuizSummary(float x, float y, float cw, float ch)
    {
        float cardW = MathF.Min(820f, cw);
        float cardH = MathF.Min(488f, ch);
        var card = new Rectangle(x + (cw - cardW) * 0.5f, y + MathF.Max(0f, (ch - cardH) * 0.5f), cardW, cardH);
        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 14f);
        UiKit.DrawAccentStripTop(card, UiTheme.Green, 3f, 24f);

        float cx = card.X + 28f;
        float iw = card.Width - 56f;
        float cy = card.Y + 22f;

        UiKit.DrawText("RINGKASAN MICRO-QUIZ GAMESENSE", cx, cy, 11f, Accent, FontWeight.SemiBold, 0.5f);
        string saveLbl = _savedThisQuiz ? "TERSIMPAN KE DB" : "TIDAK DISIMPAN";
        UiKit.DrawBadge(cx + iw - UiKit.MeasureBadgeWidth(saveLbl, 10.5f, FontWeight.Bold), cy - 2f, saveLbl, UiTheme.Green, UiTheme.GreenSoft, 10.5f, FontWeight.Bold, 22f);

        int total = _answers.Count;
        int ok = _answers.Count(a => a.IsCorrect);
        double acc = total > 0 ? ok * 100.0 / total : 0.0;
        double avgSec = total > 0 ? _answers.Average(a => a.DecisionMs) / 1000.0 : 0.0;
        string weakLbl = string.IsNullOrEmpty(_lastWeakestCategory) || _lastWeakestCategory == "Tidak Ada"
            ? "Tidak Ada"
            : GamesenseCatalog.FormatCategoryFromCode(_lastWeakestCategory);

        UiKit.DrawText(_selectedFilter.HasValue ? $"Fokus: {GamesenseCatalog.CategoryLabel(_selectedFilter.Value)}" : "Fokus: Semua Kategori", cx, cy + 18f, 22f, UiTheme.Text, FontWeight.Bold);

        cy += 58f;
        float kw = (iw - 36f) / 4f;
        DrawMiniTile(new Rectangle(cx, cy, kw, 72f), "SKOR BENAR", $"{ok}/{total}", UiTheme.Green);
        DrawMiniTile(new Rectangle(cx + kw + 12f, cy, kw, 72f), "AKURASI", $"{acc:0.0}%", acc >= 75.0 ? UiTheme.Green : (acc >= 50.0 ? UiTheme.Yellow : UiTheme.Red));
        DrawMiniTile(new Rectangle(cx + (kw + 12f) * 2f, cy, kw, 72f), "AVG KEPUTUSAN", $"{avgSec:0.1}s", UiTheme.Teal);
        DrawMiniTile(new Rectangle(cx + (kw + 12f) * 3f, cy, kw, 72f), "PERLU DILATIH", UiKit.TruncateToWidth(weakLbl, 15f, kw - 24f, FontWeight.Bold), weakLbl == "Tidak Ada" ? UiTheme.Green : UiTheme.Yellow, valSize: 15f, valWeight: FontWeight.Bold);

        // Breakdown per kategori
        cy += 88f;
        var brBox = new Rectangle(cx, cy, iw, 232f);
        UiKit.DrawCard(brBox, UiTheme.InputBg, UiTheme.Divider, 10f);
        UiKit.DrawText("AKURASI PER KATEGORI", brBox.X + 18f, brBox.Y + 14f, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);

        var grouped = _answers
            .GroupBy(a => a.Category)
            .OrderBy(g => g.Count(a => a.IsCorrect) / (double)g.Count())
            .ToList();

        float by = brBox.Y + 40f;
        foreach (var g in grouped)
        {
            int gOk = g.Count(a => a.IsCorrect);
            int gTot = g.Count();
            float ratio = gTot > 0 ? (float)gOk / gTot : 0f;
            Color col = ratio >= 0.75f ? UiTheme.Green : (ratio >= 0.5f ? UiTheme.Yellow : UiTheme.Red);

            UiKit.DrawText(GamesenseCatalog.FormatCategoryFromCode(g.Key), brBox.X + 18f, by, 13f, UiTheme.Text);
            UiKit.DrawTextRight($"{gOk}/{gTot} ({ratio * 100f:0}%)", brBox.X + brBox.Width - 18f, by, 12f, col, FontWeight.Mono);
            UiKit.DrawProgressBar(new Rectangle(brBox.X + 18f, by + 19f, brBox.Width - 36f, 6f), ratio, col, UiTheme.Card);
            by += 31f;
            if (by > brBox.Y + brBox.Height - 28f) break;
        }

        // Actions
        cy = card.Y + card.Height - 62f;
        if (UiKit.DrawPrimaryButton(new Rectangle(cx, cy, iw - 420f, 42f), "Ulangi Quiz  [ENTER]", 13.5f))
            StartQuizSession();
        if (UiKit.DrawButton(new Rectangle(cx + iw - 408f, cy, 128f, 42f), "Ganti Fokus", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 13f))
            _quizStage = QuizStage.Setup;
        if (UiKit.DrawButton(new Rectangle(cx + iw - 268f, cy, 136f, 42f), "Replay Check", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Teal, 13f))
            _tab = GamesenseTab.Replay;
        if (UiKit.DrawButton(new Rectangle(cx + iw - 120f, cy, 120f, 42f), "Dashboard", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 13f))
            RequestExitToDashboard = true;
    }

    private void StartQuizSession()
    {
        int count = SessionLengths[_lengthIdx];
        _questions = GamesenseCatalog.PickSession(_selectedFilter, count, _rng);
        _answers.Clear();
        _currentIdx = 0;
        _selectedOption = -1;
        _questionTimerSec = 0f;
        _savedThisQuiz = false;
        _lastWeakestCategory = "";
        _quizStage = QuizStage.Active;
    }

    private void SelectAnswer(int idx)
    {
        if (_currentIdx >= _questions.Count || _selectedOption >= 0) return;
        var q = _questions[_currentIdx];
        if (idx < 0 || idx >= q.ShuffledOptions.Length) return;

        _selectedOption = idx;
        _answers.Add(new QuizAnswerSummary(
            q.Scenario.Id,
            GamesenseCatalog.CategoryCode(q.Scenario.Category),
            idx,
            q.CorrectIndex,
            Math.Round(_questionTimerSec * 1000.0, 0)));
    }

    private void AdvanceQuiz()
    {
        if (_currentIdx < _questions.Count - 1)
        {
            _currentIdx++;
            _selectedOption = -1;
            _questionTimerSec = 0f;
        }
        else
        {
            FinishQuizSession();
        }
    }

    private void FinishQuizSession()
    {
        _quizStage = QuizStage.Summary;
        if (_answers.Count == 0 || _savedThisQuiz) return;

        int total = _answers.Count;
        int ok = _answers.Count(a => a.IsCorrect);
        double acc = ok * 100.0 / total;
        double avgMs = _answers.Average(a => a.DecisionMs);

        var missedGroup = _answers
            .Where(a => !a.IsCorrect)
            .GroupBy(a => a.Category)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();
        _lastWeakestCategory = missedGroup?.Key ?? "Tidak Ada";

        var rec = new GamesenseQuizRecord
        {
            DateLocal = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            CategoryFilter = _selectedFilter.HasValue ? GamesenseCatalog.CategoryCode(_selectedFilter.Value) : "All",
            TotalQuestions = total,
            CorrectCount = ok,
            AccuracyPct = Math.Round(acc, 1),
            AvgDecisionMs = Math.Round(avgMs, 0),
            WeakestCategory = _lastWeakestCategory,
            AnswersJson = JsonSerializer.Serialize(_answers)
        };
        _db.InsertGamesenseQuizSession(rec);
        _savedThisQuiz = true;
        RefreshData();
        ShowToast($"Quiz tersimpan: {ok}/{total} benar ({acc:0}%)", UiTheme.Green);
    }

    // -------------------------------------------------------------------------
    // Sub-Tab 2: Checklist Evaluasi Replay Valorant
    // -------------------------------------------------------------------------

    private void DrawReplayTab(float x, float y, float cw, float ch)
    {
        float formW = MathF.Min(510f, cw * 0.48f);
        var f = new Rectangle(x, y, formW, ch);
        UiKit.DrawCardElevated(f, UiTheme.Card, UiTheme.Border, 12f);

        float fx = f.X + 18f;
        float fw = f.Width - 36f;
        float cy = f.Y + 12f;

        // Form Header + Live Discipline Badge
        int passed = GamesenseCatalog.CountPassedChecks(_checksMask);
        int totalChk = GamesenseCatalog.ReplayChecklist.Length;
        Color passCol = passed >= 5 ? UiTheme.Green : (passed >= 3 ? UiTheme.Yellow : UiTheme.Red);
        Color passSoft = passed >= 5 ? UiTheme.GreenSoft : (passed >= 3 ? UiTheme.YellowSoft : UiTheme.RedSoft);

        UiKit.DrawText("Checklist Ronde Replay", fx, cy + 2f, 15.5f, UiTheme.Text, FontWeight.SemiBold);
        string scoreBadge = $"{passed}/{totalChk} OK";
        UiKit.DrawBadge(fx + fw - UiKit.MeasureBadgeWidth(scoreBadge, 11f, FontWeight.Mono), cy, scoreBadge, passCol, passSoft, 11f, FontWeight.Mono, 22f);
        cy += 28f;

        // Map Pills (2x4)
        float mw = (fw - 18f) / 4f;
        for (int i = 0; i < GamesenseCatalog.CommonMaps.Length; i++)
        {
            int row = i / 4;
            int col = i % 4;
            string map = GamesenseCatalog.CommonMaps[i];
            if (UiKit.DrawPill(new Rectangle(fx + col * (mw + 6f), cy + row * 28f, mw, 24f), map, _formMap == map, UiTheme.Teal, UiTheme.TealSoft, 11.5f))
                _formMap = map;
        }
        cy += 58f;

        // Round + Result row
        float rndW = 112f;
        UiKit.DrawText("Ronde", fx, cy, 11.5f, UiTheme.Muted, FontWeight.SemiBold);
        var rndRect = new Rectangle(fx, cy + 16f, rndW, 26f);
        bool rndActive = _activeField == ReplayField.Round;
        bool rndHov = UiKit.IsHovered(rndRect);
        if (rndHov) UiKit.RequestCursor(MouseCursor.IBeam);
        UiKit.DrawCard(rndRect, UiTheme.InputBg, rndActive ? UiTheme.Teal : (rndHov ? UiTheme.BorderBright : UiTheme.Border), 7f);
        if (rndHov && Raylib.IsMouseButtonPressed(MouseButton.Left))
            _activeField = ReplayField.Round;
        UiKit.DrawTextCentered(_formRound + (rndActive ? "|" : ""), rndRect, 12.5f, UiTheme.Text, FontWeight.Mono);

        UiKit.DrawText("Hasil Match", fx + rndW + 12f, cy, 11.5f, UiTheme.Muted, FontWeight.SemiBold);
        float resTotalW = fw - rndW - 12f;
        float resW = (resTotalW - 12f) / 3f;
        if (UiKit.DrawPill(new Rectangle(fx + rndW + 12f, cy + 16f, resW, 26f), "WIN", _formResult == "WIN", UiTheme.Green, UiTheme.GreenSoft, 11.5f)) _formResult = "WIN";
        if (UiKit.DrawPill(new Rectangle(fx + rndW + 12f + resW + 6f, cy + 16f, resW, 26f), "LOSS", _formResult == "LOSS", UiTheme.Red, UiTheme.RedSoft, 11.5f)) _formResult = "LOSS";
        if (UiKit.DrawPill(new Rectangle(fx + rndW + 12f + (resW + 6f) * 2f, cy + 16f, resW, 26f), "DRAW", _formResult == "DRAW", UiTheme.Yellow, UiTheme.YellowSoft, 11.5f)) _formResult = "DRAW";
        cy += 50f;

        // Penyebab mati utama di ronde itu
        UiKit.DrawText("Penyebab mati / salah utama di ronde ini", fx, cy, 11.5f, UiTheme.Muted, FontWeight.SemiBold);
        cy += 17f;
        float c3w = (fw - 12f) / 3f;
        for (int i = 0; i < 3; i++)
        {
            if (UiKit.DrawPill(new Rectangle(fx + i * (c3w + 6f), cy, c3w, 24f), DeathCauses.All[i], _formCause == DeathCauses.All[i], UiTheme.Red, UiTheme.RedSoft, 11f))
                _formCause = DeathCauses.All[i];
        }
        cy += 28f;
        float c2w = (fw - 6f) / 2f;
        for (int i = 3; i < 5; i++)
        {
            if (UiKit.DrawPill(new Rectangle(fx + (i - 3) * (c2w + 6f), cy, c2w, 24f), DeathCauses.All[i], _formCause == DeathCauses.All[i], UiTheme.Red, UiTheme.RedSoft, 11.5f))
                _formCause = DeathCauses.All[i];
        }
        cy += 32f;

        // 6 Checklist Items
        UiKit.DrawText("Klik item yang sudah disiplin saat menonton Replay:", fx, cy, 11.5f, UiTheme.Muted, FontWeight.SemiBold);
        cy += 16f;
        float rowH = 27f;
        float rowGap = 3f;
        foreach (var item in GamesenseCatalog.ReplayChecklist)
        {
            int bit = 1 << item.BitIndex;
            bool checkedItem = (_checksMask & bit) != 0;
            var rr = new Rectangle(fx, cy, fw, rowH);
            bool hov = UiKit.IsHovered(rr);
            if (hov) UiKit.RequestCursor(MouseCursor.PointingHand);
            if (hov && Raylib.IsMouseButtonPressed(MouseButton.Left))
                _checksMask ^= bit;

            UiKit.DrawCard(rr, checkedItem ? UiTheme.GreenSoft : (hov ? UiTheme.CardAlt : UiTheme.InputBg), checkedItem ? UiKit.WithAlpha(UiTheme.Green, 145) : (hov ? UiTheme.BorderBright : UiTheme.Divider), 7f);

            var statusBox = new Rectangle(rr.X + 8f, rr.Y + 5f, 38f, 17f);
            UiKit.DrawRoundedRectPx(statusBox, 4f, checkedItem ? UiTheme.Green : UiTheme.CardAlt);
            UiKit.DrawTextCentered(checkedItem ? "OK" : "FIX", statusBox, 10f, checkedItem ? UiTheme.PrimaryText : UiTheme.Dim, FontWeight.Bold);

            string itemTitle = UiKit.TruncateToWidth(item.Title, 12f, rr.Width - 62f, checkedItem ? FontWeight.SemiBold : FontWeight.Regular);
            UiKit.DrawTextMiddleLeft(itemTitle, rr.X + 54f, rr, 12f, checkedItem ? UiTheme.Text : UiTheme.Muted, checkedItem ? FontWeight.SemiBold : FontWeight.Regular);
            cy += rowH + rowGap;
        }

        // Lesson note (1 baris action item)
        cy += 5f;
        var noteRect = new Rectangle(fx, cy, fw, 32f);
        bool noteActive = _activeField == ReplayField.Lesson;
        bool noteHov = UiKit.IsHovered(noteRect);
        if (noteHov) UiKit.RequestCursor(MouseCursor.IBeam);
        UiKit.DrawCard(noteRect, UiTheme.InputBg, noteActive ? UiTheme.Teal : (noteHov ? UiTheme.BorderBright : UiTheme.Border), 7f);
        if (noteHov && Raylib.IsMouseButtonPressed(MouseButton.Left))
            _activeField = ReplayField.Lesson;
        string noteText = string.IsNullOrEmpty(_formLesson) && !noteActive
            ? "1 perbaikan utama (misal: tunggu flash sebelum peek B)"
            : _formLesson + (noteActive ? "|" : "");
        UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(noteText, 12f, fw - 20f), noteRect.X + 10f, noteRect, 12f, string.IsNullOrEmpty(_formLesson) && !noteActive ? UiTheme.Dim : UiTheme.Text);

        // Save button docked cleanly at bottom of card
        float saveY = f.Y + f.Height - 48f;
        if (UiKit.DrawPrimaryButton(new Rectangle(fx, saveY, fw, 36f), "Simpan Evaluasi Replay", 13.5f))
        {
            var rec = new ReplayReviewRecord
            {
                DateLocal = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                MapName = _formMap,
                RoundLabel = string.IsNullOrWhiteSpace(_formRound) ? "R01" : _formRound.Trim().ToUpperInvariant(),
                MatchResult = _formResult,
                DeathCause = _formCause,
                ChecksPassed = passed,
                ChecksTotal = totalChk,
                ChecksMask = _checksMask,
                LessonNote = _formLesson.Trim()
            };
            _db.InsertReplayReview(rec);
            _formLesson = "";
            _activeField = ReplayField.None;
            _scrollOffset = 0;
            RefreshData();
            ShowToast($"Evaluasi tersimpan: {rec.MapName} {rec.RoundLabel} ({rec.ChecksPassed}/{rec.ChecksTotal} OK)", UiTheme.Green);
        }

        // Right Column: Summary + Saved Replay Reviews
        float rx = f.X + formW + 16f;
        float rw = cw - formW - 16f;

        var summaryRect = new Rectangle(rx, y, rw, 86f);
        UiKit.DrawCardElevated(summaryRect, UiTheme.Card, UiTheme.Border, 12f);
        UiKit.DrawAccentStripTop(summaryRect, UiTheme.Teal, 2.5f, 16f);

        if (_replayHistory.Count > 0)
        {
            double avgPass = _replayHistory.Average(r => r.ChecksPassed);
            string topMiss = FindTopMissedChecklistItem();
            UiKit.DrawText("POLA KELEMAHAN DARI REPLAY", summaryRect.X + 18f, summaryRect.Y + 14f, 10.5f, UiTheme.Teal, FontWeight.SemiBold, 0.45f);
            UiKit.DrawTextRight($"Avg Disiplin: {avgPass:0.0}/6", summaryRect.X + summaryRect.Width - 18f, summaryRect.Y + 13f, 11.5f, UiTheme.Text, FontWeight.Mono);
            UiKit.DrawText(UiKit.TruncateToWidth(topMiss, 14f, rw - 36f, FontWeight.Bold), summaryRect.X + 18f, summaryRect.Y + 34f, 14f, UiTheme.Yellow, FontWeight.Bold);
            UiKit.DrawText($"Berdasarkan {_replayHistory.Count} ronde tersimpan · fokus perbaiki 1 item ini dulu di ranked.", summaryRect.X + 18f, summaryRect.Y + 58f, 11.5f, UiTheme.Muted);
        }
        else
        {
            UiKit.DrawText("CARA PAKAI COMPANION REPLAY", summaryRect.X + 18f, summaryRect.Y + 14f, 10.5f, UiTheme.Teal, FontWeight.SemiBold, 0.45f);
            UiKit.DrawText("Buka Replay Valorant -> tonton 2–3 kematian terbesar -> isi checklist di kiri.", summaryRect.X + 18f, summaryRect.Y + 37f, 13f, UiTheme.Text, FontWeight.SemiBold);
            UiKit.DrawText("Tidak ada overlay/injeksi ke game (100% aman Vanguard).", summaryRect.X + 18f, summaryRect.Y + 59f, 11.5f, UiTheme.Muted);
        }

        // List Card
        var listRect = new Rectangle(rx, y + 98f, rw, ch - 98f);
        UiKit.DrawCardElevated(listRect, UiTheme.Card, UiTheme.Border, 12f);

        const string title = "Riwayat Evaluasi";
        UiKit.DrawText(title, listRect.X + 18f, listRect.Y + 16f, 15f, UiTheme.Text, FontWeight.SemiBold);
        float tw = UiKit.MeasureText(title, 15f, FontWeight.SemiBold).X;
        UiKit.DrawBadge(listRect.X + 18f + tw + 10f, listRect.Y + 15f, $"{_replayHistory.Count}", UiTheme.Teal, UiTheme.TealSoft, 10.5f, FontWeight.Mono, 22f);

        if (_replayHistory.Count > 0)
        {
            string delLabel = _confirmDeleteLast ? "Klik lagi utk Hapus" : "Hapus Terbaru";
            Color delCol = _confirmDeleteLast ? UiTheme.Red : UiTheme.Muted;
            if (UiKit.DrawButton(new Rectangle(listRect.X + listRect.Width - 154f, listRect.Y + 13f, 138f, 28f), delLabel, UiTheme.InputBg, UiTheme.RedSoft, _confirmDeleteLast ? UiTheme.Red : UiTheme.Border, delCol, 11.5f))
            {
                if (_confirmDeleteLast)
                {
                    _db.DeleteReplayReview(_replayHistory[0].Id);
                    _confirmDeleteLast = false;
                    RefreshData();
                    ShowToast("Evaluasi replay terbaru dihapus.", UiTheme.Yellow);
                }
                else
                {
                    _confirmDeleteLast = true;
                    _confirmDeleteTimer = 4.0f;
                }
            }
        }

        if (_replayHistory.Count == 0)
        {
            UiKit.DrawTextCentered("Belum ada catatan evaluasi Replay.", listRect, 13.5f, UiTheme.Dim, FontWeight.Regular);
            return;
        }

        float ly = listRect.Y + 52f;
        float availH = listRect.Height - 66f;
        int visible = Math.Max(1, (int)(availH / 56f));
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _replayHistory.Count - visible));
        float rowW = listRect.Width - (_replayHistory.Count > visible ? 44f : 32f);

        for (int i = _scrollOffset; i < Math.Min(_replayHistory.Count, _scrollOffset + visible); i++)
        {
            var r = _replayHistory[i];
            var rr = new Rectangle(listRect.X + 16f, ly, rowW, 49f);
            bool hov = UiKit.IsHovered(rr);
            UiKit.DrawCard(rr, hov ? UiTheme.CardAlt : UiTheme.InputBg, hov ? UiTheme.BorderBright : UiTheme.Divider, 8f);

            Color scoreCol = r.ChecksPassed >= 5 ? UiTheme.Green : (r.ChecksPassed >= 3 ? UiTheme.Yellow : UiTheme.Red);
            Color scoreSoft = r.ChecksPassed >= 5 ? UiTheme.GreenSoft : (r.ChecksPassed >= 3 ? UiTheme.YellowSoft : UiTheme.RedSoft);
            UiKit.DrawBadge(rr.X + 10f, rr.Y + 13.5f, $"{r.ChecksPassed}/{r.ChecksTotal}", scoreCol, scoreSoft, 10.5f, FontWeight.Mono, 22f);

            float textX = rr.X + 68f;
            UiKit.DrawText($"{r.MapName} {r.RoundLabel}", textX, rr.Y + 8f, 13f, UiTheme.Text, FontWeight.SemiBold);
            Color resCol = r.MatchResult == "WIN" ? UiTheme.Green : (r.MatchResult == "LOSS" ? UiTheme.Red : UiTheme.Yellow);
            UiKit.DrawText($"· {r.MatchResult}", textX + UiKit.MeasureText($"{r.MapName} {r.RoundLabel}", 13f, FontWeight.SemiBold).X + 6f, rr.Y + 9f, 11.5f, resCol, FontWeight.Mono);

            string causeTxt = UiKit.TruncateToWidth(r.DeathCause, 11.5f, 150f, FontWeight.SemiBold);
            UiKit.DrawTextRight(causeTxt, rr.X + rr.Width - 12f, rr.Y + 9f, 11.5f, UiTheme.Red, FontWeight.SemiBold);

            string sub = string.IsNullOrEmpty(r.LessonNote) ? r.TimestampLocal : $"{r.TimestampLocal} · {r.LessonNote}";
            UiKit.DrawText(UiKit.TruncateToWidth(sub, 11.5f, rr.Width - 82f), textX, rr.Y + 27f, 11.5f, UiTheme.Dim);

            ly += 56f;
        }

        DrawMiniScrollbar(listRect.X + listRect.Width - 13f, listRect.Y + 52f, availH - 4f, _scrollOffset, visible, _replayHistory.Count);
    }

    private string FindTopMissedChecklistItem()
    {
        var counts = new int[GamesenseCatalog.ReplayChecklist.Length];
        foreach (var r in _replayHistory)
        {
            for (int i = 0; i < counts.Length; i++)
            {
                if ((r.ChecksMask & (1 << i)) == 0)
                    counts[i]++;
            }
        }

        int bestIdx = -1;
        int bestCount = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] > bestCount)
            {
                bestCount = counts[i];
                bestIdx = i;
            }
        }

        if (bestIdx < 0) return "Semua poin checklist terpenuhi!";
        return $"{GamesenseCatalog.ReplayChecklist[bestIdx].Title} ({bestCount}× perlu perbaikan)";
    }

    private void HandleReplayTyping()
    {
        if (_activeField == ReplayField.None) return;

        if (Raylib.IsKeyPressed(KeyboardKey.Escape) || Raylib.IsKeyPressed(KeyboardKey.Enter))
        {
            _activeField = ReplayField.None;
            return;
        }

        if (_activeField == ReplayField.Round)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Backspace) && _formRound.Length > 0)
                _formRound = _formRound[..^1];

            int ch = Raylib.GetCharPressed();
            while (ch > 0)
            {
                if (ch >= 32 && ch <= 126 && _formRound.Length < 8)
                    _formRound += (char)ch;
                ch = Raylib.GetCharPressed();
            }
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Backspace) && _formLesson.Length > 0)
            _formLesson = _formLesson[..^1];

        int lch = Raylib.GetCharPressed();
        while (lch > 0)
        {
            if (lch >= 32 && lch <= 126 && _formLesson.Length < 64)
                _formLesson += (char)lch;
            lch = Raylib.GetCharPressed();
        }
    }

    private void ShowToast(string msg, Color col)
    {
        _toastText = msg;
        _toastColor = col;
        _toastTimer = 3.0f;
    }

    private static void DrawMiniTile(
        Rectangle rect, string label, string value, Color col,
        float valSize = 21f, FontWeight valWeight = FontWeight.Mono)
    {
        UiKit.DrawCard(rect, UiTheme.InputBg, UiTheme.Divider, 9f);
        UiKit.DrawText(label, rect.X + 12f, rect.Y + 10f, 10f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
        UiKit.DrawText(value, rect.X + 12f, rect.Y + 30f, valSize, col, valWeight);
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
}
