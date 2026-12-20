using System;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Raylib_cs;
using ValoLab.Calibration;
using ValoLab.Audio;
using ValoLab.Core;
using ValoLab.Dashboard;
using ValoLab.Data;
using ValoLab.Readiness;
using ValoLab.Ui;
using ValoLab.Movement;
using ValoLab.Gamesense;

namespace ValoLab.Arena;

public enum ArenaMode
{
    Dashboard,
    AimDrill,
    RulerTest,
    Calibration,
    Readiness,
    Movement,
    Gamesense
}

public sealed class TrainingArena
{
    private static readonly Color ColMarker = new((byte)240, (byte)185, (byte)99, (byte)255);
    private static readonly Color ColWarn = new((byte)242, (byte)134, (byte)138, (byte)255);
    private const float HitPulseDuration = 0.22f;
    private const float HitFlashDuration = 0.12f;

    private readonly SessionConfig _config;
    private readonly Win32RawInput _rawInput;
    private readonly ValoLabDb _db;
    private readonly MusicManager _music;
    private readonly CalibrationEngine _calibration;
    private readonly ReadinessEngine _readiness;
    private readonly DashboardScreen _dashboard;
    private readonly Random _rng = new();
    private readonly MovementTrainerEngine _movement;
    private readonly GamesenseScreen _gamesense;

    private readonly float[] _distances = { 10f, 15f, 25f, 35f };
    private readonly double[] _rulerPresetsCm = { 10.0, 15.55, 20.0, 31.10 };
    private int _distanceIndex = 1;
    private int _rulerPresetIndex = 1;

    private ArenaMode _mode = ArenaMode.Dashboard;
    private bool _unlimitedFps;
    private bool _isFullscreen;
    private bool _cursorLocked;
    private bool _skipFirstDelta = true;
    private float _hitFlashTimer;
    private float _hitPulseTimer;
    private Vector3 _lastHitPos;
    private float _statusTimer;
    private string _statusMessage = "";

    public double YawDeg { get; private set; }
    public double PitchDeg { get; private set; }
    public Vector3 CameraPos => new(0f, _aimEyeHeight, 0f);
    public bool IsPaused { get; private set; }
    private float _aimEyeHeight = AimMath.EyeHeightMeters;
    private bool _aimCrouching;

    // Aim Drill state
    private Vector3 _targetHeadPos;
    private float _lastTargetAngleDeg;
    private long _targetSpawnTimestamp;
    private int _pendingCrossSign;
    private int _currentTargetOvershoots;
    public int Hits { get; private set; }
    public int Shots { get; private set; }
    public int TotalOvershoots { get; private set; }
    public double TotalTimeToHitMs { get; private set; }
    public double LastTimeToHitMs { get; private set; }
    public int LastTargetOvershoots { get; private set; }
    public float CurrentErrorDeg { get; private set; }

    // Ruler Test state
    private double _rulerDistanceCm = 15.55;
    private double _accumYawDeg;
    private long _rawSumX;
    private double _raylibSumX;
    private double _measuredDpiPreview;

    public float ActiveDistanceMeters => _distances[_distanceIndex];

    public TrainingArena(SessionConfig config, Win32RawInput rawInput, ValoLabDb db, MusicManager music)
    {
        _config = config;
        _rawInput = rawInput;
        _db = db;
        _music = music;
        _calibration = new CalibrationEngine(config, rec => _db.InsertCalibrationSession(rec));
        _readiness = new ReadinessEngine(config, db);
        _movement = new MovementTrainerEngine(config, db);
        _gamesense = new GamesenseScreen(db);
        _dashboard = new DashboardScreen(config, db, music);
        SpawnTarget(initial: true);
    }

    public void LockCursor()
    {
        IsPaused = false;
        ApplyCursorLock(true);
    }

    public void UnlockCursor()
    {
        IsPaused = true;
        ApplyCursorLock(false);
    }

    private void ApplyCursorLock(bool shouldLock)
    {
        if (shouldLock && !_cursorLocked)
        {
            _cursorLocked = true;
            _skipFirstDelta = true;
            _rawInput.ResetAccumulator();
            _rawInput.CaptureEnabled = true;
            Raylib.DisableCursor();
        }
        else if (!shouldLock && _cursorLocked)
        {
            _cursorLocked = false;
            _rawInput.CaptureEnabled = false;
            _rawInput.ResetAccumulator();
            Raylib.EnableCursor();
        }
    }

    private void SwitchMode(ArenaMode next)
    {
        _mode = next;
        IsPaused = false;
        switch (next)
        {
            case ArenaMode.Dashboard:
                ApplyCursorLock(false);
                _dashboard.RefreshData();
                break;
            case ArenaMode.AimDrill:
                ApplyCursorLock(true);
                ResetStats();
                break;
            case ArenaMode.RulerTest:
                ApplyCursorLock(true);
                ResetRulerTest();
                break;
            case ArenaMode.Calibration:
                _calibration.Enter();
                ApplyCursorLock(_calibration.NeedsCursorLock);
                break;
            case ArenaMode.Readiness:
                _readiness.Enter();
                ApplyCursorLock(_readiness.NeedsCursorLock);
                break;
            case ArenaMode.Movement:
                _movement.Enter();
                ApplyCursorLock(_movement.NeedsCursorLock);
                break;
            case ArenaMode.Gamesense:
                ApplyCursorLock(false);
                _gamesense.Enter(GamesenseTab.Quiz);
                break;
        }
    }

