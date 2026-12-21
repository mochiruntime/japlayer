using Japlayer.Data.Context;
using Japlayer.Data.Contracts;
using Japlayer.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Japlayer.Data.Services
{
    public class DatabaseMediaSceneProvider(IDbContextFactory<DatabaseContext> contextFactory) : IMediaSceneProvider
    {
        private readonly IDbContextFactory<DatabaseContext> _contextFactory = contextFactory;

        public async Task<IEnumerable<MediaScene>> GetMediaScenesAsync(string mediaId)
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var locations = await context.MediaLocations
                .AsNoTracking()
                .Where(location => location.MediaId == mediaId)
                .Select(location => new
                {
                    location.Scene,
                    location.Hostname,
                    location.Path,
                    location.VrProjectionType,
                    location.VrStereoLayout,
                    location.VrEyeSelection
                })
                .ToListAsync();

            return locations
                .GroupBy(location => location.Scene)
                .Select(group => new MediaScene
                {
                    MediaId = mediaId,
                    SceneNumber = group.Key,
                    FilePaths = [.. group.Select(location => location.Path)],
                    Locations = [.. group.Select(location => new MediaSceneLocation
                    {
                        Hostname = location.Hostname,
                        Path = location.Path,
                        VrProjectionType = location.VrProjectionType.HasValue
                            ? (VrProjectionType)location.VrProjectionType.Value
                            : null,
                        VrStereoLayout = location.VrStereoLayout.HasValue
                            ? (VrStereoLayout)location.VrStereoLayout.Value
                            : null,
                        VrEyeSelection = location.VrEyeSelection.HasValue
                            ? (VrEyeSelection)location.VrEyeSelection.Value
                            : null
                    })]
                });
        }

        public async Task SetVrPropertiesAsync(
            string mediaId,
            int scene,
            string hostname,
            string path,
            VrProjectionType? projectionType,
            VrStereoLayout? stereoLayout,
            VrEyeSelection? eyeSelection)
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var location = await context.MediaLocations.FirstOrDefaultAsync(candidate =>
                candidate.MediaId == mediaId &&
                candidate.Scene == scene &&
                candidate.Hostname == hostname &&
                candidate.Path == path);

            if (location == null)
            {
                return;
            }

            location.VrProjectionType = projectionType.HasValue ? (int)projectionType.Value : null;
            location.VrStereoLayout = stereoLayout.HasValue ? (int)stereoLayout.Value : null;
            location.VrEyeSelection = eyeSelection.HasValue ? (int)eyeSelection.Value : null;

            await context.SaveChangesAsync();
        }
    }
}
