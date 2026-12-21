using Japlayer.OpenXr.Contracts;
using Japlayer.OpenXr.Models;
using Microsoft.Win32;

namespace Japlayer.OpenXr
{
    /// <summary>
    /// Passive OpenXR runtime detector using the Khronos Windows registry key.
    /// Does not invoke xrCreateInstance so app startup stays fast and never wakes VR runtimes.
    /// </summary>
    public sealed class OpenXrRuntimeDetector : IOpenXrRuntimeDetector
    {
        private const string ActiveRuntimeRegistryPath = @"SOFTWARE\Khronos\OpenXR\1";
        private const string ActiveRuntimeValueName = "ActiveRuntime";

        public OpenXrRuntimeStatus DetectRuntime()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(ActiveRuntimeRegistryPath);
                var manifestPath = key?.GetValue(ActiveRuntimeValueName) as string;

                if (string.IsNullOrWhiteSpace(manifestPath))
                {
                    return new OpenXrRuntimeStatus(
                        OpenXrRuntimeAvailability.NoRuntime,
                        null,
                        "No active OpenXR runtime is configured on this PC.");
                }

                if (!File.Exists(manifestPath))
                {
                    return new OpenXrRuntimeStatus(
                        OpenXrRuntimeAvailability.ManifestMissing,
                        manifestPath,
                        $"OpenXR runtime manifest was not found at '{manifestPath}'.");
                }

                return new OpenXrRuntimeStatus(
                    OpenXrRuntimeAvailability.Available,
                    manifestPath,
                    "OpenXR runtime detected.");
            }
            catch (Exception exception)
            {
                return new OpenXrRuntimeStatus(
                    OpenXrRuntimeAvailability.Error,
                    null,
                    $"Could not inspect OpenXR runtime: {exception.Message}");
            }
        }
    }
}
