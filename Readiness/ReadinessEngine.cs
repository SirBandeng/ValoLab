using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Raylib_cs;
using ValoLab.Arena;
using ValoLab.Calibration;
using ValoLab.Core;
using ValoLab.Data;
using ValoLab.Ui;

namespace ValoLab.Readiness;

public enum ReadinessPhase
{
    PreCheck,
    ReadyBlock,
    RunningBlock,
    Result
}

public enum ReadinessExitTarget
{
    None,
    Dashboard,
    AimDrill
}

public sealed class ReadinessEngine
{
    private const int MicroTargetCount = 10;
    private const int WideTargetCount = 8;
    private const float MicroDistanceMeters = 25f;
    private const float WideDistanceMeters = 15f;
    private const float TrackDistanceMeters = 15f;
    private const float TrackRadiusMeters = 0.19f;
    private const double TrackLeadInSec = 0.50;
    private const double TrackMeasureSec = 8.00;
    private const double JitterBinSec = 0.05;
    private const float HitFlashDuration = 0.12f;

    private readonly SessionConfig _config;
    private readonly ValoLabDb _db;
    private readonly Random _rng = new();
    private readonly Vector3 _cameraPos = new(0f, AimMath.EyeHeightMeters, 0f);
    private readonly DrillType[] _drillOrder =
    {
        DrillType.MicroFlick,
        DrillType.WideFlick,
        DrillType.SmoothTracking
    };

    private static readonly (string label, double hours)[] SleepOptions =
    {
        ("<5 jam", 4.5),
        ("5-6 jam", 5.5),
        ("6-7 jam", 6.5),
        ("7-8 jam", 7.5),
        ("8+ jam", 8.5)
    };

    public ReadinessPhase Phase { get; private set; } = ReadinessPhase.PreCheck;
    public ReadinessExitTarget ExitTarget { get; set; } = ReadinessExitTarget.None;
    public bool NeedsCursorLock => Phase == ReadinessPhase.ReadyBlock || Phase == ReadinessPhase.RunningBlock;
    public double YawDeg { get; private set; }
    public double PitchDeg { get; private set; }

    private int _moodScore = 3;
    private int _handFeelCode = 2;
    private int _sleepIdx = 2;
    private int _drillIndex;
    private float _readyLockout;
    private float _hitFlashTimer;

    private Vector3 _targetHeadPos;
    private int _lastFlickSign = 1;
    private long _targetSpawnTs;
    private long _microEnterTs;
    private int _pendingCrossSign;
    private int _currentTargetOvershoots;
    private int _hits;
    private int _shots;
    private double _sumTtkMs;
    private double _sumMicroCorrMs;
    private int _sumOvershoots;

    private double _trackElapsedSec;
    private double _trackMeasuredSec;
    private double _trackOnTargetSec;
    private bool _trackOnTargetNow;
    private double _trackErrorWeightedSum;
    private double _trackSign = 1.0;
    private double _trackPhaseOffset;
    private bool _binInit;
    private double _binPrevErr;
    private double _binElapsed;
    private double _errVelSqSum;
    private int _errVelBins;

    private double _microScore, _wideScore, _trackScore;
    private double _microOv, _wideOv, _microTtk, _wideTtk, _microCorrMs, _trackJitterRms;
    private ReadinessRecord? _lastResult;
    private double _baseComp, _baseOv, _baseTtk, _baseJitter;
    private bool _hasBaseline;

    private double ActiveSens => _config.AnchorValorantSens ?? _config.CurrentValorantSens;
    private DrillType CurrentDrill => _drillOrder[_drillIndex];

    public ReadinessEngine(SessionConfig config, ValoLabDb db)
    {
        _config = config;
        _db = db;
    }

    public void Enter()
    {
        ExitTarget = ReadinessExitTarget.None;
        Phase = ReadinessPhase.PreCheck;
        YawDeg = 0;
        PitchDeg = 0;
        _drillIndex = 0;
        _moodScore = 3;
        _handFeelCode = 2;
        _sleepIdx = 2;
        _lastResult = null;
        _hasBaseline = false;
    }

