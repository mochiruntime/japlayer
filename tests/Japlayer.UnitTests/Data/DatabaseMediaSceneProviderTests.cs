using Japlayer.Data.Context;
using Japlayer.Data.Entities;
using Japlayer.Data.Models;
using Japlayer.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Japlayer.UnitTests.Data
{
    [TestClass]
    public class DatabaseMediaSceneProviderTests : IDisposable
    {
        private readonly SqliteConnection _sqliteConnection;
        private readonly DatabaseContext _databaseContext;
        private readonly DatabaseMediaSceneProvider _sceneProvider;

        public DatabaseMediaSceneProviderTests()
        {
            _sqliteConnection = new SqliteConnection("Data Source=:memory:");
            _sqliteConnection.Open();

            var options = new DbContextOptionsBuilder<DatabaseContext>()
                .UseSqlite(_sqliteConnection)
                .Options;

            _databaseContext = new DatabaseContext(options);
            _databaseContext.Database.EnsureCreated();

            _databaseContext.Media.Add(new Media { MediaId = "VR-001" });
            _databaseContext.MediaLocations.AddRange(
                new MediaLocation { MediaId = "VR-001", Scene = 1, Hostname = "host1", Path = @"C:\vr\scene1_sbs.mp4" },
                new MediaLocation { MediaId = "VR-001", Scene = 1, Hostname = "host1", Path = @"C:\vr\scene1_tb.mp4" });
            _databaseContext.SaveChanges();

            _sceneProvider = new DatabaseMediaSceneProvider(new TestDbContextFactory(options));
        }

        public void Dispose()
        {
            _databaseContext.Dispose();
            _sqliteConnection.Dispose();
        }

        [TestMethod]
        public async Task SetVrPropertiesAsync_PersistsPerMediaLocationIndependently()
        {
            // Act
            await _sceneProvider.SetVrPropertiesAsync(
                "VR-001", 1, "host1", @"C:\vr\scene1_sbs.mp4",
                VrProjectionType.Degrees180, VrStereoLayout.SideBySide, VrEyeSelection.Left);
            await _sceneProvider.SetVrPropertiesAsync(
                "VR-001", 1, "host1", @"C:\vr\scene1_tb.mp4",
                VrProjectionType.Degrees360, VrStereoLayout.TopBottom, VrEyeSelection.Right);

            // Assert
            var scenes = (await _sceneProvider.GetMediaScenesAsync("VR-001")).ToList();
            Assert.AreEqual(1, scenes.Count);
            Assert.AreEqual(2, scenes[0].Locations.Count);

            var sbsLocation = scenes[0].Locations.Single(location => location.Path.EndsWith("sbs.mp4"));
            Assert.AreEqual(VrProjectionType.Degrees180, sbsLocation.VrProjectionType);
            Assert.AreEqual(VrStereoLayout.SideBySide, sbsLocation.VrStereoLayout);
            Assert.AreEqual(VrEyeSelection.Left, sbsLocation.VrEyeSelection);

            var tbLocation = scenes[0].Locations.Single(location => location.Path.EndsWith("tb.mp4"));
            Assert.AreEqual(VrProjectionType.Degrees360, tbLocation.VrProjectionType);
            Assert.AreEqual(VrStereoLayout.TopBottom, tbLocation.VrStereoLayout);
            Assert.AreEqual(VrEyeSelection.Right, tbLocation.VrEyeSelection);
        }

        [TestMethod]
        public async Task GetMediaScenesAsync_NewRows_HaveNullVrProperties()
        {
            var scenes = (await _sceneProvider.GetMediaScenesAsync("VR-001")).ToList();
            Assert.IsTrue(scenes[0].Locations.All(location =>
                !location.VrProjectionType.HasValue &&
                !location.VrStereoLayout.HasValue &&
                !location.VrEyeSelection.HasValue));
        }
    }
}
