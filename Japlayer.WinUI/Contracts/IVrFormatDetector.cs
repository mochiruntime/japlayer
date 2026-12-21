#nullable enable
using System.Threading.Tasks;
using Japlayer.Data.Models;

namespace Japlayer.Contracts
{
    public interface IVrFormatDetector
    {
        public VrFormatSettings DetectFromDimensions(uint width, uint height);
        public Task<VrFormatSettings> DetectFromFileAsync(string? filePath);
    }
}