    public void Update(float rawDt, double inputDx, double inputDy)
    {
        float dt = MathF.Min(MathF.Max(rawDt, 0.0001f), 0.05f);
        if (_hitFlashTimer > 0f)
            _hitFlashTimer = MathF.Max(0f, _hitFlashTimer - dt);

        if (Phase == ReadinessPhase.ReadyBlock)
        {
            if (_readyLockout > 0f)
            {
                _readyLockout = MathF.Max(0f, _readyLockout - dt);
                return;
            }
            if (Raylib.IsKeyPressed(KeyboardKey.Space) || Raylib.IsMouseButtonPressed(MouseButton.Left))
            {
                _targetSpawnTs = Stopwatch.GetTimestamp();
                _microEnterTs = 0;
                _binInit = false;
                Phase = ReadinessPhase.RunningBlock;
            }
            return;
        }

        if (Phase != ReadinessPhase.RunningBlock)
            return;

        var (dYaw, dPitch) = AimMath.MouseCountsToAngles(inputDx, inputDy, ActiveSens);
        YawDeg = NormalizeYaw(YawDeg + dYaw);
        PitchDeg = Math.Clamp(PitchDeg + dPitch, -89.0, 89.0);
        Vector3 forward = AimMath.AnglesToForward(YawDeg, PitchDeg);

        if (CurrentDrill == DrillType.SmoothTracking)
        {
            UpdateTracking(dt, forward);
            return;
        }

        float errDeg = AimMath.ComputeAngularErrorDeg(_cameraPos, forward, _targetHeadPos);
        if (_microEnterTs == 0 && errDeg <= 2.5f)
            _microEnterTs = Stopwatch.GetTimestamp();

        float signedErr = AimMath.ComputeSignedHorizontalErrorDeg(_cameraPos, YawDeg, _targetHeadPos);
        if (_pendingCrossSign == 0 && MathF.Abs(signedErr) > 0.5f)
            _pendingCrossSign = MathF.Sign(signedErr);
        else if (_pendingCrossSign != 0 && MathF.Abs(signedErr) > 0.25f && MathF.Sign(signedErr) == -_pendingCrossSign)
        {
            _currentTargetOvershoots++;
            _pendingCrossSign = MathF.Sign(signedErr);
        }

        if (Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            _shots++;
            if (AimMath.RayHitsSphere(_cameraPos, forward, _targetHeadPos, AimMath.HeadRadiusMeters))
            {
                long now = Stopwatch.GetTimestamp();
                double ttkMs = (now - _targetSpawnTs) * 1000.0 / Stopwatch.Frequency;
                double microMs = _microEnterTs != 0
                    ? Math.Max(0.0, (now - _microEnterTs) * 1000.0 / Stopwatch.Frequency)
                    : ttkMs;

                _hits++;
                _sumTtkMs += ttkMs;
                _sumMicroCorrMs += microMs;
                _sumOvershoots += _currentTargetOvershoots;
                _hitFlashTimer = HitFlashDuration;

                int needed = CurrentDrill == DrillType.MicroFlick ? MicroTargetCount : WideTargetCount;
                if (_hits >= needed)
                {
                    FinishBlock();
                    return;
                }
                SpawnFlickTarget(false);
            }
        }
    }

    private void StartTestRun()
    {
        _drillIndex = 0;
        _microScore = _wideScore = _trackScore = 0;
        _microOv = _wideOv = _microTtk = _wideTtk = _microCorrMs = _trackJitterRms = 0;
        PrepareBlock();
    }

    private void PrepareBlock()
    {
        YawDeg = 0;
        PitchDeg = 0;
        _readyLockout = 0.35f;
        _hits = 0;
        _shots = 0;
        _sumTtkMs = 0;
        _sumMicroCorrMs = 0;
        _sumOvershoots = 0;
        _currentTargetOvershoots = 0;
        _pendingCrossSign = 0;
        _microEnterTs = 0;
        _trackElapsedSec = 0;
        _trackMeasuredSec = 0;
        _trackOnTargetSec = 0;
        _trackErrorWeightedSum = 0;
        _binInit = false;
        _binElapsed = 0;
        _errVelSqSum = 0;
        _errVelBins = 0;
        _trackSign = _rng.Next(2) == 0 ? 1.0 : -1.0;
        _trackPhaseOffset = _rng.NextDouble() * Math.PI * 2.0;

        if (CurrentDrill == DrillType.SmoothTracking) UpdateTrackingTargetPosition(0.0);
        else SpawnFlickTarget(true);

        Phase = ReadinessPhase.ReadyBlock;
    }

    private void UpdateTracking(float dt, Vector3 forward)
    {
        _trackElapsedSec += dt;
        UpdateTrackingTargetPosition(_trackElapsedSec);

        float errDeg = AimMath.ComputeAngularErrorDeg(_cameraPos, forward, _targetHeadPos);
        _trackOnTargetNow = AimMath.RayHitsSphere(_cameraPos, forward, _targetHeadPos, TrackRadiusMeters);

        if (_trackElapsedSec >= TrackLeadInSec)
        {
            _trackMeasuredSec += dt;
            if (_trackOnTargetNow) _trackOnTargetSec += dt;
            _trackErrorWeightedSum += errDeg * dt;

            double signedErr = AimMath.ComputeSignedHorizontalErrorDeg(_cameraPos, YawDeg, _targetHeadPos);
            if (!_binInit)
            {
                _binPrevErr = signedErr;
                _binElapsed = 0;
                _binInit = true;
            }
            else
            {
                _binElapsed += dt;
                if (_binElapsed >= JitterBinSec)
                {
                    double dErr = signedErr - _binPrevErr;
                    while (dErr > 180.0) dErr -= 360.0;
                    while (dErr < -180.0) dErr += 360.0;
                    double errVel = dErr / _binElapsed;
                    _errVelSqSum += errVel * errVel;
                    _errVelBins++;
                    _binPrevErr = signedErr;
                    _binElapsed = 0;
                }
            }
        }

        if (_trackElapsedSec >= TrackLeadInSec + TrackMeasureSec)
            FinishBlock();
    }

