using System;
using System.Numerics;

namespace ValoLab.Core;

public static class AimMath
{
    // Konstanta resmi Valorant: 0.07 derajat per raw count pada sens 1.0
    public const double ValorantYawPerCount = 0.07;

    // Horizontal FOV Valorant terkunci di 103 derajat (16:9)
    public const double ValorantHorizontalFovDeg = 103.0;

    // Referensi ukuran kepala Valorant (~26 cm), tinggi mata berdiri (1.60 m), & jongkok (~1.05 m)
    public const float HeadDiameterMeters = 0.26f;
    public const float HeadRadiusMeters = HeadDiameterMeters * 0.5f;
    public const float EyeHeightMeters = 1.60f;
    public const float CrouchEyeHeightMeters = 1.05f;

    /// <summary>
    /// Konversi Horizontal FOV Valorant ke Vertical FOV untuk kamera Raylib.
    /// Pada rasio 16:9 menghasilkan ~70.53 derajat.
    /// </summary>
    public static float ComputeVerticalFovDeg(float aspectRatio = 16f / 9f)
    {
        if (aspectRatio <= 0.1f) aspectRatio = 16f / 9f;
        double hFovRad = ValorantHorizontalFovDeg * (Math.PI / 180.0);
        double vFovRad = 2.0 * Math.Atan(Math.Tan(hFovRad * 0.5) / aspectRatio);
        return (float)(vFovRad * (180.0 / Math.PI));
    }

    public static double ComputeEdpi(double effectiveDpi, double sensitivity)
        => effectiveDpi * sensitivity;

    public static double ComputeCmPer360(double effectiveDpi, double sensitivity)
    {
        double edpi = ComputeEdpi(effectiveDpi, sensitivity);
        if (edpi <= 0) return 0;
        return (360.0 * 2.54) / (edpi * ValorantYawPerCount);
    }

    public static double ComputeCmPer180(double effectiveDpi, double sensitivity)
        => ComputeCmPer360(effectiveDpi, sensitivity) * 0.5;

    /// <summary>
    /// Konversi delta mouse ke perubahan yaw/pitch (sistem right-handed, +Y atas, -Z depan).
    /// </summary>
    public static (double dYawDeg, double dPitchDeg) MouseCountsToAngles(
        double deltaX, double deltaY, double sensitivity)
    {
        double dYaw = -deltaX * sensitivity * ValorantYawPerCount;
        double dPitch = -deltaY * sensitivity * ValorantYawPerCount;
        return (dYaw, dPitch);
    }

    public static Vector3 AnglesToForward(double yawDeg, double pitchDeg)
    {
        double yawRad = yawDeg * (Math.PI / 180.0);
        double pitchRad = pitchDeg * (Math.PI / 180.0);

        float cosPitch = (float)Math.Cos(pitchRad);
        float x = (float)(-Math.Sin(yawRad) * cosPitch);
        float y = (float)Math.Sin(pitchRad);
        float z = (float)(-Math.Cos(yawRad) * cosPitch);

        return Vector3.Normalize(new Vector3(x, y, z));
    }

    public static float ComputeAngularErrorDeg(Vector3 cameraPos, Vector3 forward, Vector3 targetCenter)
    {
        Vector3 toTarget = Vector3.Normalize(targetCenter - cameraPos);
        float dot = Math.Clamp(Vector3.Dot(Vector3.Normalize(forward), toTarget), -1f, 1f);
        return (float)(Math.Acos(dot) * (180.0 / Math.PI));
    }

    /// <summary>
    /// Error horizontal bertanda (derajat). Perubahan tanda saat melewati 0° = overshoot.
    /// </summary>
    public static float ComputeSignedHorizontalErrorDeg(Vector3 cameraPos, double yawDeg, Vector3 targetCenter)
    {
        Vector3 toTarget = targetCenter - cameraPos;
        double targetYawDeg = Math.Atan2(-toTarget.X, -toTarget.Z) * (180.0 / Math.PI);
        double diff = targetYawDeg - yawDeg;
        while (diff > 180.0) diff -= 360.0;
        while (diff < -180.0) diff += 360.0;
        return (float)diff;
    }

    public static bool RayHitsSphere(Vector3 rayOrigin, Vector3 rayDirUnit, Vector3 sphereCenter, float radius)
    {
        Vector3 oc = rayOrigin - sphereCenter;
        float b = Vector3.Dot(oc, rayDirUnit);
        float c = Vector3.Dot(oc, oc) - radius * radius;
        float discriminant = b * b - c;
        if (discriminant < 0f) return false;

        float sqrtD = MathF.Sqrt(discriminant);
        float t1 = -b - sqrtD;
        float t2 = -b + sqrtD;
        return t1 >= 0f || t2 >= 0f;
    }
}