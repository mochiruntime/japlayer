using System.Numerics;
using Japlayer.Data.Models;
using Japlayer.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Japlayer.UnitTests.Helpers
{
    [TestClass]
    public class VrProjectionMathTests
    {
        [TestMethod]
        public void ProjectDirectionToTextureUv_ForwardCenter_MapsToEyeCenter()
        {
            var forward = new Vector3(0f, 0f, 1f);

            var sbsLeft = VrProjectionMath.ProjectDirectionToTextureUv(forward, VrProjectionType.Degrees180, VrStereoLayout.SideBySide, VrEyeSelection.Left);
            Assert.IsTrue(sbsLeft.IsInBounds);
            Assert.AreEqual(0.25f, sbsLeft.TextureUv.X, 1e-4f);
            Assert.AreEqual(0.5f, sbsLeft.TextureUv.Y, 1e-4f);

            var sbsRight = VrProjectionMath.ProjectDirectionToTextureUv(forward, VrProjectionType.Degrees180, VrStereoLayout.SideBySide, VrEyeSelection.Right);
            Assert.IsTrue(sbsRight.IsInBounds);
            Assert.AreEqual(0.75f, sbsRight.TextureUv.X, 1e-4f);
            Assert.AreEqual(0.5f, sbsRight.TextureUv.Y, 1e-4f);

            var tbLeft = VrProjectionMath.ProjectDirectionToTextureUv(forward, VrProjectionType.Degrees180, VrStereoLayout.TopBottom, VrEyeSelection.Left);
            Assert.IsTrue(tbLeft.IsInBounds);
            Assert.AreEqual(0.5f, tbLeft.TextureUv.X, 1e-4f);
            Assert.AreEqual(0.25f, tbLeft.TextureUv.Y, 1e-4f);

            var tbRight = VrProjectionMath.ProjectDirectionToTextureUv(forward, VrProjectionType.Degrees180, VrStereoLayout.TopBottom, VrEyeSelection.Right);
            Assert.IsTrue(tbRight.IsInBounds);
            Assert.AreEqual(0.5f, tbRight.TextureUv.X, 1e-4f);
            Assert.AreEqual(0.75f, tbRight.TextureUv.Y, 1e-4f);

            var mono = VrProjectionMath.ProjectDirectionToTextureUv(forward, VrProjectionType.Degrees360, VrStereoLayout.Mono, VrEyeSelection.Left);
            Assert.IsTrue(mono.IsInBounds);
            Assert.AreEqual(0.5f, mono.TextureUv.X, 1e-4f);
            Assert.AreEqual(0.5f, mono.TextureUv.Y, 1e-4f);
        }

        [TestMethod]
        public void ProjectDirectionToTextureUv_BehindCamera_OutOfBoundsFor180And270_InBoundsFor360()
        {
            var behind = new Vector3(0f, 0f, -1f);

            var result180 = VrProjectionMath.ProjectDirectionToTextureUv(behind, VrProjectionType.Degrees180, VrStereoLayout.SideBySide, VrEyeSelection.Left);
            Assert.IsFalse(result180.IsInBounds);

            var result270 = VrProjectionMath.ProjectDirectionToTextureUv(behind, VrProjectionType.Degrees270, VrStereoLayout.SideBySide, VrEyeSelection.Left);
            Assert.IsFalse(result270.IsInBounds);

            var result360 = VrProjectionMath.ProjectDirectionToTextureUv(behind, VrProjectionType.Degrees360, VrStereoLayout.Mono, VrEyeSelection.Left);
            Assert.IsTrue(result360.IsInBounds);
        }

        [TestMethod]
        public void ClampCamera_RespectsPitchFovAndYawBounds()
        {
            var clamped180 = VrProjectionMath.ClampCamera(new VrCameraState(150, 120, 200), VrProjectionType.Degrees180);
            Assert.AreEqual(90.0, clamped180.YawDegrees, 1e-4);
            Assert.AreEqual(VrCameraState.MaxPitchDegrees, clamped180.PitchDegrees, 1e-4);
            Assert.AreEqual(VrCameraState.MaxHorizontalFovDegrees, clamped180.HorizontalFovDegrees, 1e-4);

            var clamped270 = VrProjectionMath.ClampCamera(new VrCameraState(-160, -120, 10), VrProjectionType.Degrees270);
            Assert.AreEqual(-135.0, clamped270.YawDegrees, 1e-4);
            Assert.AreEqual(VrCameraState.MinPitchDegrees, clamped270.PitchDegrees, 1e-4);
            Assert.AreEqual(VrCameraState.MinHorizontalFovDegrees, clamped270.HorizontalFovDegrees, 1e-4);

            var wrapped360 = VrProjectionMath.ClampCamera(new VrCameraState(270, 0, 90), VrProjectionType.Degrees360);
            Assert.AreEqual(-90.0, wrapped360.YawDegrees, 1e-4);
        }

        [TestMethod]
        public void HighlightTimelineHelper_SeparatesOverlappingBubblesWithinCanvas()
        {
            var layout = HighlightTimelineHelper.ComputeLayout(
                [10, 11, 12],
                durationSeconds: 100,
                sliderLeft: 0,
                sliderActualWidth: 400,
                canvasWidth: 400);

            Assert.AreEqual(3, layout.TickXPositions.Length);
            Assert.AreEqual(3, layout.BubbleLeftPositions.Length);
            Assert.IsTrue(layout.BubbleLeftPositions[1] >= layout.BubbleLeftPositions[0] + HighlightTimelineHelper.ThumbnailWidth + HighlightTimelineHelper.DefaultBubbleSpacing - 1e-4);
            Assert.IsTrue(layout.BubbleLeftPositions[2] <= 400 - HighlightTimelineHelper.ThumbnailWidth + 1e-4);
        }

        [TestMethod]
        public void VrSphericalRenderer_EmbeddedShaderResourcesExistInMainAssembly()
        {
            var resourceNames = typeof(Rendering.VrSphericalRenderer).Assembly.GetManifestResourceNames();

            CollectionAssert.Contains(resourceNames, "Japlayer.Shaders.VrEquirectangularVS.cso");
            CollectionAssert.Contains(resourceNames, "Japlayer.Shaders.VrEquirectangularPS.cso");
        }

        [TestMethod]
        public void ComputeFlatFitTransform_LetterboxesWiderVideo()
        {
            // 16:9 video in 4:3 viewport -> bars on top and bottom (Scale.X == 1, Scale.Y < 1).
            var transform = VrProjectionMath.ComputeFlatFitTransform(1920, 1080, 800, 600);

            Assert.AreEqual(1.0f, transform.Scale.X, 1e-4f);
            Assert.AreEqual(0.75f, transform.Scale.Y, 1e-4f);
            Assert.AreEqual(0.0f, transform.Offset.X, 1e-4f);
            Assert.AreEqual(0.125f, transform.Offset.Y, 1e-4f);
        }

        [TestMethod]
        public void ComputeFlatFitTransform_PillarboxesTallerVideo()
        {
            // 4:3 video in 16:9 viewport -> bars on left and right (Scale.X < 1, Scale.Y == 1).
            var transform = VrProjectionMath.ComputeFlatFitTransform(800, 600, 1920, 1080);

            Assert.AreEqual(0.75f, transform.Scale.X, 1e-4f);
            Assert.AreEqual(1.0f, transform.Scale.Y, 1e-4f);
            Assert.AreEqual(0.125f, transform.Offset.X, 1e-4f);
            Assert.AreEqual(0.0f, transform.Offset.Y, 1e-4f);
        }

        [TestMethod]
        public void ComputeFlatFitTransform_ExactMatchAndInvalidDimensions_ReturnIdentity()
        {
            var exact = VrProjectionMath.ComputeFlatFitTransform(1920, 1080, 1280, 720);
            Assert.AreEqual(Vector2.One, exact.Scale);
            Assert.AreEqual(Vector2.Zero, exact.Offset);

            var invalid = VrProjectionMath.ComputeFlatFitTransform(0, 1080, 1280, 720);
            Assert.AreEqual(Vector2.One, invalid.Scale);
            Assert.AreEqual(Vector2.Zero, invalid.Offset);
        }
    }
}