    private void UpdateTrackingTargetPosition(double t)
    {
        double angleDeg = _trackSign * (10.0 * Math.Sin(1.1 * t + _trackPhaseOffset)
                                      + 5.0 * Math.Sin(1.9 * t + _trackPhaseOffset * 0.7));
        double rad = angleDeg * (Math.PI / 180.0);
        _targetHeadPos = new Vector3(
            (float)(Math.Sin(rad) * TrackDistanceMeters),
            AimMath.EyeHeightMeters,
            (float)(-Math.Cos(rad) * TrackDistanceMeters)
        );
    }

    private void SpawnFlickTarget(bool initial)
    {
        float dist = CurrentDrill == DrillType.MicroFlick ? MicroDistanceMeters : WideDistanceMeters;
        float minOff = CurrentDrill == DrillType.MicroFlick ? 3.5f : 18.0f;
        float maxOff = CurrentDrill == DrillType.MicroFlick ? 8.0f : 32.0f;
        float maxAbs = CurrentDrill == DrillType.MicroFlick ? 36.0f : 38.0f;

        _lastFlickSign = initial ? (_rng.Next(2) == 0 ? 1 : -1) : -_lastFlickSign;
        float mag = (float)(minOff + _rng.NextDouble() * (maxOff - minOff));
        float angle = (float)YawDeg + _lastFlickSign * mag;
        if (MathF.Abs(angle) > maxAbs)
        {
            _lastFlickSign = -_lastFlickSign;
            angle = (float)YawDeg + _lastFlickSign * mag;
        }
        angle = Math.Clamp(angle, -maxAbs, maxAbs);

        float rad = angle * (MathF.PI / 180f);
        _targetHeadPos = new Vector3(MathF.Sin(rad) * dist, AimMath.EyeHeightMeters, -MathF.Cos(rad) * dist);

        _targetSpawnTs = Stopwatch.GetTimestamp();
        _microEnterTs = 0;
        _currentTargetOvershoots = 0;
        float startErr = AimMath.ComputeSignedHorizontalErrorDeg(_cameraPos, YawDeg, _targetHeadPos);
        _pendingCrossSign = MathF.Abs(startErr) > 0.5f ? MathF.Sign(startErr) : 0;
    }

    private void FinishBlock()
    {
        if (CurrentDrill == DrillType.SmoothTracking)
        {
            double onRatio = _trackMeasuredSec > 0 ? _trackOnTargetSec / _trackMeasuredSec : 0;
            double avgErr = _trackMeasuredSec > 0 ? _trackErrorWeightedSum / _trackMeasuredSec : 5;
            double errVelRms = _errVelBins > 0 ? Math.Sqrt(_errVelSqSum / _errVelBins) : 30;
            _trackJitterRms = errVelRms;

            double onS = Math.Clamp(onRatio / 0.75, 0, 1) * 100.0;
            double errS = Math.Clamp((2.5 - avgErr) / 2.2, 0, 1) * 100.0;
            double smoothS = Math.Clamp((30.0 - errVelRms) / 24.0, 0, 1) * 100.0;
            _trackScore = 0.45 * onS + 0.30 * errS + 0.25 * smoothS;
        }
        else
        {
            double acc = _shots > 0 ? (double)_hits / _shots : 0;
            double avgTtk = _hits > 0 ? _sumTtkMs / _hits : 1500;
            double avgMicro = _hits > 0 ? _sumMicroCorrMs / _hits : 600;
            double avgOv = _hits > 0 ? (double)_sumOvershoots / _hits : 3;

            if (CurrentDrill == DrillType.MicroFlick)
            {
                _microOv = avgOv;
                _microTtk = avgTtk;
                _microCorrMs = avgMicro;
                double accS = Math.Clamp(acc, 0, 1) * 100.0;
                double spdS = Math.Clamp((1100.0 - avgTtk) / 750.0, 0, 1) * 100.0;
                double mS = Math.Clamp((450.0 - avgMicro) / 330.0, 0, 1) * 100.0;
                double ovS = Math.Clamp(1.0 - (avgOv / 2.0), 0, 1) * 100.0;
                _microScore = 0.35 * accS + 0.25 * spdS + 0.20 * mS + 0.20 * ovS;
            }
            else
            {
                _wideOv = avgOv;
                _wideTtk = avgTtk;
                double accS = Math.Clamp(acc, 0, 1) * 100.0;
                double spdS = Math.Clamp((1250.0 - avgTtk) / 800.0, 0, 1) * 100.0;
                double ovS = Math.Clamp(1.0 - (avgOv / 2.5), 0, 1) * 100.0;
                _wideScore = 0.30 * accS + 0.35 * spdS + 0.35 * ovS;
            }
        }

        _drillIndex++;
        if (_drillIndex >= _drillOrder.Length)
        {
            EvaluateAndSave();
            return;
        }
        PrepareBlock();
    }

