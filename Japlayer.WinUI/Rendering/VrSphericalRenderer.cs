#nullable enable
using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Japlayer.Data.Models;
using Japlayer.Helpers;
using Microsoft.UI.Xaml.Controls;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using WinRT;

namespace Japlayer.Rendering
{
    public sealed class VrSphericalRenderer : IDisposable
    {
        private const string VertexShaderResourceName = "Japlayer.Shaders.VrEquirectangularVS.cso";
        private const string PixelShaderResourceName = "Japlayer.Shaders.VrEquirectangularPS.cso";

        [StructLayout(LayoutKind.Sequential)]
        private struct VrConstantBufferData
        {
            public Matrix4x4 ViewRotation;
            public Vector4 TanFovBounds; // x=tanLeft, y=tanRight, z=tanDown, w=tanUp
            public float ArcAngleRadians;
            public float IsFull360;
            public float ConvertSrgbToLinear;
            public float IsFlat2D;
            public Vector2 UvScale;
            public Vector2 UvOffset;
        }

        [ComImport]
        [Guid("63aad0b8-7c24-40ff-85a8-640d944cc325")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISwapChainPanelNative
        {
            [PreserveSig]
            public int SetSwapChain(IntPtr swapChain);
        }

        private ID3D11Device? _device;
        private ID3D11DeviceContext? _deviceContext;
        private ID3D11VertexShader? _vertexShader;
        private ID3D11PixelShader? _pixelShader;
        private ID3D11Buffer? _constantBuffer;
        private ID3D11SamplerState? _samplerState;
        private ID3D11RasterizerState? _rasterizerState;
        private IDXGISwapChain1? _swapChain;
        private ID3D11RenderTargetView? _backBufferRtv;
        private SwapChainPanel? _attachedPanel;
        private int _swapChainWidth;
        private int _swapChainHeight;
        private bool _isDisposed;

        public event EventHandler? DeviceLost;

        /// <summary>
        /// Caller must hold the shared GPU context lock.
        /// </summary>
        public void Initialize(ID3D11Device device, ID3D11DeviceContext deviceContext)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            ReleasePipelineResources();

            _device = device;
            _deviceContext = deviceContext;

            var vertexShaderBytes = LoadEmbeddedResource(VertexShaderResourceName);
            var pixelShaderBytes = LoadEmbeddedResource(PixelShaderResourceName);

            _vertexShader = device.CreateVertexShader(vertexShaderBytes);
            _pixelShader = device.CreatePixelShader(pixelShaderBytes);

            var constantBufferDescription = new BufferDescription(
                (uint)Marshal.SizeOf<VrConstantBufferData>(),
                BindFlags.ConstantBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write);
            _constantBuffer = device.CreateBuffer(constantBufferDescription);

            var samplerDescription = new SamplerDescription(
                Filter.MinMagMipLinear,
                TextureAddressMode.Clamp,
                TextureAddressMode.Clamp,
                TextureAddressMode.Clamp);
            _samplerState = device.CreateSamplerState(samplerDescription);

            var rasterizerDescription = new RasterizerDescription(CullMode.None, FillMode.Solid);
            _rasterizerState = device.CreateRasterizerState(rasterizerDescription);
        }

        /// <summary>
        /// Caller must hold the shared GPU context lock.
        /// </summary>
        public void AttachSwapChainPanel(
            SwapChainPanel panel,
            int pixelWidth,
            int pixelHeight,
            float compositionScaleX = 1.0f,
            float compositionScaleY = 1.0f,
            bool forceRebind = false)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_device == null)
            {
                return;
            }

            var isSamePanel = ReferenceEquals(_attachedPanel, panel);
            _attachedPanel = panel;
            var safeWidth = Math.Max(1, pixelWidth);
            var safeHeight = Math.Max(1, pixelHeight);

            if (_swapChain != null)
            {
                if (safeWidth != _swapChainWidth || safeHeight != _swapChainHeight)
                {
                    ResizeSwapChainInternal(safeWidth, safeHeight);
                }

                ApplyCompositionScale(compositionScaleX, compositionScaleY);

                if (!isSamePanel || forceRebind)
                {
                    BindSwapChainToPanel(panel);
                }
                return;
            }

            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();
            using var factory = adapter.GetParent<IDXGIFactory2>();

            var swapChainDescription = new SwapChainDescription1
            {
                Width = (uint)safeWidth,
                Height = (uint)safeHeight,
                Format = Format.B8G8R8A8_UNorm,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Ignore
            };

