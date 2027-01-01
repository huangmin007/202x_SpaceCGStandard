using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using SharpDX;
using D3D9 = SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SpaceCG.Extensions;

namespace SpaceCG.Controls
{
    /// <summary>D3D 适配器选择模式。</summary>
    public enum AdapterSelectionMode
    {
        /// <summary>使用默认适配器，即适配器索引 0。</summary>
        Default,

        /// <summary>自动选择适配器，优先级为 NVIDIA → AMD → Intel。</summary>
        Auto,

        /// <summary>优先选择 NVIDIA 适配器，未找到时回退到适配器 0。</summary>
        NVIDIA,

        /// <summary>优先选择 AMD 适配器，未找到时回退到适配器 0。</summary>
        AMD,

        /// <summary>优先选择 Intel 适配器，未找到时回退到适配器 0。</summary>
        Intel,
    }

    /// <summary>
    /// 基于 D3D9Ex RenderTarget 纹理和 WPF <see cref="D3DImage"/> 的通用 D3D9 渲染基类。
    /// </summary>
    /// <remarks>
    /// <para>线程安全：非线程安全，须在 UI 线程（Dispatcher）访问和更新。</para>
    /// <para>子类通过 <see cref="D3D9DeviceEx"/>、<see cref="D3D9RTSurface"/> 等受保护成员完成渲染。</para>
    /// </remarks>
    public abstract class D3D9MediaElement : Image
    {
        /// <summary>全局共享的 D3D9Ex 对象，仅用于适配器枚举、索引和 LUID 查询。</summary>
        /// <remarks>进程生命周期内持有，不主动 Dispose；各控件只释放自己的 DeviceEx/Texture/Surface。</remarks>
        static readonly D3D9.Direct3DEx _direct3DEx = new D3D9.Direct3DEx();

        #region DependencyProperty.Register
        /// <summary>标识 <see cref="AdapterSelection"/> 依赖属性。</summary>
        /// <remarks>非法枚举值会被强制回退为 <see cref="AdapterSelectionMode.Default"/>；变更时立即重新计算 <see cref="AdapterIndex"/>。</remarks>
        public static readonly DependencyProperty AdapterSelectionProperty = DependencyProperty.Register(nameof(AdapterSelection), typeof(AdapterSelectionMode), typeof(D3D9MediaElement), new PropertyMetadata(AdapterSelectionMode.Default, 
        (d, e) =>
        {
            var element = (D3D9MediaElement)d;
            var mode = (AdapterSelectionMode)e.NewValue;
            element.AdapterIndex = GetAdapterIndex(mode);
        },
        (d, bv) =>
        {
            var mode = (AdapterSelectionMode)bv;
            return Enum.IsDefined(typeof(AdapterSelectionMode), mode) ? mode : AdapterSelectionMode.Default;
        }));
        /// <summary>获取或设置 D3D 适配器选择策略。</summary>
        /// <remarks>
        /// <para>变更时会立即更新 <see cref="AdapterIndex"/>，但不会立即重建设备；新索引在下次创建 D3D9 设备时生效。</para>
        /// <para>该属性会在下一次打开媒体源或创建 D3D 设备时使用。</para>
        /// </remarks>
        public AdapterSelectionMode AdapterSelection
        {
            get => (AdapterSelectionMode)GetValue(AdapterSelectionProperty);
            set => SetValue(AdapterSelectionProperty, value);
        }
        #endregion

        #region private
        private readonly D3DImage _d3dImage;
        private Int32Rect _dirtyRect = Int32Rect.Empty;   // 待提交给 D3DImage 的脏矩形；Empty 表示当前无有效帧

        private D3D9.DeviceEx _d3d9DeviceEx;              // D3D9Ex 设备
        private D3D9.Texture _d3d9RTTexture;              // RenderTarget 纹理
        private D3D9.Surface _d3d9RTSurface;              // RenderTarget 纹理的 mip 0 Surface，绑定为 D3DImage 后台缓冲

        // 共享纹理句柄；小于 0 表示纹理未创建/已释放，等于 0 表示非共享纹理，大于 0 表示共享纹理
        private long _sharedHandle;
        private int _maxTextureWidth;
        private int _maxTextureHeight;
        #endregion