    public void ResetStats()
    {
        Hits = 0;
        Shots = 0;
        TotalOvershoots = 0;
        TotalTimeToHitMs = 0;
        LastTimeToHitMs = 0;
        LastTargetOvershoots = 0;
        YawDeg = 0;
        PitchDeg = 0;
        _aimEyeHeight = AimMath.EyeHeightMeters;
        _aimCrouching = false;
        SpawnTarget(initial: true);
    }

    public void ResetRulerTest()
    {
        YawDeg = 0;
        PitchDeg = 0;
        _accumYawDeg = 0;
        _rawSumX = 0;
        _raylibSumX = 0;
        _measuredDpiPreview = 0;
        _rawInput.ResetAccumulator();
        _skipFirstDelta = true;
    }

    public void UpdateAndRender(float dt)
    {
        _music.Update();

        if (_hitFlashTimer > 0f) _hitFlashTimer = MathF.Max(0f, _hitFlashTimer - dt);
        if (_hitPulseTimer > 0f) _hitPulseTimer = MathF.Max(0f, _hitPulseTimer - dt);
        if (_statusTimer > 0f) _statusTimer = MathF.Max(0f, _statusTimer - dt);

        if (!IsPaused && !Raylib.IsWindowFocused() && _cursorLocked)
            UnlockCursor();

        // Hotkey global aman di semua mode
        bool typingText = (_mode == ArenaMode.Dashboard && _dashboard.IsTypingText) ||
                          (_mode == ArenaMode.Gamesense && _gamesense.IsTypingText);
        if (!typingText && Raylib.IsKeyPressed(KeyboardKey.M) && _music.IsAudioReady)
        {
            _music.TogglePlay();
            string msg = _music.IsPlaying ? $"Musik ON: {_music.CurrentTrackName}" : "Musik Dijeda [M]";
            if (_mode == ArenaMode.Dashboard)
                _dashboard.ShowToast(msg, _music.IsPlaying ? UiTheme.Teal : UiTheme.Muted);
            else
                ShowStatus(msg);
        }

        if (Raylib.IsKeyPressed(KeyboardKey.F11))
        {
            ToggleFullscreen();
        }
        else if (Raylib.IsKeyPressed(KeyboardKey.F10))
        {
            ToggleFps();
        }
        else if (Raylib.IsKeyPressed(KeyboardKey.F1) && _mode != ArenaMode.Dashboard)
        {
            SwitchMode(ArenaMode.Dashboard);
            return;
        }

        if (_mode == ArenaMode.Dashboard)
        {
            UiKit.BeginUiFrame();
            Raylib.BeginDrawing();
            var act = _dashboard.UpdateAndRender(
                Raylib.GetScreenWidth(),
                Raylib.GetScreenHeight(),
                Raylib.GetFPS(),
                _isFullscreen,
                _unlimitedFps,
                _config.UseWin32RawInput,
                _rawInput.IsAttached
            );
            Raylib.EndDrawing();
            UiKit.ApplyUiCursor();
            HandleDashboardAction(act);
            return;
        }

        if (_mode == ArenaMode.Gamesense)
        {
            UiKit.BeginUiFrame();
            Raylib.BeginDrawing();
            _gamesense.UpdateAndRender(dt, Raylib.GetScreenWidth(), Raylib.GetScreenHeight());
            Raylib.EndDrawing();
            UiKit.ApplyUiCursor();
            if (_gamesense.RequestExitToDashboard)
            {
                _gamesense.RequestExitToDashboard = false;
                SwitchMode(ArenaMode.Dashboard);
            }
            return;
        }

        UiKit.BeginUiFrame();
        UpdateNonDashboard(dt);
        RenderNonDashboard();
        if (!_cursorLocked)
            UiKit.ApplyUiCursor();
    }

    private void HandleDashboardAction(DashboardAction act)
    {
        switch (act)
        {
            case DashboardAction.OpenReadiness: SwitchMode(ArenaMode.Readiness); break;
            case DashboardAction.OpenCalibration: SwitchMode(ArenaMode.Calibration); break;
            case DashboardAction.OpenAimDrill: SwitchMode(ArenaMode.AimDrill); break;
            case DashboardAction.OpenRulerTest: SwitchMode(ArenaMode.RulerTest); break;
            case DashboardAction.ToggleFullscreen: ToggleFullscreen(); break;
            case DashboardAction.ToggleFps: ToggleFps(); break;
            case DashboardAction.ToggleInput: ToggleInputSource(); break;
            case DashboardAction.OpenMovement: SwitchMode(ArenaMode.Movement); break;
            case DashboardAction.OpenGamesense: SwitchMode(ArenaMode.Gamesense); break;
        }
    }

    private void ToggleFullscreen()
    {
        Raylib.ToggleBorderlessWindowed();
        _isFullscreen = !_isFullscreen;
        _skipFirstDelta = true;
        _rawInput.ResetAccumulator();
        ShowStatus(_isFullscreen ? "Mode: Borderless Fullscreen" : "Mode: Windowed");
    }

