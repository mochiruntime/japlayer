using System.Numerics;
using Japlayer.OpenXr;
using Japlayer.OpenXr.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Japlayer.UnitTests.Helpers
{
    [TestClass]
    public class OpenXrProjectionMathTests
    {
        [TestMethod]
        public void CreateShaderViewRotation_IdentityOrientation_MapsForwardToPlusZ()
        {
            var rotation = OpenXrProjectionMath.CreateShaderViewRotation(Quaternion.Identity);
            var worldForward = Vector3.TransformNormal(Vector3.UnitZ, rotation);

            Assert.AreEqual(0f, worldForward.X, 1e-4f);
            Assert.AreEqual(0f, worldForward.Y, 1e-4f);
            Assert.AreEqual(1f, worldForward.Z, 1e-4f);
        }

        [TestMethod]
        public void CreateShaderViewRotation_CombinedYawPitchRoll_PreservesAllAxesAndOrthonormality()
        {
            var yaw = 30f * MathF.PI / 180f;
            var pitch = 20f * MathF.PI / 180f;
            var roll = 15f * MathF.PI / 180f;
            var orientation = Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll);

            var rotation = OpenXrProjectionMath.CreateShaderViewRotation(orientation);
            var right = Vector3.TransformNormal(Vector3.UnitX, rotation);
            var up = Vector3.TransformNormal(Vector3.UnitY, rotation);
            var forward = Vector3.TransformNormal(Vector3.UnitZ, rotation);

            Assert.AreEqual(1f, right.Length(), 1e-4f);
            Assert.AreEqual(1f, up.Length(), 1e-4f);
            Assert.AreEqual(1f, forward.Length(), 1e-4f);
            Assert.AreEqual(0f, Vector3.Dot(right, up), 1e-4f);
            Assert.AreEqual(0f, Vector3.Dot(up, forward), 1e-4f);
            Assert.AreEqual(0f, Vector3.Dot(right, forward), 1e-4f);

            // Roll should tilt the right vector vertically away from the horizon.
            Assert.IsTrue(MathF.Abs(right.Y) > 0.1f, "Expected head roll to tilt right basis vector vertically.");
        }

        [TestMethod]
        public void CreateShaderViewRotation_WithRecenterYaw_AlignsHeadForwardToPlusZ()
        {
            var headTurnedRight = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 3f);
            var recenterYaw = OpenXrProjectionMath.ExtractHeadYawRadians(headTurnedRight);

            var centeredRotation = OpenXrProjectionMath.CreateShaderViewRotation(headTurnedRight, recenterYaw);
            var worldForward = Vector3.TransformNormal(Vector3.UnitZ, centeredRotation);

            Assert.AreEqual(0f, worldForward.X, 1e-4f);
            Assert.AreEqual(0f, worldForward.Y, 1e-4f);
            Assert.AreEqual(1f, worldForward.Z, 1e-4f);
        }

        [TestMethod]
        public void ToTanFovBounds_PreservesAsymmetricAngles()
        {
            var fov = new OpenXrFovAngles(
                AngleLeftRadians: -0.9f,
                AngleRightRadians: 0.7f,
                AngleUpRadians: 0.8f,
                AngleDownRadians: -0.85f);

            var bounds = OpenXrProjectionMath.ToTanFovBounds(fov);

            Assert.AreEqual(MathF.Tan(-0.9f), bounds.X, 1e-5f);
            Assert.AreEqual(MathF.Tan(0.7f), bounds.Y, 1e-5f);
            Assert.AreEqual(MathF.Tan(-0.85f), bounds.Z, 1e-5f);
            Assert.AreEqual(MathF.Tan(0.8f), bounds.W, 1e-5f);
        }

        [TestMethod]
        public void EvaluateThumbstickSeek_SinglePushFastDoublePushAndHoldRepeat()
        {
            var state = OpenXrProjectionMath.ThumbstickSeekState.Initial;

            // Inside deadzone -> null
            Assert.IsNull(OpenXrProjectionMath.EvaluateThumbstickSeek(0.2f, 1.0, ref state));

            // First push right -> +10s
            Assert.AreEqual(10.0, OpenXrProjectionMath.EvaluateThumbstickSeek(0.9f, 1.0, ref state));

            // Held too briefly -> no repeat yet
            Assert.IsNull(OpenXrProjectionMath.EvaluateThumbstickSeek(0.9f, 1.1, ref state));

            // Release stick and quickly push right again (within 0.45s) -> fast seek +60s
            Assert.IsNull(OpenXrProjectionMath.EvaluateThumbstickSeek(0.0f, 1.15, ref state));
            Assert.AreEqual(60.0, OpenXrProjectionMath.EvaluateThumbstickSeek(0.9f, 1.25, ref state));

            // Holding after double-push repeats normal +10s (not +60s)
            Assert.AreEqual(10.0, OpenXrProjectionMath.EvaluateThumbstickSeek(0.9f, 1.75, ref state));

            // Opposite direction starts fresh at -10s, then quick double push left -> -60s
            Assert.IsNull(OpenXrProjectionMath.EvaluateThumbstickSeek(0.0f, 1.80, ref state));
            Assert.AreEqual(-10.0, OpenXrProjectionMath.EvaluateThumbstickSeek(-0.9f, 1.85, ref state));
            Assert.IsNull(OpenXrProjectionMath.EvaluateThumbstickSeek(0.0f, 1.90, ref state));
            Assert.AreEqual(-60.0, OpenXrProjectionMath.EvaluateThumbstickSeek(-0.9f, 2.00, ref state));
        }

        [TestMethod]
        public void EvaluateThumbstickZoom_AndClampZoomFactor_BehaveSmoothlyAndRespectBounds()
        {
            Assert.IsNull(OpenXrProjectionMath.EvaluateThumbstickZoom(0.2f, 0.016));
            Assert.IsNull(OpenXrProjectionMath.EvaluateThumbstickZoom(0.9f, 0.0));

            var zoomIn = OpenXrProjectionMath.EvaluateThumbstickZoom(1.0f, 0.1);
            var zoomOut = OpenXrProjectionMath.EvaluateThumbstickZoom(-1.0f, 0.1);
            Assert.IsNotNull(zoomIn);
            Assert.IsNotNull(zoomOut);
            Assert.IsTrue(zoomIn.Value > 0f);
            Assert.IsTrue(zoomOut.Value < 0f);

            Assert.AreEqual(OpenXrProjectionMath.MinZoomFactor, OpenXrProjectionMath.ClampZoomFactor(0.1f), 1e-5f);
            Assert.AreEqual(OpenXrProjectionMath.MaxZoomFactor, OpenXrProjectionMath.ClampZoomFactor(5.0f), 1e-5f);
            Assert.AreEqual(1.5f, OpenXrProjectionMath.ClampZoomFactor(1.5f), 1e-5f);
        }

        [TestMethod]
        public void GetPreviousHighlightTime_StepsBackAndWrapsToLast()
        {
            int[] highlights = [10, 30, 60];

            Assert.AreEqual(30.0, Japlayer.Helpers.MediaPlaybackHelper.GetPreviousHighlightTime(45.0, highlights));
            Assert.AreEqual(10.0, Japlayer.Helpers.MediaPlaybackHelper.GetPreviousHighlightTime(30.5, highlights));
            Assert.AreEqual(60.0, Japlayer.Helpers.MediaPlaybackHelper.GetPreviousHighlightTime(10.2, highlights));
        }

        [TestMethod]
        public void VrSphericalRenderer_SymmetricTanFovBounds_MatchesHalfTanHorizontalAndVertical()
        {
            var bounds = Japlayer.Rendering.VrSphericalRenderer.CreateSymmetricTanFovBounds(90.0, 16.0 / 9.0);

            Assert.AreEqual(-1.0f, bounds.X, 1e-5f);
            Assert.AreEqual(1.0f, bounds.Y, 1e-5f);
            Assert.AreEqual(-9f / 16f, bounds.Z, 1e-5f);
            Assert.AreEqual(9f / 16f, bounds.W, 1e-5f);
        }
    }
}
