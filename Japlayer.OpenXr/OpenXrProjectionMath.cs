using System.Numerics;
using Japlayer.OpenXr.Models;

namespace Japlayer.OpenXr
{
    public static class OpenXrProjectionMath
    {
        /// <summary>
        /// Converts an OpenXR right-handed head orientation (+X right, +Y up, -Z forward)
        /// into a left-handed shader view rotation matrix (+X right, +Y up, +Z forward)
        /// suitable for row-major mul(float4(viewRay, 0), ViewRotation), preserving yaw, pitch, and roll.
        /// </summary>
        public static Matrix4x4 CreateShaderViewRotation(Quaternion openXrOrientation, float recenterYawRadians = 0.0f)
        {
            var normalized = Quaternion.Normalize(openXrOrientation);

            // Convert camera basis vectors from OpenXR RH to shader LH by flipping Z.
            var rightRh = Vector3.Transform(Vector3.UnitX, normalized);
            var upRh = Vector3.Transform(Vector3.UnitY, normalized);
            var forwardRh = Vector3.Transform(-Vector3.UnitZ, normalized);

            var rightLh = new Vector3(rightRh.X, rightRh.Y, -rightRh.Z);
            var upLh = new Vector3(upRh.X, upRh.Y, -upRh.Z);
            var forwardLh = new Vector3(forwardRh.X, forwardRh.Y, -forwardRh.Z);

            // Row-major basis matrix: row0=right, row1=up, row2=forward.
            var viewRotation = new Matrix4x4(
                rightLh.X, rightLh.Y, rightLh.Z, 0f,
                upLh.X, upLh.Y, upLh.Z, 0f,
                forwardLh.X, forwardLh.Y, forwardLh.Z, 0f,
                0f, 0f, 0f, 1f);

            if (MathF.Abs(recenterYawRadians) > 1e-6f)
            {
                viewRotation *= Matrix4x4.CreateRotationY(-recenterYawRadians);
            }

            return viewRotation;
        }

        /// <summary>
        /// Extracts the horizontal yaw angle (in radians) of an OpenXR head orientation
        /// projected into the shader's left-handed coordinate frame, suitable as a recenter offset.
        /// </summary>
        public static float ExtractHeadYawRadians(Quaternion openXrOrientation)
        {
            var normalized = Quaternion.Normalize(openXrOrientation);
            var forwardRh = Vector3.Transform(-Vector3.UnitZ, normalized);
            var forwardLh = new Vector3(forwardRh.X, forwardRh.Y, -forwardRh.Z);
            return MathF.Atan2(forwardLh.X, forwardLh.Z);
        }

        /// <summary>
        /// Converts asymmetric OpenXR per-eye FOV angles into shader TanFovBounds (x=tanLeft, y=tanRight, z=tanDown, w=tanUp).
        /// </summary>
        public static Vector4 ToTanFovBounds(OpenXrFovAngles fov) => new(
            MathF.Tan(fov.AngleLeftRadians),
            MathF.Tan(fov.AngleRightRadians),
            MathF.Tan(fov.AngleDownRadians),
            MathF.Tan(fov.AngleUpRadians));

        public struct ThumbstickSeekState
        {
            public bool IsHeld;
            public int LastPushDirection;
            public double LastPushTimeSeconds;
            public double LastEmitTimeSeconds;

            public static ThumbstickSeekState Initial => new()
            {
                IsHeld = false,
                LastPushDirection = 0,
                LastPushTimeSeconds = double.NegativeInfinity,
                LastEmitTimeSeconds = double.NegativeInfinity
            };
        }

        /// <summary>
        /// Evaluates a thumbstick X value into a seek delta in seconds.
        /// Single push emits ±normalSeekSeconds; double push in the same direction within doublePushWindowSeconds
        /// emits ±fastSeekSeconds; holding repeats ±normalSeekSeconds every repeatIntervalSeconds.
        /// </summary>
        public static double? EvaluateThumbstickSeek(
            float thumbstickX,
            double elapsedSeconds,
            ref ThumbstickSeekState state,
            float deadzone = 0.5f,
            double doublePushWindowSeconds = 0.45,
            double repeatIntervalSeconds = 0.45,
            double normalSeekSeconds = 10.0,
            double fastSeekSeconds = 60.0)
        {
            if (MathF.Abs(thumbstickX) < deadzone)
            {
                state.IsHeld = false;
                return null;
            }

            var direction = thumbstickX > 0 ? 1 : -1;

            if (!state.IsHeld)
            {
                state.IsHeld = true;
                var isDoublePush = direction == state.LastPushDirection &&
                                   (elapsedSeconds - state.LastPushTimeSeconds) <= doublePushWindowSeconds;

                state.LastPushDirection = isDoublePush ? 0 : direction;
                state.LastPushTimeSeconds = isDoublePush ? double.NegativeInfinity : elapsedSeconds;
                state.LastEmitTimeSeconds = elapsedSeconds;

                var magnitude = isDoublePush ? fastSeekSeconds : normalSeekSeconds;
                return direction * magnitude;
            }

            if (elapsedSeconds - state.LastEmitTimeSeconds < repeatIntervalSeconds)
            {
                return null;
            }

            state.LastEmitTimeSeconds = elapsedSeconds;
            return direction * normalSeekSeconds;
        }

        public const float DefaultZoomFactor = 1.0f;
        public const float MinZoomFactor = 0.65f;
        public const float MaxZoomFactor = 2.5f;

        public static float ClampZoomFactor(float zoomFactor) =>
            Math.Clamp(zoomFactor, MinZoomFactor, MaxZoomFactor);

        /// <summary>
        /// Evaluates a thumbstick Y value into a smooth per-frame zoom delta (up = zoom in, down = zoom out).
        /// </summary>
        public static float? EvaluateThumbstickZoom(
            float thumbstickY,
            double deltaSeconds,
            float deadzone = 0.4f,
            float zoomSpeedPerSecond = 0.9f)
        {
            if (MathF.Abs(thumbstickY) < deadzone || deltaSeconds <= 0.0)
            {
                return null;
            }

            var scaledInput = (MathF.Abs(thumbstickY) - deadzone) / (1.0f - deadzone);
            var signedInput = thumbstickY > 0 ? scaledInput : -scaledInput;
            return signedInput * zoomSpeedPerSecond * (float)deltaSeconds;
        }
    }
}
