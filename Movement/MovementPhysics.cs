using System;
using System.Numerics;
using ValoLab.Core;

namespace ValoLab.Movement;

public enum MovementStance
{
    Stand,
    Walk,
    Crouch
}

public enum ShotTimingClassification
{
    DeadzoneClean,
    EarlyMoving,
    LateStationary,
    OverBurst
}

public sealed class MovementTuning
{
    // Pendekatan awal rasa movement rifle Valorant (dapat disetel ulang terhadap The Range)
    public float MaxRunSpeedMps { get; set; } = 5.4f;
    public float WalkSpeedRatio { get; set; } = 0.55f;   // Shift-walk Valorant (~2.97 m/s, senyap)
    public float CrouchSpeedRatio { get; set; } = 0.45f; // Crouch-walk Valorant (~2.43 m/s)
    public float CrouchTransitionSpeed { get; set; } = 14.0f;
    public float AccelerationMps2 { get; set; } = 34.0f;
    public float GroundFrictionDecelMps2 { get; set; } = 42.0f;

    // Bonus pengereman tipis saat counter-strafe (di Valorant, lepas A/D sudah hampir seinstan tekan lawan)
    public float CounterStrafeBrakeBonusMps2 { get; set; } = 10.0f;

    // Ambang kecepatan di mana tembakan pertama dianggap akurat (zona deadzone)
    public float DeadzoneSpeedRatio { get; set; } = 0.27f;

    // Parameter inaccuracy & burst reset
    public float MovingInaccuracyMaxDeg { get; set; } = 4.2f;
    public float WalkInaccuracyMultiplier { get; set; } = 0.65f;
    public float CrouchMoveInaccuracyMultiplier { get; set; } = 0.48f;
    public float CrouchOverBurstMultiplier { get; set; } = 0.78f;
    public int MaxBurstCleanShots { get; set; } = 2;
    public float BurstResetSec { get; set; } = 0.32f;
    public float OverBurstInaccuracyPerShotDeg { get; set; } = 0.9f;
    public float OverBurstInaccuracyMaxDeg { get; set; } = 4.5f;

    // Batas area gerak (meter)
    public float MinX { get; set; } = -6.0f;
    public float MaxX { get; set; } = 6.0f;
    public float MinZ { get; set; } = -2.0f;
    public float MaxZ { get; set; } = 2.0f;

    public float DeadzoneSpeedMps => MaxRunSpeedMps * DeadzoneSpeedRatio;
    public float MaxCleanStandSec { get; set; } = 0.38f;
}

public readonly record struct MovementTelemetrySnapshot(
    float PositionX,
    float PositionZ,
    float VelocityX,
    float VelocityZ,
    float HorizontalSpeedMps,
    float SignedStrafeSpeedMps,
    float SpeedRatio,
    bool IsInDeadzone,
    float StationaryDurationSec,
    float InaccuracyDeg,
    int BurstCount,
    double LastFlipToDeadzoneMs,
    MovementStance Stance,
    float EyeHeightMeters,
    float EffectiveMaxSpeedMps
);

public readonly record struct ShotEvaluation(
    ShotTimingClassification Timing,
    float SpeedAtShotMps,
    float InaccuracyDeg,
    float OffsetYawDeg,
    float OffsetPitchDeg,
    double StationaryBeforeShotMs,
    int BurstIndex,
    double TimeSinceFlipMs
);

public sealed class MovementSessionStats
{
    public int TotalShots { get; private set; }
    public int Hits { get; private set; }
    public int CleanDeadzoneShots { get; private set; }
    public int EarlyMovingShots { get; private set; }
    public int LateStationaryShots { get; private set; }
    public int OverBurstShots { get; private set; }
    public double SumSpeedAtShotMps { get; private set; }
    public double SumStationaryMs { get; private set; }

    public double AccuracyPct => TotalShots > 0 ? Hits * 100.0 / TotalShots : 0.0;
    public double CleanPct => TotalShots > 0 ? CleanDeadzoneShots * 100.0 / TotalShots : 0.0;
    public double EarlyPct => TotalShots > 0 ? EarlyMovingShots * 100.0 / TotalShots : 0.0;
    public double LatePct => TotalShots > 0 ? LateStationaryShots * 100.0 / TotalShots : 0.0;
    public double OverBurstPct => TotalShots > 0 ? OverBurstShots * 100.0 / TotalShots : 0.0;
    public double AvgShotSpeedMps => TotalShots > 0 ? SumSpeedAtShotMps / TotalShots : 0.0;
    public double AvgStationaryMs => TotalShots > 0 ? SumStationaryMs / TotalShots : 0.0;

