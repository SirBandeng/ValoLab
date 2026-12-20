using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Raylib_cs;
using ValoLab.Arena;
using ValoLab.Core;
using ValoLab.Data;
using ValoLab.Ui;

namespace ValoLab.Movement;

public enum MovementDrillType
{
    DeadzoneRhythm,
    StrafeBurst,
    PeekAndClear
}

public enum MovementExitTarget
{
    None,
    Dashboard,
    AimDrill
}

public sealed class MovementTrainerEngine
{
    private enum Stage { Setup, Active, Summary }
    private enum PeekStage { SwingAndShoot, TuckBack }

    private readonly record struct ShotBarSample(
        float SignedSpeedMps,
        ShotTimingClassification Timing,
        bool BlockedByWall);

    private readonly record struct ShotTracer(
        Vector3 Start,
        Vector3 End,
        float RemainingSec,
        float TotalSec,
        Color Color,
        bool ShowImpactDot);

    private static readonly Color ColOverBurst = new((byte)255, (byte)158, (byte)84, (byte)255);
    private static readonly Color ColCoverEdge = new((byte)79, (byte)216, (byte)201, (byte)210);
    private static readonly Color ColLaneRail = new((byte)44, (byte)62, (byte)86, (byte)185);
    private static readonly Color ColWallHit = new((byte)185, (byte)198, (byte)218, (byte)255);

    private static readonly float[] Distances = { 15f, 25f, 35f };
    private static readonly int[] DurationsSec = { 30, 60, 90 };

    private const float FireIntervalSec = 0.105f;
    private const float HitPulseDuration = 0.22f;
    private const float HitFlashDuration = 0.12f;
    private const float CoverZ = -4.5f;
    private const float CoverDepth = 0.45f;
    private const float CoverWidth = 10.0f;
    private const float CoverHeight = 3.2f;
    private const float MaxBarSamples = 16;

    private readonly SessionConfig _config;
    private readonly ValoLabDb _db;
    private readonly MovementPhysics _physics = new();
    private readonly MovementSessionStats _stats = new();
    private readonly Random _rng = new();
    private readonly List<ShotBarSample> _barSamples = new();
    private readonly List<ShotTracer> _tracers = new();

    private Stage _stage = Stage.Setup;
    private MovementDrillType _drill = MovementDrillType.DeadzoneRhythm;
    private int _distanceIdx;
    private int _durationIdx = 1; // default 60 detik
    private bool _peekRight = true;
    private PeekStage _peekStage = PeekStage.SwingAndShoot;

    private bool _usingRawInput;
    private bool _isFullscreen;
    private float _remainingSec;
    private float _elapsedSec;
    private float _fireCooldown;
    private float _hitFlashTimer;
    private float _hitPulseTimer;
    private float _summaryLockTimer;
    private Vector3 _lastHitPos;

    private Vector3 _targetHeadPos;
    private float _lastTargetAngleDeg;
    private MovementTelemetrySnapshot _lastTelemetry;

    // Feedback & metrik tambahan (tanpa perlu mengubah MovementPhysics.cs)
    private double _lastSeenFlipMs;
    private double _sumFlipMs;
    private int _flipSampleCount;
    private float _peakSpeedSinceShot;
    private int _wallBlockedShots;
    private float _feedbackTimer;
    private string _feedbackTitle = "";
    private string _feedbackDetail = "";
    private Color _feedbackColor = UiTheme.Muted;
    private bool _savedThisRun;

    public double YawDeg { get; private set; }
    public double PitchDeg { get; private set; }
    public Vector3 CameraPos => _physics.GetEyePosition();
    public bool NeedsCursorLock => _stage == Stage.Active;
    public MovementExitTarget ExitTarget { get; set; } = MovementExitTarget.None;

    private float ActiveDistance => Distances[_distanceIdx];
    private int ActiveDurationSec => DurationsSec[_durationIdx];

    public MovementTrainerEngine(SessionConfig config, ValoLabDb db)
    {
        _config = config;
        _db = db;
    }

    public void Enter()
    {
        _stage = Stage.Setup;
        ExitTarget = MovementExitTarget.None;
        _savedThisRun = false;
        _tracers.Clear();
        _barSamples.Clear();
    }

