using System.Numerics;
using Vortice.Direct3D11;

namespace Japlayer.OpenXr.Models
{
    public enum OpenXrRuntimeAvailability
    {
        Available,
        NoRuntime,
        ManifestMissing,
        Error
    }

    public readonly record struct OpenXrRuntimeStatus(
        OpenXrRuntimeAvailability Availability,
        string? RuntimeManifestPath,
        string Message)
    {
        public bool IsAvailable => Availability == OpenXrRuntimeAvailability.Available;
    }

    public enum OpenXrCommandType
    {
        PlayPause,
        Seek,
        Zoom,
        SaveHighlight,
        SkipHighlight,
        PreviousHighlight,
        Recenter,
        Exit
    }

    public readonly record struct OpenXrCommand(
        OpenXrCommandType Type,
        double Value = 0.0)
    {
        public static OpenXrCommand PlayPause => new(OpenXrCommandType.PlayPause);
        public static OpenXrCommand Seek(double deltaSeconds) => new(OpenXrCommandType.Seek, deltaSeconds);
        public static OpenXrCommand Zoom(double deltaFactor) => new(OpenXrCommandType.Zoom, deltaFactor);
        public static OpenXrCommand SaveHighlight => new(OpenXrCommandType.SaveHighlight);
        public static OpenXrCommand SkipHighlight => new(OpenXrCommandType.SkipHighlight);
        public static OpenXrCommand PreviousHighlight => new(OpenXrCommandType.PreviousHighlight);
        public static OpenXrCommand Recenter => new(OpenXrCommandType.Recenter);
        public static OpenXrCommand Exit => new(OpenXrCommandType.Exit);
    }

    public readonly record struct OpenXrFovAngles(
        float AngleLeftRadians,
        float AngleRightRadians,
        float AngleUpRadians,
        float AngleDownRadians);

    public readonly record struct OpenXrEyeView(
        ID3D11RenderTargetView RenderTargetView,
        int Width,
        int Height,
        Matrix4x4 ViewRotation,
        Vector4 TanFovBounds,
        bool IsRightEye,
        bool ConvertSrgbToLinear);
}