    private void EvaluateAndSave()
    {
        double sens = ActiveSens;
        double comp = 0.45 * _microScore + 0.35 * _wideScore + 0.20 * _trackScore;
        double avgOv = (_microOv + _wideOv) * 0.5;
        double avgTtk = (_microTtk + _wideTtk) * 0.5;
        double sleepHrs = SleepOptions[_sleepIdx].hours;

        var prevReady = _db.GetReadinessRecords(40)
            .Where(r => Math.Abs(r.SensUsed - sens) < 0.001)
            .Take(10)
            .ToList();

        string baseSource = "FIRST";
        _hasBaseline = false;
        if (prevReady.Count >= 2)
        {
            baseSource = $"READINESS ({prevReady.Count})";
            _hasBaseline = true;
            _baseComp = prevReady.Average(r => r.CompositeScore);
            _baseOv = prevReady.Average(r => r.AvgOvershoot);
            _baseTtk = prevReady.Average(r => r.AvgTtkMs);
            _baseJitter = prevReady.Average(r => r.JitterRms);
        }
        else
        {
            var calMatches = _db.GetCalibrationSessions()
                .SelectMany(s => s.CandidateSummaries)
                .Where(c => Math.Abs(c.Sensitivity - sens) < 0.001)
                .ToList();
            if (calMatches.Count >= 1)
            {
                baseSource = $"M3 ({calMatches.Count})";
                _hasBaseline = true;
                _baseComp = calMatches.Average(c => c.CompositeScore);
                _baseOv = calMatches.Average(c => c.AvgOvershoot);
                _baseTtk = avgTtk;
                _baseJitter = _trackJitterRms;
            }
        }

        double scoreDelta = _hasBaseline ? comp - _baseComp : 0;
        double ovDelta = _hasBaseline ? avgOv - _baseOv : 0;
        double ttkDelta = _hasBaseline ? avgTtk - _baseTtk : 0;
        double jitterPct = (_hasBaseline && _baseJitter > 1.0) ? (_trackJitterRms - _baseJitter) / _baseJitter : 0;

        string status;
        string diag;
        string recipe;

        bool severeFatigue = (_moodScore <= 1 && sleepHrs <= 5.0) || (_handFeelCode == 3 && _moodScore <= 2 && _hasBaseline && scoreDelta <= -5.0);
        bool perfDropRed = _hasBaseline && (scoreDelta <= -12.0 || (jitterPct >= 0.35 && scoreDelta <= -6.0) || (ttkDelta >= 140 && scoreDelta <= -7.0));

        if (severeFatigue || perfDropRed)
        {
            status = "RED";
            diag = severeFatigue
                ? "Kelelahan / kondisi fisik tidak ideal untuk Ranked."
                : $"Performa jatuh ({scoreDelta:0.0} poin vs baseline); tremor/respon melambat.";
            recipe = "Jangan push Ranked dulu. Main Swiftplay/TDM/Unrated atau istirahat 20-30 mnt, lalu ulang tes. JANGAN ganti sens.";
        }
        else if ((_hasBaseline && (scoreDelta <= -5.0 || ovDelta >= 0.25 || jitterPct >= 0.20 || ttkDelta >= 70))
                 || _handFeelCode == 3 || avgOv >= 0.90 || sleepHrs < 6.0 || _moodScore <= 2)
        {
            status = "YELLOW";
            if ((_hasBaseline && ovDelta >= 0.25) || avgOv >= 0.90)
            {
                diag = "Overshoot naik (pergelangan cenderung tegang / terburu-buru).";
                recipe = "3 mnt AimDrill 25m tempo pelan (100% stop sebelum klik), kendurkan claw grip. Tetap kunci sens.";
            }
            else if (_hasBaseline && jitterPct >= 0.20)
            {
                diag = "Jitter / tremor meningkat dibanding baseline.";
                recipe = "Hangatkan tangan 2 mnt, kurangi tekanan jari di mouse, lanjut Smooth Tracking santai sebelum queue.";
            }
            else if (_hasBaseline && ttkDelta >= 70)
            {
                diag = "Respon agak lambat / tangan terasa berat.";
                recipe = "2 mnt Wide-Flick progresif (santai ke cepat) + 50 eliminasi bot The Range sebelum Ranked.";
            }
            else
            {
                diag = "Kondisi fisik/mood kurang prima, tapi kontrol masih terjaga.";
                recipe = "Warmup terukur 5 mnt, batasi sesi 1-2 Ranked, main disiplin info dan hindari ego peek.";
            }
        }
        else
        {
            status = "GREEN";
            diag = _hasBaseline
                ? "Skor & kontrol stabil sesuai baseline. Siap kompetitif."
                : "Sesi baseline pertama tercatat (delta aktif mulai sesi ke-2).";
            recipe = "Warmup ringan 3-5 mnt (The Range + 1 DM) lalu gas Ranked dengan sens terkunci.";
        }

        _lastResult = new ReadinessRecord
        {
            DateLocal = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            SensUsed = sens,
            EffectiveDpi = _config.EffectiveDpi,
            MoodScore = _moodScore,
            HandFeelCode = _handFeelCode,
            SleepHours = sleepHrs,
            MicroScore = _microScore,
            WideScore = _wideScore,
            TrackScore = _trackScore,
            CompositeScore = comp,
            AvgOvershoot = avgOv,
            AvgTtkMs = avgTtk,
            AvgMicroCorrMs = _microCorrMs,
            JitterRms = _trackJitterRms,
            StatusCode = status,
            BaselineSource = baseSource,
            DiagnosisText = diag,
            WarmupRecipe = recipe
        };

        _db.InsertReadiness(_lastResult);
        Phase = ReadinessPhase.Result;
    }

