using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Japlayer.OpenXr.Models;
using Silk.NET.Core;
using Silk.NET.OpenXR;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Japlayer.OpenXr
{
    public sealed unsafe class OpenXrNativeSession : IDisposable
    {
        private const string D3D11ExtensionName = "XR_KHR_D3D11_enable";
        private const int ViewCount = 2;

        private sealed class EyeSwapchain : IDisposable
        {
            public Swapchain Swapchain;
            public uint Width;
            public uint Height;
            public bool IsSrgb;
            public List<ID3D11RenderTargetView> RenderTargetViews { get; } = [];

            public void Dispose()
            {
                foreach (var rtv in RenderTargetViews)
                {
                    rtv.Dispose();
                }
                RenderTargetViews.Clear();
            }
        }

        private readonly XR _xr = XR.GetApi();
        private Instance _instance;
        private ulong _systemId;
        private Session _session;
        private Space _localSpace;
        private OpenXrInputMapper? _inputMapper;
        private readonly EyeSwapchain[] _eyeSwapchains = new EyeSwapchain[ViewCount];
        private Thread? _renderThread;
        private CancellationTokenSource? _cancellationSource;
        private volatile bool _recenterRequested = true;
        private float _recenterYawRadians;
        private float _zoomFactor = OpenXrProjectionMath.DefaultZoomFactor;
        private bool _isSessionRunning;
        private bool _isDisposed;

        public string? RuntimeName { get; private set; }
        public string? SystemName { get; private set; }
        public bool IsRunning => _renderThread?.IsAlive == true;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler? SessionEnded;

        public static long? QueryRequiredAdapterLuid()
        {
            var xr = XR.GetApi();
            Instance tempInstance = default;
            try
            {
                tempInstance = CreateInstance(xr);
                var systemInfo = new SystemGetInfo(StructureType.SystemGetInfo)
                {
                    FormFactor = FormFactor.HeadMountedDisplay
                };
                ulong systemId = 0;
                if (xr.GetSystem(tempInstance, &systemInfo, ref systemId) != Result.Success)
                {
                    return null;
                }

                if (!TryGetD3D11GraphicsRequirements(xr, tempInstance, systemId, out var requirements, out _))
                {
                    return null;
                }

                return (long)requirements.AdapterLuid;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (tempInstance.Handle != 0)
                {
                    xr.DestroyInstance(tempInstance);
                }
                xr.Dispose();
            }
        }

        public void RequestRecenter()
        {
            _zoomFactor = OpenXrProjectionMath.DefaultZoomFactor;
            _recenterRequested = true;
        }

        public void AdjustZoom(float deltaFactor) =>
            _zoomFactor = OpenXrProjectionMath.ClampZoomFactor(_zoomFactor + deltaFactor);

        public void Start(
            ID3D11Device d3d11Device,
            object gpuLock,
            Action<OpenXrEyeView> renderEyeCallback,
            Action<OpenXrCommand> commandCallback)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (IsRunning)
            {
                return;
            }

            _instance = CreateInstance(_xr);
            ReadInstanceProperties();

            var systemInfo = new SystemGetInfo(StructureType.SystemGetInfo)
            {
                FormFactor = FormFactor.HeadMountedDisplay
            };
            CheckResult(_xr.GetSystem(_instance, &systemInfo, ref _systemId), "GetSystem (is your headset connected?)");
            ReadSystemProperties();

            if (!TryGetD3D11GraphicsRequirements(_xr, _instance, _systemId, out _, out var d3d11Error))
            {
                throw new InvalidOperationException($"OpenXR runtime D3D11 initialization failed ({RuntimeName ?? "unknown"}): {d3d11Error}");
            }

            var graphicsBinding = new GraphicsBindingD3D11KHR(StructureType.GraphicsBindingD3D11Khr)
            {
                Device = (void*)d3d11Device.NativePointer
            };
            var sessionCreateInfo = new SessionCreateInfo(StructureType.SessionCreateInfo)
            {
                Next = &graphicsBinding,
                SystemId = _systemId
            };
            CheckResult(_xr.CreateSession(_instance, &sessionCreateInfo, ref _session), "CreateSession");

            var referenceSpaceInfo = new ReferenceSpaceCreateInfo(StructureType.ReferenceSpaceCreateInfo)
            {
                ReferenceSpaceType = ReferenceSpaceType.Local,
                PoseInReferenceSpace = new Posef(new Quaternionf(0f, 0f, 0f, 1f), new Vector3f(0f, 0f, 0f))
            };
            CheckResult(_xr.CreateReferenceSpace(_session, &referenceSpaceInfo, ref _localSpace), "CreateReferenceSpace(LOCAL)");

            _inputMapper = new OpenXrInputMapper(_xr, _instance, _session);
            _inputMapper.Initialize();

            CreateEyeSwapchains(d3d11Device);

            _cancellationSource = new CancellationTokenSource();
            var token = _cancellationSource.Token;
            _renderThread = new Thread(() => RunLoop(gpuLock, renderEyeCallback, commandCallback, token))
            {
                Name = "Japlayer.OpenXr.RenderThread",
                IsBackground = true
            };
            _renderThread.Start();
            StatusChanged?.Invoke(this, $"Headset connected: {SystemName ?? "OpenXR HMD"}");
        }

        private void RunLoop(
            object gpuLock,
            Action<OpenXrEyeView> renderEyeCallback,
            Action<OpenXrCommand> commandCallback,
            CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();
            var views = stackalloc View[ViewCount];
            var projectionViews = stackalloc CompositionLayerProjectionView[ViewCount];
            var exitRequested = false;

            try
            {
                while (!cancellationToken.IsCancellationRequested && !exitRequested)
                {
                    PollEvents(ref exitRequested);
                    if (exitRequested || !_isSessionRunning)
                    {
                        Thread.Sleep(10);
                        continue;
                    }

                    var frameWaitInfo = new FrameWaitInfo(StructureType.FrameWaitInfo);
                    var frameState = new FrameState(StructureType.FrameState);
                    if (_xr.WaitFrame(_session, &frameWaitInfo, &frameState) != Result.Success)
                    {
                        continue;
                    }

                    var frameBeginInfo = new FrameBeginInfo(StructureType.FrameBeginInfo);
                    if (_xr.BeginFrame(_session, &frameBeginInfo) != Result.Success)
                    {
                        continue;
                    }

                    _inputMapper?.PollCommands(stopwatch.Elapsed.TotalSeconds, commandCallback);

                    var layerCount = 0u;
                    CompositionLayerBaseHeader* layerPtr = null;
                    CompositionLayerProjection projectionLayer = default;

                    if (frameState.ShouldRender != 0)
                    {
                        var viewLocateInfo = new ViewLocateInfo(StructureType.ViewLocateInfo)
                        {
                            ViewConfigurationType = ViewConfigurationType.PrimaryStereo,
                            DisplayTime = frameState.PredictedDisplayTime,
                            Space = _localSpace
                        };
                        var viewState = new ViewState(StructureType.ViewState);
                        views[0] = new View(StructureType.View);
                        views[1] = new View(StructureType.View);

                        uint viewCountOutput = 0;
                        if (_xr.LocateView(_session, &viewLocateInfo, &viewState, ViewCount, &viewCountOutput, views) == Result.Success &&
                            viewCountOutput == ViewCount &&
                            (viewState.ViewStateFlags & ViewStateFlags.OrientationValidBit) != 0)
                        {
                            var headOrientation = new Quaternion(
                                views[0].Pose.Orientation.X,
                                views[0].Pose.Orientation.Y,
                                views[0].Pose.Orientation.Z,
                                views[0].Pose.Orientation.W);

                            if (_recenterRequested)
                            {
                                _recenterYawRadians = OpenXrProjectionMath.ExtractHeadYawRadians(headOrientation);
                                _recenterRequested = false;
                            }

                            var allEyesRendered = true;
                            for (var eyeIndex = 0; eyeIndex < ViewCount; eyeIndex++)
                            {
                                var eyeSwapchain = _eyeSwapchains[eyeIndex];
                                var acquireInfo = new SwapchainImageAcquireInfo(StructureType.SwapchainImageAcquireInfo);
                                uint imageIndex = 0;
                                if (_xr.AcquireSwapchainImage(eyeSwapchain.Swapchain, &acquireInfo, ref imageIndex) != Result.Success)
                                {
                                    allEyesRendered = false;
                                    break;
                                }

                                var waitInfo = new SwapchainImageWaitInfo(StructureType.SwapchainImageWaitInfo)
                                {
                                    Timeout = long.MaxValue
                                };
                                _xr.WaitSwapchainImage(eyeSwapchain.Swapchain, &waitInfo);

                                var eyeOrientation = new Quaternion(
                                    views[eyeIndex].Pose.Orientation.X,
                                    views[eyeIndex].Pose.Orientation.Y,
                                    views[eyeIndex].Pose.Orientation.Z,
                                    views[eyeIndex].Pose.Orientation.W);

                                var viewRotation = OpenXrProjectionMath.CreateShaderViewRotation(eyeOrientation, _recenterYawRadians);
                                var fov = new OpenXrFovAngles(
                                    views[eyeIndex].Fov.AngleLeft,
                                    views[eyeIndex].Fov.AngleRight,
                                    views[eyeIndex].Fov.AngleUp,
                                    views[eyeIndex].Fov.AngleDown);
                                var tanFovBounds = OpenXrProjectionMath.ToTanFovBounds(fov) * (1.0f / _zoomFactor);

                                var eyeView = new OpenXrEyeView(
                                    eyeSwapchain.RenderTargetViews[(int)imageIndex],
                                    (int)eyeSwapchain.Width,
                                    (int)eyeSwapchain.Height,
                                    viewRotation,
                                    tanFovBounds,
                                    eyeIndex == 1,
                                    eyeSwapchain.IsSrgb);

                                lock (gpuLock)
                                {
                                    renderEyeCallback(eyeView);
                                }

                                var releaseInfo = new SwapchainImageReleaseInfo(StructureType.SwapchainImageReleaseInfo);
                                _xr.ReleaseSwapchainImage(eyeSwapchain.Swapchain, &releaseInfo);

                                projectionViews[eyeIndex] = new CompositionLayerProjectionView(StructureType.CompositionLayerProjectionView)
                                {
                                    Pose = views[eyeIndex].Pose,
                                    Fov = views[eyeIndex].Fov,
                                    SubImage = new SwapchainSubImage
                                    {
                                        Swapchain = eyeSwapchain.Swapchain,
                                        ImageRect = new Rect2Di(new Offset2Di(0, 0), new Extent2Di((int)eyeSwapchain.Width, (int)eyeSwapchain.Height)),
                                        ImageArrayIndex = 0
                                    }
                                };
                            }

                            if (allEyesRendered)
                            {
                                projectionLayer = new CompositionLayerProjection(StructureType.CompositionLayerProjection)
                                {
                                    Space = _localSpace,
                                    ViewCount = ViewCount,
                                    Views = projectionViews
                                };
                                layerPtr = (CompositionLayerBaseHeader*)&projectionLayer;
                                layerCount = 1;
                            }
                        }
                    }

                    var endInfo = new FrameEndInfo(StructureType.FrameEndInfo)
                    {
                        DisplayTime = frameState.PredictedDisplayTime,
                        EnvironmentBlendMode = EnvironmentBlendMode.Opaque,
                        LayerCount = layerCount,
                        Layers = layerCount > 0 ? &layerPtr : null
                    };
                    _xr.EndFrame(_session, &endInfo);
                }
            }
            catch (Exception exception)
            {
                StatusChanged?.Invoke(this, $"Headset error: {exception.Message}");
            }
            finally
            {
                SessionEnded?.Invoke(this, EventArgs.Empty);
            }
        }

        private void PollEvents(ref bool exitRequested)
        {
            while (true)
            {
                var eventData = new EventDataBuffer(StructureType.EventDataBuffer);
                var result = _xr.PollEvent(_instance, &eventData);
                if (result != Result.Success)
                {
                    break;
                }

                if (eventData.Type == StructureType.EventDataSessionStateChanged)
                {
                    var stateChanged = *(EventDataSessionStateChanged*)&eventData;
                    switch (stateChanged.State)
                    {
                        case SessionState.Ready:
                            var beginInfo = new SessionBeginInfo(StructureType.SessionBeginInfo)
                            {
                                PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo
                            };
                            if (_xr.BeginSession(_session, &beginInfo) == Result.Success)
                            {
                                _isSessionRunning = true;
                            }
                            break;
                        case SessionState.Stopping:
                            _isSessionRunning = false;
                            _xr.EndSession(_session);
                            break;
                        case SessionState.Exiting:
                        case SessionState.LossPending:
                            _isSessionRunning = false;
                            exitRequested = true;
                            break;
                    }
                }
            }
        }

        private void CreateEyeSwapchains(ID3D11Device d3d11Device)
        {
            var configViews = stackalloc ViewConfigurationView[ViewCount];
            configViews[0] = new ViewConfigurationView(StructureType.ViewConfigurationView);
            configViews[1] = new ViewConfigurationView(StructureType.ViewConfigurationView);
            uint viewCountOutput = 0;
            CheckResult(
                _xr.EnumerateViewConfigurationView(_instance, _systemId, ViewConfigurationType.PrimaryStereo, ViewCount, &viewCountOutput, configViews),
                "EnumerateViewConfigurationViews");

            var (swapchainFormat, isSrgb) = ChooseSwapchainFormat();

            for (var eyeIndex = 0; eyeIndex < ViewCount; eyeIndex++)
            {
                var width = configViews[eyeIndex].RecommendedImageRectWidth;
                var height = configViews[eyeIndex].RecommendedImageRectHeight;

                var createInfo = new SwapchainCreateInfo(StructureType.SwapchainCreateInfo)
                {
                    UsageFlags = SwapchainUsageFlags.ColorAttachmentBit | SwapchainUsageFlags.SampledBit,
                    Format = (long)swapchainFormat,
                    SampleCount = 1,
                    Width = width,
                    Height = height,
                    FaceCount = 1,
                    ArraySize = 1,
                    MipCount = 1
                };
                Swapchain swapchain = default;
                CheckResult(_xr.CreateSwapchain(_session, &createInfo, ref swapchain), $"CreateSwapchain(eye {eyeIndex})");

                uint imageCount = 0;
                _xr.EnumerateSwapchainImages(swapchain, 0, &imageCount, null);
                var images = new SwapchainImageD3D11KHR[imageCount];
                for (var imageIndex = 0; imageIndex < imageCount; imageIndex++)
                {
                    images[imageIndex] = new SwapchainImageD3D11KHR(StructureType.SwapchainImageD3D11Khr);
                }

                fixed (SwapchainImageD3D11KHR* imagesPtr = images)
                {
                    CheckResult(
                        _xr.EnumerateSwapchainImages(swapchain, imageCount, &imageCount, (SwapchainImageBaseHeader*)imagesPtr),
                        "EnumerateSwapchainImages");
                }

                var eyeSwapchain = new EyeSwapchain
                {
                    Swapchain = swapchain,
                    Width = width,
                    Height = height,
                    IsSrgb = isSrgb
                };

                for (var imageIndex = 0; imageIndex < imageCount; imageIndex++)
                {
                    var texturePointer = (IntPtr)images[imageIndex].Texture;
                    if (texturePointer == IntPtr.Zero)
                    {
                        throw new InvalidOperationException($"OpenXR returned a null swapchain texture for eye {eyeIndex}, image {imageIndex}.");
                    }

                    // Balance Vortice's ID3D11Texture2D Dispose/Release since OpenXR owns the swapchain texture.
                    Marshal.AddRef(texturePointer);
                    using var texture = new ID3D11Texture2D(texturePointer);
                    var rtvDescription = new RenderTargetViewDescription(texture, RenderTargetViewDimension.Texture2D, swapchainFormat);
                    eyeSwapchain.RenderTargetViews.Add(d3d11Device.CreateRenderTargetView(texture, rtvDescription));
                }

                _eyeSwapchains[eyeIndex] = eyeSwapchain;
            }
        }

        private (Format Format, bool IsSrgb) ChooseSwapchainFormat()
        {
            uint formatCount = 0;
            _xr.EnumerateSwapchainFormats(_session, 0, &formatCount, null);
            var formats = new long[formatCount];
            fixed (long* ptr = formats)
            {
                _xr.EnumerateSwapchainFormats(_session, formatCount, &formatCount, ptr);
            }

            // Prefer B8G8R8A8_UNorm so sRGB video samples write without double-gamma.
            if (formats.Contains((long)Format.B8G8R8A8_UNorm))
            {
                return (Format.B8G8R8A8_UNorm, false);
            }

            if (formats.Contains((long)Format.B8G8R8A8_UNorm_SRgb))
            {
                return (Format.B8G8R8A8_UNorm_SRgb, true);
            }

            if (formats.Contains((long)Format.R8G8B8A8_UNorm))
            {
                return (Format.R8G8B8A8_UNorm, false);
            }

            return (Format.B8G8R8A8_UNorm_SRgb, true);
        }

        private static Instance CreateInstance(XR xr)
        {
            var extensionBytes = Encoding.UTF8.GetBytes(D3D11ExtensionName + "\0");
            fixed (byte* extPtr = extensionBytes)
            {
                var extPtrArray = stackalloc byte*[1];
                extPtrArray[0] = extPtr;

                var appInfo = new ApplicationInfo
                {
                    ApplicationVersion = 1,
                    EngineVersion = 1,
                    ApiVersion = new Version64(1, 0, 0)
                };
                CopyAscii("Japlayer", appInfo.ApplicationName, 128);
                CopyAscii("Japlayer.OpenXr", appInfo.EngineName, 128);

                var createInfo = new InstanceCreateInfo(StructureType.InstanceCreateInfo)
                {
                    ApplicationInfo = appInfo,
                    EnabledExtensionCount = 1,
                    EnabledExtensionNames = extPtrArray
                };

                Instance instance = default;
                CheckResult(xr.CreateInstance(&createInfo, ref instance), "CreateInstance (ensure OpenXR runtime & headset are active)");
                return instance;
            }
        }

        private static bool TryGetD3D11GraphicsRequirements(
            XR xr,
            Instance instance,
            ulong systemId,
            out GraphicsRequirementsD3D11KHR requirements,
            out string? errorDetail)
        {
            requirements = new GraphicsRequirementsD3D11KHR(StructureType.GraphicsRequirementsD3D11Khr);
            errorDetail = null;

            PfnVoidFunction procAddress = default;
            var nameBytes = Encoding.UTF8.GetBytes("xrGetD3D11GraphicsRequirementsKHR\0");
            Result procResult;
            fixed (byte* namePtr = nameBytes)
            {
                procResult = xr.GetInstanceProcAddr(instance, namePtr, ref procAddress);
            }

            var rawHandle = (IntPtr)procAddress.Handle;
            if (procResult != Result.Success || rawHandle == IntPtr.Zero)
            {
                errorDetail = $"GetInstanceProcAddr(xrGetD3D11GraphicsRequirementsKHR) returned {procResult} (handle=0x{rawHandle:X}).";
                return false;
            }

            var getRequirements = (delegate* unmanaged[Stdcall]<Instance, ulong, GraphicsRequirementsD3D11KHR*, Result>)rawHandle;
            fixed (GraphicsRequirementsD3D11KHR* requirementsPtr = &requirements)
            {
                var result = getRequirements(instance, systemId, requirementsPtr);
                if (result != Result.Success)
                {
                    errorDetail = $"xrGetD3D11GraphicsRequirementsKHR returned {result}.";
                    return false;
                }
            }

            return true;
        }

        private void ReadInstanceProperties()
        {
            var properties = new InstanceProperties(StructureType.InstanceProperties);
            if (_xr.GetInstanceProperties(_instance, &properties) == Result.Success)
            {
                RuntimeName = ReadAscii(properties.RuntimeName, 128);
            }
        }

        private void ReadSystemProperties()
        {
            var properties = new SystemProperties(StructureType.SystemProperties);
            if (_xr.GetSystemProperties(_instance, _systemId, &properties) == Result.Success)
            {
                SystemName = ReadAscii(properties.SystemName, 256);
            }
        }

        private static void CopyAscii(string value, byte* destination, int capacity)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var count = Math.Min(bytes.Length, capacity - 1);
            Marshal.Copy(bytes, 0, (IntPtr)destination, count);
            destination[count] = 0;
        }

        private static string ReadAscii(byte* source, int capacity)
        {
            var length = 0;
            while (length < capacity && source[length] != 0)
            {
                length++;
            }
            return Encoding.UTF8.GetString(source, length);
        }

        private static void CheckResult(Result result, string operation)
        {
            if (result != Result.Success)
            {
                throw new InvalidOperationException($"OpenXR {operation} failed: {result}");
            }
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _cancellationSource?.Cancel();
            var threadStopped = true;
            if (_renderThread?.IsAlive == true && Thread.CurrentThread != _renderThread)
            {
                threadStopped = _renderThread.Join(TimeSpan.FromSeconds(3));
            }
            _cancellationSource?.Dispose();
            _cancellationSource = null;

            if (!threadStopped)
            {
                return;
            }

            foreach (var eyeSwapchain in _eyeSwapchains)
            {
                if (eyeSwapchain != null)
                {
                    eyeSwapchain.Dispose();
                    if (eyeSwapchain.Swapchain.Handle != 0)
                    {
                        _xr.DestroySwapchain(eyeSwapchain.Swapchain);
                    }
                }
            }

            _inputMapper?.Dispose();
            _inputMapper = null;

            if (_localSpace.Handle != 0)
            {
                _xr.DestroySpace(_localSpace);
                _localSpace = default;
            }

            if (_session.Handle != 0)
            {
                _xr.DestroySession(_session);
                _session = default;
            }

            if (_instance.Handle != 0)
            {
                _xr.DestroyInstance(_instance);
                _instance = default;
            }

            _xr.Dispose();
        }
    }
}