    // Skor gabungan untuk dashboard/SQLite (55% disiplin deadzone + 35% akurasi + 10% penalti over-burst)
    public double CompositeScore
    {
        get
        {
            if (TotalShots == 0) return 0.0;
            double cleanScore = CleanPct;
            double accScore = AccuracyPct;
            double burstDiscipline = Math.Clamp(100.0 - OverBurstPct * 1.5, 0.0, 100.0);
            return 0.55 * cleanScore + 0.35 * accScore + 0.10 * burstDiscipline;
        }
    }

    public void Record(ShotEvaluation shot, bool hit)
    {
        TotalShots++;
        if (hit) Hits++;
        SumSpeedAtShotMps += shot.SpeedAtShotMps;
        SumStationaryMs += shot.StationaryBeforeShotMs;

        switch (shot.Timing)
        {
            case ShotTimingClassification.DeadzoneClean: CleanDeadzoneShots++; break;
            case ShotTimingClassification.EarlyMoving: EarlyMovingShots++; break;
            case ShotTimingClassification.LateStationary: LateStationaryShots++; break;
            case ShotTimingClassification.OverBurst: OverBurstShots++; break;
        }
    }

    public void Reset()
    {
        TotalShots = 0;
        Hits = 0;
        CleanDeadzoneShots = 0;
        EarlyMovingShots = 0;
        LateStationaryShots = 0;
        OverBurstShots = 0;
        SumSpeedAtShotMps = 0;
        SumStationaryMs = 0;
    }
}

public sealed class MovementPhysics
{
    private readonly MovementTuning _tuning;

    private Vector2 _posXZ;
    private Vector2 _velXZ;
    private int _prevStrafeSign;
    private bool _hasMoved;
    private bool _flipPendingDeadzone;
    private double _sinceFlipSec;
    private double _lastFlipToDeadzoneMs;
    private float _stationarySec;
    private float _burstResetTimer;
    private int _burstCount;
    private float _lastSignedStrafeSpeed;
    private float _lastInaccuracyDeg;
    private MovementStance _currentStance = MovementStance.Stand;
    private float _currentEyeHeight = AimMath.EyeHeightMeters;

    public MovementTuning Tuning => _tuning;
    public Vector2 PositionXZ => _posXZ;
    public MovementStance CurrentStance => _currentStance;
    public float CurrentEyeHeight => _currentEyeHeight;

    public MovementPhysics(MovementTuning? tuning = null)
    {
        _tuning = tuning ?? new MovementTuning();
        Reset();
    }

    public void Reset(float startX = 0f, float startZ = 0f)
    {
        _posXZ = new Vector2(startX, startZ);
        _velXZ = Vector2.Zero;
        _prevStrafeSign = 0;
        _hasMoved = false;
        _flipPendingDeadzone = false;
        _sinceFlipSec = 0;
        _lastFlipToDeadzoneMs = 0;
        _stationarySec = 0;
        _burstResetTimer = 0;
        _burstCount = 0;
        _lastSignedStrafeSpeed = 0;
        _lastInaccuracyDeg = 0;
        _currentStance = MovementStance.Stand;
        _currentEyeHeight = AimMath.EyeHeightMeters;
    }

    public Vector3 GetEyePosition()
        => new(_posXZ.X, _currentEyeHeight, _posXZ.Y);

    public Vector3 GetEyePosition(float eyeHeightMeters)
        => new(_posXZ.X, eyeHeightMeters, _posXZ.Y);

