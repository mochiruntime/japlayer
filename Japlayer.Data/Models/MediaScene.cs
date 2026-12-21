namespace Japlayer.Data.Models
{
    public class MediaSceneLocation
    {
        public required string Hostname { get; init; }
        public required string Path { get; init; }
        public VrProjectionType? VrProjectionType { get; set; }
        public VrStereoLayout? VrStereoLayout { get; set; }
        public VrEyeSelection? VrEyeSelection { get; set; }
    }

    public class MediaScene
    {
        public required string MediaId { get; init; }
        public int? SceneNumber { get; init; }
        public List<string> FilePaths { get; init; } = [];
        public List<MediaSceneLocation> Locations { get; init; } = [];
    }
}