    public void RenderWorld()
    {
        ArenaVisuals.DrawFloorGrid();
        ArenaVisuals.DrawRangeWalls();

        if (Phase == ReadinessPhase.ReadyBlock || Phase == ReadinessPhase.RunningBlock)
        {
            bool isTrack = CurrentDrill == DrillType.SmoothTracking;
            float radius = isTrack ? TrackRadiusMeters : AimMath.HeadRadiusMeters;
            Color headCol = isTrack
                ? (_trackOnTargetNow ? ArenaVisuals.TargetTrackOn : ArenaVisuals.TargetTrackOff)
                : ArenaVisuals.TargetHead;

            ArenaVisuals.DrawTargetBot(_targetHeadPos, radius, headCol, drawTrackHalo: isTrack, trackOnTarget: _trackOnTargetNow);
        }
    }

    public void RenderHud(int w, int h, int fps)
    {
        switch (Phase)
        {
            case ReadinessPhase.PreCheck:
                DrawPreCheck(w, h);
                break;
            case ReadinessPhase.ReadyBlock:
                DrawCrosshair(w, h);
                DrawActiveHud(w, h, fps);
                DrawReadyCard(w, h);
                break;
            case ReadinessPhase.RunningBlock:
                DrawCrosshair(w, h);
                DrawActiveHud(w, h, fps);
                break;
            case ReadinessPhase.Result:
                DrawResultCard(w, h);
                break;
        }
    }

    private void DrawPreCheck(int w, int h)
    {
        Raylib.DrawRectangle(0, 0, w, h, UiTheme.Bg);
        float cw = MathF.Min(736f, w - 48f);
        float ch = 496f;
        float cx = (w - cw) * 0.5f;
        float cy = (h - ch) * 0.5f;
        var card = new Rectangle(cx, cy, cw, ch);
        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 16f);
        UiKit.DrawAccentStripTop(card, UiTheme.Teal, 3f, 24f);

        double cm360 = AimMath.ComputeCmPer360(_config.EffectiveDpi, ActiveSens);
        string sensTxt = ActiveSens.ToString("0.000", CultureInfo.InvariantCulture);
        string lockLabel = _config.AnchorValorantSens.HasValue ? "ANCHOR TERKUNCI" : "SENS AKTIF (BELUM LOCK)";
        float bw = UiKit.MeasureBadgeWidth(lockLabel, 11f, FontWeight.Bold);