    public MovementTelemetrySnapshot Step(
        bool moveLeft,
        bool moveRight,
        bool moveForward,
        bool moveBack,
        double yawDeg,
        float rawDt,
        bool isWalking = false,
        bool isCrouching = false)
    {
        float dt = Math.Clamp(rawDt, 0.0001f, 0.05f);

        // Prioritas stance seperti Valorant: Crouch > Walk > Stand
        _currentStance = isCrouching
            ? MovementStance.Crouch
            : (isWalking ? MovementStance.Walk : MovementStance.Stand);

        float targetEye = isCrouching ? AimMath.CrouchEyeHeightMeters : AimMath.EyeHeightMeters;
        float blend = 1f - MathF.Exp(-_tuning.CrouchTransitionSpeed * dt);
        _currentEyeHeight += (targetEye - _currentEyeHeight) * blend;
        if (MathF.Abs(targetEye - _currentEyeHeight) < 0.001f)
            _currentEyeHeight = targetEye;

        float effectiveMaxSpeed = _currentStance switch
        {
            MovementStance.Crouch => _tuning.MaxRunSpeedMps * _tuning.CrouchSpeedRatio,
            MovementStance.Walk => _tuning.MaxRunSpeedMps * _tuning.WalkSpeedRatio,
            _ => _tuning.MaxRunSpeedMps
        };

        // Basis right-handed sesuai AimMath: yaw=0 menghadap -Z, kanan = +X
        double yawRad = yawDeg * (Math.PI / 180.0);
        Vector2 forward = new((float)(-Math.Sin(yawRad)), (float)(-Math.Cos(yawRad)));
        Vector2 right = new((float)Math.Cos(yawRad), (float)(-Math.Sin(yawRad)));

        int strafeSign = (moveRight ? 1 : 0) - (moveLeft ? 1 : 0);
        int fwdSign = (moveForward ? 1 : 0) - (moveBack ? 1 : 0);

        // Deteksi perpindahan arah A <-> D untuk mengukur jeda flip ke deadzone
        if (strafeSign != 0)
        {
            if (_prevStrafeSign != 0 && strafeSign == -_prevStrafeSign)
            {
                _sinceFlipSec = 0;
                _flipPendingDeadzone = true;
            }
            _prevStrafeSign = strafeSign;
        }
        _sinceFlipSec += dt;

        Vector2 wishDir = right * strafeSign + forward * fwdSign;
        if (wishDir.LengthSquared() > 1e-6f)
        {
            wishDir = Vector2.Normalize(wishDir);
            _hasMoved = true;
        }

        float speed = _velXZ.Length();
        if (wishDir.LengthSquared() < 1e-6f)
        {
            float nextSpeed = MathF.Max(0f, speed - _tuning.GroundFrictionDecelMps2 * dt);
            _velXZ = speed > 1e-6f ? _velXZ * (nextSpeed / speed) : Vector2.Zero;
        }
        else
        {
            float along = Vector2.Dot(_velXZ, wishDir);
            Vector2 velAlong = wishDir * along;
            Vector2 velPerp = _velXZ - velAlong;

            float perpSpeed = velPerp.Length();
            if (perpSpeed > 1e-6f)
            {
                float nextPerp = MathF.Max(0f, perpSpeed - _tuning.GroundFrictionDecelMps2 * dt);
                velPerp *= nextPerp / perpSpeed;
            }

            if (along < 0f)
            {
                float brakeDecel = _tuning.GroundFrictionDecelMps2 + _tuning.CounterStrafeBrakeBonusMps2;
                float brakeDrop = brakeDecel * dt;
                if (brakeDrop >= -along)
                {
                    float usedDt = (-along) / brakeDecel;
                    float remDt = MathF.Max(0f, dt - usedDt);
                    along = MathF.Min(effectiveMaxSpeed, _tuning.AccelerationMps2 * remDt);
                }
                else
                {
                    along += brakeDrop;
                }
            }
            else if (along > effectiveMaxSpeed)
            {
                // Saat transisi dari lari -> walk/crouch, rem halus memakai friksi tanah
                along = MathF.Max(effectiveMaxSpeed, along - _tuning.GroundFrictionDecelMps2 * dt);
            }
            else
            {
                along = MathF.Min(effectiveMaxSpeed, along + _tuning.AccelerationMps2 * dt);
            }

            _velXZ = velPerp + wishDir * along;
            float clampedSpeed = _velXZ.Length();
            if (clampedSpeed > effectiveMaxSpeed)
            {
                float reduced = MathF.Max(effectiveMaxSpeed, clampedSpeed - _tuning.GroundFrictionDecelMps2 * dt);
                _velXZ *= reduced / clampedSpeed;
            }
        }

        // Update posisi dan clamp ke batas arena
        _posXZ += _velXZ * dt;
        if (_posXZ.X < _tuning.MinX) { _posXZ.X = _tuning.MinX; if (_velXZ.X < 0f) _velXZ.X = 0f; }
        if (_posXZ.X > _tuning.MaxX) { _posXZ.X = _tuning.MaxX; if (_velXZ.X > 0f) _velXZ.X = 0f; }
        if (_posXZ.Y < _tuning.MinZ) { _posXZ.Y = _tuning.MinZ; if (_velXZ.Y < 0f) _velXZ.Y = 0f; }
        if (_posXZ.Y > _tuning.MaxZ) { _posXZ.Y = _tuning.MaxZ; if (_velXZ.Y > 0f) _velXZ.Y = 0f; }

        // Telemetri deadzone & burst reset
        float horizSpeed = _velXZ.Length();
        bool inDeadzone = horizSpeed <= _tuning.DeadzoneSpeedMps;
        if (inDeadzone)
        {
            if (_flipPendingDeadzone)
            {
                _lastFlipToDeadzoneMs = _sinceFlipSec * 1000.0;
                _flipPendingDeadzone = false;
            }
            if (_hasMoved) _stationarySec += dt;
        }
        else
        {
            _stationarySec = 0f;
        }

        if (_burstResetTimer > 0f)
        {
            _burstResetTimer -= dt;
            if (_burstResetTimer <= 0f)
            {
                _burstResetTimer = 0f;
                _burstCount = 0;
            }
        }

        _lastSignedStrafeSpeed = Vector2.Dot(_velXZ, right);
        _lastInaccuracyDeg = ComputeCurrentInaccuracyDeg(horizSpeed, _burstCount, _currentStance);

        return new MovementTelemetrySnapshot(
            PositionX: _posXZ.X,
            PositionZ: _posXZ.Y,
            VelocityX: _velXZ.X,
            VelocityZ: _velXZ.Y,
            HorizontalSpeedMps: horizSpeed,
            SignedStrafeSpeedMps: _lastSignedStrafeSpeed,
            SpeedRatio: _tuning.MaxRunSpeedMps > 0f ? horizSpeed / _tuning.MaxRunSpeedMps : 0f,
            IsInDeadzone: inDeadzone,
            StationaryDurationSec: _stationarySec,
            InaccuracyDeg: _lastInaccuracyDeg,
            BurstCount: _burstCount,
            LastFlipToDeadzoneMs: _lastFlipToDeadzoneMs,
            Stance: _currentStance,
            EyeHeightMeters: _currentEyeHeight,
            EffectiveMaxSpeedMps: effectiveMaxSpeed
        );
    }

