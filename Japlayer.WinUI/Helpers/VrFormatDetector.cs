#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using Japlayer.Contracts;
using Japlayer.Data.Models;
using Windows.Storage;

namespace Japlayer.Helpers
{
    public sealed class VrFormatDetector : IVrFormatDetector
    {
        public VrFormatSettings DetectFromDimensions(uint width, uint height)
        {
            if (width == 0 || height == 0)
            {
                return VrFormatSettings.Default;
            }

            var aspectRatio = (double)width / height;

            // Ultra-wide ~4:1 (e.g., 3840x960 -> two 2:1 eyes side-by-side)
            if (aspectRatio >= 3.2)
            {
                return new VrFormatSettings(
                    VrProjectionType.Degrees360,
                    VrStereoLayout.SideBySide,
                    VrEyeSelection.Left);
            }

            // Standard ~2:1 (e.g., 4096x2048, 8192x4096, 3840x1920 -> 180° SBS)
            if (aspectRatio >= 1.85 && aspectRatio <= 2.2)
            {
                return new VrFormatSettings(
                    VrProjectionType.Degrees180,
                    VrStereoLayout.SideBySide,
                    VrEyeSelection.Left);
            }

            // Square ~1:1 (e.g., 2160x2160, 2048x2048 -> 180° Top-Bottom)
            if (aspectRatio >= 0.85 && aspectRatio <= 1.15)
            {
                return new VrFormatSettings(
                    VrProjectionType.Degrees180,
                    VrStereoLayout.TopBottom,
                    VrEyeSelection.Left);
            }

            // Standard 16:9 / 4:3 (e.g., 3840x2160 -> Mono)
            if (aspectRatio >= 1.25 && aspectRatio < 1.85)
            {
                return new VrFormatSettings(
                    VrProjectionType.Degrees180,
                    VrStereoLayout.Mono,
                    VrEyeSelection.Left);
            }

            return VrFormatSettings.Default;
        }

        public async Task<VrFormatSettings> DetectFromFileAsync(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return VrFormatSettings.Default;
            }

            // Proprietary containers (e.g. .wsdcf) are not readable by WinRT video properties.
            if (string.Equals(Path.GetExtension(filePath), ".wsdcf", StringComparison.OrdinalIgnoreCase))
            {
                return VrFormatSettings.Default;
            }

            try
            {
                var storageFile = await StorageFile.GetFileFromPathAsync(filePath);
                var videoProperties = await storageFile.Properties.GetVideoPropertiesAsync();
                return DetectFromDimensions(videoProperties.Width, videoProperties.Height);
            }
            catch
            {
                return VrFormatSettings.Default;
            }
        }
    }
}
