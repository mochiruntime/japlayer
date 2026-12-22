#nullable enable
using System;
using System.Numerics;
using Japlayer.Data.Models;

namespace Japlayer.Helpers
{
    public readonly record struct VrCameraState(
        double YawDegrees,
        double PitchDegrees,
        double HorizontalFovDegrees)
    {
        public const double DefaultYawDegrees = 0.0;
        public const double DefaultPitchDegrees = 0.0;
        public const double DefaultHorizontalFovDegrees = 90.0;
        public const double MinHorizontalFovDegrees = 35.0;
        public const double MaxHorizontalFovDegrees = 120.0;
        public const double MinPitchDegrees = -89.0;
        public const double MaxPitchDegrees = 89.0;

        public static VrCameraState Default => new(
            DefaultYawDegrees,
            DefaultPitchDegrees,
            DefaultHorizontalFovDegrees);
    }

    public readonly record struct VrUvTransform(Vector2 Scale, Vector2 Offset);

    public readonly record struct VrSampleResult(bool IsInBounds, Vector2 TextureUv);

    public static class VrProjectionMath
    {
        public static double GetArcAngleDegrees(VrProjectionType projectionType) => projectionType switch
        {
            VrProjectionType.Degrees180 => 180.0,
            VrProjectionType.Degrees270 => 270.0,
            VrProjectionType.Degrees360 => 360.0,
            _ => 180.0
        };

        public static float GetArcAngleRadians(VrProjectionType projectionType) =>
            (float)(GetArcAngleDegrees(projectionType) * Math.PI / 180.0);

        public static VrUvTransform ComputeFlatFitTransform(
            double videoWidth,
            double videoHeight,
            double viewportWidth,
            double viewportHeight)
        {
            if (videoWidth <= 0 || videoHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
            {
                return new VrUvTransform(Vector2.One, Vector2.Zero);
            }

            var videoAspect = videoWidth / videoHeight;
            var viewportAspect = viewportWidth / viewportHeight;
            if (Math.Abs(videoAspect - viewportAspect) < 1e-4)
            {
                return new VrUvTransform(Vector2.One, Vector2.Zero);
            }

            if (videoAspect > viewportAspect)
            {
                // Video is wider than viewport: letterbox top and bottom.
                var scaleY = (float)(viewportAspect / videoAspect);
                return new VrUvTransform(
                    new Vector2(1.0f, scaleY),
                    new Vector2(0.0f, (1.0f - scaleY) * 0.5f));
            }

            // Video is taller than viewport: pillarbox left and right.
            var scaleX = (float)(videoAspect / viewportAspect);
            return new VrUvTransform(
                new Vector2(scaleX, 1.0f),
                new Vector2((1.0f - scaleX) * 0.5f, 0.0f));
        }

        public static VrUvTransform GetUvTransform(VrStereoLayout stereoLayout, VrEyeSelection eyeSelection)
        {
            return stereoLayout switch
            {
                VrStereoLayout.SideBySide => new VrUvTransform(
                    new Vector2(0.5f, 1.0f),
                    new Vector2(eyeSelection == VrEyeSelection.Right ? 0.5f : 0.0f, 0.0f)),
                VrStereoLayout.TopBottom => new VrUvTransform(
                    new Vector2(1.0f, 0.5f),
                    new Vector2(0.0f, eyeSelection == VrEyeSelection.Right ? 0.5f : 0.0f)),
                VrStereoLayout.Mono => new VrUvTransform(
                    Vector2.One,
                    Vector2.Zero),
                _ => new VrUvTransform(
                    new Vector2(0.5f, 1.0f),
                    Vector2.Zero)
            };
        }

        public static VrCameraState ClampCamera(VrCameraState camera, VrProjectionType projectionType)
        {
            var clampedPitch = Math.Clamp(
                camera.PitchDegrees,
                VrCameraState.MinPitchDegrees,
                VrCameraState.MaxPitchDegrees);

            var clampedFov = Math.Clamp(
                camera.HorizontalFovDegrees,
                VrCameraState.MinHorizontalFovDegrees,
                VrCameraState.MaxHorizontalFovDegrees);

            var yaw = camera.YawDegrees;
            if (projectionType == VrProjectionType.Degrees360)
            {
                yaw = WrapAngleDegrees(yaw);
            }
            else
            {
                var halfArc = GetArcAngleDegrees(projectionType) * 0.5;
                yaw = Math.Clamp(yaw, -halfArc, halfArc);
            }

            return new VrCameraState(yaw, clampedPitch, clampedFov);
        }

        public static double WrapAngleDegrees(double degrees)
        {
            var wrapped = (degrees + 180.0) % 360.0;
            if (wrapped < 0.0)
            {
                wrapped += 360.0;
            }
            return wrapped - 180.0;
        }

        public static Matrix4x4 CreateViewRotationMatrix(VrCameraState camera)
        {
            var yawRadians = (float)(camera.YawDegrees * Math.PI / 180.0);
            var pitchRadians = (float)(camera.PitchDegrees * Math.PI / 180.0);

            // Left-handed (+X right, +Y up, +Z forward):
            // Positive yaw looks right; positive pitch looks up.
            var rotationX = Matrix4x4.CreateRotationX(-pitchRadians);
            var rotationY = Matrix4x4.CreateRotationY(yawRadians);
            return rotationX * rotationY;
        }

        public static float ComputeVerticalFovRadians(double horizontalFovDegrees, double viewportAspectRatio)
        {
            var safeAspect = viewportAspectRatio > 0.01 ? viewportAspectRatio : 16.0 / 9.0;
            var halfHorizontalFovRadians = (horizontalFovDegrees * Math.PI / 180.0) * 0.5;
            var halfVerticalTan = Math.Tan(halfHorizontalFovRadians) / safeAspect;
            return (float)(2.0 * Math.Atan(halfVerticalTan));
        }

        public static VrSampleResult ProjectDirectionToTextureUv(
            Vector3 worldDirection,
            VrProjectionType projectionType,
            VrStereoLayout stereoLayout,
            VrEyeSelection eyeSelection)
        {
            var lengthSquared = worldDirection.LengthSquared();
            if (lengthSquared <= 1e-8f)
            {
                return new VrSampleResult(false, Vector2.Zero);
            }

            var direction = Vector3.Normalize(worldDirection);
            var longitude = MathF.Atan2(direction.X, direction.Z);
            var latitude = MathF.Asin(Math.Clamp(direction.Y, -1.0f, 1.0f));

            var arcRadians = GetArcAngleRadians(projectionType);
            var normalizedU = 0.5f + (longitude / arcRadians);
            var normalizedV = 0.5f - (latitude / MathF.PI);

            if (projectionType != VrProjectionType.Degrees360 &&
                (normalizedU < 0.0f || normalizedU > 1.0f || normalizedV < 0.0f || normalizedV > 1.0f))
            {
                return new VrSampleResult(false, Vector2.Zero);
            }

            normalizedU = Math.Clamp(normalizedU, 0.0f, 1.0f);
            normalizedV = Math.Clamp(normalizedV, 0.0f, 1.0f);

            var transform = GetUvTransform(stereoLayout, eyeSelection);
            var textureUv = new Vector2(
                transform.Offset.X + (normalizedU * transform.Scale.X),
                transform.Offset.Y + (normalizedV * transform.Scale.Y));

            return new VrSampleResult(true, textureUv);
        }
    }
}