        #region protected
        protected internal readonly object D3D9Lock = new object();

        /// <summary>当前 D3D9Ex 设备；尚未创建或已释放时为 <c>null</c>。</summary>
        protected D3D9.DeviceEx D3D9DeviceEx => _d3d9DeviceEx;
        /// <summary>当前 RenderTarget Surface；尚未创建或已释放时为 <c>null</c>。</summary>
        protected D3D9.Surface D3D9RTSurface => _d3d9RTSurface;

        /// <summary>当前 RenderTarget 纹理使用的共享句柄，小于等于 0 时表示非共享纹理。</summary>
        /// <remarks>小于 0 时，表示纹理未创建或已释放；等于 0 时，表示纹理为非共享纹理；大于 0 时，表示纹理为共享纹理。</remarks>
        protected long SharedHandle => _sharedHandle;

        /// <summary>D3D9 设备支持的最大纹理宽度；设备未创建或已释放时为 0。</summary>
        protected int MaxTextureWidth => _maxTextureWidth;
        /// <summary>D3D9 设备支持的最大纹理高度；设备未创建或已释放时为 0。</summary>
        protected int MaxTextureHeight => _maxTextureHeight;

        /// <summary>当前 D3D9 RenderTarget 纹理宽度（像素）；无有效纹理时为 0。</summary>
        protected int TextrueWidth => _dirtyRect.Width;
        /// <summary>当前 D3D9 RenderTarget 纹理高度（像素）；无有效纹理时为 0。</summary>
        protected int TextrueHeight => _dirtyRect.Height;

        /// <summary>待提交给 D3DImage 的脏矩形；无有效帧时为 <see cref="Int32Rect.Empty"/>。</summary>
        protected Int32Rect DirtyRect => _dirtyRect;

        /// <summary>当前选择/使用的 D3D9 适配器索引；尚未计算时为 -1。</summary>
        protected int AdapterIndex { get; private set; } = -1;
        #endregion

        /// <summary>类型初始化：枚举并记录系统 D3D9 适配器信息（用于调试日志）。</summary>
        static D3D9MediaElement()
        {
            var adapterCount = _direct3DEx.AdapterCount;
            for (int i = 0; i < adapterCount; i++)
            {
                var adapterIdentifier = _direct3DEx.GetAdapterIdentifier(i);
                Trace.TraceInformation($"Adapter({i}) DeviceName:{adapterIdentifier.DeviceName} DeviceId:{adapterIdentifier.DeviceId} VendorId:0x{adapterIdentifier.VendorId:X4} ");
            }
        }

        /// <summary>初始化 <see cref="D3D9MediaElement"/> 的新实例。</summary>
        public D3D9MediaElement()
        {
            AdapterIndex = GetAdapterIndex(AdapterSelection);

            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            this.Source = _d3dImage;
            this.Loaded += D3D9MediaElement_Loaded;
            this.Unloaded += D3D9MediaElement_Unloaded;
        }

        private void D3D9MediaElement_Loaded(object sender, RoutedEventArgs e) { OnLoaded(e); }
        private void D3D9MediaElement_Unloaded(object sender, RoutedEventArgs e) { OnUnloaded(e); }
        /// <summary>D3DImage 前台缓冲可用状态变化时重新设置后台缓冲。</summary>
        /// <remarks>前台缓冲丢失后，原有纹理仍然有效；恢复可用时重新绑定同一个 D3D9 RenderTarget Surface 并再次提交脏矩形刷新画面。</remarks>
        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceWarning($"{this.GetType().Name} D3DImage IsFrontBufferAvailable:{_d3dImage.IsFrontBufferAvailable} Changed.");

            if (_dirtyRect == Int32Rect.Empty) return;
            if (!_d3dImage.IsFrontBufferAvailable) return;
            if (_d3d9RTSurface == null || _d3d9RTSurface.IsDisposed) return;

