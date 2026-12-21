using Japlayer.OpenXr.Models;

namespace Japlayer.OpenXr.Contracts
{
    public interface IOpenXrRuntimeDetector
    {
        public OpenXrRuntimeStatus DetectRuntime();
    }
}