    public ShotEvaluation EvaluateShot(Random rng)
    {
        float horizSpeed = _velXZ.Length();
        _burstCount++;
        _burstResetTimer = _tuning.BurstResetSec;

        float inaccDeg = ComputeCurrentInaccuracyDeg(horizSpeed, _burstCount, _currentStance);
        _lastInaccuracyDeg = inaccDeg;

        ShotTimingClassification timing;
        if (horizSpeed > _tuning.DeadzoneSpeedMps)
            timing = ShotTimingClassification.EarlyMoving;
        else if (_burstCount > _tuning.MaxBurstCleanShots)
            timing = ShotTimingClassification.OverBurst;
        else if (_hasMoved && _stationarySec > _tuning.MaxCleanStandSec)
            timing = ShotTimingClassification.LateStationary;
        else
            timing = ShotTimingClassification.DeadzoneClean;

        float offsetYaw = 0f;
        float offsetPitch = 0f;
        if (inaccDeg > 0.001f)
        {
            // Distribusi sebaran acak dalam kerucut radius inaccDeg
            float radius = MathF.Sqrt((float)rng.NextDouble()) * inaccDeg;
            float theta = (float)(rng.NextDouble() * Math.PI * 2.0);
            offsetYaw = MathF.Cos(theta) * radius;
            offsetPitch = MathF.Sin(theta) * radius;
        }

        return new ShotEvaluation(
            Timing: timing,
            SpeedAtShotMps: horizSpeed,
            InaccuracyDeg: inaccDeg,
            OffsetYawDeg: offsetYaw,
            OffsetPitchDeg: offsetPitch,
            StationaryBeforeShotMs: _stationarySec * 1000.0,
            BurstIndex: _burstCount,
            TimeSinceFlipMs: _sinceFlipSec * 1000.0
        );
    }

    private float ComputeCurrentInaccuracyDeg(float horizSpeed, int burstCount, MovementStance stance)
    {
        float moveInacc = 0f;
        float dz = _tuning.DeadzoneSpeedMps;
        if (horizSpeed > dz)
        {
            float t = Math.Clamp((horizSpeed - dz) / MathF.Max(0.01f, _tuning.MaxRunSpeedMps - dz), 0f, 1f);
            float stanceMult = stance switch
            {
                MovementStance.Crouch => _tuning.CrouchMoveInaccuracyMultiplier,
                MovementStance.Walk => _tuning.WalkInaccuracyMultiplier,
                _ => 1.0f
            };
            moveInacc = MathF.Pow(t, 1.35f) * _tuning.MovingInaccuracyMaxDeg * stanceMult;
        }

        float burstInacc = 0f;
        if (burstCount > _tuning.MaxBurstCleanShots)
        {
            int over = burstCount - _tuning.MaxBurstCleanShots;
            float crouchBonus = stance == MovementStance.Crouch ? _tuning.CrouchOverBurstMultiplier : 1.0f;
            burstInacc = MathF.Min(_tuning.OverBurstInaccuracyMaxDeg, over * _tuning.OverBurstInaccuracyPerShotDeg) * crouchBonus;
        }

        return moveInacc + burstInacc;
    }
}