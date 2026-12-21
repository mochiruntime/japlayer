using Japlayer.Data.Models;
using Japlayer.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Japlayer.UnitTests.Helpers
{
    [TestClass]
    public class VrFormatDetectorTests
    {
        private readonly VrFormatDetector _detector = new();

        [TestMethod]
        [DataRow(4096u, 2048u, VrProjectionType.Degrees180, VrStereoLayout.SideBySide)]
        [DataRow(8192u, 4096u, VrProjectionType.Degrees180, VrStereoLayout.SideBySide)]
        [DataRow(3840u, 1920u, VrProjectionType.Degrees180, VrStereoLayout.SideBySide)]
        [DataRow(2160u, 2160u, VrProjectionType.Degrees180, VrStereoLayout.TopBottom)]
        [DataRow(2048u, 2048u, VrProjectionType.Degrees180, VrStereoLayout.TopBottom)]
        [DataRow(3840u, 960u, VrProjectionType.Degrees360, VrStereoLayout.SideBySide)]
        [DataRow(3840u, 2160u, VrProjectionType.Degrees180, VrStereoLayout.Mono)]
        public void DetectFromDimensions_MapsVerifiedLibraryResolutions(
            uint width,
            uint height,
            VrProjectionType expectedProjection,
            VrStereoLayout expectedLayout)
        {
            var result = _detector.DetectFromDimensions(width, height);

            Assert.AreEqual(expectedProjection, result.ProjectionType);
            Assert.AreEqual(expectedLayout, result.StereoLayout);
            Assert.AreEqual(VrEyeSelection.Left, result.EyeSelection);
        }

        [TestMethod]
        public void DetectFromDimensions_ZeroDimensions_ReturnsDefault()
        {
            var result = _detector.DetectFromDimensions(0, 0);

            Assert.AreEqual(VrFormatSettings.Default, result);
        }
    }
}
