using System;
using System.Diagnostics;
using System.Windows;
using SharpDX;
using SharpDX.Direct3D;
using D3D11 = SharpDX.Direct3D11;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 D3D11 设备的媒体渲染基类，负责创建 D3D11 设备及与 D3D9 共享的纹理。
    /// </summary>
    /// <remarks>
    /// <para>继承 <see cref="D3D9MediaElement"/>，渲染链路为 D3D11 纹理 → D3D9 RenderTarget 纹理 → D3DImage。</para>
    /// <para>线程安全：非线程安全，须在 UI 线程（Dispatcher）访问。</para>
    /// </remarks>
    public abstract class D3D11MediaElement : D3D9MediaElement
    {
        private D3D11.Device _d3d11Device;               // D3D11 设备
        private D3D11.Texture2D _d3d11SharedTexture;     // 与 D3D9 RenderTarget 共享的 D3D11 纹理

        /// <summary>当前 D3D11 设备所在适配器的 LUID；未创建设备时为 -1。</summary>
        protected long AdapterLuid { get; private set; } = -1;
        /// <summary>当前 D3D11 设备；未创建或已释放时为 <c>null</c>。</summary>
        protected D3D11.Device D3D11Device => _d3d11Device;
        /// <summary>当前与 D3D9 共享的 D3D11 纹理；未创建或已释放时为 <c>null</c>。</summary>
        protected D3D11.Texture2D D3D11SharedTexture => _d3d11SharedTexture;

        static D3D11MediaElement()
        {
            AdapterSelectionProperty.OverrideMetadata(typeof(D3D11MediaElement), new PropertyMetadata(OnPropertyChangedCallback));
        }
        private static void OnPropertyChangedCallback(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var element = (D3D11MediaElement)d;
            element.AdapterLuid = GetAdapterLuid(element.AdapterIndex);
        }

        /// <summary>初始化 <see cref="D3D11MediaElement"/> 的新实例。</summary>
        public D3D11MediaElement()
        {
        }

        /// <summary>创建或复用 D3D11 设备，并确保对应适配器上的 D3D9 设备已创建。</summary>
        /// <remarks>
        /// <para>已存在 D3D11 设备且适配器 LUID 未变化时直接复用；适配器变化时先释放旧设备和纹理。</para>
        /// <para>内部调用基类 <c>CreateD3D9Device()</c>，保证 D3D9 与 D3D11 设备位于同一适配器。</para>
        /// </remarks>
        protected void CreateD3D11Device()
        {
            var adapterIndex = GetAdapterIndex(AdapterSelection);
            var adapterLuid = GetAdapterLuid(adapterIndex);

            if (_d3d11Device != null && !_d3d11Device.IsDisposed)
            {
                if (adapterLuid == AdapterLuid) return;
            }

            DisposeD3D11Device();

            CreateD3D9Device();
            _d3d11Device = CreateD3D11Device(adapterLuid);
        }
        /// <summary>释放 D3D11 设备及其共享纹理、D3D9 RenderTarget 纹理和设备。</summary>
        /// <remarks>释放顺序：D3D9 纹理/设备 → D3D11 共享纹理 → D3D11 设备，并将适配器 LUID 归零。</remarks>
        protected void DisposeD3D11Device()
        {
            DisposeD3D9Device();
            DisposeD3D11Texture();

            if (_d3d11Device == null) return;            
            try { _d3d11Device?.Dispose(); } finally { _d3d11Device = null; }

            Trace.TraceInformation($"{this.GetType().Name} {nameof(DisposeD3D11Device)}");
        }
        /// <summary>创建或复用 D3D11 共享纹理及对应的 D3D9 RenderTarget 纹理。</summary>
        /// <param name="width">纹理宽度（像素）。</param>
        /// <param name="height">纹理高度（像素）。</param>
        /// <exception cref="InvalidOperationException">D3D11 设备尚未创建或已释放。</exception>
        /// <exception cref="ArgumentOutOfRangeException">宽高无效或超出 D3D9 设备最大纹理尺寸。</exception>
        /// <remarks>
        /// <para>D3D11 纹理使用 B8G8R8A8_UNorm（共享、RenderTarget/ShaderResource），D3D9 侧使用 A8R8G8B8 RenderTarget。</para>
        /// <para>仅当 D3D11 纹理和 D3D9 RenderTarget 尺寸均一致且存在有效共享句柄时复用，否则释放旧纹理后重建。</para>
        /// </remarks>
        protected void CreateD3D11Texture(int width, int height)
        {
            if (_d3d11Device == null || _d3d11Device.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D11.Device 对象。");
            if (width < 1 || height < 1 || width > MaxTextureWidth || height > MaxTextureHeight)
                throw new ArgumentOutOfRangeException("size", $"超出最大纹理尺寸 {MaxTextureWidth}x{MaxTextureHeight} 范围");

            int textureWidth = 0, textureHeight = 0;
            int rtWidth = TextrueWidth, rtHeight = TextrueHeight;
            if (_d3d11SharedTexture != null && !_d3d11SharedTexture.IsDisposed)
            {
                var description = _d3d11SharedTexture.Description;
                textureWidth = description.Width;
                textureHeight = description.Height;
            }
            if (textureWidth == width && rtWidth == width &&
                textureHeight == height && rtHeight == height && SharedHandle > 0) return;

            DisposeD3D11Texture();

            // 创建 D3D11 共享纹理
            var desc = new D3D11.Texture2DDescription
            {
                Width = width,
                Height = height,
                Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = D3D11.ResourceUsage.Default,
                BindFlags = D3D11.BindFlags.RenderTarget | D3D11.BindFlags.ShaderResource,
                CpuAccessFlags = D3D11.CpuAccessFlags.None,
                OptionFlags = D3D11.ResourceOptionFlags.Shared,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            };
            _d3d11SharedTexture = new D3D11.Texture2D(_d3d11Device, desc);

            // 获取 D3D11 纹理的共享句柄，供 D3D9 侧打开同一共享纹理
            IntPtr sharedHandle = IntPtr.Zero;
            using (var dxgiResource = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                sharedHandle = dxgiResource.SharedHandle;
            }
            Trace.TraceInformation($"{this.GetType().Name} {nameof(CreateD3D11Texture)} SharedHanlde:0x{sharedHandle.ToInt64():X8} TextureSize:{width}x{height}");

            // 创建 D3D9 RenderTarget 纹理
            CreateD3D9Texture(width, height, ref sharedHandle);
        }
        /// <summary>释放 D3D9 RenderTarget 纹理和 D3D11 共享纹理。</summary>
        /// <remarks>释放顺序：先 D3D9 纹理，再 D3D11 共享纹理。</remarks>
        protected void DisposeD3D11Texture()
        {
            DisposeD3D9Texture();

            if (_d3d11SharedTexture == null) return;
            try { _d3d11SharedTexture?.Dispose(); } finally { _d3d11SharedTexture = null; }
            Trace.TraceInformation($"{this.GetType().Name} {nameof(DisposeD3D11Texture)}");
        }

        #region Static Method
        /// <summary>根据适配器 LUID 创建 D3D11 设备。</summary>
        /// <param name="adapterLuid">DXGI 适配器 LUID。</param>
        /// <returns>创建成功的 D3D11 设备。</returns>
        /// <remarks>
        /// <para>通过 DXGI <c>Factory4.GetAdapterByLuid</c> 按 LUID 定位适配器，并启用
        /// <see cref="DeviceCreationFlags.BgraSupport"/> 和 <see cref="DeviceCreationFlags.VideoSupport"/>。</para>
        /// <para>按 11.1/11.0 → 10.1/10.0 → 9.3/9.2/9.1 分组尝试 Feature Level，直到创建成功。</para>
        /// <para>创建成功后会启用多线程保护；返回的 D3D11 设备由调用方负责释放。</para>
        /// </remarks>
        /// <exception cref="ArgumentException"><paramref name="adapterLuid"/> 小于等于 0 时抛出。</exception>
        /// <exception cref="InvalidOperationException">没有任何可用 Feature Level 时抛出。</exception>
        /// <exception cref="SharpDXException">DXGI 工厂或适配器获取失败时抛出。</exception>
        internal static D3D11.Device CreateD3D11Device(long adapterLuid)
        {
            if (adapterLuid <= 0) throw new ArgumentException(nameof(adapterLuid));

            var flags = D3D11.DeviceCreationFlags.BgraSupport | D3D11.DeviceCreationFlags.VideoSupport;
            FeatureLevel[][] levelGroups =
            {
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
            };

            D3D11.Device d3d11device = null;

            using (var factory = new SharpDX.DXGI.Factory4())
            using (var adapter = factory.GetAdapterByLuid(adapterLuid))
            {
                foreach (var levels in levelGroups)
                {
                    try
                    {
                        d3d11device = new D3D11.Device(adapter, flags, levels);
                        break;
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"D3D11 Device feature level {levels[0]} unavailable: {ex.Message}");
                    }
                }

                if (d3d11device == null)
                    throw new InvalidOperationException("无法创建任何可用 feature level 的 D3D11 硬件设备。");

                using (var multithread = d3d11device.QueryInterface<D3D11.Multithread>())
                {
                    multithread.SetMultithreadProtected(true);
                }
            }

            return d3d11device;
        }
        #endregion
    }

}