        UiKit.DrawText("Daily Readiness Check", cx + 30f, cy + 24f, 24f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawBadge(cx + cw - bw - 30f, cy + 28f, lockLabel, UiTheme.Teal, UiTheme.TealSoft, 11f, FontWeight.Bold, 24f);
        UiKit.DrawText($"Sens diuji: {sensTxt} ({cm360:0.0} cm/360 · Eff DPI {_config.EffectiveDpi:0.0})  ·  Durasi ~75 detik", cx + 30f, cy + 59f, 13f, UiTheme.Muted, FontWeight.Mono);

        float y = cy + 104f;
        UiKit.DrawText("1. Mood & fokus saat ini", cx + 30f, y, 14f, UiTheme.Text, FontWeight.SemiBold);
        string[] moodLabels = { "1 Buruk", "2 Kurang", "3 Netral", "4 Fokus", "5 Tajam" };
        float mw = (cw - 60f - 32f) / 5f;
        for (int i = 0; i < 5; i++)
        {
            var r = new Rectangle(cx + 30f + i * (mw + 8f), y + 26f, mw, 40f);
            Color acc = i <= 1 ? UiTheme.Red : (i == 2 ? UiTheme.Yellow : UiTheme.Green);
            Color soft = i <= 1 ? UiTheme.RedSoft : (i == 2 ? UiTheme.YellowSoft : UiTheme.GreenSoft);
            if (UiKit.DrawPill(r, moodLabels[i], _moodScore == i + 1, acc, soft))
                _moodScore = i + 1;
        }

        y += 92f;
        UiKit.DrawText("2. Kondisi fisik pergelangan & jari", cx + 30f, y, 14f, UiTheme.Text, FontWeight.SemiBold);
        string[] handLabels = { "Rileks & Hangat", "Normal", "Tegang / Dingin / Capek" };
        float hw = (cw - 60f - 16f) / 3f;
        for (int i = 0; i < 3; i++)
        {
            var r = new Rectangle(cx + 30f + i * (hw + 8f), y + 26f, hw, 40f);
            Color acc = i == 0 ? UiTheme.Green : (i == 1 ? UiTheme.Teal : UiTheme.Red);
            Color soft = i == 0 ? UiTheme.GreenSoft : (i == 1 ? UiTheme.TealSoft : UiTheme.RedSoft);
            if (UiKit.DrawPill(r, handLabels[i], _handFeelCode == i + 1, acc, soft))
                _handFeelCode = i + 1;
        }

        y += 92f;
        UiKit.DrawText("3. Jam tidur terakhir", cx + 30f, y, 14f, UiTheme.Text, FontWeight.SemiBold);
        float sw = (cw - 60f - 32f) / 5f;
        for (int i = 0; i < SleepOptions.Length; i++)
        {
            var r = new Rectangle(cx + 30f + i * (sw + 8f), y + 26f, sw, 40f);
            Color acc = i <= 1 ? UiTheme.Yellow : UiTheme.Teal;
            Color soft = i <= 1 ? UiTheme.YellowSoft : UiTheme.TealSoft;
            if (UiKit.DrawPill(r, SleepOptions[i].label, _sleepIdx == i, acc, soft))
                _sleepIdx = i;
        }

        UiKit.DrawDividerH(cx + 30f, cy + ch - 84f, cw - 60f);
        float by = cy + ch - 66f;
        if (UiKit.DrawButton(new Rectangle(cx + 30f, by, 166f, 42f), "Kembali [F1]", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Muted, 13.5f))
            ExitTarget = ReadinessExitTarget.Dashboard;

        if (UiKit.DrawPrimaryButton(new Rectangle(cx + cw - 270f, by, 240f, 42f), "Mulai Readiness Test", 14.5f))
            StartTestRun();
    }

    private void DrawActiveHud(int w, int h, int fps)
    {
        string sensTxt = ActiveSens.ToString("0.000", CultureInfo.InvariantCulture);
        var card = new Rectangle(18f, 18f, 356f, 96f);
        UiKit.DrawCardElevated(card, UiTheme.HudBg, UiTheme.Border, 12f);
        UiKit.DrawText($"READINESS CHECK · SENS {sensTxt}", card.X + 16f, card.Y + 13f, 11f, UiTheme.Teal, FontWeight.SemiBold, 0.45f);

        string title;
        string rightTxt;
        float ratio;
        if (CurrentDrill == DrillType.SmoothTracking)
        {
            double total = TrackLeadInSec + TrackMeasureSec;
            double remain = Math.Max(0.0, total - _trackElapsedSec);
            title = _trackElapsedSec < TrackLeadInSec ? "Smooth Tracking (Adaptasi)" : "Smooth Tracking (Ukur)";
            rightTxt = $"{remain:0.0}s";
            ratio = (float)(_trackElapsedSec / total);
        }
        else
        {
            int need = CurrentDrill == DrillType.MicroFlick ? MicroTargetCount : WideTargetCount;
            title = CurrentDrill == DrillType.MicroFlick ? "Micro-Flick 25m" : "Wide-Flick 15m";
            rightTxt = $"{_hits}/{need}";
            ratio = _hits / (float)need;
        }

        UiKit.DrawText(title, card.X + 16f, card.Y + 34f, 15.5f, UiTheme.Text, FontWeight.SemiBold);
        UiKit.DrawTextRight(rightTxt, card.X + card.Width - 16f, card.Y + 36f, 13f, UiTheme.Teal, FontWeight.Mono);
        UiKit.DrawProgressBar(new Rectangle(card.X + 16f, card.Y + 61f, card.Width - 32f, 7f), ratio, UiTheme.Teal, UiTheme.InputBg);
        UiKit.DrawText($"Drill {_drillIndex + 1}/3 · Baseline terkunci", card.X + 16f, card.Y + 75f, 11.5f, UiTheme.Dim);

        string fpsLabel = $"{fps} FPS";
        float fpsW = UiKit.MeasureBadgeWidth(fpsLabel, 11.5f, FontWeight.Mono);
        UiKit.DrawBadge(w - fpsW - 18f, 18f, fpsLabel, UiTheme.Muted, UiTheme.HudBg, 11.5f, FontWeight.Mono, 24f);
        UiKit.DrawKeyHintBar(18f, h - 36f, ("ESC", "Pause"), ("F1", "Dashboard"));
    }

