using Japlayer.Data.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Japlayer.UnitTests.Helpers
{
    [TestClass]
    public class VrTagMatcherTests
    {
        [TestMethod]
        public void IsVrTagged_MatchesCaseInsensitively()
        {
            Assert.IsTrue(VrTagMatcher.IsVrTagged(["VR"]));
            Assert.IsTrue(VrTagMatcher.IsVrTagged(["favorite", "vr"]));
            Assert.IsTrue(VrTagMatcher.IsVrTagged(["Vr"]));
        }

        [TestMethod]
        public void IsVrTagged_ReturnsFalseForNullEmptyOrNonVr()
        {
            Assert.IsFalse(VrTagMatcher.IsVrTagged(null));
            Assert.IsFalse(VrTagMatcher.IsVrTagged([]));
            Assert.IsFalse(VrTagMatcher.IsVrTagged(["favorite", "VR180", "3D"]));
        }
    }
}
