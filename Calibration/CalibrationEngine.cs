using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Raylib_cs;
using ValoLab.Arena;
using ValoLab.Core;
using ValoLab.Ui;

namespace ValoLab.Calibration;

public sealed class CalibrationEngine
{
    private const int MicroTargetCount = 10;
    private const int WideTargetCount = 8;
    private const float MicroDistanceMeters = 25f;
    private const float WideDistanceMeters = 15f;
    private const float TrackDistanceMeters = 15f;
    private const float TrackRadiusMeters = 0.19f; // ~1.45 deg diameter agar ramah untuk evaluasi kontinu
    private const double TrackLeadInSec = 0.50;
    private const double TrackMeasureSec = 8.00;
    private const double JitterBinSec = 0.05;
    private const float HitFlashDuration = 0.12f;

    private readonly SessionConfig _config;
    private readonly CalibrationStore _store = new();
    private readonly Action<CalibrationDayRecord>? _onSessionSaved;
    private readonly Random _rng = new();

    private readonly Vector3 _cameraPos = new(0f, AimMath.EyeHeightMeters, 0f);
    private readonly DrillType[] _drillOrder =
    {
        DrillType.MicroFlick,
        DrillType.WideFlick,
        DrillType.SmoothTracking
    };

    private double[] _shuffledCandidates = Array.Empty<double>();
    private readonly List<CandidateBlockResult> _currentDayBlocks = new();
    private CalibrationDayRecord? _lastCompletedDay;

    private int _candidateIndex;
    private int _drillIndex;
    private int _moodScore = 3;
    private int _handFeelCode = 2;
    private float _blockReadyLockout;
    private float _hitFlashTimer;

    // State per block
    public double YawDeg { get; private set; }
    public double PitchDeg { get; private set; }
    public CalibrationPhase Phase { get; private set; } = CalibrationPhase.PreMood;
    public bool NeedsCursorLock => Phase == CalibrationPhase.ReadyBlock || Phase == CalibrationPhase.RunningBlock;
    public bool RequestExitToAimDrill { get; set; }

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
    private float _currentErrorDeg;

    // State khusus SmoothTracking (50 ms bin anti-quantization)
    private double _trackElapsedSec;
    private double _trackMeasuredSec;
    private double _trackOnTargetSec;
    private double _trackErrorWeightedSum;
    private double _trackSign = 1.0;
    private double _trackPhaseOffset;
    private bool _trackOnTargetNow;
    private bool _binInitialized;
    private double _binPrevSignedErr;
    private double _binElapsed;
    private double _errVelSqSum;
    private int _errVelBins;

    public CalibrationEngine(SessionConfig config, Action<CalibrationDayRecord>? onSessionSaved = null)
    {
        _config = config;
        _onSessionSaved = onSessionSaved;
        _store.Load();
    }

    public int TotalSessions => _store.Sessions.Count;
    public int DistinctDays => _store.DistinctDayCount;

    public double ActiveSensitivity =>
        (_shuffledCandidates.Length > 0 && _candidateIndex >= 0 && _candidateIndex < _shuffledCandidates.Length)
            ? _shuffledCandidates[_candidateIndex]
            : _config.CurrentValorantSens;

    private DrillType CurrentDrill => _drillOrder[_drillIndex];

    public void Enter(bool openHistoryIfAvailable = false)
    {
        RequestExitToAimDrill = false;
        _store.Load();
        if (openHistoryIfAvailable && _store.Sessions.Count > 0)
        {
            Phase = CalibrationPhase.HistoryView;
            return;
        }
        StartNewSessionPrompt();
    }

    private void StartNewSessionPrompt()
    {
        _shuffledCandidates = _config.BuildBlindCandidates().OrderBy(_ => _rng.Next()).ToArray();
        _currentDayBlocks.Clear();
        _candidateIndex = 0;
        _drillIndex = 0;
        _moodScore = 3;
        _handFeelCode = 2;
        YawDeg = 0;
        PitchDeg = 0;
        Phase = CalibrationPhase.PreMood;
    }

    public void Update(float rawDt, double inputDx, double inputDy, bool isFullscreen)
    {
        float dt = MathF.Min(MathF.Max(rawDt, 0.0001f), 0.05f);
        if (_hitFlashTimer > 0f)
            _hitFlashTimer = MathF.Max(0f, _hitFlashTimer - dt);

        switch (Phase)
        {
            case CalibrationPhase.PreMood:
                UpdatePreMood();
                break;
            case CalibrationPhase.PreHandFeel:
                UpdatePreHandFeel();
                break;
            case CalibrationPhase.ReadyBlock:
                UpdateReadyBlock(dt);
                break;
            case CalibrationPhase.RunningBlock:
                UpdateRunningBlock(dt, inputDx, inputDy, isFullscreen);
                break;
            case CalibrationPhase.DaySummary:
                UpdateSummaryOrHistory(isSummary: true);
                break;
            case CalibrationPhase.HistoryView:
                UpdateSummaryOrHistory(isSummary: false);
                break;
        }
    }