    private void DrawReadyCard(int w, int h)
    {
        float bw = 500f, bh = 176f;
        float bx = (w - bw) * 0.5f, by = (h - bh) * 0.5f + 22f;
        var card = new Rectangle(bx, by, bw, bh);
        UiKit.DrawCardElevated(card, UiKit.WithAlpha(UiTheme.Card, 244), UiTheme.Teal, 14f);

        string title = CurrentDrill switch
        {
            DrillType.MicroFlick => "Micro-Flick (25m)",
            DrillType.WideFlick => "Wide-Flick (15m)",
            _ => "Smooth Tracking (15m)"
        };
        string sub = CurrentDrill == DrillType.SmoothTracking
            ? "Ikuti bola bergerak selama 8 detik (tidak perlu tahan klik kiri)."
            : "Tembak secepat dan seakurat mungkin tanpa panik klik.";

        UiKit.DrawBadge(bx + 26f, by + 22f, $"DRILL {_drillIndex + 1} / 3", UiTheme.Teal, UiTheme.TealSoft, 10.5f, FontWeight.Mono, 22f);
        UiKit.DrawText(title, bx + 26f, by + 50f, 22f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawWrappedText(sub, bx + 26f, by + 84f, bw - 52f, 13.5f, 19f, UiTheme.Muted, FontWeight.Regular, 2);
        UiKit.DrawKeyHintBar(bx + 26f, by + bh - 38f, ("SPACE", "Mulai"), ("KLIK KIRI", "Mulai Instan"));
    }

    private void DrawResultCard(int w, int h)
    {
        Raylib.DrawRectangle(0, 0, w, h, UiTheme.Bg);
        if (_lastResult == null) return;

        Color accent = _lastResult.StatusCode switch
        {
            "GREEN" => UiTheme.Green,
            "YELLOW" => UiTheme.Yellow,
            _ => UiTheme.Red
        };
        Color soft = _lastResult.StatusCode switch
        {
            "GREEN" => UiTheme.GreenSoft,
            "YELLOW" => UiTheme.YellowSoft,
            _ => UiTheme.RedSoft
        };
        string statusHeadline = _lastResult.StatusCode switch
        {
            "GREEN" => "SIAP RANKED",
            "YELLOW" => "WARMUP TERARAH DULU",
            _ => "ISTIRAHAT / UNRATED DULU"
        };

        float cw = MathF.Min(820f, w - 48f);
        float ch = 516f;
        float cx = (w - cw) * 0.5f;
        float cy = (h - ch) * 0.5f;
        var card = new Rectangle(cx, cy, cw, ch);
        UiKit.DrawCardElevated(card, UiTheme.Card, UiKit.WithAlpha(accent, 180), 16f);
        UiKit.DrawAccentStripTop(card, accent, 3.5f, 26f);

        UiKit.DrawBadge(cx + 30f, cy + 26f, statusHeadline, accent, soft, 12.5f, FontWeight.Bold, 26f);
        UiKit.DrawText($"Baseline: {_lastResult.BaselineSource}  ·  Tersimpan di valolab.db", cx + 30f, cy + 62f, 12.5f, UiTheme.Muted, FontWeight.Mono);

        // 4 metric tiles
        float gap = 12f;
        float tw = (cw - 60f - gap * 3f) / 4f;
        float ty = cy + 94f;
        DrawMiniStat(new Rectangle(cx + 30f, ty, tw, 94f), "SKOR TOTAL", $"{_lastResult.CompositeScore:0.0}", _hasBaseline ? $"{(_lastResult.CompositeScore - _baseComp):+0.0;-0.0;0.0} vs base" : "Baseline baru", accent);
        DrawMiniStat(new Rectangle(cx + 30f + (tw + gap), ty, tw, 94f), "AVG OVERSHOOT", $"{_lastResult.AvgOvershoot:0.00}", _hasBaseline ? $"{(_lastResult.AvgOvershoot - _baseOv):+0.00;-0.00;0.00} vs base" : "Target < 0.70", UiTheme.Text);
        DrawMiniStat(new Rectangle(cx + 30f + (tw + gap) * 2f, ty, tw, 94f), "AVG TTK", $"{_lastResult.AvgTtkMs:0} ms", _hasBaseline ? $"{(_lastResult.AvgTtkMs - _baseTtk):+0;-0;0} ms" : $"Micro {_lastResult.AvgMicroCorrMs:0} ms", UiTheme.Text);
        DrawMiniStat(new Rectangle(cx + 30f + (tw + gap) * 3f, ty, tw, 94f), "JITTER (RMS)", $"{_lastResult.JitterRms:0.0}", "deg/s (bin 50ms)", UiTheme.Text);

        // Breakdown 3 Drill Bars
        float dy = ty + 112f;
        float dw = (cw - 60f - 28f) / 3f;
        DrawScoreBar(cx + 30f, dy, dw, "Micro-Flick (45%)", _lastResult.MicroScore, UiTheme.Teal);
        DrawScoreBar(cx + 30f + dw + 14f, dy, dw, "Wide-Flick (35%)", _lastResult.WideScore, UiTheme.Teal);
        DrawScoreBar(cx + 30f + (dw + 14f) * 2f, dy, dw, "Smooth Track (20%)", _lastResult.TrackScore, UiTheme.Teal);

        // Diagnosis & Warmup Recipe Box
        var box = new Rectangle(cx + 30f, dy + 56f, cw - 60f, 162f);
        UiKit.DrawCard(box, soft, UiKit.WithAlpha(accent, 140), 12f);
        UiKit.DrawText("DIAGNOSA", box.X + 20f, box.Y + 16f, 11f, accent, FontWeight.SemiBold, 0.5f);
        float nextY = UiKit.DrawWrappedText(_lastResult.DiagnosisText, box.X + 20f, box.Y + 36f, box.Width - 40f, 15f, 20f, UiTheme.Text, FontWeight.SemiBold, 2);
        UiKit.DrawText("RESEP WARMUP & REKOMENDASI", box.X + 20f, MathF.Max(box.Y + 82f, nextY + 10f), 11f, accent, FontWeight.SemiBold, 0.5f);
        UiKit.DrawWrappedText(_lastResult.WarmupRecipe, box.X + 20f, MathF.Max(box.Y + 102f, nextY + 30f), box.Width - 40f, 13.5f, 19.5f, UiTheme.Text, FontWeight.Regular, 3);

        float by = cy + ch - 62f;
        if (UiKit.DrawButton(new Rectangle(cx + 30f, by, 214f, 42f), "Kembali ke Dashboard", UiTheme.CardAlt, UiTheme.Hover, UiTheme.Border, UiTheme.Text, 13.5f))
            ExitTarget = ReadinessExitTarget.Dashboard;

        if (UiKit.DrawPrimaryButton(new Rectangle(cx + cw - 260f, by, 230f, 42f), "Warmup di AimDrill 3D", 14f))
            ExitTarget = ReadinessExitTarget.AimDrill;
    }

    private static void DrawScoreBar(float x, float y, float w, string label, double score, Color col)
    {
        UiKit.DrawText(label, x, y, 12.5f, UiTheme.Muted, FontWeight.SemiBold);
        UiKit.DrawTextRight($"{score:0.0}", x + w, y, 12.5f, UiTheme.Text, FontWeight.Mono);
        UiKit.DrawProgressBar(new Rectangle(x, y + 21f, w, 8f), (float)(score / 100.0), col, UiTheme.InputBg);
    }

    private static void DrawMiniStat(Rectangle rect, string label, string value, string sub, Color valueCol)
    {
        UiKit.DrawCard(rect, UiTheme.InputBg, UiTheme.Divider, 10f);
        UiKit.DrawText(label, rect.X + 14f, rect.Y + 13f, 10.5f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawText(value, rect.X + 14f, rect.Y + 34f, 24f, valueCol, FontWeight.Mono);
        UiKit.DrawText(UiKit.TruncateToWidth(sub, 12f, rect.Width - 28f), rect.X + 14f, rect.Y + 68f, 12f, UiTheme.Muted);
    }

    private void DrawCrosshair(int w, int h)
    {
        float hm = _hitFlashTimer > 0f ? _hitFlashTimer / HitFlashDuration : 0f;
        ArenaVisuals.DrawCrosshair(w, h, ArenaVisuals.ActiveCrosshairColor, hm);
    }

    private static double NormalizeYaw(double yawDeg)
    {
        while (yawDeg > 180.0) yawDeg -= 360.0;
        while (yawDeg < -180.0) yawDeg += 360.0;
        return yawDeg;
    }
}