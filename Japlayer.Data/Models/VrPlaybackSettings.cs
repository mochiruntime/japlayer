namespace Japlayer.Data.Models
{
    public enum VideoPlayerMode
    {
        Standard2D = 0,
        VrSpherical = 1
    }

    public enum VrProjectionType
    {
        Degrees180 = 0,
        Degrees270 = 1,
        Degrees360 = 2
    }

    public enum VrStereoLayout
    {
        SideBySide = 0,
        TopBottom = 1,
        Mono = 2
    }

    public enum VrEyeSelection
    {
        Left = 0,
        Right = 1
    }

    public readonly record struct VrFormatSettings(
        VrProjectionType ProjectionType,
        VrStereoLayout StereoLayout,
        VrEyeSelection EyeSelection)
    {
        public static VrFormatSettings Default => new(
            VrProjectionType.Degrees180,
            VrStereoLayout.SideBySide,
            VrEyeSelection.Left);
    }
}