    private void ToggleFps()
    {
        _unlimitedFps = !_unlimitedFps;
        Raylib.SetTargetFPS(_unlimitedFps ? 0 : 300);
        ShowStatus(_unlimitedFps ? "FPS Limit: Unlimited" : "FPS Limit: 300");
    }

    private void ToggleInputSource()
    {
        if (_rawInput.IsAttached)
        {
            _config.UseWin32RawInput = !_config.UseWin32RawInput;
            _config.Save();
            _skipFirstDelta = true;
            _rawInput.ResetAccumulator();
            ShowStatus(_config.UseWin32RawInput ? "Input: Win32 WM_INPUT" : "Input: Raylib Delta");
        }
        else
        {
            ShowStatus("WM_INPUT tidak aktif; memakai Raylib Delta");
        }
    }

    private void UpdateNonDashboard(float dt)
    {
        if (Raylib.IsKeyPressed(KeyboardKey.C) && (_mode == ArenaMode.AimDrill || _mode == ArenaMode.RulerTest || _calibration.NeedsCursorLock || _readiness.NeedsCursorLock || (_mode == ArenaMode.Movement && _movement.NeedsCursorLock)))
        {
            ArenaVisuals.CycleCrosshairPreset();
            ShowStatus($"Crosshair: {ArenaVisuals.ActiveCrosshairName}");
        }

        if (_mode == ArenaMode.AimDrill || _mode == ArenaMode.RulerTest)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.F4))
            {
                SwitchMode(ArenaMode.Movement);
                return;
            }
            if (Raylib.IsKeyPressed(KeyboardKey.I)) ToggleInputSource();
            if (Raylib.IsKeyPressed(KeyboardKey.F2))
            {
                SwitchMode(_mode == ArenaMode.RulerTest ? ArenaMode.AimDrill : ArenaMode.RulerTest);
                return;
            }
            if (Raylib.IsKeyPressed(KeyboardKey.F3))
            {
                SwitchMode(ArenaMode.Calibration);
                return;
            }
        }

        bool canPause = _mode switch
        {
            ArenaMode.Movement => _movement.NeedsCursorLock,
            ArenaMode.Calibration => _calibration.NeedsCursorLock,
            ArenaMode.Readiness => _readiness.NeedsCursorLock,
            _ => true
        };

        if (canPause && Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            if (IsPaused) LockCursor();
            else UnlockCursor();
            return;
        }

        if (_mode == ArenaMode.Calibration)
        {
            UpdateCalibrationMode(dt);
            return;
        }

        if (_mode == ArenaMode.Readiness)
        {
            UpdateReadinessMode(dt);
            return;
        }

        if (_mode == ArenaMode.Movement)
        {
            UpdateMovementMode(dt);
            return;
        }

        if (_mode == ArenaMode.AimDrill)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.R)) { ResetStats(); return; }
            if (Raylib.IsKeyPressed(KeyboardKey.Tab))
            {
                _distanceIndex = (_distanceIndex + 1) % _distances.Length;
                SpawnTarget(initial: true);
                return;
            }
        }
        else
        {
            HandleRulerHotkeys();
        }

        if (IsPaused)
        {
            if (Raylib.IsMouseButtonPressed(MouseButton.Left)) LockCursor();
            return;
        }

        var (rawDx, rawDy) = _rawInput.ConsumeDelta();
        Vector2 raylibDelta = Raylib.GetMouseDelta();
        if (_skipFirstDelta)
        {
            _skipFirstDelta = false;
            rawDx = 0; rawDy = 0; raylibDelta = Vector2.Zero;
        }

        bool useRaw = _config.UseWin32RawInput && _rawInput.IsAttached;
        double dx = useRaw ? rawDx : raylibDelta.X;
        double dy = useRaw ? rawDy : raylibDelta.Y;

        double activeSens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
        var (dYaw, dPitch) = AimMath.MouseCountsToAngles(dx, dy, activeSens);
        YawDeg = NormalizeYaw(YawDeg + dYaw);
        PitchDeg = _mode == ArenaMode.RulerTest ? 0.0 : Math.Clamp(PitchDeg + dPitch, -89.0, 89.0);

        if (_mode == ArenaMode.RulerTest)
        {
            _accumYawDeg += dYaw;
            _rawSumX += rawDx;
            _raylibSumX += raylibDelta.X;
            double inches = _rulerDistanceCm / 2.54;
            long measured = _rawInput.IsAttached ? Math.Abs(_rawSumX) : (long)Math.Round(Math.Abs(_raylibSumX));
            _measuredDpiPreview = inches > 0 ? measured / inches : 0;
            return;
        }

        UpdateAimDrill(dt);
    }

    private void UpdateCalibrationMode(float dt)
    {
        if (IsPaused)
        {
            if (Raylib.IsMouseButtonPressed(MouseButton.Left)) LockCursor();
            return;
        }

        ApplyCursorLock(_calibration.NeedsCursorLock);
        var (rawDx, rawDy) = _rawInput.ConsumeDelta();
        Vector2 raylibDelta = Raylib.GetMouseDelta();
        if (_skipFirstDelta || !_cursorLocked)
        {
            _skipFirstDelta = false;
            rawDx = 0; rawDy = 0; raylibDelta = Vector2.Zero;
        }

        bool useRaw = _config.UseWin32RawInput && _rawInput.IsAttached;
        _calibration.Update(dt, useRaw ? rawDx : raylibDelta.X, useRaw ? rawDy : raylibDelta.Y, _isFullscreen);
        ApplyCursorLock(_calibration.NeedsCursorLock);

        if (_calibration.RequestExitToAimDrill)
        {
            _calibration.RequestExitToAimDrill = false;
            SwitchMode(ArenaMode.Dashboard);
            if (_config.AnchorValorantSens.HasValue)
                _dashboard.ShowToast($"Anchor Sens tersimpan: {_config.AnchorValorantSens.Value.ToString("0.000", CultureInfo.InvariantCulture)}", UiTheme.Green);
        }
    }

    private void UpdateReadinessMode(float dt)
    {
        if (IsPaused)
        {
            if (Raylib.IsMouseButtonPressed(MouseButton.Left)) LockCursor();
            return;
        }

        ApplyCursorLock(_readiness.NeedsCursorLock);
        var (rawDx, rawDy) = _rawInput.ConsumeDelta();
        Vector2 raylibDelta = Raylib.GetMouseDelta();
        if (_skipFirstDelta || !_cursorLocked)
        {
            _skipFirstDelta = false;
            rawDx = 0; rawDy = 0; raylibDelta = Vector2.Zero;
        }

        bool useRaw = _config.UseWin32RawInput && _rawInput.IsAttached;
        _readiness.Update(dt, useRaw ? rawDx : raylibDelta.X, useRaw ? rawDy : raylibDelta.Y);
        ApplyCursorLock(_readiness.NeedsCursorLock);

        if (_readiness.ExitTarget == ReadinessExitTarget.Dashboard)
        {
            _readiness.ExitTarget = ReadinessExitTarget.None;
            SwitchMode(ArenaMode.Dashboard);
        }
        else if (_readiness.ExitTarget == ReadinessExitTarget.AimDrill)
        {
            _readiness.ExitTarget = ReadinessExitTarget.None;
            SwitchMode(ArenaMode.AimDrill);
        }
    }

    private void UpdateMovementMode(float dt)
    {
        if (IsPaused)
        {
            if (Raylib.IsMouseButtonPressed(MouseButton.Left)) LockCursor();
            return;
        }

        ApplyCursorLock(_movement.NeedsCursorLock);
        var (rawDx, rawDy) = _rawInput.ConsumeDelta();
        Vector2 raylibDelta = Raylib.GetMouseDelta();
        if (_skipFirstDelta || !_cursorLocked)
        {
            _skipFirstDelta = false;
            rawDx = 0; rawDy = 0; raylibDelta = Vector2.Zero;
        }

        bool useRaw = _config.UseWin32RawInput && _rawInput.IsAttached;
        _movement.Update(dt, useRaw ? rawDx : raylibDelta.X, useRaw ? rawDy : raylibDelta.Y, useRaw, _isFullscreen);
        ApplyCursorLock(_movement.NeedsCursorLock);

        if (_movement.ExitTarget == MovementExitTarget.Dashboard)
        {
            _movement.ExitTarget = MovementExitTarget.None;
            SwitchMode(ArenaMode.Dashboard);
        }
        else if (_movement.ExitTarget == MovementExitTarget.AimDrill)
        {
            _movement.ExitTarget = MovementExitTarget.None;
            SwitchMode(ArenaMode.AimDrill);
        }
    }
    private void HandleRulerHotkeys()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.X) || Raylib.IsKeyPressed(KeyboardKey.R)) { ResetRulerTest(); return; }
        if (Raylib.IsKeyPressed(KeyboardKey.Up))
        {
            _rulerPresetIndex = (_rulerPresetIndex + 1) % _rulerPresetsCm.Length;
            _rulerDistanceCm = _rulerPresetsCm[_rulerPresetIndex];
        }
        else if (Raylib.IsKeyPressed(KeyboardKey.Down))
        {
            _rulerPresetIndex = (_rulerPresetIndex - 1 + _rulerPresetsCm.Length) % _rulerPresetsCm.Length;
            _rulerDistanceCm = _rulerPresetsCm[_rulerPresetIndex];
        }
        else if (Raylib.IsKeyPressed(KeyboardKey.Right))
            _rulerDistanceCm = Math.Min(60.0, Math.Round(_rulerDistanceCm + 0.5, 2));
        else if (Raylib.IsKeyPressed(KeyboardKey.Left))
            _rulerDistanceCm = Math.Max(2.0, Math.Round(_rulerDistanceCm - 0.5, 2));

        if (Raylib.IsKeyPressed(KeyboardKey.Enter) && _measuredDpiPreview >= 100 && _measuredDpiPreview <= 30000)
        {
            _config.EffectiveDpi = Math.Round(_measuredDpiPreview, 1);
            _config.Save();
            ShowStatus($"Effective DPI disimpan: {_config.EffectiveDpi:0.0} (config.json)");
        }
    }

    private void UpdateAimDrill(float dt)
    {
        _aimCrouching = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl);
        float targetEye = _aimCrouching ? AimMath.CrouchEyeHeightMeters : AimMath.EyeHeightMeters;
        float blend = 1f - MathF.Exp(-14f * Math.Clamp(dt, 0.0001f, 0.05f));
        _aimEyeHeight += (targetEye - _aimEyeHeight) * blend;
        if (MathF.Abs(targetEye - _aimEyeHeight) < 0.001f)
            _aimEyeHeight = targetEye;

        Vector3 forward = AimMath.AnglesToForward(YawDeg, PitchDeg);
        CurrentErrorDeg = AimMath.ComputeAngularErrorDeg(CameraPos, forward, _targetHeadPos);

        float signedErr = AimMath.ComputeSignedHorizontalErrorDeg(CameraPos, YawDeg, _targetHeadPos);
        if (_pendingCrossSign == 0 && MathF.Abs(signedErr) > 0.5f)
            _pendingCrossSign = MathF.Sign(signedErr);
        else if (_pendingCrossSign != 0 && MathF.Abs(signedErr) > 0.25f && MathF.Sign(signedErr) == -_pendingCrossSign)
        {
            _currentTargetOvershoots++;
            _pendingCrossSign = MathF.Sign(signedErr);
        }

        if (Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            Shots++;
            if (AimMath.RayHitsSphere(CameraPos, forward, _targetHeadPos, AimMath.HeadRadiusMeters))
            {
                long now = Stopwatch.GetTimestamp();
                LastTimeToHitMs = (now - _targetSpawnTimestamp) * 1000.0 / Stopwatch.Frequency;
                LastTargetOvershoots = _currentTargetOvershoots;
                Hits++;
                TotalTimeToHitMs += LastTimeToHitMs;
                TotalOvershoots += LastTargetOvershoots;
                _lastHitPos = _targetHeadPos;
                _hitFlashTimer = HitFlashDuration;
                _hitPulseTimer = HitPulseDuration;
                SpawnTarget(initial: false);
            }
        }
    }

    private void RenderNonDashboard()
    {
        int w = Raylib.GetScreenWidth();
        int h = Raylib.GetScreenHeight();
        float aspect = h > 0 ? (float)w / h : 16f / 9f;

        double rYaw = _mode switch
        {
            ArenaMode.Movement => _movement.YawDeg,
            ArenaMode.Calibration => _calibration.YawDeg,
            ArenaMode.Readiness => _readiness.YawDeg,
            _ => YawDeg
        };
        double rPitch = _mode switch
        {
            ArenaMode.Movement => _movement.PitchDeg,
            ArenaMode.Calibration => _calibration.PitchDeg,
            ArenaMode.Readiness => _readiness.PitchDeg,
            _ => PitchDeg
        };

        Vector3 forward = AimMath.AnglesToForward(rYaw, rPitch);
        Vector3 camPos = _mode == ArenaMode.Movement ? _movement.CameraPos : CameraPos;
        var camera = new Camera3D
        {
            Position = camPos,
            Target = camPos + forward,
            Up = Vector3.UnitY,
            FovY = AimMath.ComputeVerticalFovDeg(aspect),
            Projection = CameraProjection.Perspective
        };

        Raylib.BeginDrawing();
        Raylib.ClearBackground(ArenaVisuals.Bg);

        bool draw3d = _mode switch
        {
            ArenaMode.Movement => _movement.NeedsCursorLock,
            ArenaMode.Readiness => _readiness.NeedsCursorLock,
            _ => true
        };

        if (draw3d)
        {
            Raylib.BeginMode3D(camera);
            if (_mode == ArenaMode.Calibration) _calibration.RenderWorld();
            else if (_mode == ArenaMode.Readiness) _readiness.RenderWorld();
            else if (_mode == ArenaMode.Movement) _movement.RenderWorld();
            else
            {
                ArenaVisuals.DrawFloorGrid();
                if (_mode == ArenaMode.AimDrill)
                {
                    ArenaVisuals.DrawRangeWalls();
                    ArenaVisuals.DrawTargetBot(_targetHeadPos, AimMath.HeadRadiusMeters, ArenaVisuals.TargetHead);
                    if (_hitPulseTimer > 0f)
                        ArenaVisuals.DrawHitPulse(_lastHitPos, 1f - (_hitPulseTimer / HitPulseDuration));
                }
                else
                {
                    RenderRulerMarkers3D();
                }
            }
            Raylib.EndMode3D();
        }

        if (_mode == ArenaMode.RulerTest) DrawRulerLabels(camera, forward);

        if (_mode == ArenaMode.Calibration) _calibration.RenderHud(w, h, Raylib.GetFPS());
        else if (_mode == ArenaMode.Readiness) _readiness.RenderHud(w, h, Raylib.GetFPS());
        else if (_mode == ArenaMode.Movement) _movement.RenderHud(w, h, Raylib.GetFPS());
        else
        {
            DrawCrosshair(w, h);
            if (_mode == ArenaMode.AimDrill) DrawAimHud(w, h);
            else DrawRulerHud(w, h);
        }

        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
            UiKit.DrawToast(w * 0.5f, 58f, _statusMessage, UiTheme.Teal);

        if (IsPaused)
        {
            Raylib.DrawRectangle(0, 0, w, h, UiTheme.Backdrop);
            var pr = new Rectangle((w - 430f) * 0.5f, (h - 168f) * 0.5f, 430f, 168f);
            UiKit.DrawCardElevated(pr, UiTheme.Card, UiTheme.Teal, 14f);
            UiKit.DrawAccentStripTop(pr, UiTheme.Teal, 3f, 24f);
            UiKit.DrawTextCentered("PAUSED", new Rectangle(pr.X, pr.Y + 22f, pr.Width, 32f), 22f, UiTheme.Teal, FontWeight.Bold, 1.0f);
            UiKit.DrawTextCentered("Klik layar atau tekan ESC untuk lanjut", new Rectangle(pr.X, pr.Y + 62f, pr.Width, 24f), 14f, UiTheme.Text, FontWeight.Regular);
            UiKit.DrawDividerH(pr.X + 26f, pr.Y + 106f, pr.Width - 52f);
            UiKit.DrawKeyHintBar(pr.X + 68f, pr.Y + 124f, ("ESC", "Lanjut"), ("F1", "Dashboard"));
        }

        Raylib.EndDrawing();
    }

    private void RenderRulerMarkers3D()
    {
        float r = 15f;
        // Cincin lantai referensi putaran 360°
        const int segs = 72;
        for (int i = 0; i < segs; i++)
        {
            float a0 = i * (MathF.PI * 2f / segs);
            float a1 = (i + 1) * (MathF.PI * 2f / segs);
            Raylib.DrawLine3D(
                new Vector3(MathF.Sin(a0) * r, 0.015f, -MathF.Cos(a0) * r),
                new Vector3(MathF.Sin(a1) * r, 0.015f, -MathF.Cos(a1) * r),
                ArenaVisuals.GridMajor);
        }

        (float deg, Color col)[] markers = { (0f, UiTheme.Teal), (-90f, ColMarker), (90f, ColMarker), (180f, ColWarn) };
        foreach (var (deg, col) in markers)
        {
            Vector3 dir = AimMath.AnglesToForward(deg, 0);
            Vector3 pos = new(dir.X * r, 0f, dir.Z * r);
            Raylib.DrawCylinder(new Vector3(pos.X, 0.004f, pos.Z), 0.28f, 0.28f, 0.008f, 16, ArenaVisuals.BotShadow);
            Raylib.DrawCylinder(pos, 0.07f, 0.07f, 3.8f, 12, col);
            Raylib.DrawSphere(new Vector3(pos.X, AimMath.EyeHeightMeters, pos.Z), 0.16f, col);
        }
    }

    private void DrawRulerLabels(Camera3D camera, Vector3 forward)
    {
        float r = 15f;
        (float deg, string label, Color col)[] markers =
        {
            (0f, "0° START", UiTheme.Teal),
            (-90f, "+90° KANAN", ColMarker),
            (90f, "-90° KIRI", ColMarker),
            (180f, "180° BELAKANG", ColWarn)
        };
        foreach (var (deg, label, col) in markers)
        {
            Vector3 dir = AimMath.AnglesToForward(deg, 0);
            Vector3 worldPos = new(dir.X * r, 2.35f, dir.Z * r);
            if (Vector3.Dot(forward, worldPos - CameraPos) <= 0.1f) continue;
            Vector2 screen = Raylib.GetWorldToScreen(worldPos, camera);
            float bw = UiKit.MeasureBadgeWidth(label, 12f, FontWeight.SemiBold);
            UiKit.DrawBadge(screen.X - bw * 0.5f, screen.Y, label, col, UiTheme.HudBg, 12f, FontWeight.SemiBold, 24f);
        }
    }

    private void DrawAimHud(int w, int h)
    {
        string inputLabel = _config.UseWin32RawInput && _rawInput.IsAttached ? "WM_INPUT" : "Raylib";
        double activeSens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
        double cm360 = AimMath.ComputeCmPer360(_config.EffectiveDpi, activeSens);
        double edpi = AimMath.ComputeEdpi(_config.EffectiveDpi, activeSens);
        double acc = Shots > 0 ? Hits * 100.0 / Shots : 0.0;
        double avgTtk = Hits > 0 ? TotalTimeToHitMs / Hits : 0.0;
        double avgOv = Hits > 0 ? (double)TotalOvershoots / Hits : 0.0;
        string sensTxt = activeSens.ToString("0.000", CultureInfo.InvariantCulture);

        var card = new Rectangle(18f, 18f, 384f, 224f);
        UiKit.DrawCardElevated(card, UiTheme.HudBg, UiTheme.Border, 12f);
        UiKit.DrawAccentStripTop(card, UiTheme.Teal, 2.5f, 16f);

        UiKit.DrawText("AIM DRILL 3D", card.X + 16f, card.Y + 14f, 11f, UiTheme.Teal, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextRight($"{inputLabel} · {(_isFullscreen ? "Fullscreen" : "Windowed")} · {(_unlimitedFps ? "Unlimited" : "300 cap")}", card.X + card.Width - 16f, card.Y + 14f, 11f, UiTheme.Green, FontWeight.Mono);

        // Hero stats strip: Akurasi & Avg TTK
        float tileY = card.Y + 38f;
        float tileW = (card.Width - 44f) * 0.5f;
        var accBox = new Rectangle(card.X + 16f, tileY, tileW, 56f);
        var ttkBox = new Rectangle(card.X + 16f + tileW + 12f, tileY, tileW, 56f);
        UiKit.DrawCard(accBox, UiTheme.InputBg, UiTheme.Divider, 8f);
        UiKit.DrawCard(ttkBox, UiTheme.InputBg, UiTheme.Divider, 8f);

        UiKit.DrawText("AKURASI", accBox.X + 12f, accBox.Y + 8f, 10.5f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawText($"{acc:0.0}%", accBox.X + 12f, accBox.Y + 25f, 20f, UiTheme.Green, FontWeight.Mono);
        UiKit.DrawTextRight($"{Hits}/{Shots}", accBox.X + accBox.Width - 12f, accBox.Y + 30f, 11.5f, UiTheme.Muted, FontWeight.Mono);

        UiKit.DrawText("AVG TTK", ttkBox.X + 12f, ttkBox.Y + 8f, 10.5f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        UiKit.DrawText($"{avgTtk:0}", ttkBox.X + 12f, ttkBox.Y + 25f, 20f, UiTheme.Text, FontWeight.Mono);
        UiKit.DrawTextRight("ms", ttkBox.X + ttkBox.Width - 12f, ttkBox.Y + 30f, 11.5f, UiTheme.Muted, FontWeight.Mono);

        float ry = tileY + 68f;
        DrawHudRow(card, ref ry, "Sens / Eff DPI / eDPI", $"{sensTxt} · {_config.EffectiveDpi:0.0} · {edpi:0}", UiTheme.Text);
        DrawHudRow(card, ref ry, "cm/360 · Crosshair", $"{cm360:0.00} cm · {ArenaVisuals.ActiveCrosshairName}", ArenaVisuals.ActiveCrosshairColor);
        DrawHudRow(card, ref ry, "Overshoot · Last TTK · Err", $"{avgOv:0.00} · {LastTimeToHitMs:0} ms · {CurrentErrorDeg:0.00}°", UiTheme.Muted);

        // Distance selector chips (visual feedback untuk [TAB])
        float dy = card.Y + card.Height - 36f;
        UiKit.DrawText("JARAK", card.X + 16f, dy + 4f, 10.5f, UiTheme.Dim, FontWeight.SemiBold, 0.45f);
        float px = card.X + 68f;
        for (int i = 0; i < _distances.Length; i++)
        {
            bool active = i == _distanceIndex;
            string lbl = $"{_distances[i]:0}m";
            var pill = new Rectangle(px, dy, 46f, 22f);
            UiKit.DrawCard(pill, active ? UiTheme.TealSoft : UiTheme.InputBg, active ? UiTheme.Teal : UiTheme.Divider, 6f);
            UiKit.DrawTextCentered(lbl, pill, 11f, active ? UiTheme.Teal : UiTheme.Muted, FontWeight.Mono);
            px += 52f;
        }

        string fpsLbl = $"{Raylib.GetFPS()} FPS";
        float fpsW = UiKit.MeasureBadgeWidth(fpsLbl, 11.5f, FontWeight.Mono);
        UiKit.DrawBadge(w - fpsW - 18f, 18f, fpsLbl, UiTheme.Muted, UiTheme.HudBg, 11.5f, FontWeight.Mono, 24f);
        if (_aimCrouching)
        {
            float cW = UiKit.MeasureBadgeWidth("CROUCH", 10.5f, FontWeight.Bold);
            UiKit.DrawBadge(w - fpsW - cW - 26f, 18f, "CROUCH", UiTheme.Yellow, UiTheme.YellowSoft, 10.5f, FontWeight.Bold, 24f);
        }
        UiKit.DrawKeyHintBar(18f, h - 36f, ("F1", "Dashboard"), ("F2", "Ruler"), ("F4", "Move"), ("CTRL", "Crouch"), ("TAB", "Jarak"), ("C", "Crosshair"), ("R", "Reset"), ("ESC", "Pause"));
    }

    private void DrawRulerHud(int w, int h)
    {
        string inputLabel = _config.UseWin32RawInput && _rawInput.IsAttached ? "WM_INPUT" : "Raylib";
        double activeSens = _config.AnchorValorantSens ?? _config.CurrentValorantSens;
        double target180 = 180.0 / (activeSens * AimMath.ValorantYawPerCount);
        double ratio = _rawSumX != 0 ? _raylibSumX / _rawSumX : 0.0;
        Color ratioCol = _rawSumX == 0 ? UiTheme.Muted : (Math.Abs(ratio - 1.0) <= 0.02 ? UiTheme.Green : UiTheme.Red);

        var card = new Rectangle(18f, 18f, 446f, 266f);
        UiKit.DrawCardElevated(card, UiTheme.HudBg, UiKit.WithAlpha(UiTheme.Yellow, 180), 12f);
        UiKit.DrawAccentStripTop(card, UiTheme.Yellow, 2.5f, 16f);

        UiKit.DrawText("RULER TEST & PARITY CHECK", card.X + 16f, card.Y + 14f, 11f, UiTheme.Yellow, FontWeight.SemiBold, 0.5f);
        UiKit.DrawTextRight($"{inputLabel} · Raw {(_rawInput.IsAttached ? "ON" : "OFF")}", card.X + card.Width - 16f, card.Y + 14f, 11f, _rawInput.IsAttached ? UiTheme.Green : UiTheme.Muted, FontWeight.Mono);

        UiKit.DrawDividerH(card.X + 16f, card.Y + 36f, card.Width - 32f);

        // Progress bar putaran menuju 180°
        float absDeg = (float)Math.Abs(_accumYawDeg);
        float turnRatio = Math.Clamp(absDeg / 180f, 0f, 1f);
        UiKit.DrawText($"Putaran: {_accumYawDeg:0.00}° / 180°", card.X + 16f, card.Y + 46f, 12.5f, UiTheme.Teal, FontWeight.Mono);
        UiKit.DrawTextRight($"{Math.Min(100f, turnRatio * 100f):0}%", card.X + card.Width - 16f, card.Y + 46f, 12f, UiTheme.Muted, FontWeight.Mono);
        UiKit.DrawProgressBar(new Rectangle(card.X + 16f, card.Y + 67f, card.Width - 32f, 7f), turnRatio, absDeg >= 178f && absDeg <= 182f ? UiTheme.Green : UiTheme.Teal, UiTheme.InputBg);

        float ry = card.Y + 86f;
        DrawHudRow(card, ref ry, $"Target 180° (Sens {activeSens.ToString("0.000", CultureInfo.InvariantCulture)})", $"{target180:0} cnt", UiTheme.Muted);
        DrawHudRow(card, ref ry, "Raw WM_INPUT Sum X", $"{_rawSumX}", UiTheme.Text);
        DrawHudRow(card, ref ry, "Raylib Delta Sum X", $"{_raylibSumX:0.0}", UiTheme.Text);
        DrawHudRow(card, ref ry, "Rasio Raylib / Raw", _rawSumX == 0 ? "—" : ratio.ToString("0.000", CultureInfo.InvariantCulture), ratioCol);
        DrawHudRow(card, ref ry, "Jarak Penggaris (↑/↓/←/→)", $"{_rulerDistanceCm:0.00} cm", UiTheme.Text);
        DrawHudRow(card, ref ry, $"Est. Eff DPI (Nom {_config.NominalDpi:0})", $"{_measuredDpiPreview:0.0} DPI", UiTheme.Green);

        UiKit.DrawText("Tekan [ENTER] untuk simpan Effective DPI ke config.json", card.X + 16f, card.Y + card.Height - 28f, 11.5f, UiTheme.Dim);

        string fpsLbl = $"{Raylib.GetFPS()} FPS";
        UiKit.DrawBadge(w - UiKit.MeasureBadgeWidth(fpsLbl, 11.5f, FontWeight.Mono) - 18f, 18f, fpsLbl, UiTheme.Muted, UiTheme.HudBg, 11.5f, FontWeight.Mono, 24f);
        UiKit.DrawKeyHintBar(18f, h - 36f, ("F1", "Dashboard"), ("F2", "AimDrill"), ("C", "Crosshair"), ("X", "Reset"), ("ENTER", "Simpan DPI"), ("F11", "Fullscreen"), ("ESC", "Pause"));
    }

    private static void DrawHudRow(Rectangle card, ref float y, string label, string value, Color valCol)
    {
        UiKit.DrawText(label, card.X + 16f, y, 12.5f, UiTheme.Muted);
        UiKit.DrawTextRight(value, card.X + card.Width - 16f, y, 12.5f, valCol, FontWeight.Mono);
        y += 24f;
    }

    private void DrawCrosshair(int w, int h)
    {
        float hm = _hitFlashTimer > 0f ? _hitFlashTimer / HitFlashDuration : 0f;
        ArenaVisuals.DrawCrosshair(w, h, ArenaVisuals.ActiveCrosshairColor, hm);
    }

    private void SpawnTarget(bool initial)
    {
        float dist = ActiveDistanceMeters;
        float angleDeg;
        if (initial) angleDeg = 0f;
        else
        {
            do
            {
                angleDeg = (float)(_rng.NextDouble() * 36.0 - 18.0);
            } while (MathF.Abs(angleDeg - _lastTargetAngleDeg) < 5.0f);
        }
        _lastTargetAngleDeg = angleDeg;
        float rad = angleDeg * (MathF.PI / 180f);
        _targetHeadPos = new Vector3(MathF.Sin(rad) * dist, AimMath.EyeHeightMeters, -MathF.Cos(rad) * dist);
        _targetSpawnTimestamp = Stopwatch.GetTimestamp();
        _currentTargetOvershoots = 0;
        float startSignedErr = AimMath.ComputeSignedHorizontalErrorDeg(CameraPos, YawDeg, _targetHeadPos);
        _pendingCrossSign = MathF.Abs(startSignedErr) > 0.5f ? MathF.Sign(startSignedErr) : 0;
    }

    private void ShowStatus(string message)
    {
        _statusMessage = message;
        _statusTimer = 2.6f;
    }

    private static double NormalizeYaw(double yawDeg)
    {
        while (yawDeg > 180.0) yawDeg -= 360.0;
        while (yawDeg < -180.0) yawDeg += 360.0;
        return yawDeg;
    }
}