            SetBackBuffer(_d3d9RTSurface.NativePointer);
            UpdateDisplay();
        }
        /// <summary>控件加载到元素树后调用；设计模式下跳过，否则创建 D3D9Ex 设备。</summary>
        /// <remarks>子类重写时必须调用 <c>base.OnLoaded(e)</c>（或自行确保 <c>CreateD3D9Device()</c> 已执行）。</remarks>
        protected virtual void OnLoaded(RoutedEventArgs e)
        {
            CreateD3D9Device();
        }
        /// <summary>控件从元素树移除后调用；释放 RenderTarget 纹理、D3D9Ex 设备并解绑 D3DImage 后台缓冲。</summary>
        /// <remarks>子类重写时建议先停止自身渲染线程/媒体，再调用 <c>base.OnUnloaded(e)</c>。</remarks>
        protected virtual void OnUnloaded(RoutedEventArgs e) 
        {
            DisposeD3D9Device();
            SetBackBuffer(IntPtr.Zero);
        }

        #region UpdateDisplay/SetBackBuffer/BeginInvokeOnUIThread
        /// <summary>将脏矩形提交给 D3DImage 并刷新显示。</summary>
        /// <remarks>没有脏矩形或前台缓冲不可用时直接返回；若 Source 被外部改掉，会强制切回 D3DImage。</remarks>
        protected void UpdateDisplay()
        {
            if (!_d3dImage.IsFrontBufferAvailable) return;
            if (_d3d9RTSurface == null || _d3d9RTSurface.IsDisposed) return;
            if (_dirtyRect == Int32Rect.Empty || _dirtyRect.Width < 1 || _dirtyRect.Height < 1) return;

            _d3dImage.Lock();
            try
            {
                _d3dImage.AddDirtyRect(_dirtyRect);
                Trace.WriteLine($"Update::{_dirtyRect}");
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{this.GetType().Name} D3DImage.AddDirtyRect Exception: {ex.Message}");
            }
            finally
            {
                _d3dImage.Unlock();
            }
            // 为兼顾画面的无缝切换效果，以及从外部切换了源的情况
            if (Source != _d3dImage) Source = _d3dImage;
        }
        /// <summary>设置 D3DImage 的 IDirect3DSurface9 后台缓冲。</summary>
        /// <param name="backBuffer">D3D9 Surface 指针；传入 <see cref="IntPtr.Zero"/> 可清空后台缓冲。</param>
        /// <remarks>须在 UI 线程调用；内部通过 D3DImage.Lock/Unlock 保护设置过程。</remarks>
        protected void SetBackBuffer(IntPtr backBuffer)
        {
            _d3dImage.Lock();
            try
            {
                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBuffer);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{this.GetType().Name} D3DImage.SetBackBuffer Exception: {ex.Message}");
            }
            finally
            {
                _d3dImage.Unlock();
            }
        }
        /// <summary>将回调切换到 UI 线程执行；已在 UI 线程时同步执行。</summary>
        /// <param name="callback">需要在 UI 线程执行的回调。</param>
        /// <remarks>使用 BeginInvoke，避免 MF 回调线程或渲染线程阻塞等待 UI 线程。</remarks>
        protected void BeginInvokeOnUIThread(Action callback)
        {
            if (this.Dispatcher.CheckAccess())
                callback.Invoke();
            else
                this.Dispatcher.BeginInvoke(callback);
        }
        #endregion


        #region CreateD3D9Device/DisposeD3D9Device/CreateD3D9Texture/DisposeD3D9Texture
        /// <summary>创建 D3D9Ex 设备；当前设备适配器索引未变化时复用现有设备。</summary>
        /// <remarks>使用 <see cref="AdapterIndex"/> 创建设备；适配器变化时先释放旧设备和纹理，创建成功后更新最大纹理尺寸。</remarks>
        protected void CreateD3D9Device()
        {
            if (_d3d9DeviceEx != null && !_d3d9DeviceEx.IsDisposed)
            {
                var d3d9AdapterIndex = _d3d9DeviceEx.CreationParameters.AdapterOrdinal;
                if (d3d9AdapterIndex == AdapterIndex) return;
            }

            DisposeD3D9Device();

            _d3d9DeviceEx = CreateD3D9DeviceEx(AdapterIndex);
            _maxTextureWidth = _d3d9DeviceEx.Capabilities.MaxTextureWidth;
            _maxTextureHeight = _d3d9DeviceEx.Capabilities.MaxTextureHeight;
            Trace.TraceInformation($"{this.GetType().Name} {nameof(CreateD3D9Device)} Adapter={AdapterIndex}, MaxTextureSize:{_maxTextureWidth}x{_maxTextureHeight}");
        }
        /// <summary>释放 D3D9Ex 设备及其 RenderTarget 纹理。</summary>
        /// <remarks>先释放 RenderTarget 纹理并归零最大纹理尺寸，再释放设备；可重复调用。</remarks>
        protected void DisposeD3D9Device()
        {
            DisposeD3D9Texture();

            _maxTextureWidth = 0;
            _maxTextureHeight = 0;
            if (_d3d9DeviceEx == null) return;

            try { _d3d9DeviceEx?.Dispose(); } finally { _d3d9DeviceEx = null; }
            Trace.TraceInformation($"{this.GetType().Name} {nameof(DisposeD3D9Device)}");
        }
        /// <summary>创建 D3D9 RenderTarget 纹理及对应 Surface。</summary>
        /// <param name="width">纹理宽度（像素）。</param>
        /// <param name="height">纹理高度（像素）。</param>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放。</exception>
        /// <exception cref="ArgumentOutOfRangeException">宽高超出设备支持的最大纹理尺寸。</exception>
        /// <remarks>
        /// <para>尺寸与现有非共享 RenderTarget 纹理一致时直接复用；若当前为共享纹理则会重建为非共享纹理。</para>
        /// <para>创建成功后设置脏矩形为整帧大小，并调用 <c>SetBackBuffer</c> 绑定 D3DImage 后台缓冲。</para>
        /// </remarks>
        protected void CreateD3D9Texture(int width, int height)
        {
            if (_d3d9DeviceEx == null || _d3d9DeviceEx.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D9.Device 对象。");
            if (width < 1 || height < 1 || width > _maxTextureWidth || height > _maxTextureHeight)
                throw new ArgumentOutOfRangeException("width/height", $"超出最大纹理尺寸 {_maxTextureWidth}x{_maxTextureHeight} 范围。");

            if (_d3d9RTSurface != null && !_d3d9RTSurface.IsDisposed)
            {
                if (TextrueWidth == width && TextrueHeight == height && _sharedHandle <= 0) return;
            }

            DisposeD3D9Texture();

            _d3d9RTTexture = new D3D9.Texture(_d3d9DeviceEx, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default);
            _d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0);
            //_d3d9RTSurface = Surface.CreateRenderTargetEx(_d3d9DeviceEx, width, height, D3D9.Format.A8R8G8B8, D3D9.MultisampleType.None, 0, false, D3D9.Usage.None);

            _sharedHandle = 0;
            _dirtyRect = new Int32Rect(0, 0, width, height);
            SetBackBuffer(_d3d9RTSurface.NativePointer);

            Trace.TraceInformation($"{this.GetType().Name} {nameof(CreateD3D9Texture)} TextureSize:{width}x{height}");
        }
        /// <summary>使用已有共享句柄创建 D3D9 RenderTarget 纹理。</summary>
        /// <param name="width">纹理宽度（像素）。</param>
        /// <param name="height">纹理高度（像素）。</param>
        /// <param name="sharedHandle">共享纹理句柄；创建后更新为实际句柄。</param>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放。</exception>
        /// <exception cref="ArgumentOutOfRangeException">宽高超出设备支持的最大纹理尺寸。</exception>
        /// <exception cref="ArgumentNullException"><paramref name="sharedHandle"/> 为空句柄。</exception>
        /// <remarks>
        /// <para>宽高和共享句柄均与当前 RenderTarget 纹理一致时直接复用，否则释放旧纹理后重建。</para>
        /// <para>创建成功后记录共享句柄、设置脏矩形为整帧大小，并调用 <c>SetBackBuffer</c> 绑定 D3DImage 后台缓冲。</para>
        /// </remarks>
        protected void CreateD3D9Texture(int width, int height, ref IntPtr sharedHandle)
        {
            if (_d3d9DeviceEx == null || _d3d9DeviceEx.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D9.Device 对象。");
            if (width < 1 || height < 1 || width > _maxTextureWidth || height > _maxTextureHeight)
                throw new ArgumentOutOfRangeException("size", $"超出最大纹理尺寸 {_maxTextureWidth}x{_maxTextureHeight} 范围");
            if (sharedHandle == IntPtr.Zero) throw new ArgumentNullException(nameof(sharedHandle));

            if (_d3d9RTSurface != null && !_d3d9RTSurface.IsDisposed)
            {
                if (TextrueWidth == width && TextrueHeight == height && _sharedHandle == sharedHandle.ToInt64()) return;
            }

            DisposeD3D9Texture();

            _d3d9RTTexture = new D3D9.Texture(_d3d9DeviceEx, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
            _d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0);
            //_d3d9RTSurface = Surface.CreateRenderTargetEx(_d3d9DeviceEx, width, height, D3D9.Format.A8R8G8B8, D3D9.MultisampleType.None, 0, false, D3D9.Usage.None, ref sharedHandle);
            
            _sharedHandle = sharedHandle.ToInt64();
            _dirtyRect = new Int32Rect(0, 0, width, height);
            SetBackBuffer(_d3d9RTSurface.NativePointer);

            Trace.TraceInformation($"{this.GetType().Name} {nameof(CreateD3D9Texture)} SharedHandle:0x{_sharedHandle:X8} TextureSize:{width}x{height}");
        }
        /// <summary>释放 D3D9 RenderTarget 纹理及对应 Surface。</summary>
        /// <remarks>
        /// <para>清空脏矩形并释放纹理/Surface，不主动调用 SetBackBuffer(IntPtr.Zero)，以保留旧画面直到新纹理绑定完成。</para>
        /// <para>该行为仅适用于紧接着重建纹理的同线程场景；释放 D3D9 设备前应先解绑 D3DImage 后台缓冲。</para>
        /// </remarks>
        protected void DisposeD3D9Texture()
        {
            _dirtyRect = Int32Rect.Empty;
            _sharedHandle = long.MinValue;
            if (_d3d9RTTexture == null && _d3d9RTSurface == null) return;

            try { _d3d9RTSurface?.Dispose(); } finally { _d3d9RTSurface = null; }
            try { _d3d9RTTexture?.Dispose(); } finally { _d3d9RTTexture = null; }
            Trace.TraceInformation($"{this.GetType().Name} {nameof(DisposeD3D9Texture)}");
        }
        #endregion


        #region Public Method
        /// <summary>使用指定颜色填充当前 D3D9 RenderTarget 纹理并刷新显示。</summary>
        /// <param name="color">填充颜色（ARGB）；其 RGB 分量会按 <c>color.A</c> 预乘后写入纹理。</param>
        /// <param name="width">目标纹理宽度（像素）；小于 1 时沿用当前 RenderTarget 宽度，宽度仍无效时使用 1024。默认值为 0，表示沿用当前纹理宽度。</param>
        /// <param name="height">目标纹理高度（像素）；小于 1 时沿用当前 RenderTarget 高度，高度仍无效时使用 1024。默认值为 0，表示沿用当前纹理高度。</param>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">最终纹理尺寸超出 D3D9 设备支持的最大纹理尺寸时抛出。</exception>
        /// <remarks>尺寸与当前 RenderTarget 不一致时会先调用 <c>CreateD3D9Texture</c> 重建纹理；颜色以预乘 Alpha 写入 A8R8G8B8 纹理。</remarks>
        public void RenderColor(System.Windows.Media.Color color, int width = 0, int height = 0)
        {
            var d3d9Device = _d3d9DeviceEx;
            if (d3d9Device == null || d3d9Device.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 D3D9.Device 对象。");
            
            if (width < 1)
            {
                width = TextrueWidth < 1 ? 1024 : TextrueWidth;
            }
            if (height < 1)
            {
                height = TextrueHeight < 1 ? 1024 : TextrueHeight;
            }

            // 尺寸不一致时就需要重新创建纹理，不关心是否是 sharedHandle 创建的纹理
            if (width != TextrueWidth || height != TextrueHeight)
            {
                CreateD3D9Texture(width, height);
            }

            // 预乘 alpha（premultiplied）
            byte a = color.A;
            byte r = (byte)((color.R * a + 127) / 255.0);
            byte g = (byte)((color.G * a + 127) / 255.0);
            byte b = (byte)((color.B * a + 127) / 255.0);

            d3d9Device.ColorFill(_d3d9RTSurface, new RawColorBGRA(b, g, r, a));
            UpdateDisplay();
        }

        /// <summary>将 <see cref="BitmapSource"/> 像素写入 D3D9 RenderTarget 纹理并显示。</summary>
        /// <param name="bitmapSource">要渲染的位图源；建议为已冻结对象，尺寸不能超过 D3D9 设备支持的最大纹理尺寸。</param>
        /// <exception cref="ArgumentNullException"><paramref name="bitmapSource"/> 为 <c>null</c> 时抛出。</exception>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">位图尺寸无效或超过设备最大纹理尺寸时抛出。</exception>
        /// <remarks>
        /// <para>非 <see cref="PixelFormats.Pbgra32"/> 格式会自动转换为 Pbgra32；尺寸变化时先重建 RenderTarget 纹理。</para>
        /// <para>每次调用会临时创建 Pool.SystemMemory 离屏 Surface 接收位图像素，再通过 UpdateSurface 拷贝到 RenderTarget。</para>
        /// </remarks>
        public void RenderBitmapSource(BitmapSource bitmapSource)
        {
            if (bitmapSource == null) throw new ArgumentNullException(nameof(bitmapSource));
            var d3d9Device = _d3d9DeviceEx;
            if (d3d9Device == null || d3d9Device.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 D3D9.Device 对象。");

            var width = bitmapSource.PixelWidth;
            var height = bitmapSource.PixelHeight;
            if (width < 1 || height < 1 || width > _maxTextureWidth || height > _maxTextureHeight)
                throw new ArgumentOutOfRangeException(nameof(bitmapSource), $"图像源尺寸超出纹理渲染的尺寸 {_maxTextureWidth}x{_maxTextureHeight}");
            
            // 尺寸不一致时就需要重新创建纹理，不关心是否是 sharedHandle 创建的纹理
            if (width != TextrueWidth || height != TextrueHeight)
            {
                CreateD3D9Texture(width, height);
            }

            var source = bitmapSource;
            if (source.Format != PixelFormats.Pbgra32)
            {
                var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
                converted.Freeze();
                source = converted;
            }

            // 临时可锁 surface 接 WIC 像素（SystemMemory 可 Lock）                    
            using (var offscreenSurface = D3D9.Surface.CreateOffscreenPlainEx(d3d9Device, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None))
            {
                var lockRect = offscreenSurface.LockRectangle(D3D9.LockFlags.None);
                try
                {
                    source.CopyPixels(Int32Rect.Empty, lockRect.DataPointer, lockRect.Pitch * height, lockRect.Pitch);
                }
                finally
                {
                    offscreenSurface.UnlockRectangle();
                }

                // 拷进 RenderTarget 后台缓冲（符合 D3DImage 要求）
                d3d9Device.UpdateSurface(offscreenSurface, _d3d9RTSurface);
            }

            UpdateDisplay();
        }

        /// <summary>从当前 D3D9 RenderTarget 捕获一帧，并转换为冻结的 <see cref="BitmapSource"/>。</summary>
        /// <returns>捕获成功时返回冻结位图；无有效纹理或转换失败时返回 <c>null</c>。</returns>
        /// <remarks>
        /// <para>该方法须在 UI 线程调用；通过 GetRenderTargetData 同步读取 GPU 数据，建议避免高频调用。</para>
        /// <para>返回位图为 A8R8G8B8 内存布局对应的 Pbgra32 格式。</para>
        /// </remarks>
        public BitmapSource CaptureCurrentFrame()
        {
            var d3d9Device = _d3d9DeviceEx;
            var d3d9RTSurface = _d3d9RTSurface;
            if (d3d9Device == null || d3d9Device.IsDisposed) return null;
            if (d3d9RTSurface == null || d3d9RTSurface.IsDisposed) return null;

            var width = TextrueWidth;
            var height = TextrueHeight;
            if (width < 1 || height < 1) return null;

            using (var offscreenSurface = D3D9.Surface.CreateOffscreenPlainEx(d3d9Device, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None))
            {
                d3d9Device.GetRenderTargetData(d3d9RTSurface, offscreenSurface);   // RT → sysmem，同步等待
                var lockRect = offscreenSurface.LockRectangle(D3D9.LockFlags.ReadOnly);
                try
                {
                    var bitmapSource = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, lockRect.DataPointer, lockRect.Pitch * height, lockRect.Pitch);
                    bitmapSource.Freeze();
                    return bitmapSource;
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{this.GetType().Name} {nameof(CaptureCurrentFrame)} Exception: {ex.Message}");
                    return null;
                }
                finally
                {
                    offscreenSurface.UnlockRectangle();
                }
            }
        }

        /// <summary>将当前 D3D9 RenderTarget 保存为本地图片文件。</summary>
        /// <param name="fileName">目标文件路径。文件扩展名用于推断保存格式；无法识别或格式不支持时默认使用 PNG。</param>
        /// <returns>保存成功返回 <c>true</c>；当前纹理无效或保存失败返回 <c>false</c>。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="fileName"/> 为 <c>null</c>、空字符串或空白时抛出。</exception>
        /// <remarks>
        /// <para>扩展名映射：jpg 对应 Jpg，jpeg 对应 Jpg，tga/ppm 回退为 Png，其余无法识别的扩展名默认 Png。</para>
        /// <para>通过 GetRenderTargetData 读取帧后调用 Surface.ToFile 保存；调用方需保证目标目录存在，同名文件会被覆盖。</para>
        /// </remarks>
        public bool SaveCurrentFrame(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentNullException(nameof(fileName));

            var d3d9Device = _d3d9DeviceEx;
            var d3d9RTSurface = _d3d9RTSurface;
            if (d3d9Device == null || d3d9Device.IsDisposed) return false;
            if (d3d9RTSurface == null || d3d9RTSurface.IsDisposed) return false;

            var width = TextrueWidth;
            var height = TextrueHeight;
            if (width < 1 || height < 1) return false;

            var imageFormat = D3D9.ImageFileFormat.Png;
            var fileExtension = System.IO.Path.GetExtension(fileName).TrimStart('.');
            if (Enum.TryParse(fileExtension, true, out D3D9.ImageFileFormat format) && Enum.IsDefined(typeof(D3D9.ImageFileFormat), format))
            {
                imageFormat = (format == D3D9.ImageFileFormat.Tga || format == D3D9.ImageFileFormat.Ppm) ? D3D9.ImageFileFormat.Png : format;  // ToFile 不支持几种保存格式
            }
            else
            {
                imageFormat = fileExtension.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ? D3D9.ImageFileFormat.Jpg : D3D9.ImageFileFormat.Png;
            }

            using (var offscreenSurface = D3D9.Surface.CreateOffscreenPlainEx(d3d9Device, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None))
            {
                try
                {
                    d3d9Device.GetRenderTargetData(d3d9RTSurface, offscreenSurface);
                    D3D9.Surface.ToFile(offscreenSurface, fileName, imageFormat);
                    return true;
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{this.GetType().Name} {nameof(SaveCurrentFrame)} Exception: {ex.Message}");
                    return false;
                }
            }
        }
        #endregion

        #region Static Method
        /// <summary>获取 D3D9 适配器索引对应的 LUID。</summary>
        /// <param name="adapterIndex">D3D9 适配器索引。</param>
        /// <returns>该适配器的 LUID，用于与 DXGI/D3D11 适配器匹配。</returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="adapterIndex"/> 小于 0 或大于等于适配器数量时抛出。
        /// </exception>
        protected internal static long GetAdapterLuid(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));
            return _direct3DEx.GetAdapterLuid(adapterIndex);
        }
        /// <summary>根据适配器选择策略返回 D3D9 适配器索引。</summary>
        /// <param name="mode">适配器选择策略。</param>
        /// <returns> 匹配到的适配器索引；未找到指定厂商、默认策略或未知策略时返回 0。</returns>
        /// <remarks>
        /// <para><see cref="AdapterSelectionMode.Auto"/> 的选择顺序为 NVIDIA → AMD → Intel；指定厂商未匹配时回退到 0。</para>
        /// <para><see cref="AdapterSelectionMode.Default"/> 直接返回 0；未知枚举值同样返回 0。</para>
        /// <para>本方法仅按 VendorId 判断，不比较显存大小、性能等级、是否连接显示器等因素。</para>
        /// </remarks>
        protected internal static int GetAdapterIndex(AdapterSelectionMode mode)
        {
            var adapterCount = _direct3DEx.AdapterCount;
            var adapterDetails = new D3D9.AdapterDetails[adapterCount];

            for (int i = 0; i < adapterCount; i++)
            {
                adapterDetails[i] = _direct3DEx.GetAdapterIdentifier(i);
            }

            switch (mode)
            {
                case AdapterSelectionMode.Default: return 0;

                case AdapterSelectionMode.Auto:
                    for (int i = 0; i < adapterCount; i++)
                        if (adapterDetails[i].VendorId == 0x10DE) return i;   // Nvidia
                    for (int i = 0; i < adapterCount; i++)
                        if (adapterDetails[i].VendorId == 0x1002) return i;   // AMD
                    for (int i = 0; i < adapterCount; i++)
                        if (adapterDetails[i].VendorId == 0x8086) return i;   // Intel
                    return 0;

                case AdapterSelectionMode.NVIDIA:
                    for (int i = 0; i < adapterCount; i++)
                        if (adapterDetails[i].VendorId == 0x10DE) return i;   // Nvidia
                    return 0;

                case AdapterSelectionMode.AMD:
                    for (int i = 0; i < adapterCount; i++)
                        if (adapterDetails[i].VendorId == 0x1002) return i;   // AMD
                    return 0;

                case AdapterSelectionMode.Intel:
                    for (int i = 0; i < adapterCount; i++)
                        if (adapterDetails[i].VendorId == 0x8086) return i;   // Intel
                    return 0;

                default:
                    return 0;
            }
        }
        /// <summary>根据 D3D9 适配器索引创建窗口模式 D3D9Ex 设备。</summary>
        /// <param name="adapterIndex">D3D9 适配器索引。</param>
        /// <returns>创建成功的 <see cref="SharpDX.Direct3D9.DeviceEx"/> 实例。</returns>
        /// <remarks>
        /// <para>创建参数启用多线程和 FPU 保留，并使用桌面窗口句柄作为设备窗口。</para>
        /// <para>优先使用硬件顶点处理；失败时回退到软件顶点处理。</para>
        /// <para>返回的 D3D9 设备由调用方负责释放。</para>
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="adapterIndex"/> 越界时抛出。</exception>
        /// <exception cref="SharpDXException">硬件/软件顶点处理创建设备均失败时抛出。</exception>
        protected internal static D3D9.DeviceEx CreateD3D9DeviceEx(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            var flags = D3D9.CreateFlags.Multithreaded | D3D9.CreateFlags.FpuPreserve;
            var displayMode = _direct3DEx.GetAdapterDisplayMode(adapterIndex);

            var parameters = new D3D9.PresentParameters
            {
                Windowed = true,
                DeviceWindowHandle = NativeMethods.GetDesktopWindow(),
                SwapEffect = D3D9.SwapEffect.Discard,
                PresentFlags = D3D9.PresentFlags.Video,
                PresentationInterval = D3D9.PresentInterval.Immediate,
                EnableAutoDepthStencil = false,
                BackBufferCount = 1,
                BackBufferWidth = displayMode.Width,
                BackBufferHeight = displayMode.Height,
                BackBufferFormat = displayMode.Format,
            };

            D3D9.DeviceEx d3d9Device;
            try
            {
                d3d9Device = new D3D9.DeviceEx(_direct3DEx, adapterIndex, D3D9.DeviceType.Hardware, IntPtr.Zero, flags | D3D9.CreateFlags.HardwareVertexProcessing, parameters);
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"D3D9 Device hardware vertex processing unavailable: {ex.Message}");
                d3d9Device = new D3D9.DeviceEx(_direct3DEx, adapterIndex, D3D9.DeviceType.Hardware, IntPtr.Zero, flags | D3D9.CreateFlags.SoftwareVertexProcessing, parameters);
            }

            return d3d9Device;
        }
        #endregion
    }

}
