#nullable enable
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

namespace Japlayer.Contracts
{
    public interface IVideoPlaybackHost
    {
        public MediaPlayer? MediaPlayer { get; }
        public FrameworkElement HostElement { get; }
        public double NormalSeekResolution { get; }
        public double ModifierSeekResolution { get; }
        public void ToggleFullScreen();
    }
}