    public void Update(float dt, double dx, double dy, bool usingRawInput, bool isFullscreen)
    {
        _usingRawInput = usingRawInput;
        _isFullscreen = isFullscreen;

        if (_stage == Stage.Setup)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Enter))
                StartActiveRun();
            return;
        }

        if (_stage == Stage.Summary)
        {
            if (_summaryLockTimer > 0f) _summaryLockTimer = MathF.Max(0f, _summaryLockTimer - dt);
            if (_summaryLockTimer <= 0f)
            {
                if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.R))
                    StartActiveRun();
            }
            return;
        }

        // Hotkeys saat drill aktif
        if (Raylib.IsKeyPressed(KeyboardKey.R))
        {
            StartActiveRun();
            return;
        }

        if (_drill == MovementDrillType.PeekAndClear && Raylib.IsKeyPressed(KeyboardKey.Q))
        {
            _peekRight = !_peekRight;
            ResetPeekPositionAndTarget();
            SetFeedback("SISI BERGANTI", _peekRight ? "Swing Kanan" : "Swing Kiri", UiTheme.Teal);
        }

        // Timer mundur & animasi feedback
        _remainingSec = MathF.Max(0f, _remainingSec - dt);
        _elapsedSec += dt;
        if (_fireCooldown > 0f) _fireCooldown = MathF.Max(0f, _fireCooldown - dt);
        if (_hitFlashTimer > 0f) _hitFlashTimer = MathF.Max(0f, _hitFlashTimer - dt);
        if (_hitPulseTimer > 0f) _hitPulseTimer = MathF.Max(0f, _hitPulseTimer - dt);
        if (_feedbackTimer > 0f) _feedbackTimer = MathF.Max(0f, _feedbackTimer - dt);

        for (int i = _tracers.Count - 1; i >= 0; i--)
        {
            var t = _tracers[i];
            float rem = t.RemainingSec - dt;
            if (rem <= 0f) _tracers.RemoveAt(i);
            else _tracers[i] = t with { RemainingSec = rem };
        }

        // Mouse look dengan sens aktif yang sama persis dengan AimDrill / Kalibrasi
        double activeSens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
        var (dYaw, dPitch) = AimMath.MouseCountsToAngles(dx, dy, activeSens);
        YawDeg = NormalizeYaw(YawDeg + dYaw);
        PitchDeg = Math.Clamp(PitchDeg + dPitch, -85.0, 85.0);

        // Input gerak WASD + Walk (Shift) + Crouch (Ctrl)
        bool left = Raylib.IsKeyDown(KeyboardKey.A);
        bool right = Raylib.IsKeyDown(KeyboardKey.D);
        bool fwd = Raylib.IsKeyDown(KeyboardKey.W);
        bool back = Raylib.IsKeyDown(KeyboardKey.S);
        bool walk = Raylib.IsKeyDown(KeyboardKey.LeftShift) || Raylib.IsKeyDown(KeyboardKey.RightShift);
        bool crouch = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl);

        _lastTelemetry = _physics.Step(left, right, fwd, back, YawDeg, dt, walk, crouch);
        if (_lastTelemetry.HorizontalSpeedMps > _peakSpeedSinceShot)
            _peakSpeedSinceShot = _lastTelemetry.HorizontalSpeedMps;

        if (_lastTelemetry.LastFlipToDeadzoneMs > 1.0 &&
            Math.Abs(_lastTelemetry.LastFlipToDeadzoneMs - _lastSeenFlipMs) > 0.05)
        {
            _lastSeenFlipMs = _lastTelemetry.LastFlipToDeadzoneMs;
            _sumFlipMs += _lastTelemetry.LastFlipToDeadzoneMs;
            _flipSampleCount++;
        }

        // Deteksi kembali ke cover di Peek & Clear
        if (_drill == MovementDrillType.PeekAndClear && _peekStage == PeekStage.TuckBack)
        {
            float px = _lastTelemetry.PositionX;
            bool safeMargin = _peekRight ? px <= -0.65f : px >= 0.65f;
            if (safeMargin && IsLineOccludedByWall(CameraPos, _targetHeadPos))
            {
                _peekStage = PeekStage.SwingAndShoot;
                SpawnPeekTarget();
                SetFeedback("SIAP PEEK", "Swing & lepas 1-2 peluru", UiTheme.Teal);
            }
        }

        // Tembak (mendukung single tap maupun tahan LMB untuk menguji disiplin burst)
        bool wantsFire = Raylib.IsMouseButtonPressed(MouseButton.Left) ||
                         (Raylib.IsMouseButtonDown(MouseButton.Left) && _fireCooldown <= 0f);
        if (wantsFire && _fireCooldown <= 0f)
        {
            FireShot();
            _fireCooldown = FireIntervalSec;
        }

        if (_remainingSec <= 0f)
            FinishRun();
    }

    public void RenderWorld()
    {
        ArenaVisuals.DrawFloorGrid();
        ArenaVisuals.DrawRangeWalls();
        DrawMovementLaneMarker();

        if (_drill == MovementDrillType.PeekAndClear)
            DrawPeekCoverWall();

        bool showTarget = !(_drill == MovementDrillType.PeekAndClear && _peekStage == PeekStage.TuckBack);
        if (showTarget)
        {
            Color headCol = _drill == MovementDrillType.DeadzoneRhythm && _lastTelemetry.IsInDeadzone
                ? ArenaVisuals.TargetTrackOn
                : ArenaVisuals.TargetHead;
            ArenaVisuals.DrawTargetBot(_targetHeadPos, AimMath.HeadRadiusMeters, headCol);
        }

        if (_hitPulseTimer > 0f)
            ArenaVisuals.DrawHitPulse(_lastHitPos, 1f - (_hitPulseTimer / HitPulseDuration));

        // Gambar bullet tracer sesaat mengikuti arah peluru terdeviasi
        foreach (var tr in _tracers)
        {
            float a01 = Math.Clamp(tr.RemainingSec / tr.TotalSec, 0f, 1f);
            Color lineCol = UiKit.WithAlpha(tr.Color, (byte)(a01 * 215f));
            Raylib.DrawLine3D(tr.Start, tr.End, lineCol);
            if (tr.ShowImpactDot)
                Raylib.DrawSphere(tr.End, 0.045f, UiKit.WithAlpha(tr.Color, (byte)(a01 * 240f)));
        }
    }

    public void RenderHud(int w, int h, int fps)
    {
        switch (_stage)
        {
            case Stage.Setup:
                RenderSetupScreen(w, h);
                break;
            case Stage.Active:
                RenderActiveHud(w, h, fps);
                break;
            case Stage.Summary:
                RenderSummaryScreen(w, h);
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Logika Drill & Fisika Tembakan
    // -------------------------------------------------------------------------

    private void StartActiveRun()
    {
        ConfigureArenaBounds();
        _stats.Reset();
        _barSamples.Clear();
        _tracers.Clear();

        _remainingSec = ActiveDurationSec;
        _elapsedSec = 0f;
        _fireCooldown = 0.25f; // cegah klik tombol Mulai memicu tembakan pertama
        _hitFlashTimer = 0f;
        _hitPulseTimer = 0f;
        _feedbackTimer = 0f;
        _savedThisRun = false;
        _wallBlockedShots = 0;
        _lastSeenFlipMs = 0;
        _sumFlipMs = 0;
        _flipSampleCount = 0;
        _peakSpeedSinceShot = 0f;
        _lastTargetAngleDeg = 0f;
        PitchDeg = 0.0;

        if (_drill == MovementDrillType.PeekAndClear)
        {
            ResetPeekPositionAndTarget();
            SetFeedback("PEEK & CLEAR", _peekRight ? "Tahan D -> berhenti -> tembak" : "Tahan A -> berhenti -> tembak", UiTheme.Teal);
        }
        else
        {
            _physics.Reset(0f, 0f);
            YawDeg = 0.0;
            _lastTelemetry = _physics.Step(false, false, false, false, YawDeg, 0.001f);
            SpawnOpenTarget(initial: true);
            SetFeedback(
                _drill == MovementDrillType.DeadzoneRhythm ? "DEADZONE RHYTHM" : "STRAFE-BURST",
                "Strafe A/D, berhenti di zona hijau, lepas 1-2 peluru",
                UiTheme.Teal);
        }

        _stage = Stage.Active;
    }

    private void ConfigureArenaBounds()
    {
        var t = _physics.Tuning;
        t.MinZ = -1.5f;
        t.MaxZ = 1.5f;

        if (_drill == MovementDrillType.PeekAndClear)
        {
            t.MinX = -3.4f;
            t.MaxX = 3.4f;
        }
        else
        {
            t.MinX = -4.2f;
            t.MaxX = 4.2f;
        }
    }

    private void ResetPeekPositionAndTarget()
    {
        float startX = _peekRight ? -1.8f : 1.8f;
        _physics.Reset(startX, 0f);
        // Negatif yaw menghadap ke kanan (+X) sesuai konvensi AimMath
        YawDeg = _peekRight ? -15.0 : 15.0;
        PitchDeg = 0.0;
        _peekStage = PeekStage.SwingAndShoot;
        _lastTelemetry = _physics.Step(false, false, false, false, YawDeg, 0.001f);
        SpawnPeekTarget();
    }

    private void SpawnOpenTarget(bool initial)
    {
        float dist = ActiveDistance;
        float angleDeg;

        if (_drill == MovementDrillType.DeadzoneRhythm || initial)
        {
            angleDeg = 0f;
        }
        else
        {
            do
            {
                angleDeg = (float)(_rng.NextDouble() * 24.0 - 12.0);
            } while (MathF.Abs(angleDeg - _lastTargetAngleDeg) < 5.0f);
        }

        _lastTargetAngleDeg = angleDeg;
        float rad = angleDeg * (MathF.PI / 180f);
        _targetHeadPos = new Vector3(MathF.Sin(rad) * dist, AimMath.EyeHeightMeters, -MathF.Cos(rad) * dist);
    }

    private void SpawnPeekTarget()
    {
        float dist = ActiveDistance;
        float deg = (float)(6.5 + _rng.NextDouble() * 5.0);
        float offsetX = dist * MathF.Tan(deg * (MathF.PI / 180f));
        _targetHeadPos = new Vector3(_peekRight ? offsetX : -offsetX, AimMath.EyeHeightMeters, -dist);
    }

    private void FireShot()
    {
        float preShotPeak = _peakSpeedSinceShot;
        _peakSpeedSinceShot = _lastTelemetry.HorizontalSpeedMps;

        var eval = _physics.EvaluateShot(_rng);
        Vector3 camPos = CameraPos;

        // Arah peluru yang sudah dipengaruhi movement inaccuracy & over-burst spread
        Vector3 shotDir = AimMath.AnglesToForward(YawDeg + eval.OffsetYawDeg, PitchDeg + eval.OffsetPitchDeg);

        float wallDist = _drill == MovementDrillType.PeekAndClear
            ? IntersectRayCoverWallDist(camPos, shotDir)
            : float.MaxValue;

        bool targetActive = !(_drill == MovementDrillType.PeekAndClear && _peekStage == PeekStage.TuckBack);
        float headDist = targetActive
            ? IntersectRaySphereDist(camPos, shotDir, _targetHeadPos, AimMath.HeadRadiusMeters)
            : float.MaxValue;

        bool blockedByWall = wallDist < headDist && wallDist < ActiveDistance + 6f;
        bool hit = !blockedByWall && headDist < float.MaxValue;

        _stats.Record(eval, hit);
        if (blockedByWall) _wallBlockedShots++;

        _barSamples.Add(new ShotBarSample(_lastTelemetry.SignedStrafeSpeedMps, eval.Timing, blockedByWall));
        if (_barSamples.Count > MaxBarSamples)
            _barSamples.RemoveAt(0);

        // Hitung posisi akhir tracer
        float endDist = blockedByWall
            ? wallDist
            : (hit ? headDist : ComputeFallbackPlaneDist(camPos, shotDir, ActiveDistance));
        Vector3 tracerEnd = camPos + shotDir * MathF.Min(endDist, 55f);

        Vector3 viewFwd = AimMath.AnglesToForward(YawDeg, PitchDeg);
        Vector3 right = Vector3.Normalize(Vector3.Cross(viewFwd, Vector3.UnitY));
        Vector3 up = Vector3.Cross(right, viewFwd);
        Vector3 muzzle = camPos + right * 0.14f - up * 0.12f + viewFwd * 0.35f;

        Color tracerCol = blockedByWall ? ColWallHit : TimingColor(eval.Timing);
        _tracers.Add(new ShotTracer(muzzle, tracerEnd, 0.34f, 0.34f, tracerCol, !hit));

        if (hit)
        {
            _lastHitPos = _targetHeadPos;
            _hitFlashTimer = HitFlashDuration;
            _hitPulseTimer = HitPulseDuration;

            if (_drill == MovementDrillType.StrafeBurst)
                SpawnOpenTarget(initial: false);
            else if (_drill == MovementDrillType.PeekAndClear)
                _peekStage = PeekStage.TuckBack;
        }

        // Feedback ringkas satu baris
        if (blockedByWall)
        {
            SetFeedback("TERHALANG COVER", "Swing sedikit lebih keluar dari sudut", UiTheme.Muted);
        }
        else if (_drill == MovementDrillType.DeadzoneRhythm && preShotPeak < 1.6f && eval.Timing == ShotTimingClassification.DeadzoneClean)
        {
            SetFeedback("CLEAN (KURANG STRAFE)", "Ayunkan A/D dulu supaya ritmenya nyata", UiTheme.Yellow);
        }
        else if (_drill == MovementDrillType.PeekAndClear && hit)
        {
            SetFeedback("HIT! MASUK COVER", _peekRight ? "Tahan A kembali ke belakang dinding" : "Tahan D kembali ke belakang dinding", UiTheme.Green);
        }
        else
        {
            string title = eval.Timing switch
            {
                ShotTimingClassification.DeadzoneClean => hit ? "CLEAN DEADZONE · HIT" : "CLEAN DEADZONE",
                ShotTimingClassification.EarlyMoving => "EARLY (MASIH GERAK)",
                ShotTimingClassification.LateStationary => "LATE (KELAMAAN DIAM)",
                _ => $"OVER-BURST (#{eval.BurstIndex})"
            };
            string detail = eval.Timing switch
            {
                ShotTimingClassification.DeadzoneClean => $"{eval.SpeedAtShotMps:0.00} m/s · deviasi 0.0°",
                ShotTimingClassification.EarlyMoving => $"{eval.SpeedAtShotMps:0.00} m/s · spread ±{eval.InaccuracyDeg:0.0}°",
                ShotTimingClassification.LateStationary => $"diam {eval.StationaryBeforeShotMs:0} ms · cepat balik strafe",
                _ => $"spread ±{eval.InaccuracyDeg:0.0}° · reset 0.32s"
            };
            SetFeedback(title, detail, TimingColor(eval.Timing));
        }
    }

    private void FinishRun()
    {
        _stage = Stage.Summary;
        _summaryLockTimer = 0.45f;
        _tracers.Clear();

        if (!_savedThisRun && _stats.TotalShots >= 3)
        {
            double activeSens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
            double avgFlip = _flipSampleCount > 0 ? _sumFlipMs / _flipSampleCount : 0.0;

            var rec = new MovementSessionRecord
            {
                DateLocal = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                DrillMode = DrillCode(_drill),
                DistanceM = ActiveDistance,
                DurationSec = Math.Round(_elapsedSec, 1),
                TotalShots = _stats.TotalShots,
                Hits = _stats.Hits,
                CleanShots = _stats.CleanDeadzoneShots,
                EarlyShots = _stats.EarlyMovingShots,
                LateShots = _stats.LateStationaryShots,
                OverBurstShots = _stats.OverBurstShots,
                AccuracyPct = Math.Round(_stats.AccuracyPct, 2),
                CleanPct = Math.Round(_stats.CleanPct, 2),
                AvgSpeedMps = Math.Round(_stats.AvgShotSpeedMps, 2),
                AvgStationaryMs = Math.Round(_stats.AvgStationaryMs, 1),
                AvgFlipDeadzoneMs = Math.Round(avgFlip, 1),
                CompositeScore = Math.Round(_stats.CompositeScore, 2),
                SensUsed = activeSens,
                EffectiveDpi = _config.EffectiveDpi
            };
            _db.InsertMovementSession(rec);
            _savedThisRun = true;
        }
    }

    private void SetFeedback(string title, string detail, Color color)
    {
        _feedbackTitle = title;
        _feedbackDetail = detail;
        _feedbackColor = color;
        _feedbackTimer = 1.35f;
    }

    // -------------------------------------------------------------------------
    // Render 3D Geometri Prosedural (Area Gerak & Cover Peek)
    // -------------------------------------------------------------------------

    private void DrawMovementLaneMarker()
    {
        var t = _physics.Tuning;
        float y = 0.012f;
        var a = new Vector3(t.MinX, y, t.MinZ);
        var b = new Vector3(t.MaxX, y, t.MinZ);
        var c = new Vector3(t.MaxX, y, t.MaxZ);
        var d = new Vector3(t.MinX, y, t.MaxZ);

        Raylib.DrawLine3D(a, b, ColLaneRail);
        Raylib.DrawLine3D(b, c, ColLaneRail);
        Raylib.DrawLine3D(c, d, ColLaneRail);
        Raylib.DrawLine3D(d, a, ColLaneRail);
    }

    private void DrawPeekCoverWall()
    {
        float cx = _peekRight ? -CoverWidth * 0.5f : CoverWidth * 0.5f;
        Raylib.DrawCube(new Vector3(cx, CoverHeight * 0.5f, CoverZ), CoverWidth, CoverHeight, CoverDepth, ArenaVisuals.Wall);
        Raylib.DrawCube(new Vector3(cx, 0.16f, CoverZ + CoverDepth * 0.5f + 0.03f), CoverWidth, 0.32f, 0.08f, ArenaVisuals.WallTrim);

        // Garis tinggi kepala & strip tepi sudut untuk latihan crosshair placement
        Raylib.DrawCube(new Vector3(cx, AimMath.EyeHeightMeters, CoverZ + CoverDepth * 0.5f + 0.035f), CoverWidth, 0.045f, 0.05f, ArenaVisuals.HeadLevelLine);
        float edgeX = _peekRight ? 0.02f : -0.02f;
        Raylib.DrawCube(new Vector3(edgeX, CoverHeight * 0.5f, CoverZ + CoverDepth * 0.5f + 0.02f), 0.05f, CoverHeight, 0.06f, ColCoverEdge);
    }

    private float IntersectRayCoverWallDist(Vector3 origin, Vector3 dir)
    {
        float minX = _peekRight ? -CoverWidth : 0f;
        float maxX = _peekRight ? 0f : CoverWidth;
        var bMin = new Vector3(minX, 0f, CoverZ - CoverDepth * 0.5f);
        var bMax = new Vector3(maxX, CoverHeight, CoverZ + CoverDepth * 0.5f);
        return IntersectRayAabbDist(origin, dir, bMin, bMax);
    }

    private bool IsLineOccludedByWall(Vector3 from, Vector3 to)
    {
        Vector3 delta = to - from;
        float dist = delta.Length();
        if (dist < 0.01f) return false;
        float hitWall = IntersectRayCoverWallDist(from, delta / dist);
        return hitWall < dist;
    }

    // -------------------------------------------------------------------------
    // UI Setup, HUD Aktif & Summary
    // -------------------------------------------------------------------------

    private void RenderSetupScreen(int w, int h)
    {
        const float cardW = 680f;
        const float cardH = 508f;
        var card = new Rectangle((w - cardW) * 0.5f, (h - cardH) * 0.5f - 10f, cardW, cardH);

        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 14f);
        UiKit.DrawAccentStripTop(card, UiTheme.Teal, 3f, 24f);

        float cx = card.X + 28f;
        float cw = card.Width - 56f;
        float y = card.Y + 22f;

        UiKit.DrawText("FASE 2 · MOVEMENT & DEADZONING TRAINER", cx, y, 11f, UiTheme.Teal, FontWeight.SemiBold, 0.6f);
        UiKit.DrawText("Latih Berhenti Bersih & Disiplin Burst", cx, y + 18f, 22f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText("Peluru benar-benar melenceng saat menembak sambil bergerak atau over-burst (>2 peluru).", cx, y + 50f, 13f, UiTheme.Muted);
        UiKit.DrawDividerH(cx, y + 80f, cw);

        // Pilih Drill
        y += 96f;
        UiKit.DrawText("PILIH DRILL", cx, y, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        y += 20f;
        float dw = (cw - 24f) / 3f;
        DrawDrillOptionCard(new Rectangle(cx, y, dw, 90f), MovementDrillType.DeadzoneRhythm, "Deadzone Rhythm", "Strafe A/D dan tembak tepat di zona hijau.");
        DrawDrillOptionCard(new Rectangle(cx + dw + 12f, y, dw, 90f), MovementDrillType.StrafeBurst, "Strafe-Burst", "Target acak; disiplin max 2 peluru lalu pindah.");
        DrawDrillOptionCard(new Rectangle(cx + (dw + 12f) * 2f, y, dw, 90f), MovementDrillType.PeekAndClear, "Peek & Clear", "Swing keluar cover, berhenti bersih, lalu masuk.");

        // Parameter
        y += 110f;
        float col1W = 200f;
        float col2W = 200f;
        float col3X = cx + col1W + col2W + 32f;
        float col3W = cw - (col1W + col2W + 32f);

        UiKit.DrawText("JARAK TARGET", cx, y, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        for (int i = 0; i < Distances.Length; i++)
        {
            if (UiKit.DrawPill(new Rectangle(cx + i * 66f, y + 20f, 60f, 36f), $"{Distances[i]:0}m", _distanceIdx == i, UiTheme.Teal, UiTheme.TealSoft))
                _distanceIdx = i;
        }

        float d2x = cx + col1W + 16f;
        UiKit.DrawText("DURASI SESI", d2x, y, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        for (int i = 0; i < DurationsSec.Length; i++)
        {
            if (UiKit.DrawPill(new Rectangle(d2x + i * 66f, y + 20f, 60f, 36f), $"{DurationsSec[i]}s", _durationIdx == i, UiTheme.Teal, UiTheme.TealSoft))
                _durationIdx = i;
        }

        UiKit.DrawText(_drill == MovementDrillType.PeekAndClear ? "ARAH PEEK" : "ARAH (PEEK)", col3X, y, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.5f);
        float sw = (col3W - 8f) * 0.5f;
        if (UiKit.DrawPill(new Rectangle(col3X, y + 20f, sw, 36f), "Kanan", _peekRight, UiTheme.Yellow, UiTheme.YellowSoft))
            _peekRight = true;
        if (UiKit.DrawPill(new Rectangle(col3X + sw + 8f, y + 20f, sw, 36f), "Kiri", !_peekRight, UiTheme.Yellow, UiTheme.YellowSoft))
            _peekRight = false;

        // Ringkasan parameter & kontrol
        y += 78f;
        var infoBox = new Rectangle(cx, y, cw, 78f);
        UiKit.DrawCard(infoBox, UiTheme.InputBg, UiTheme.Divider, 10f);
        double sens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
        string sensTxt = sens.ToString("0.000", CultureInfo.InvariantCulture);
        UiKit.DrawText($"Sens aktif: {sensTxt} · Eff DPI {_config.EffectiveDpi:0.0} · Deadzone <= {_physics.Tuning.DeadzoneSpeedMps:0.00} m/s · Max Burst {_physics.Tuning.MaxBurstCleanShots} peluru",
            infoBox.X + 16f, infoBox.Y + 16f, 12.5f, UiTheme.Text, FontWeight.Mono);
        UiKit.DrawText("Gunakan [F11] Borderless Fullscreen supaya feel gerak & pacing frame konsisten.",
            infoBox.X + 16f, infoBox.Y + 42f, 12.5f, UiTheme.Muted);

        // Tombol aksi
        y += 98f;
        if (UiKit.DrawPrimaryButton(new Rectangle(cx, y, cw - 208f, 44f), "Mulai Drill  [ENTER]", 14.5f))
            StartActiveRun();
        if (UiKit.DrawButton(new Rectangle(cx + cw - 196f, y, 196f, 44f), "Kembali ke Dashboard", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 13.5f))
            ExitTarget = MovementExitTarget.Dashboard;

        UiKit.DrawKeyHintBar(card.X + 46f, card.Y + card.Height + 16f, ("WASD", "Gerak"), ("SHIFT", "Walk"), ("CTRL", "Crouch"), ("LMB", "Tembak"), ("Q", "Flip Cover"), ("F1", "Dashboard"));
    }

    private void DrawDrillOptionCard(Rectangle rect, MovementDrillType type, string title, string desc)
    {
        bool selected = _drill == type;
        bool hovered = UiKit.IsHovered(rect);
        if (hovered) UiKit.RequestCursor(MouseCursor.PointingHand);
        if (hovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
            _drill = type;

        Color bg = selected ? UiTheme.TealSoft : (hovered ? UiTheme.CardAlt : UiTheme.InputBg);
        Color bdr = selected ? UiTheme.Teal : (hovered ? UiTheme.BorderBright : UiTheme.Divider);
        UiKit.DrawCard(rect, bg, bdr, 10f);
        UiKit.DrawText(title, rect.X + 14f, rect.Y + 13f, 14f, selected ? UiTheme.Teal : UiTheme.Text, FontWeight.SemiBold);
        UiKit.DrawWrappedText(desc, rect.X + 14f, rect.Y + 37f, rect.Width - 28f, 12f, 16f, selected ? UiTheme.Text : UiTheme.Muted, FontWeight.Regular, 2);
    }

    private void RenderActiveHud(int w, int h, int fps)
    {
        // Dynamic crosshair gap berdasarkan inakurasi gerak & burst
        float hm = _hitFlashTimer > 0f ? _hitFlashTimer / HitFlashDuration : 0f;
        int dynGap = 3 + (int)MathF.Round(Math.Clamp(_lastTelemetry.InaccuracyDeg, 0f, 5f) * 4.5f);
        ArenaVisuals.DrawCrosshair(w, h, ArenaVisuals.ActiveCrosshairColor, hm, dynGap);

        // Panel Telemetri Kiri Atas
        var card = new Rectangle(18f, 18f, 368f, 168f);
        UiKit.DrawCardElevated(card, UiTheme.HudBg, UiTheme.Border, 12f);
        UiKit.DrawAccentStripTop(card, UiTheme.Teal, 2.5f, 16f);

        string inputLbl = _usingRawInput ? "WM_INPUT" : "Raylib";
        UiKit.DrawText($"{DrillLabel(_drill).ToUpperInvariant()} · {ActiveDistance:0}m", card.X + 16f, card.Y + 13f, 11f, UiTheme.Teal, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextRight($"{inputLbl} · {(_isFullscreen ? "FS" : "WIN")}", card.X + card.Width - 16f, card.Y + 13f, 11f, UiTheme.Green, FontWeight.Mono);

        // 3 Hero Tiles: Timer, Skor, Clean%
        float ty = card.Y + 36f;
        float tw = (card.Width - 48f) / 3f;
        DrawMiniTile(new Rectangle(card.X + 16f, ty, tw, 54f), "SISA", FormatTime(_remainingSec), _remainingSec <= 5f ? UiTheme.Red : UiTheme.Text);
        DrawMiniTile(new Rectangle(card.X + 24f + tw, ty, tw, 54f), "SKOR", $"{_stats.CompositeScore:0.0}", UiTheme.Teal);
        DrawMiniTile(new Rectangle(card.X + 32f + tw * 2f, ty, tw, 54f), "CLEAN", _stats.TotalShots > 0 ? $"{_stats.CleanPct:0}%" : "-", UiTheme.Green);

        float ry = ty + 66f;
        UiKit.DrawText("Akurasi · Hit/Shot", card.X + 16f, ry, 12f, UiTheme.Muted);
        UiKit.DrawTextRight($"{_stats.AccuracyPct:0.0}% · {_stats.Hits}/{_stats.TotalShots}", card.X + card.Width - 16f, ry, 12f, UiTheme.Text, FontWeight.Mono);
        ry += 22f;
        UiKit.DrawText("Avg Speed · Early · Over-Burst", card.X + 16f, ry, 12f, UiTheme.Muted);
        UiKit.DrawTextRight($"{_stats.AvgShotSpeedMps:0.00} m/s · {_stats.EarlyMovingShots} · {_stats.OverBurstShots}", card.X + card.Width - 16f, ry, 12f, UiTheme.Muted, FontWeight.Mono);

        // Stance badge (STAND / WALK / CROUCH) di bawah panel kiri atas
        float badgeY = card.Y + card.Height + 10f;
        float badgeX = card.X;
        string stanceLbl = _lastTelemetry.Stance switch
        {
            MovementStance.Crouch => "CROUCH",
            MovementStance.Walk => "WALK · SENYAP",
            _ => "STAND"
        };
        Color stanceCol = _lastTelemetry.Stance switch
        {
            MovementStance.Crouch => UiTheme.Yellow,
            MovementStance.Walk => UiTheme.Teal,
            _ => UiTheme.Muted
        };
        Color stanceSoft = _lastTelemetry.Stance switch
        {
            MovementStance.Crouch => UiTheme.YellowSoft,
            MovementStance.Walk => UiTheme.TealSoft,
            _ => UiTheme.HudBg
        };
        UiKit.DrawBadge(badgeX, badgeY, stanceLbl, stanceCol, stanceSoft, 10.5f, FontWeight.Bold, 24f);
        badgeX += UiKit.MeasureBadgeWidth(stanceLbl, 10.5f, FontWeight.Bold) + 8f;

        if (_drill == MovementDrillType.PeekAndClear)
        {
            string pLbl = _peekStage == PeekStage.TuckBack ? "MASUK COVER!" : (_peekRight ? "SWING KANAN" : "SWING KIRI");
            Color pCol = _peekStage == PeekStage.TuckBack ? UiTheme.Yellow : UiTheme.Teal;
            Color pSoft = _peekStage == PeekStage.TuckBack ? UiTheme.YellowSoft : UiTheme.TealSoft;
            UiKit.DrawBadge(badgeX, badgeY, pLbl, pCol, pSoft, 10.5f, FontWeight.Bold, 24f);
        }

        // FPS Kanan Atas
        string fpsLbl = $"{fps} FPS";
        UiKit.DrawBadge(w - UiKit.MeasureBadgeWidth(fpsLbl, 11.5f, FontWeight.Mono) - 18f, 18f, fpsLbl, UiTheme.Muted, UiTheme.HudBg, 11.5f, FontWeight.Mono, 24f);

        // Shooting Error / Deadzone Bar di Tengah Bawah
        DrawShootingErrorBar(w, h);

        // KeyHintBar paling bawah
        if (_drill == MovementDrillType.PeekAndClear)
            UiKit.DrawKeyHintBar(18f, h - 34f, ("F1", "Dashboard"), ("SHIFT", "Walk"), ("CTRL", "Crouch"), ("Q", "Sisi"), ("R", "Reset"), ("C", "Crosshair"), ("ESC", "Pause"));
        else
            UiKit.DrawKeyHintBar(18f, h - 34f, ("F1", "Dashboard"), ("SHIFT", "Walk"), ("CTRL", "Crouch"), ("R", "Reset"), ("C", "Crosshair"), ("F11", "Fullscreen"), ("ESC", "Pause"));
    }

    private void DrawShootingErrorBar(int w, int h)
    {
        const float boxW = 476f;
        const float boxH = 82f;
        var box = new Rectangle((w - boxW) * 0.5f, h - 128f, boxW, boxH);
        UiKit.DrawCardElevated(box, UiTheme.HudBg, UiTheme.Border, 11f);

        // Baris atas: feedback tembakan terakhir + burst pips
        string headTxt = _feedbackTimer > 0f && !string.IsNullOrEmpty(_feedbackTitle)
            ? _feedbackTitle
            : (_lastTelemetry.IsInDeadzone ? "ZONA DEADZONE (AKURAT)" : "BERGERAK (INAKURAT)");
        Color headCol = _feedbackTimer > 0f && !string.IsNullOrEmpty(_feedbackTitle)
            ? _feedbackColor
            : (_lastTelemetry.IsInDeadzone ? UiTheme.Green : UiTheme.Red);

        UiKit.DrawText(headTxt, box.X + 16f, box.Y + 10f, 11.5f, headCol, FontWeight.Bold, 0.35f);

        // Burst indicator dots (1..3)
        float dotBaseX = box.X + box.Width - 16f;
        for (int i = 2; i >= 0; i--)
        {
            bool lit = _lastTelemetry.BurstCount > i;
            Color dc = !lit ? UiTheme.Divider : (i >= _physics.Tuning.MaxBurstCleanShots ? ColOverBurst : UiTheme.Teal);
            Raylib.DrawCircleV(new Vector2(dotBaseX - (2 - i) * 14f, box.Y + 17f), 4.5f, dc);
        }
        UiKit.DrawTextRight($"{_lastTelemetry.HorizontalSpeedMps:0.00} m/s", dotBaseX - 48f, box.Y + 10f, 11.5f, _lastTelemetry.IsInDeadzone ? UiTheme.Green : UiTheme.Text, FontWeight.Mono);

        // Track horizontal speed [-MaxRunSpeed, +MaxRunSpeed]
        float barX = box.X + 16f;
        float barY = box.Y + 33f;
        float barW = box.Width - 32f;
        float barH = 22f;
        var barRect = new Rectangle(barX, barY, barW, barH);
        UiKit.DrawRoundedRectPx(barRect, 6f, UiTheme.InputBg);

        float dzRatio = Math.Clamp(_physics.Tuning.DeadzoneSpeedRatio, 0.05f, 0.6f);
        float dzW = barW * dzRatio;
        float midX = barX + barW * 0.5f;
        var dzRect = new Rectangle(midX - dzW * 0.5f, barY + 2f, dzW, barH - 4f);
        UiKit.DrawRoundedRectPx(dzRect, 4f, UiKit.WithAlpha(UiTheme.Green, 52));
        Raylib.DrawLineEx(new Vector2(midX, barY + 1f), new Vector2(midX, barY + barH - 1f), 1f, UiKit.WithAlpha(UiTheme.Green, 140));

        float maxSpd = MathF.Max(0.1f, _physics.Tuning.MaxRunSpeedMps);

        // History ticks dari tembakan sebelumnya
        foreach (var s in _barSamples)
        {
            float norm = Math.Clamp(s.SignedSpeedMps / maxSpd, -1f, 1f);
            float sx = midX + norm * (barW * 0.5f - 3f);
            Color sc = s.BlockedByWall ? ColWallHit : TimingColor(s.Timing);
            Raylib.DrawLineEx(new Vector2(sx, barY + 3f), new Vector2(sx, barY + barH - 3f), 2f, UiKit.WithAlpha(sc, 195));
        }

        // Jarum kecepatan saat ini
        float curNorm = Math.Clamp(_lastTelemetry.SignedStrafeSpeedMps / maxSpd, -1f, 1f);
        float curX = midX + curNorm * (barW * 0.5f - 3f);
        Color needleCol = _lastTelemetry.BurstCount > _physics.Tuning.MaxBurstCleanShots
            ? ColOverBurst
            : (_lastTelemetry.IsInDeadzone ? UiTheme.Green : UiTheme.Red);
        UiKit.DrawRoundedRectPx(new Rectangle(curX - 2.5f, barY - 2f, 5f, barH + 4f), 2.5f, needleCol);

        // Sub-caption bawah
        string sub = _feedbackTimer > 0f && !string.IsNullOrEmpty(_feedbackDetail)
            ? _feedbackDetail
            : "Tahan A/D -> berhenti bersih di zona hijau sebelum klik LMB";
        UiKit.DrawText(UiKit.TruncateToWidth(sub, 11f, barW - 84f), barX, box.Y + 61f, 11f, UiTheme.Muted);
        UiKit.DrawTextRight($"Inacc ±{_lastTelemetry.InaccuracyDeg:0.0}°", barX + barW, box.Y + 61f, 11f, _lastTelemetry.InaccuracyDeg > 0.05f ? UiTheme.Yellow : UiTheme.Green, FontWeight.Mono);
    }

    private void RenderSummaryScreen(int w, int h)
    {
        const float cardW = 680f;
        const float cardH = 516f;
        var card = new Rectangle((w - cardW) * 0.5f, (h - cardH) * 0.5f - 6f, cardW, cardH);
        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 14f);
        UiKit.DrawAccentStripTop(card, UiTheme.Green, 3f, 24f);

        float cx = card.X + 28f;
        float cw = card.Width - 56f;
        float y = card.Y + 22f;

        UiKit.DrawText("RINGKASAN MOVEMENT TRAINER", cx, y, 11f, UiTheme.Teal, FontWeight.SemiBold, 0.55f);
        string saveBadge = _savedThisRun ? "TERSIMPAN KE DB" : "< 3 TEMBAKAN · TIDAK DISIMPAN";
        Color sbCol = _savedThisRun ? UiTheme.Green : UiTheme.Yellow;
        Color sbSoft = _savedThisRun ? UiTheme.GreenSoft : UiTheme.YellowSoft;
        UiKit.DrawBadge(cx + cw - UiKit.MeasureBadgeWidth(saveBadge, 10.5f, FontWeight.Bold), y - 2f, saveBadge, sbCol, sbSoft, 10.5f, FontWeight.Bold, 22f);

        UiKit.DrawText($"{DrillLabel(_drill)}  ·  {ActiveDistance:0}m  ·  {_elapsedSec:0}s", cx, y + 20f, 22f, UiTheme.Text, FontWeight.Bold);

        // 4 KPI Cards
        y += 60f;
        float kw = (cw - 36f) / 4f;
        DrawSummaryKpi(new Rectangle(cx, y, kw, 76f), "SKOR KOMPOSIT", $"{_stats.CompositeScore:0.0}", "55% Clean · 35% Acc", UiTheme.Teal);
        DrawSummaryKpi(new Rectangle(cx + kw + 12f, y, kw, 76f), "CLEAN DEADZONE", $"{_stats.CleanPct:0.0}%", $"{_stats.CleanDeadzoneShots}/{_stats.TotalShots} tembakan", UiTheme.Green);
        DrawSummaryKpi(new Rectangle(cx + (kw + 12f) * 2f, y, kw, 76f), "AKURASI HEAD", $"{_stats.AccuracyPct:0.0}%", $"{_stats.Hits}/{_stats.TotalShots} kena", UiTheme.Text);
        DrawSummaryKpi(new Rectangle(cx + (kw + 12f) * 3f, y, kw, 76f), "AVG SPEED SHOT", $"{_stats.AvgShotSpeedMps:0.00}", $"Target <= {_physics.Tuning.DeadzoneSpeedMps:0.00} m/s", _stats.AvgShotSpeedMps <= _physics.Tuning.DeadzoneSpeedMps ? UiTheme.Green : UiTheme.Red);

        // Breakdown timing bars
        y += 96f;
        var brBox = new Rectangle(cx, y, cw, 166f);
        UiKit.DrawCard(brBox, UiTheme.InputBg, UiTheme.Divider, 10f);
        UiKit.DrawText("DISTRIBUSI TIMING TEMBAKAN", brBox.X + 18f, brBox.Y + 14f, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);

        float by = brBox.Y + 38f;
        DrawTimingBarRow(brBox.X + 18f, brBox.Width - 36f, ref by, "Clean Deadzone (akurat)", _stats.CleanDeadzoneShots, _stats.TotalShots, UiTheme.Green);
        DrawTimingBarRow(brBox.X + 18f, brBox.Width - 36f, ref by, "Early (masih bergerak)", _stats.EarlyMovingShots, _stats.TotalShots, UiTheme.Red);
        DrawTimingBarRow(brBox.X + 18f, brBox.Width - 36f, ref by, "Late (diam terlalu lama)", _stats.LateStationaryShots, _stats.TotalShots, UiTheme.Yellow);
        DrawTimingBarRow(brBox.X + 18f, brBox.Width - 36f, ref by, "Over-Burst (>2 peluru)", _stats.OverBurstShots, _stats.TotalShots, ColOverBurst);

        // Diagnosa singkat
        y += 180f;
        double avgFlip = _flipSampleCount > 0 ? _sumFlipMs / _flipSampleCount : 0.0;
        var diagBox = new Rectangle(cx, y, cw, 68f);
        UiKit.DrawCard(diagBox, UiTheme.CardAlt, UiTheme.Border, 10f);
        UiKit.DrawText(BuildSummaryDiagnosis(), diagBox.X + 16f, diagBox.Y + 14f, 13f, UiTheme.Text, FontWeight.SemiBold);
        string metaLine = $"Avg diam sebelum tembak: {_stats.AvgStationaryMs:0} ms  ·  Avg flip -> deadzone: {avgFlip:0} ms  ·  Terhalang cover: {_wallBlockedShots}×";
        UiKit.DrawText(metaLine, diagBox.X + 16f, diagBox.Y + 39f, 12f, UiTheme.Muted, FontWeight.Mono);

        // Actions
        y += 88f;
        if (UiKit.DrawPrimaryButton(new Rectangle(cx, y, cw - 320f, 44f), "Ulangi Drill  [ENTER]", 14f))
            StartActiveRun();
        if (UiKit.DrawButton(new Rectangle(cx + cw - 308f, y, 148f, 44f), "Ganti Drill", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 13.5f))
            _stage = Stage.Setup;
        if (UiKit.DrawButton(new Rectangle(cx + cw - 148f, y, 148f, 44f), "Dashboard [F1]", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 13.5f))
            ExitTarget = MovementExitTarget.Dashboard;
    }

    private string BuildSummaryDiagnosis()
    {
        if (_stats.TotalShots < 3)
            return "Sampel terlalu sedikit (<3 tembakan) untuk menilai konsistensi deadzoning.";
        if (_stats.EarlyPct >= 25.0)
            return "Masih sering menembak terlalu cepat sebelum berhenti. Fokus tunggu bar masuk hijau.";
        if (_stats.OverBurstPct >= 20.0)
            return "Disiplin burst bocor (>2 peluru beruntun). Biasakan langsung strafe ulang tiap 2 peluru.";
        if (_stats.LatePct >= 25.0)
            return "Berhentinya sudah bersih, tapi terlalu lama diam jadi target mudah. Percepat transisi keluar.";
        if (_stats.CleanPct >= 75.0 && _stats.AccuracyPct >= 65.0)
            return "Disiplin movement sudah sangat rapi. Siap naik jarak ke 25m/35m atau mode Peek & Clear.";
        return "Timing berhenti sudah cukup oke — lanjut pertajam akurasi micro-adjustment di posisi kepala.";
    }

    // -------------------------------------------------------------------------
    // Helpers UI & Raycast
    // -------------------------------------------------------------------------

    private static void DrawMiniTile(Rectangle r, string label, string value, Color valCol)
    {
        UiKit.DrawCard(r, UiTheme.InputBg, UiTheme.Divider, 8f);
        UiKit.DrawText(label, r.X + 10f, r.Y + 7f, 10f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawText(value, r.X + 10f, r.Y + 23f, 20f, valCol, FontWeight.Mono);
    }

    private static void DrawSummaryKpi(Rectangle r, string label, string value, string sub, Color col)
    {
        UiKit.DrawCard(r, UiTheme.InputBg, UiTheme.Divider, 10f);
        UiKit.DrawText(label, r.X + 12f, r.Y + 10f, 10f, UiTheme.Dim, FontWeight.SemiBold, 0.4f);
        UiKit.DrawText(value, r.X + 12f, r.Y + 28f, 22f, col, FontWeight.Mono);
        UiKit.DrawText(UiKit.TruncateToWidth(sub, 11f, r.Width - 24f), r.X + 12f, r.Y + 55f, 11f, UiTheme.Muted);
    }

    private static void DrawTimingBarRow(float x, float w, ref float y, string label, int count, int total, Color col)
    {
        float ratio = total > 0 ? (float)count / total : 0f;
        UiKit.DrawText(label, x, y, 12.5f, UiTheme.Muted);
        UiKit.DrawTextRight($"{count}× ({ratio * 100f:0}%)", x + w, y, 12f, col, FontWeight.Mono);
        UiKit.DrawProgressBar(new Rectangle(x, y + 18f, w, 6f), ratio, col, UiTheme.Card);
        y += 30f;
    }

    private static Color TimingColor(ShotTimingClassification t) => t switch
    {
        ShotTimingClassification.DeadzoneClean => UiTheme.Green,
        ShotTimingClassification.EarlyMoving => UiTheme.Red,
        ShotTimingClassification.LateStationary => UiTheme.Yellow,
        _ => ColOverBurst
    };

    private static string DrillCode(MovementDrillType d) => d switch
    {
        MovementDrillType.DeadzoneRhythm => "DeadzoneRhythm",
        MovementDrillType.StrafeBurst => "StrafeBurst",
        _ => "PeekAndClear"
    };

    public static string DrillLabel(MovementDrillType d) => d switch
    {
        MovementDrillType.DeadzoneRhythm => "Deadzone Rhythm",
        MovementDrillType.StrafeBurst => "Strafe-Burst",
        _ => "Peek & Clear"
    };

    private static string FormatTime(float sec)
    {
        int s = Math.Max(0, (int)MathF.Ceiling(sec));
        return $"{s / 60:00}:{s % 60:00}";
    }

    private static double NormalizeYaw(double yawDeg)
    {
        while (yawDeg > 180.0) yawDeg -= 360.0;
        while (yawDeg < -180.0) yawDeg += 360.0;
        return yawDeg;
    }

    private static float ComputeFallbackPlaneDist(Vector3 origin, Vector3 dir, float targetDist)
    {
        if (MathF.Abs(dir.Z) < 1e-4f) return targetDist;
        float t = (-targetDist - origin.Z) / dir.Z;
        return t > 1f ? t : targetDist;
    }

    private static float IntersectRaySphereDist(Vector3 origin, Vector3 dir, Vector3 center, float radius)
    {
        Vector3 oc = origin - center;
        float b = Vector3.Dot(oc, dir);
        float c = Vector3.Dot(oc, oc) - radius * radius;
        float disc = b * b - c;
        if (disc < 0f) return float.MaxValue;
        float sqrtD = MathF.Sqrt(disc);
        float t1 = -b - sqrtD;
        if (t1 > 0f) return t1;
        float t2 = -b + sqrtD;
        return t2 > 0f ? t2 : float.MaxValue;
    }

    private static float IntersectRayAabbDist(Vector3 origin, Vector3 dir, Vector3 bMin, Vector3 bMax)
    {
        float tMin = 0f;
        float tMax = float.MaxValue;

        if (!ClipAxis(origin.X, dir.X, bMin.X, bMax.X, ref tMin, ref tMax)) return float.MaxValue;
        if (!ClipAxis(origin.Y, dir.Y, bMin.Y, bMax.Y, ref tMin, ref tMax)) return float.MaxValue;
        if (!ClipAxis(origin.Z, dir.Z, bMin.Z, bMax.Z, ref tMin, ref tMax)) return float.MaxValue;

        return tMin > 0f ? tMin : float.MaxValue;
    }

    private static bool ClipAxis(float o, float d, float minV, float maxV, ref float tMin, ref float tMax)
    {
        if (MathF.Abs(d) < 1e-6f) return o >= minV && o <= maxV;
        float invD = 1f / d;
        float t1 = (minV - o) * invD;
        float t2 = (maxV - o) * invD;
        if (t1 > t2) (t1, t2) = (t2, t1);
        tMin = MathF.Max(tMin, t1);
        tMax = MathF.Min(tMax, t2);
        return tMax >= tMin;
    }
}