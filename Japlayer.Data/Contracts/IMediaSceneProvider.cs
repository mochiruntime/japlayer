using Japlayer.Data.Models;

namespace Japlayer.Data.Contracts
{
    public interface IMediaSceneProvider
    {
        public Task<IEnumerable<MediaScene>> GetMediaScenesAsync(string mediaId);

        public Task SetVrPropertiesAsync(
            string mediaId,
            int scene,
            string hostname,
            string path,
            VrProjectionType? projectionType,
            VrStereoLayout? stereoLayout,
            VrEyeSelection? eyeSelection);
    }
}
