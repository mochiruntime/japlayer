#nullable enable
using System;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Playback;
using WinRT;

namespace Japlayer.Rendering
{
    public sealed class VrVideoFrameBridge : IDisposable
    {
        [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        private static extern uint CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11SurfaceFromDXGISurface", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        private static extern uint CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);

        private object _gpuLock = new();
        private ID3D11Device? _device;
        private ID3D11DeviceContext? _deviceContext;
        private IDirect3DDevice? _winrtDevice;
        private ID3D11Texture2D? _frameTexture;
        private ID3D11ShaderResourceView? _frameShaderResourceView;
        private IDirect3DSurface? _frameSurface;
        private int _frameWidth;
        private int _frameHeight;
        private long? _activeAdapterLuid;
        private MediaPlayer? _mediaPlayer;
        private bool _isDisposed;

        public event EventHandler? FrameUpdated;

        public object GpuLock => _gpuLock;
        public ID3D11Device? Device => _device;
        public ID3D11DeviceContext? DeviceContext => _deviceContext;
        public long? ActiveAdapterLuid => _activeAdapterLuid;
        public MediaPlayer? MediaPlayer => _mediaPlayer;
        public bool HasFrame => _frameShaderResourceView != null;
        public int FrameWidth => _frameWidth;
        public int FrameHeight => _frameHeight;

        public void Initialize(long? adapterLuid = null, object? sharedGpuLock = null)
        {
            if (sharedGpuLock != null)
            {
                _gpuLock = sharedGpuLock;
            }

            lock (_gpuLock)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                ReleaseResources();

                var featureLevels = new[]
                {
                    FeatureLevel.Level_11_1,
                    FeatureLevel.Level_11_0
                };

                using var adapter = adapterLuid.HasValue ? FindAdapterByLuid(adapterLuid.Value) : null;
                var driverType = adapter != null ? DriverType.Unknown : DriverType.Hardware;

                D3D11.D3D11CreateDevice(
                    adapter,
                    driverType,
                    DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                    featureLevels,
                    out _device,
                    out _deviceContext).CheckError();

                // Required when sharing ID3D11Device across Media Foundation, WinUI, and OpenXR/SteamVR.
                using var multithread = _deviceContext.QueryInterfaceOrNull<ID3D11Multithread>();
                multithread?.SetMultithreadProtected(true);

                using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
                using var activeAdapter = dxgiDevice.GetAdapter();
                _activeAdapterLuid = (long)activeAdapter.Description.Luid;

                var deviceResult = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var graphicsDevicePointer);
                Marshal.ThrowExceptionForHR((int)deviceResult);
                try
                {
                    _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(graphicsDevicePointer);
                }
                finally
                {
                    if (graphicsDevicePointer != IntPtr.Zero)
                    {
                        Marshal.Release(graphicsDevicePointer);
                    }
                }

                _mediaPlayer = new MediaPlayer
                {
                    IsVideoFrameServerEnabled = true,
                    AutoPlay = true
                };
                _mediaPlayer.VideoFrameAvailable += MediaPlayer_VideoFrameAvailable;
            }
        }

        public void ExecuteWithFrameSrv(Action<ID3D11ShaderResourceView?> action)
        {
            lock (_gpuLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                action(_frameShaderResourceView);
            }
        }

        private static IDXGIAdapter1? FindAdapterByLuid(long targetLuid)
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint index = 0; factory.EnumAdapters1(index, out var adapter).Success; index++)
            {
                if ((long)adapter.Description1.Luid == targetLuid)
                {
                    return adapter;
                }
                adapter.Dispose();
            }

            return null;
        }

        private void MediaPlayer_VideoFrameAvailable(MediaPlayer sender, object args)
        {
            var updated = false;
            lock (_gpuLock)
            {
                if (_isDisposed || _device == null || _winrtDevice == null)
                {
                    return;
                }

                var width = (int)sender.PlaybackSession.NaturalVideoWidth;
                var height = (int)sender.PlaybackSession.NaturalVideoHeight;
                if (width <= 0 || height <= 0)
                {
                    return;
                }

                try
                {
                    EnsureFrameSurface(width, height);
                    if (_frameSurface != null)
                    {
                        sender.CopyFrameToVideoSurface(_frameSurface);
                        updated = true;
                    }
                }
                catch
                {
                    // Ignore transient frames during seeks/shutdown.
                }
            }

            if (updated)
            {
                FrameUpdated?.Invoke(this, EventArgs.Empty);
            }
        }

        private void EnsureFrameSurface(int width, int height)
        {
            if (_device == null || (_frameTexture != null && _frameWidth == width && _frameHeight == height))
            {
                return;
            }

            ReleaseFrameSurface();

            var textureDescription = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.None
            };

            _frameTexture = _device.CreateTexture2D(textureDescription);
            _frameShaderResourceView = _device.CreateShaderResourceView(_frameTexture);

            using var dxgiSurface = _frameTexture.QueryInterface<IDXGISurface>();
            var surfaceResult = CreateDirect3D11SurfaceFromDXGISurface(dxgiSurface.NativePointer, out var surfacePointer);
            Marshal.ThrowExceptionForHR((int)surfaceResult);
            try
            {
                _frameSurface = MarshalInterface<IDirect3DSurface>.FromAbi(surfacePointer);
            }
            finally
            {
                if (surfacePointer != IntPtr.Zero)
                {
                    Marshal.Release(surfacePointer);
                }
            }

            _frameWidth = width;
            _frameHeight = height;
        }

        private void ReleaseFrameSurface()
        {
            _frameSurface = null;
            _frameShaderResourceView?.Dispose();
            _frameShaderResourceView = null;
            _frameTexture?.Dispose();
            _frameTexture = null;
            _frameWidth = 0;
            _frameHeight = 0;
        }

        private void ReleaseResources()
        {
            if (_mediaPlayer != null)
            {
                _mediaPlayer.VideoFrameAvailable -= MediaPlayer_VideoFrameAvailable;
                try
                {
                    _mediaPlayer.Source = null;
                }
                catch
                {
                }
                _mediaPlayer.Dispose();
                _mediaPlayer = null;
            }

            ReleaseFrameSurface();
            _winrtDevice = null;
            _deviceContext?.Dispose();
            _deviceContext = null;
            _device?.Dispose();
            _device = null;
            _activeAdapterLuid = null;
        }

        public void Dispose()
        {
            lock (_gpuLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                _isDisposed = true;
                ReleaseResources();
            }
        }
    }
}
