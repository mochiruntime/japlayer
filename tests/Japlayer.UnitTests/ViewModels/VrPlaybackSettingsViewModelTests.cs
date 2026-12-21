using Japlayer.Contracts;
using Japlayer.Data.Contracts;
using Japlayer.Data.Models;
using Japlayer.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Japlayer.UnitTests.ViewModels
{
    [TestClass]
    public class VrPlaybackSettingsViewModelTests
    {
        private sealed class FakeMediaSceneProvider : IMediaSceneProvider
        {
            public int SaveCallCount { get; private set; }
            public (VrProjectionType? Projection, VrStereoLayout? Layout, VrEyeSelection? Eye) LastSaved { get; private set; }

            public Task<IEnumerable<MediaScene>> GetMediaScenesAsync(string mediaId) =>
                Task.FromResult<IEnumerable<MediaScene>>([]);

            public Task SetVrPropertiesAsync(
                string mediaId,
                int scene,
                string hostname,
                string path,
                VrProjectionType? projectionType,
                VrStereoLayout? stereoLayout,
                VrEyeSelection? eyeSelection)
            {
                SaveCallCount++;
                LastSaved = (projectionType, stereoLayout, eyeSelection);
                return Task.CompletedTask;
            }
        }

        private sealed class FakeVrFormatDetector(VrFormatSettings detected) : IVrFormatDetector
        {
            public int DetectCallCount { get; private set; }
            public VrFormatSettings DetectFromDimensions(uint width, uint height) => detected;

            public Task<VrFormatSettings> DetectFromFileAsync(string? filePath)
            {
                DetectCallCount++;
                return Task.FromResult(detected);
            }
        }

        [TestMethod]
        public void UpdateFromTags_TogglesVrModeAndDefaultsToSpherical()
        {
            var viewModel = new VrPlaybackSettingsViewModel(
                new FakeMediaSceneProvider(),
                new FakeVrFormatDetector(VrFormatSettings.Default));

            Assert.IsFalse(viewModel.IsVr);
            Assert.AreEqual(VideoPlayerMode.Standard2D, viewModel.SelectedPlayerMode);

            viewModel.UpdateFromTags(["VR"]);
            Assert.IsTrue(viewModel.IsVr);
            Assert.AreEqual(VideoPlayerMode.VrSpherical, viewModel.SelectedPlayerMode);
            Assert.IsTrue(viewModel.IsVrModeActive);

            viewModel.UpdateFromTags(["other"]);
            Assert.IsFalse(viewModel.IsVr);
            Assert.AreEqual(VideoPlayerMode.Standard2D, viewModel.SelectedPlayerMode);
            Assert.IsFalse(viewModel.IsVrModeActive);
        }

        [TestMethod]
        public async Task LoadForSourceAsync_UsesDetectorWhenUnset_AndSavedValuesWhenPresent()
        {
            var provider = new FakeMediaSceneProvider();
            var detector = new FakeVrFormatDetector(new VrFormatSettings(
                VrProjectionType.Degrees180,
                VrStereoLayout.TopBottom,
                VrEyeSelection.Left));
            var viewModel = new VrPlaybackSettingsViewModel(provider, detector);

            var unsetSource = new MediaSceneSourceItem(@"C:\vr\test.mp4", "test.mp4", "MP4", "host1");
            await viewModel.LoadForSourceAsync("VR-001", 1, unsetSource);

            Assert.AreEqual(1, detector.DetectCallCount);
            Assert.AreEqual(VrStereoLayout.TopBottom, viewModel.StereoLayout);
            Assert.AreEqual(0, provider.SaveCallCount);

            var savedSource = new MediaSceneSourceItem(
                @"C:\vr\saved.mp4",
                "saved.mp4",
                "MP4",
                "host1",
                VrProjectionType.Degrees360,
                VrStereoLayout.Mono,
                VrEyeSelection.Right);
            await viewModel.LoadForSourceAsync("VR-001", 1, savedSource);

            Assert.AreEqual(1, detector.DetectCallCount);
            Assert.AreEqual(VrProjectionType.Degrees360, viewModel.ProjectionType);
            Assert.AreEqual(VrStereoLayout.Mono, viewModel.StereoLayout);
            Assert.AreEqual(VrEyeSelection.Right, viewModel.EyeSelection);
        }

        [TestMethod]
        public async Task ChangingVrProperty_PersistsToSceneProvider()
        {
            var provider = new FakeMediaSceneProvider();
            var detector = new FakeVrFormatDetector(VrFormatSettings.Default);
            var viewModel = new VrPlaybackSettingsViewModel(provider, detector);
            var source = new MediaSceneSourceItem(@"C:\vr\test.mp4", "test.mp4", "MP4", "host1");

            await viewModel.LoadForSourceAsync("VR-001", 1, source);
            viewModel.StereoLayout = VrStereoLayout.TopBottom;
            await Task.Delay(20);

            Assert.AreEqual(1, provider.SaveCallCount);
            Assert.AreEqual(VrStereoLayout.TopBottom, provider.LastSaved.Layout);
            Assert.AreEqual(VrStereoLayout.TopBottom, source.VrStereoLayout);
        }
    }
}
