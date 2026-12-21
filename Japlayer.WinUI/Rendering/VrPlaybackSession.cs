#nullable enable
using System;
using Vortice.Direct3D11;
using Windows.Media.Playback;

namespace Japlayer.Rendering
{
    /// <summary>
    /// Shared owner of the VR MediaPlayer, D3D11 device, spherical renderer, and single GPU context lock.
    /// Ensures desktop SwapChainPanel playback and OpenXR headset rendering never double-decode or race on ID3D11DeviceContext.
    /// </summary>
    public sealed class VrPlaybackSession : IDisposable
    {
        private bool _isInitialized;
        private bool _isDisposed;

        public object GpuLock { get; } = new();
        public VrVideoFrameBridge FrameBridge { get; } = new();
        public VrSphericalRenderer Renderer { get; } = new();

        public bool IsInitialized => _isInitialized;
        public bool IsHeadsetRenderingActive { get; set; }
        public MediaPlayer? MediaPlayer => FrameBridge.MediaPlayer;
        public ID3D11Device? Device => FrameBridge.Device;
        public ID3D11DeviceContext? DeviceContext => FrameBridge.DeviceContext;
        public long? ActiveAdapterLuid => FrameBridge.ActiveAdapterLuid;

        public void EnsureInitialized(long? requiredAdapterLuid = null)
        {
            lock (GpuLock)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);

                if (_isInitialized &&
                    (!requiredAdapterLuid.HasValue || FrameBridge.ActiveAdapterLuid == requiredAdapterLuid.Value))
                {
                    return;
                }

                FrameBridge.Initialize(requiredAdapterLuid, GpuLock);
                if (FrameBridge.Device != null && FrameBridge.DeviceContext != null)
                {
                    Renderer.Initialize(FrameBridge.Device, FrameBridge.DeviceContext);
                }

                _isInitialized = true;
            }
        }

        public void Reset()
        {
            lock (GpuLock)
            {
                _isInitialized = false;
            }
        }

        public void Dispose()
        {
            lock (GpuLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                _isDisposed = true;
                _isInitialized = false;
                Renderer.Dispose();
                FrameBridge.Dispose();
            }
        }
    }
}