            _swapChain = factory.CreateSwapChainForComposition(_device, swapChainDescription);
            _swapChainWidth = safeWidth;
            _swapChainHeight = safeHeight;
            CreateBackBufferRtv();
            ApplyCompositionScale(compositionScaleX, compositionScaleY);
            BindSwapChainToPanel(panel);
        }

        private void ApplyCompositionScale(float compositionScaleX, float compositionScaleY)
        {
            if (_swapChain == null)
            {
                return;
            }

            var safeScaleX = compositionScaleX > 0.01f ? compositionScaleX : 1.0f;
            var safeScaleY = compositionScaleY > 0.01f ? compositionScaleY : 1.0f;
            using var swapChain2 = _swapChain.QueryInterfaceOrNull<IDXGISwapChain2>();
            if (swapChain2 != null)
            {
                var inverseScale = new Matrix3x2(
                    1.0f / safeScaleX, 0.0f,
                    0.0f, 1.0f / safeScaleY,
                    0.0f, 0.0f);
                swapChain2.MatrixTransform = inverseScale;
            }
        }

        /// <summary>
        /// Caller must hold the shared GPU context lock.
        /// </summary>
        public void Resize(int pixelWidth, int pixelHeight)
        {
            if (_isDisposed || _swapChain == null)
            {
                return;
            }

            var safeWidth = Math.Max(1, pixelWidth);
            var safeHeight = Math.Max(1, pixelHeight);
            if (safeWidth == _swapChainWidth && safeHeight == _swapChainHeight)
            {
                return;
            }

            ResizeSwapChainInternal(safeWidth, safeHeight);
        }

        /// <summary>
        /// Caller must hold the shared GPU context lock.
        /// </summary>
        public void RenderToSwapChain(
            ID3D11ShaderResourceView? frameShaderResourceView,
            VrCameraState camera,
            VrFormatSettings formatSettings,
            bool isFlat2D = false,
            int frameWidth = 0,
            int frameHeight = 0)
        {
            if (_isDisposed || _deviceContext == null || _swapChain == null || _backBufferRtv == null)
            {
                return;
            }

            var aspectRatio = _swapChainHeight > 0
                ? (double)_swapChainWidth / _swapChainHeight
                : 16.0 / 9.0;

            var clampedCamera = VrProjectionMath.ClampCamera(camera, formatSettings.ProjectionType);
            var tanFovBounds = CreateSymmetricTanFovBounds(clampedCamera.HorizontalFovDegrees, aspectRatio);
            var viewRotation = VrProjectionMath.CreateViewRotationMatrix(clampedCamera);

            RenderInternal(
                _backBufferRtv,
                _swapChainWidth,
                _swapChainHeight,
                viewRotation,
                tanFovBounds,
                frameShaderResourceView,
                formatSettings,
                convertSrgbToLinear: false,
                isFlat2D: isFlat2D,
                frameWidth: frameWidth,
                frameHeight: frameHeight);

            var presentResult = _swapChain.Present(0, PresentFlags.None);
            if (presentResult.Failure &&
                (presentResult == Vortice.DXGI.ResultCode.DeviceRemoved ||
                 presentResult == Vortice.DXGI.ResultCode.DeviceReset))
            {
                DeviceLost?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// UI-agnostic render entry point usable by OpenXR stereo swapchains (asymmetric FOV + pose).
        /// Caller must hold the shared GPU context lock.
        /// </summary>
        public void RenderToTarget(
            ID3D11RenderTargetView renderTargetView,
            int targetWidth,
            int targetHeight,
            Matrix4x4 viewRotation,
            Vector4 tanFovBounds,
            ID3D11ShaderResourceView? frameShaderResourceView,
            VrFormatSettings formatSettings,
            bool convertSrgbToLinear = false)
        {
            if (_isDisposed || _deviceContext == null)
            {
                return;
            }

            RenderInternal(
                renderTargetView,
                targetWidth,
                targetHeight,
                viewRotation,
                tanFovBounds,
                frameShaderResourceView,
                formatSettings,
                convertSrgbToLinear);
        }

        public static Vector4 CreateSymmetricTanFovBounds(double horizontalFovDegrees, double aspectRatio)
        {
            var halfHorizontalFovRad = (horizontalFovDegrees * Math.PI / 180.0) * 0.5;
            var halfTanHorizontal = (float)Math.Tan(halfHorizontalFovRad);
            var safeAspect = aspectRatio > 0.01 ? (float)aspectRatio : 16f / 9f;
            var halfTanVertical = halfTanHorizontal / safeAspect;
            return new Vector4(-halfTanHorizontal, halfTanHorizontal, -halfTanVertical, halfTanVertical);
        }

        private void RenderInternal(
            ID3D11RenderTargetView renderTargetView,
            int targetWidth,
            int targetHeight,
            Matrix4x4 viewRotation,
            Vector4 tanFovBounds,
            ID3D11ShaderResourceView? frameShaderResourceView,
            VrFormatSettings formatSettings,
            bool convertSrgbToLinear,
            bool isFlat2D = false,
            int frameWidth = 0,
            int frameHeight = 0)
        {
            if (_deviceContext == null ||
                _vertexShader == null ||
                _pixelShader == null ||
                _constantBuffer == null ||
                _samplerState == null ||
                _rasterizerState == null)
            {
                return;
            }

            _deviceContext.OMSetRenderTargets(renderTargetView);
            _deviceContext.ClearRenderTargetView(renderTargetView, new Color4(0f, 0f, 0f, 1f));

            if (frameShaderResourceView == null)
            {
                return;
            }

            var viewport = new Viewport(0, 0, targetWidth, targetHeight, 0f, 1f);
            _deviceContext.RSSetViewport(viewport);
            _deviceContext.RSSetState(_rasterizerState);

            var uvTransform = isFlat2D
                ? VrProjectionMath.ComputeFlatFitTransform(frameWidth, frameHeight, targetWidth, targetHeight)
                : VrProjectionMath.GetUvTransform(formatSettings.StereoLayout, formatSettings.EyeSelection);
            var constants = new VrConstantBufferData
            {
                ViewRotation = viewRotation,
                TanFovBounds = tanFovBounds,
                ArcAngleRadians = VrProjectionMath.GetArcAngleRadians(formatSettings.ProjectionType),
                IsFull360 = formatSettings.ProjectionType == VrProjectionType.Degrees360 ? 1.0f : 0.0f,
                ConvertSrgbToLinear = convertSrgbToLinear ? 1.0f : 0.0f,
                IsFlat2D = isFlat2D ? 1.0f : 0.0f,
                UvScale = uvTransform.Scale,
                UvOffset = uvTransform.Offset
            };

            var mapped = _deviceContext.Map(_constantBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            try
            {
                Marshal.StructureToPtr(constants, mapped.DataPointer, false);
            }
            finally
            {
                _deviceContext.Unmap(_constantBuffer, 0);
            }

            _deviceContext.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _deviceContext.IASetInputLayout(null!);
            _deviceContext.VSSetShader(_vertexShader);
            _deviceContext.PSSetShader(_pixelShader);
            _deviceContext.PSSetConstantBuffer(0, _constantBuffer);
            _deviceContext.PSSetShaderResource(0, frameShaderResourceView);
            _deviceContext.PSSetSampler(0, _samplerState);

            _deviceContext.Draw(3, 0);
            _deviceContext.PSSetShaderResource(0, null!);
            _deviceContext.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        }

        private void ResizeSwapChainInternal(int width, int height)
        {
            if (_swapChain == null || _deviceContext == null)
            {
                return;
            }

            _deviceContext.OMSetRenderTargets((ID3D11RenderTargetView)null!);
            _backBufferRtv?.Dispose();
            _backBufferRtv = null;

            var result = _swapChain.ResizeBuffers(2, (uint)width, (uint)height, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
            if (result.Failure &&
                (result == Vortice.DXGI.ResultCode.DeviceRemoved ||
                 result == Vortice.DXGI.ResultCode.DeviceReset))
            {
                DeviceLost?.Invoke(this, EventArgs.Empty);
                return;
            }

            _swapChainWidth = width;
            _swapChainHeight = height;
            CreateBackBufferRtv();
        }

        private void CreateBackBufferRtv()
        {
            if (_device == null || _swapChain == null)
            {
                return;
            }

            using var backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            _backBufferRtv = _device.CreateRenderTargetView(backBuffer);
        }

        private void BindSwapChainToPanel(SwapChainPanel panel)
        {
            if (_swapChain == null)
            {
                return;
            }

            var panelNative = panel.As<ISwapChainPanelNative>();
            panelNative.SetSwapChain(_swapChain.NativePointer);
        }

        private void ReleaseSwapChain()
        {
            if (_attachedPanel != null)
            {
                try
                {
                    var panelNative = _attachedPanel.As<ISwapChainPanelNative>();
                    panelNative.SetSwapChain(IntPtr.Zero);
                }
                catch
                {
                }
                _attachedPanel = null;
            }

            _backBufferRtv?.Dispose();
            _backBufferRtv = null;
            _swapChain?.Dispose();
            _swapChain = null;
        }

        private void ReleasePipelineResources()
        {
            ReleaseSwapChain();
            _rasterizerState?.Dispose();
            _rasterizerState = null;
            _samplerState?.Dispose();
            _samplerState = null;
            _constantBuffer?.Dispose();
            _constantBuffer = null;
            _pixelShader?.Dispose();
            _pixelShader = null;
            _vertexShader?.Dispose();
            _vertexShader = null;
            _deviceContext = null;
            _device = null;
        }

        private static byte[] LoadEmbeddedResource(string resourceName)
        {
            var assembly = typeof(VrSphericalRenderer).Assembly;
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Embedded shader resource '{resourceName}' was not found.");
            using var memoryStream = new MemoryStream();
            stream.CopyTo(memoryStream);
            return memoryStream.ToArray();
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            ReleasePipelineResources();
        }
    }
}