    private void UpdatePreMood()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.H) && _store.Sessions.Count > 0)
        {
            Phase = CalibrationPhase.HistoryView;
            return;
        }

        int? pick = ReadDigit1To5();
        if (pick.HasValue)
        {
            _moodScore = pick.Value;
            Phase = CalibrationPhase.PreHandFeel;
        }
    }

    private void UpdatePreHandFeel()
    {
        int? pick = ReadDigit1To5();
        if (pick.HasValue && pick.Value >= 1 && pick.Value <= 3)
        {
            _handFeelCode = pick.Value;
            PrepareBlock();
        }
    }

    private void PrepareBlock()
    {
        YawDeg = 0;
        PitchDeg = 0;
        _blockReadyLockout = 0.40f;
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
        _binInitialized = false;
        _binElapsed = 0;
        _errVelSqSum = 0;
        _errVelBins = 0;
        _trackSign = _rng.Next(2) == 0 ? 1.0 : -1.0;
        _trackPhaseOffset = _rng.NextDouble() * Math.PI * 2.0;

        if (CurrentDrill == DrillType.SmoothTracking)
            UpdateTrackingTargetPosition(0.0);
        else
            SpawnFlickTarget(initialForBlock: true);

        Phase = CalibrationPhase.ReadyBlock;
    }

    private void UpdateReadyBlock(float dt)
    {
        if (_blockReadyLockout > 0f)
        {
            _blockReadyLockout = MathF.Max(0f, _blockReadyLockout - dt);
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Space) || Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            _targetSpawnTs = Stopwatch.GetTimestamp();
            _microEnterTs = 0;
            _binInitialized = false;
            Phase = CalibrationPhase.RunningBlock;
        }
    }

    private void UpdateRunningBlock(float dt, double inputDx, double inputDy, bool isFullscreen)
    {
        var (dYaw, dPitch) = AimMath.MouseCountsToAngles(inputDx, inputDy, ActiveSensitivity);
        YawDeg = NormalizeYaw(YawDeg + dYaw);
        PitchDeg = Math.Clamp(PitchDeg + dPitch, -89.0, 89.0);

        Vector3 forward = AimMath.AnglesToForward(YawDeg, PitchDeg);

        if (CurrentDrill == DrillType.SmoothTracking)
        {
            UpdateSmoothTracking(dt, forward, isFullscreen);
            return;
        }

        _currentErrorDeg = AimMath.ComputeAngularErrorDeg(_cameraPos, forward, _targetHeadPos);
        if (_microEnterTs == 0 && _currentErrorDeg <= 2.5f)
            _microEnterTs = Stopwatch.GetTimestamp();

        float signedErr = AimMath.ComputeSignedHorizontalErrorDeg(_cameraPos, YawDeg, _targetHeadPos);
        if (_pendingCrossSign == 0 && MathF.Abs(signedErr) > 0.5f)
        {
            _pendingCrossSign = MathF.Sign(signedErr);
        }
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
                    FinishCurrentBlock(isFullscreen);
                    return;
                }

                SpawnFlickTarget(initialForBlock: false);
            }
        }
    }

    private void UpdateSmoothTracking(float dt, Vector3 forward, bool isFullscreen)
    {
        _trackElapsedSec += dt;
        UpdateTrackingTargetPosition(_trackElapsedSec);

        _currentErrorDeg = AimMath.ComputeAngularErrorDeg(_cameraPos, forward, _targetHeadPos);
        _trackOnTargetNow = AimMath.RayHitsSphere(_cameraPos, forward, _targetHeadPos, TrackRadiusMeters);

        if (_trackElapsedSec >= TrackLeadInSec)
        {
            _trackMeasuredSec += dt;
            if (_trackOnTargetNow) _trackOnTargetSec += dt;
            _trackErrorWeightedSum += _currentErrorDeg * dt;

            // Sampling error tiap 50 ms untuk mencegah distorsi kuantisasi 1 count pada 300 FPS
            double signedErr = AimMath.ComputeSignedHorizontalErrorDeg(_cameraPos, YawDeg, _targetHeadPos);
            if (!_binInitialized)
            {
                _binPrevSignedErr = signedErr;
                _binElapsed = 0;
                _binInitialized = true;
            }
            else
            {
                _binElapsed += dt;
                if (_binElapsed >= JitterBinSec)
                {
                    double dErr = signedErr - _binPrevSignedErr;
                    while (dErr > 180.0) dErr -= 360.0;
                    while (dErr < -180.0) dErr += 360.0;
                    double errVel = dErr / _binElapsed;
                    _errVelSqSum += errVel * errVel;
                    _errVelBins++;

                    _binPrevSignedErr = signedErr;
                    _binElapsed = 0;
                }
            }
        }

        if (_trackElapsedSec >= TrackLeadInSec + TrackMeasureSec)
            FinishCurrentBlock(isFullscreen);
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

    private void SpawnFlickTarget(bool initialForBlock)
    {
        float dist = CurrentDrill == DrillType.MicroFlick ? MicroDistanceMeters : WideDistanceMeters;
        float minOffset = CurrentDrill == DrillType.MicroFlick ? 3.5f : 18.0f;
        float maxOffset = CurrentDrill == DrillType.MicroFlick ? 8.0f : 32.0f;
        float maxAbsAngle = CurrentDrill == DrillType.MicroFlick ? 36.0f : 38.0f;

        if (initialForBlock)
            _lastFlickSign = _rng.Next(2) == 0 ? 1 : -1;
        else
            _lastFlickSign = -_lastFlickSign;

        float mag = (float)(minOffset + _rng.NextDouble() * (maxOffset - minOffset));
        float candidateAngle = (float)YawDeg + _lastFlickSign * mag;

        if (MathF.Abs(candidateAngle) > maxAbsAngle)
        {
            _lastFlickSign = -_lastFlickSign;
            candidateAngle = (float)YawDeg + _lastFlickSign * mag;
        }
        candidateAngle = Math.Clamp(candidateAngle, -maxAbsAngle, maxAbsAngle);

        float rad = candidateAngle * (MathF.PI / 180f);
        _targetHeadPos = new Vector3(
            MathF.Sin(rad) * dist,
            AimMath.EyeHeightMeters,
            -MathF.Cos(rad) * dist
        );

        _targetSpawnTs = Stopwatch.GetTimestamp();
        _microEnterTs = 0;
        _currentTargetOvershoots = 0;

        float startErr = AimMath.ComputeSignedHorizontalErrorDeg(_cameraPos, YawDeg, _targetHeadPos);
        _pendingCrossSign = MathF.Abs(startErr) > 0.5f ? MathF.Sign(startErr) : 0;
    }

    private void FinishCurrentBlock(bool isFullscreen)
    {
        var result = new CandidateBlockResult
        {
            Sensitivity = ActiveSensitivity,
            Drill = CurrentDrill.ToString()
        };

        if (CurrentDrill == DrillType.SmoothTracking)
        {
            double onRatio = _trackMeasuredSec > 0 ? _trackOnTargetSec / _trackMeasuredSec : 0.0;
            double avgErr = _trackMeasuredSec > 0 ? _trackErrorWeightedSum / _trackMeasuredSec : 5.0;
            double errVelRms = _errVelBins > 0 ? Math.Sqrt(_errVelSqSum / _errVelBins) : 30.0;

            double onScore = Clamp01(onRatio / 0.75) * 100.0;
            double errScore = Clamp01((2.5 - avgErr) / 2.2) * 100.0;
            double smoothScore = Clamp01((30.0 - errVelRms) / 24.0) * 100.0;

            result.TrackingOnTargetRatio = onRatio;
            result.AvgTrackingErrorDeg = avgErr;
            result.JitterErrVelRmsDegPerSec = errVelRms;
            result.Score = 0.45 * onScore + 0.30 * errScore + 0.25 * smoothScore;
        }
        else
        {
            double acc = _shots > 0 ? (double)_hits / _shots : 0.0;
            double avgTtk = _hits > 0 ? _sumTtkMs / _hits : 1500.0;
            double avgMicro = _hits > 0 ? _sumMicroCorrMs / _hits : 600.0;
            double avgOv = _hits > 0 ? (double)_sumOvershoots / _hits : 3.0;

            result.Hits = _hits;
            result.Shots = _shots;
            result.Accuracy = acc;
            result.AvgTtkMs = avgTtk;
            result.AvgMicroCorrectionMs = avgMicro;
            result.AvgOvershoot = avgOv;

            if (CurrentDrill == DrillType.MicroFlick)
            {
                double accS = Clamp01(acc) * 100.0;
                double speedS = Clamp01((1100.0 - avgTtk) / 750.0) * 100.0;
                double microS = Clamp01((450.0 - avgMicro) / 330.0) * 100.0;
                double ovS = Clamp01(1.0 - (avgOv / 2.0)) * 100.0;
                result.Score = 0.35 * accS + 0.25 * speedS + 0.20 * microS + 0.20 * ovS;
            }
            else
            {
                double accS = Clamp01(acc) * 100.0;
                double speedS = Clamp01((1250.0 - avgTtk) / 800.0) * 100.0;
                double ovS = Clamp01(1.0 - (avgOv / 2.5)) * 100.0;
                result.Score = 0.30 * accS + 0.35 * speedS + 0.35 * ovS;
            }
        }

        _currentDayBlocks.Add(result);

        _drillIndex++;
        if (_drillIndex >= _drillOrder.Length)
        {
            _drillIndex = 0;
            _candidateIndex++;
            if (_candidateIndex >= _shuffledCandidates.Length)
            {
                CompleteDayAndSave(isFullscreen);
                return;
            }
        }

        PrepareBlock();
    }

    private void CompleteDayAndSave(bool isFullscreen)
    {
        var summaries = new List<CandidateDaySummary>();
        foreach (double sens in _shuffledCandidates)
        {
            var blocks = _currentDayBlocks.Where(b => Math.Abs(b.Sensitivity - sens) < 0.0005).ToList();
            var micro = blocks.FirstOrDefault(b => b.Drill == DrillType.MicroFlick.ToString());
            var wide = blocks.FirstOrDefault(b => b.Drill == DrillType.WideFlick.ToString());
            var track = blocks.FirstOrDefault(b => b.Drill == DrillType.SmoothTracking.ToString());

            double mScore = micro?.Score ?? 0;
            double wScore = wide?.Score ?? 0;
            double tScore = track?.Score ?? 0;
            double comp = 0.45 * mScore + 0.35 * wScore + 0.20 * tScore;
            double avgOv = ((micro?.AvgOvershoot ?? 0) + (wide?.AvgOvershoot ?? 0)) * 0.5;
            double avgMicro = micro?.AvgMicroCorrectionMs ?? 0;

            string diag = avgOv >= 0.90
                ? "Overshoot (tinggi/tegang)"
                : (avgOv <= 0.20 && ((micro?.AvgTtkMs ?? 0) > 850 || (wide?.AvgTtkMs ?? 0) > 950)
                    ? "Lambat / terlalu berat"
                    : "Seimbang");

            summaries.Add(new CandidateDaySummary
            {
                Sensitivity = sens,
                CmPer360 = AimMath.ComputeCmPer360(_config.EffectiveDpi, sens),
                MicroScore = mScore,
                WideScore = wScore,
                TrackScore = tScore,
                CompositeScore = comp,
                AvgOvershoot = avgOv,
                AvgMicroCorrMs = avgMicro,
                Diagnosis = diag
            });
        }

        _lastCompletedDay = new CalibrationDayRecord
        {
            DateLocal = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            SessionIndex = _store.Sessions.Count + 1,
            MoodScore = _moodScore,
            HandFeelCode = _handFeelCode,
            DisplayMode = isFullscreen ? "Fullscreen" : "Windowed",
            EffectiveDpi = _config.EffectiveDpi,
            BlockResults = new List<CandidateBlockResult>(_currentDayBlocks),
            CandidateSummaries = summaries.OrderByDescending(s => s.CompositeScore).ToList()
        };

        _store.AddAndSave(_lastCompletedDay);
        _onSessionSaved?.Invoke(_lastCompletedDay);
        Phase = CalibrationPhase.DaySummary;
    }

    private void UpdateSummaryOrHistory(bool isSummary)
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Enter) && _store.Sessions.Count > 0)
        {
            var agg = _store.BuildAnchorAggregates(_config.EffectiveDpi);
            if (agg.Count > 0)
            {
                double recSens = agg[0].Sensitivity;
                _config.AnchorValorantSens = recSens;
                _config.CurrentValorantSens = recSens;
                _config.AnchorLockedAt = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                _config.Save();
            }
            RequestExitToAimDrill = true;
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.R))
        {
            StartNewSessionPrompt();
            return;
        }

        if (isSummary && Raylib.IsKeyPressed(KeyboardKey.H))
        {
            Phase = CalibrationPhase.HistoryView;
            return;
        }

        if (!isSummary && Raylib.IsKeyPressed(KeyboardKey.Backspace))
        {
            RequestExitToAimDrill = true;
        }
    }

    public void RenderWorld()
    {
        ArenaVisuals.DrawFloorGrid();
        ArenaVisuals.DrawRangeWalls();

        if (Phase == CalibrationPhase.ReadyBlock || Phase == CalibrationPhase.RunningBlock)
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
            case CalibrationPhase.PreMood:
                DrawPreMoodOverlay(w, h);
                break;
            case CalibrationPhase.PreHandFeel:
                DrawPreHandFeelOverlay(w, h);
                break;
            case CalibrationPhase.ReadyBlock:
                DrawCrosshair(w, h);
                DrawMinimalBlindHud(w, h, fps);
                DrawReadyBlockOverlay(w, h);
                break;
            case CalibrationPhase.RunningBlock:
                DrawCrosshair(w, h);
                DrawMinimalBlindHud(w, h, fps);
                break;
            case CalibrationPhase.DaySummary:
                DrawSummaryOverlay(w, h);
                break;
            case CalibrationPhase.HistoryView:
                DrawHistoryOverlay(w, h);
                break;
        }
    }

    private void DrawPreMoodOverlay(int w, int h)
    {
        Raylib.DrawRectangle(0, 0, w, h, UiTheme.Backdrop);
        float bw = MathF.Min(700f, w - 48f);
        float bh = 386f;
        float bx = (w - bw) * 0.5f;
        float by = (h - bh) * 0.5f;
        var card = new Rectangle(bx, by, bw, bh);

        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 16f);
        UiKit.DrawAccentStripTop(card, UiTheme.Yellow, 3f, 24f);

        UiKit.DrawText("M3 Blind Calibration", bx + 28f, by + 24f, 24f, UiTheme.Text, FontWeight.Bold);
        string dayBadge = $"{_store.DistinctDayCount}/3 HARI";
        UiKit.DrawBadge(bx + bw - UiKit.MeasureBadgeWidth(dayBadge, 11f, FontWeight.Bold) - 28f, by + 28f, dayBadge,
            _store.DistinctDayCount >= 3 ? UiTheme.Green : UiTheme.Yellow,
            _store.DistinctDayCount >= 3 ? UiTheme.GreenSoft : UiTheme.YellowSoft, 11f, FontWeight.Bold, 24f);

        UiKit.DrawText($"Sesi tersimpan: {_store.Sessions.Count}  ·  Eff DPI aktif: {_config.EffectiveDpi:0.0}  (gunakan Fullscreen [F11])", bx + 28f, by + 58f, 13f, UiTheme.Muted, FontWeight.Mono);

        UiKit.DrawBadge(bx + 28f, by + 98f, "LANGKAH 1 / 2", UiTheme.Teal, UiTheme.TealSoft, 10.5f, FontWeight.Mono, 22f);
        UiKit.DrawText("Bagaimana mood dan fokus kamu hari ini?", bx + 28f, by + 128f, 17f, UiTheme.Text, FontWeight.SemiBold);

        (string label, Color acc, Color soft)[] moods =
        {
            ("1  ·  Sangat buruk / ngantuk", UiTheme.Red, UiTheme.RedSoft),
            ("2  ·  Kurang fokus", UiTheme.Red, UiTheme.RedSoft),
            ("3  ·  Normal / netral", UiTheme.Yellow, UiTheme.YellowSoft),
            ("4  ·  Segar / fokus", UiTheme.Green, UiTheme.GreenSoft),
            ("5  ·  Sangat tajam / prima", UiTheme.Green, UiTheme.GreenSoft)
        };

        float py = by + 162f;
        float rowW = bw - 56f;
        for (int i = 0; i < moods.Length; i++)
        {
            var r = new Rectangle(bx + 28f, py, rowW, 30f);
            if (UiKit.DrawPill(r, moods[i].label, false, moods[i].acc, moods[i].soft, 13f))
            {
                _moodScore = i + 1;
                Phase = CalibrationPhase.PreHandFeel;
            }
            py += 36f;
        }

        UiKit.DrawDividerH(bx + 28f, by + bh - 48f, bw - 56f);
        if (_store.Sessions.Count > 0)
            UiKit.DrawKeyHintBar(bx + 28f, by + bh - 34f, ("1-5", "Pilih"), ("H", "Riwayat & Anchor"), ("F1", "Dashboard"));
        else
            UiKit.DrawKeyHintBar(bx + 28f, by + bh - 34f, ("1-5", "Pilih"), ("F1", "Dashboard"));
    }

    private void DrawPreHandFeelOverlay(int w, int h)
    {
        Raylib.DrawRectangle(0, 0, w, h, UiTheme.Backdrop);
        float bw = MathF.Min(700f, w - 48f);
        float bh = 330f;
        float bx = (w - bw) * 0.5f;
        float by = (h - bh) * 0.5f;
        var card = new Rectangle(bx, by, bw, bh);

        UiKit.DrawCardElevated(card, UiTheme.Card, UiTheme.Border, 16f);
        UiKit.DrawAccentStripTop(card, UiTheme.Teal, 3f, 24f);

        UiKit.DrawText("Kondisi Fisik Tangan", bx + 28f, by + 24f, 24f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawText($"Mood hari ini: {_moodScore}/5  ·  Selama tes angka sens disembunyikan (anti-plasebo)", bx + 28f, by + 58f, 13f, UiTheme.Muted);

        UiKit.DrawBadge(bx + 28f, by + 98f, "LANGKAH 2 / 2", UiTheme.Teal, UiTheme.TealSoft, 10.5f, FontWeight.Mono, 22f);
        UiKit.DrawText("Bagaimana rasa pergelangan & jari sekarang?", bx + 28f, by + 128f, 17f, UiTheme.Text, FontWeight.SemiBold);

        (string label, Color acc, Color soft)[] feels =
        {
            ("1  ·  Rileks & hangat (bergerak halus)", UiTheme.Green, UiTheme.GreenSoft),
            ("2  ·  Normal", UiTheme.Teal, UiTheme.TealSoft),
            ("3  ·  Tegang / dingin / capek", UiTheme.Red, UiTheme.RedSoft)
        };

        float py = by + 164f;
        for (int i = 0; i < feels.Length; i++)
        {
            var r = new Rectangle(bx + 28f, py, bw - 56f, 34f);
            if (UiKit.DrawPill(r, feels[i].label, false, feels[i].acc, feels[i].soft, 13.5f))
            {
                _handFeelCode = i + 1;
                PrepareBlock();
            }
            py += 40f;
        }

        UiKit.DrawDividerH(bx + 28f, by + bh - 48f, bw - 56f);
        UiKit.DrawKeyHintBar(bx + 28f, by + bh - 34f, ("1-3", "Mulai Tes Blind"), ("F1", "Dashboard"));
    }

    private void DrawReadyBlockOverlay(int w, int h)
    {
        float bw = MathF.Min(540f, w - 48f);
        float bh = 196f;
        float bx = (w - bw) * 0.5f;
        float by = (h - bh) * 0.5f + 22f;
        var card = new Rectangle(bx, by, bw, bh);

        UiKit.DrawCardElevated(card, UiKit.WithAlpha(UiTheme.Card, 244), UiTheme.Teal, 14f);
        UiKit.DrawBadge(bx + 26f, by + 22f, $"PROFIL #{_candidateIndex + 1} / {_shuffledCandidates.Length}  ·  BLIND", UiTheme.Yellow, UiTheme.YellowSoft, 10.5f, FontWeight.Mono, 22f);
        UiKit.DrawText($"Drill {_drillIndex + 1}/3: {GetDrillLabel(CurrentDrill)}", bx + 26f, by + 52f, 21f, UiTheme.Text, FontWeight.Bold);
        UiKit.DrawWrappedText(GetDrillInstruction(CurrentDrill), bx + 26f, by + 84f, bw - 52f, 13.5f, 19f, UiTheme.Muted, FontWeight.Regular, 2);

        string tip = _drillIndex == 0 && _candidateIndex > 0
            ? "Jeda 5-10 detik, rilekskan pergelangan sebelum mulai."
            : "Fokus akurasi stabil, jangan panik klik.";
        UiKit.DrawText(tip, bx + 26f, by + 118f, 13f, UiTheme.Yellow, FontWeight.SemiBold);
        UiKit.DrawKeyHintBar(bx + 26f, by + bh - 38f, ("SPACE", "Mulai"), ("KLIK KIRI", "Mulai Instan"));
    }

    private void DrawMinimalBlindHud(int w, int h, int fps)
    {
        var card = new Rectangle(18f, 18f, 368f, 96f);
        UiKit.DrawCardElevated(card, UiTheme.HudBg, UiTheme.Border, 12f);
        UiKit.DrawText($"BLIND TEST · PROFIL #{_candidateIndex + 1}/{_shuffledCandidates.Length}", card.X + 16f, card.Y + 13f, 11f, UiTheme.Yellow, FontWeight.SemiBold, 0.45f);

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
            int needed = CurrentDrill == DrillType.MicroFlick ? MicroTargetCount : WideTargetCount;
            title = GetDrillLabel(CurrentDrill);
            rightTxt = $"{_hits}/{needed}";
            ratio = _hits / (float)needed;
        }

        UiKit.DrawText(title, card.X + 16f, card.Y + 34f, 15.5f, UiTheme.Text, FontWeight.SemiBold);
        UiKit.DrawTextRight(rightTxt, card.X + card.Width - 16f, card.Y + 36f, 13f, UiTheme.Teal, FontWeight.Mono);
        UiKit.DrawProgressBar(new Rectangle(card.X + 16f, card.Y + 61f, card.Width - 32f, 7f), ratio, UiTheme.Yellow, UiTheme.InputBg);
        UiKit.DrawText("Angka sens disembunyikan (anti-plasebo)", card.X + 16f, card.Y + 75f, 11.5f, UiTheme.Dim);

        string fpsLbl = $"{fps} FPS";
        UiKit.DrawBadge(w - UiKit.MeasureBadgeWidth(fpsLbl, 11.5f, FontWeight.Mono) - 18f, 18f, fpsLbl, UiTheme.Muted, UiTheme.HudBg, 11.5f, FontWeight.Mono, 24f);
        UiKit.DrawKeyHintBar(18f, h - 36f, ("ESC", "Pause"), ("F1", "Dashboard"));
    }

    private void DrawSummaryOverlay(int w, int h)
    {
        Raylib.DrawRectangle(0, 0, w, h, UiTheme.Backdrop);
        float bw = MathF.Min(1080f, w - 48f);
        float bh = MathF.Min(650f, h - 48f);
        float bx = (w - bw) * 0.5f;
        float by = (h - bh) * 0.5f;
        var card = new Rectangle(bx, by, bw, bh);

        UiKit.DrawCardElevated(card, UiTheme.Card, UiKit.WithAlpha(UiTheme.Teal, 170), 16f);
        UiKit.DrawAccentStripTop(card, UiTheme.Teal, 3f, 26f);

        UiKit.DrawText($"Hasil Sesi #{_lastCompletedDay?.SessionIndex ?? _store.Sessions.Count} (Unblinded)", bx + 28f, by + 22f, 22f, UiTheme.Text, FontWeight.Bold);
        string meta = $"Tanggal: {_lastCompletedDay?.DateLocal}  ·  Mood: {_lastCompletedDay?.MoodScore}/5  ·  Mode: {_lastCompletedDay?.DisplayMode}  ·  Hari unik: {_store.DistinctDayCount}/3";
        UiKit.DrawText(meta, bx + 28f, by + 54f, 13f, UiTheme.Muted, FontWeight.Mono);

        float tx = bx + 28f;
        float tw = bw - 56f;
        float y = by + 90f;
        UiKit.DrawText("Ranking Hari Ini (45% Micro · 35% Wide · 20% Track)", tx, y, 14f, UiTheme.Text, FontWeight.SemiBold);
        y += 28f;
        DrawTableHeader(tx, y, tw, "SENS", "cm/360", "MICRO", "WIDE", "TRACK", "OV/TGT", "SKOR", "DIAGNOSA");
        y += 28f;

        if (_lastCompletedDay != null)
        {
            for (int i = 0; i < _lastCompletedDay.CandidateSummaries.Count; i++)
            {
                var r = _lastCompletedDay.CandidateSummaries[i];
                var rowRect = new Rectangle(tx - 6f, y, tw + 12f, 30f);
                if (i == 0) UiKit.DrawRoundedRectPx(rowRect, 6f, UiTheme.TealSoft);
                else if (i % 2 == 1) UiKit.DrawRoundedRectPx(rowRect, 6f, UiTheme.InputBg);

                Color rowCol = i == 0 ? UiTheme.Green : UiTheme.Text;
                UiKit.DrawTextMiddleLeft($"#{i + 1}  {FormatSens(r.Sensitivity)}", tx + tw * 0.00f, rowRect, 13f, rowCol, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.CmPer360:0.0} cm", tx + tw * 0.13f, rowRect, 13f, rowCol, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.MicroScore:0.0}", tx + tw * 0.24f, rowRect, 13f, rowCol, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.WideScore:0.0}", tx + tw * 0.34f, rowRect, 13f, rowCol, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.TrackScore:0.0}", tx + tw * 0.44f, rowRect, 13f, rowCol, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.AvgOvershoot:0.00}", tx + tw * 0.54f, rowRect, 13f, rowCol, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft($"{r.CompositeScore:0.0}", tx + tw * 0.64f, rowRect, 13f, rowCol, FontWeight.Mono);
                UiKit.DrawTextMiddleLeft(UiKit.TruncateToWidth(r.Diagnosis, 12.5f, tw * 0.25f), tx + tw * 0.74f, rowRect, 12.5f, UiTheme.Muted);
                y += 34f;
            }
        }

        DrawAggregateSection(tx, y + 18f, tw);

        UiKit.DrawDividerH(tx, by + bh - 54f, tw);
        UiKit.DrawKeyHintBar(tx, by + bh - 38f, ("ENTER", "Kunci Rekomendasi"), ("R", "Sesi Baru"), ("H", "Riwayat"), ("F1", "Dashboard"));
    }

    private void DrawHistoryOverlay(int w, int h)
    {
        Raylib.DrawRectangle(0, 0, w, h, UiTheme.Backdrop);
        float bw = MathF.Min(1080f, w - 48f);
        float bh = MathF.Min(620f, h - 48f);
        float bx = (w - bw) * 0.5f;
        float by = (h - bh) * 0.5f;
        var card = new Rectangle(bx, by, bw, bh);

        UiKit.DrawCardElevated(card, UiTheme.Card, UiKit.WithAlpha(UiTheme.Teal, 170), 16f);
        UiKit.DrawAccentStripTop(card, UiTheme.Teal, 3f, 26f);

        float tx = bx + 28f;
        float tw = bw - 56f;
        UiKit.DrawText("Riwayat Kalibrasi & Rekomendasi Anchor", tx, by + 22f, 22f, UiTheme.Text, FontWeight.Bold);
        string anchorTxt = _config.AnchorValorantSens.HasValue ? FormatSens(_config.AnchorValorantSens.Value) : "belum dikunci";
        UiKit.DrawText($"Total sesi: {_store.Sessions.Count}  ·  Hari unik: {_store.DistinctDayCount}/3  ·  Anchor aktif: {anchorTxt}", tx, by + 54f, 13f, UiTheme.Muted, FontWeight.Mono);

        float y = by + 92f;
        UiKit.DrawText("Sesi Tersimpan (5 terbaru)", tx, y, 14f, UiTheme.Text, FontWeight.SemiBold);
        y += 28f;
        foreach (var s in _store.Sessions.TakeLast(5).Reverse())
        {
            var top = s.CandidateSummaries.FirstOrDefault();
            string topStr = top != null ? $"{FormatSens(top.Sensitivity)} ({top.CompositeScore:0.0})" : "-";
            UiKit.DrawText($"#{s.SessionIndex} · {s.TimestampLocal} · Mood {s.MoodScore}/5 · {s.DisplayMode} · Terbaik: {topStr}", tx + 6f, y, 12.5f, UiTheme.Muted, FontWeight.Mono);
            y += 24f;
        }

        DrawAggregateSection(tx, MathF.Max(y + 18f, by + 258f), tw);

        UiKit.DrawDividerH(tx, by + bh - 54f, tw);
        UiKit.DrawKeyHintBar(tx, by + bh - 38f, ("ENTER", "Kunci Rekomendasi"), ("R", "Sesi Baru"), ("BACKSPACE", "Kembali"), ("F1", "Dashboard"));
    }

    private void DrawAggregateSection(float x, float y, float width)
    {
        var agg = _store.BuildAnchorAggregates(_config.EffectiveDpi);
        UiKit.DrawDividerH(x, y - 8f, width);
        UiKit.DrawText("Agregasi Lintas Sesi  (AdjScore = Mean - 0.35 × StdDev)", x, y + 2f, 14.5f, UiTheme.Teal, FontWeight.SemiBold);
        y += 30f;
        DrawTableHeader(x, y, width, "SENS", "cm/360", "SESI", "MEAN", "STDDEV", "OV/TGT", "ADJ SKOR", "STATUS");
        y += 28f;

        for (int i = 0; i < Math.Min(agg.Count, 5); i++)
        {
            var a = agg[i];
            var rowRect = new Rectangle(x - 6f, y, width + 12f, 28f);
            if (i == 0) UiKit.DrawRoundedRectPx(rowRect, 6f, UiTheme.GreenSoft);
            else if (i % 2 == 1) UiKit.DrawRoundedRectPx(rowRect, 6f, UiTheme.InputBg);

            Color col = i == 0 ? UiTheme.Green : UiTheme.Text;
            string status = i == 0
                ? (_store.DistinctDayCount >= 3 ? "REKOMENDASI ANCHOR" : $"Kandidat #1 ({_store.DistinctDayCount}/3 hari)")
                : "";
            UiKit.DrawTextMiddleLeft($"#{i + 1}  {FormatSens(a.Sensitivity)}", x + width * 0.00f, rowRect, 13f, col, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{a.CmPer360:0.0} cm", x + width * 0.13f, rowRect, 13f, col, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{a.SessionCount}", x + width * 0.24f, rowRect, 13f, col, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{a.MeanScore:0.0}", x + width * 0.34f, rowRect, 13f, col, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{a.StdDev:0.00}", x + width * 0.44f, rowRect, 13f, col, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{a.AvgOvershoot:0.00}", x + width * 0.54f, rowRect, 13f, col, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft($"{a.ConsistencyAdjustedScore:0.0}", x + width * 0.64f, rowRect, 13f, col, FontWeight.Mono);
            UiKit.DrawTextMiddleLeft(status, x + width * 0.74f, rowRect, 12f, i == 0 ? UiTheme.Green : UiTheme.Muted, FontWeight.SemiBold);
            y += 32f;
        }

        if (_store.DistinctDayCount < 3)
            UiKit.DrawText("Saran: Kumpulkan minimal 3 hari kalender berbeda sebelum mengunci Anchor Sens.", x, y + 8f, 13f, UiTheme.Yellow);
        else if (agg.Count > 0)
            UiKit.DrawText($"Siap dikunci! Tekan ENTER untuk menjadikan {FormatSens(agg[0].Sensitivity)} ({agg[0].CmPer360:0.0} cm/360) sebagai Anchor Sens.", x, y + 8f, 13f, UiTheme.Green, FontWeight.SemiBold);
    }

    private static void DrawTableHeader(float x, float y, float width, string c1, string c2, string c3, string c4, string c5, string c6, string c7, string c8)
    {
        var hdr = new Rectangle(x, y, width, 20f);
        UiKit.DrawTextMiddleLeft(c1, x + width * 0.00f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextMiddleLeft(c2, x + width * 0.13f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextMiddleLeft(c3, x + width * 0.24f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextMiddleLeft(c4, x + width * 0.34f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextMiddleLeft(c5, x + width * 0.44f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextMiddleLeft(c6, x + width * 0.54f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextMiddleLeft(c7, x + width * 0.64f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawTextMiddleLeft(c8, x + width * 0.74f, hdr, 11f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawDividerH(x, y + 23f, width);
    }

    private void DrawCrosshair(int w, int h)
    {
        float hm = _hitFlashTimer > 0f ? _hitFlashTimer / HitFlashDuration : 0f;
        ArenaVisuals.DrawCrosshair(w, h, ArenaVisuals.ActiveCrosshairColor, hm);
    }

    private static string GetDrillLabel(DrillType drill) => drill switch
    {
        DrillType.MicroFlick => "Micro-Flick (25m)",
        DrillType.WideFlick => "Wide-Flick (15m)",
        DrillType.SmoothTracking => "Smooth Tracking (15m)",
        _ => drill.ToString()
    };

    private static string GetDrillInstruction(DrillType drill) => drill switch
    {
        DrillType.MicroFlick => "Tembak 10 target jarak jauh (geser halus pergelangan).",
        DrillType.WideFlick => "Tembak 8 target loncat kiri-kanan (uji stop & overshoot).",
        DrillType.SmoothTracking => "Ikuti bola bergerak 8 detik (TIDAK perlu tahan klik kiri).",
        _ => ""
    };

    private static int? ReadDigit1To5()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.One)) return 1;
        if (Raylib.IsKeyPressed(KeyboardKey.Two)) return 2;
        if (Raylib.IsKeyPressed(KeyboardKey.Three)) return 3;
        if (Raylib.IsKeyPressed(KeyboardKey.Four)) return 4;
        if (Raylib.IsKeyPressed(KeyboardKey.Five)) return 5;
        return null;
    }

    private static string FormatSens(double sens)
        => sens.ToString("0.000", CultureInfo.InvariantCulture);

    private static double Clamp01(double v) => Math.Clamp(v, 0.0, 1.0);

    private static double NormalizeYaw(double yawDeg)
    {
        while (yawDeg > 180.0) yawDeg -= 360.0;
        while (yawDeg < -180.0) yawDeg += 360.0;
        return yawDeg;
    }
}