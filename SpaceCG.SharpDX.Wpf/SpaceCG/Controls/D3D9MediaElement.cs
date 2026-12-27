using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using SharpDX;
using SharpDX.Direct3D9;
using D3D9 = SharpDX.Direct3D9;
using D3D11 = SharpDX.Direct3D11;
using SharpDX.MediaFoundation;
using SharpDX.Mathematics.Interop;
using SpaceCG.Extensions;
using SharpDX.Multimedia;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 D3D9Ex RenderTarget 纹理和 WPF <see cref="D3DImage"/> 的媒体渲染基类。
    /// </summary>
    /// <remarks>线程安全：非线程安全，须在 UI 线程（Dispatcher）访问和更新。</remarks>
    public abstract class D3D9MediaElement : Image
    {
        /// <summary>全局共享的 D3D9Ex 对象，仅用于适配器枚举、索引和 LUID 查询。</summary>
        /// <remarks>进程生命周期内持有，不主动 Dispose；各控件只释放自己的 DeviceEx/Texture/Surface。</remarks>
        static readonly Direct3DEx _direct3DEx = new Direct3DEx();

        #region DependencyProperty.Register
        /// <summary>标识 <see cref="AdapterSelection"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AdapterSelectionProperty = DependencyProperty.Register(nameof(AdapterSelection), typeof(AdapterSelectionMode), typeof(D3D9MediaElement),
            new PropertyMetadata(AdapterSelectionMode.Default, null,
            (d, bv) =>
            {
                var mode = (AdapterSelectionMode)bv;
                return Enum.IsDefined(typeof(AdapterSelectionMode), mode) ? mode : AdapterSelectionMode.Default;
            }));
        /// <summary>获取或设置 D3D 适配器选择策略。</summary>
        /// <remarks>该属性会在下一次打开媒体源或创建 D3D 设备时使用；运行时单独修改不会立即重建设备。</remarks>
        public AdapterSelectionMode AdapterSelection
        {
            get => (AdapterSelectionMode)GetValue(AdapterSelectionProperty);
            set => SetValue(AdapterSelectionProperty, value);
        }
        #endregion

        #region private
        private readonly D3DImage _d3dImage;
        private Int32Rect _dirtyRect = Int32Rect.Empty;

        private DeviceEx _d3d9DeviceEx;
        private Texture _d3d9RTTexture;
        private Surface _d3d9RTSurface;

        // 共享纹理句柄；<= 0 表示非共享
        private long _sharedHandle;
        private int _maxTextureWidth;
        private int _maxTextureHeight;
        #endregion

        #region protected
        /// <summary>当前 D3D9Ex 设备；尚未创建或已释放时为 <c>null</c>。</summary>
        protected DeviceEx D3D9DeviceEx => _d3d9DeviceEx;
        /// <summary>当前 RenderTarget Surface；尚未创建或已释放时为 <c>null</c>。</summary>
        protected Surface D3D9RTSurface => _d3d9RTSurface;
        /// <summary>当前 RenderTarget 纹理使用的共享句柄，小于等于 0 时表示非共享纹理。</summary>
        /// <remarks>小于 0 时，表示纹理未创建或已释放；等于 0 时，表示纹理为非共享纹理；大于 0 时，表示纹理为共享纹理。</remarks>
        protected long SharedHandle => _sharedHandle;
        /// <summary>D3D9 设备支持的最大纹理宽度。</summary>
        protected int MaxTextureWidth => _maxTextureWidth;
        /// <summary>D3D9 设备支持的最大纹理高度。</summary>
        protected int MaxTextureHeight => _maxTextureHeight;

        /// <summary>D3D9 RenderTarget 纹理宽度。</summary>
        protected int RenderTargetWidth => _dirtyRect.Width;
        /// <summary>D3D9 RenderTarget 纹理高度。</summary>
        protected int RenderTargetHeight => _dirtyRect.Height;

        protected Int32Rect DirtyRect => _dirtyRect;
        #endregion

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
            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            this.Source = _d3dImage;
            this.Loaded += D3D9MediaElement_Loaded;
            this.Unloaded += D3D9MediaElement_Unloaded;
        }

        private void D3D9MediaElement_Loaded(object sender, RoutedEventArgs e) { OnLoaded(e); }
        private void D3D9MediaElement_Unloaded(object sender, RoutedEventArgs e) { OnUnloaded(e); }
        /// <summary>D3DImage 前台缓冲可用状态变化时重新设置后台缓冲。</summary>
        /// <remarks>前台缓冲丢失后，原有纹理仍然有效；恢复可用时重新绑定同一个 D3D9 RenderTarget Surface。</remarks>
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
            if (!DesignerProperties.GetIsInDesignMode(this))
            {
                CreateD3D9Device();
            }
        }
        /// <summary>控件从元素树移除后调用；释放 RenderTarget 纹理、D3D9Ex 设备并解绑 D3DImage 后台缓冲。</summary>
        /// <remarks>子类重写时建议先停止自身渲染线程/媒体，再调用 <c>base.OnUnloaded(e)</c>。</remarks>
        protected virtual void OnUnloaded(RoutedEventArgs e) 
        {
            DisposeD3D9Device();
            SetBackBuffer(IntPtr.Zero);
        }

        #region UpdateDisplay/SetBackBuffer/BeginInvokeOnUIThread
        /// <summary>刷新渲染显示 </summary>
        /// <remarks>没有脏矩形或前台缓冲不可用时直接返回；若 Source 被外部改掉，会强制切回 D3DImage。</remarks>
        protected void UpdateDisplay()
        {
            if (_dirtyRect == Int32Rect.Empty || !_d3dImage.IsFrontBufferAvailable) return;

            _d3dImage.Lock();
            try
            {
                _d3dImage.AddDirtyRect(_dirtyRect);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(D3D9MediaElement)} D3DImage.AddDirtyRect Exception: {ex.Message}");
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
        private void SetBackBuffer(IntPtr backBuffer)
        {
            _d3dImage.Lock();
            try
            {
                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBuffer);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(D3D9MediaElement)} D3DImage.SetBackBuffer Exception: {ex.Message}");
            }
            finally
            {
                _d3dImage.Unlock();
            }
        }
        /// <summary>将回调切换到 UI 线程执行；已在 UI 线程时同步执行。</summary>
        /// <remarks>使用 BeginInvoke，避免 MF 回调线程或渲染线程阻塞等待 UI 线程。</remarks>
        protected void BeginInvokeOnUIThread(Action callback)
        {
            if (this.Dispatcher.CheckAccess())
                callback.Invoke();
            else
                this.Dispatcher.BeginInvoke(callback);
        }
        #endregion


        #region CreateD3D9Device/DisposeD3D9Device/CreateRenderTexture/DisposeRenderTexture
        /// <summary>创建 D3D9Ex 设备，适配器未变化时复用现有设备。</summary>
        protected void CreateD3D9Device()
        {
            int adapterIndex = GetAdapterIndex(AdapterSelection);
            if (_d3d9DeviceEx != null && !_d3d9DeviceEx.IsDisposed)
            {
                var d3d9AdapterIndex = _d3d9DeviceEx.CreationParameters.AdapterOrdinal;
                if (adapterIndex == d3d9AdapterIndex) return;
            }

            DisposeD3D9Device();

            _d3d9DeviceEx = CreateD3D9DeviceEx(adapterIndex);
            _maxTextureWidth = _d3d9DeviceEx.Capabilities.MaxTextureWidth;
            _maxTextureHeight = _d3d9DeviceEx.Capabilities.MaxTextureHeight;
            Trace.TraceInformation($"{this.GetType().Name} {nameof(CreateD3D9Device)} Adapter={adapterIndex}, MaxTextureSize:{_maxTextureWidth}x{_maxTextureHeight}");
        }
        /// <summary>释放 D3D9Ex 设备及其 RenderTarget 纹理。</summary>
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
        protected void CreateD3D9Texture(int width, int height)
        {
            if (_d3d9DeviceEx == null || _d3d9DeviceEx.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D9.Device 对象。");
            if (width < 1 || height < 1 || width > _maxTextureWidth || height > _maxTextureHeight)
                throw new ArgumentOutOfRangeException("width/height", $"超出最大纹理尺寸 {_maxTextureWidth}x{_maxTextureHeight} 范围。");

            if (_d3d9RTSurface != null && !_d3d9RTSurface.IsDisposed)
            {
                if (RenderTargetWidth == width && RenderTargetHeight == height && _sharedHandle <= 0) return;
            }

            DisposeD3D9Texture();

            _d3d9RTTexture = new Texture(_d3d9DeviceEx, width, height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
            _d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0);

            SetBackBuffer(_d3d9RTSurface.NativePointer);

            _sharedHandle = 0;
            _dirtyRect = new Int32Rect(0, 0, width, height);

            Trace.TraceInformation($"{this.GetType().Name} {nameof(CreateD3D9Texture)} TextureSize:{width}x{height}");
        }
        /// <summary>使用已有共享句柄创建 D3D9 RenderTarget 纹理。</summary>
        /// <param name="width">纹理宽度（像素）。</param>
        /// <param name="height">纹理高度（像素）。</param>
        /// <param name="sharedHandle">共享纹理句柄；创建后更新为实际句柄。</param>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放。</exception>
        /// <exception cref="ArgumentOutOfRangeException">宽高超出设备支持的最大纹理尺寸。</exception>
        /// <exception cref="ArgumentNullException"><paramref name="sharedHandle"/> 为空句柄。</exception>
        protected void CreateD3D9Texture(int width, int height, ref IntPtr sharedHandle)
        {
            if (_d3d9DeviceEx == null || _d3d9DeviceEx.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D9.Device 对象。");
            if (width < 1 || height < 1 || width > _maxTextureWidth || height > _maxTextureHeight)
                throw new ArgumentOutOfRangeException("size", $"超出最大纹理尺寸 {_maxTextureWidth}x{_maxTextureHeight} 范围");
            if (sharedHandle == IntPtr.Zero) throw new ArgumentNullException(nameof(sharedHandle));

            if (_d3d9RTSurface != null && !_d3d9RTSurface.IsDisposed)
            {
                if (RenderTargetWidth == width && RenderTargetHeight == height && _sharedHandle == sharedHandle.ToInt64()) return;
            }

            DisposeD3D9Texture();

            _d3d9RTTexture = new Texture(_d3d9DeviceEx, width, height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default, ref sharedHandle);
            _d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0);

            SetBackBuffer(_d3d9RTSurface.NativePointer);

            _sharedHandle = sharedHandle.ToInt64();
            _dirtyRect = new Int32Rect(0, 0, width, height);

            Trace.TraceInformation($"{this.GetType().Name} {nameof(CreateD3D9Texture)} SharedHandle:0x{_sharedHandle:X8} TextureSize:{width}x{height}");
        }
        /// <summary>释放 D3D9 RenderTarget 纹理。</summary>
        /// <remarks>不主动 SetBackBuffer(IntPtr.Zero)，以保留旧画面直到新纹理绑定完成。</remarks>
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
        /// <param name="width">目标纹理宽度（像素）；小于 1 时使用现纹理宽度，实际宽度仍无效时使用 1024。默认值为 0，使用使用现纹理宽度。</param>
        /// <param name="height">目标纹理高度（像素）；小于 1 时使用现纹理高度，实际高度仍无效时使用 1024。默认值为 0，使用使用现纹理高度。</param>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">最终纹理尺寸超出 D3D9 设备支持的最大纹理尺寸时抛出。</exception>
        public void RenderColor(System.Windows.Media.Color color, int width = 0, int height = 0)
        {
            var d3d9Device = _d3d9DeviceEx;
            if (d3d9Device == null || d3d9Device.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 D3D9.Device 对象。");
            
            if (width < 1)
            {
                width = RenderTargetWidth < 1 ? 1024 : RenderTargetWidth;
            }
            if (height < 1)
            {
                height = RenderTargetHeight < 1 ? 1024 : RenderTargetHeight;
            }

            // 尺寸不一致时就需要重新创建纹理，不关心是否是 sharedHandle 创建的纹理
            if (width != RenderTargetWidth || height != RenderTargetHeight)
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

        /// <summary>将冻结的 <see cref="BitmapSource"/> 像素写入 D3D9 RenderTarget 纹理并显示。</summary>
        /// <param name="bitmapSource">要渲染的位图源，必须是已冻结对象，且尺寸不能超过 D3D9 设备支持的最大纹理尺寸。</param>
        /// <exception cref="ArgumentNullException"><paramref name="bitmapSource"/> 为 <c>null</c> 时抛出。</exception>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">位图尺寸无效或超过设备最大纹理尺寸时抛出。</exception>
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
            if (width != RenderTargetWidth || height != RenderTargetHeight)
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
            using (var offscreenSurface = Surface.CreateOffscreenPlainEx(d3d9Device, width, height, Format.A8R8G8B8, Pool.SystemMemory, Usage.None))
            {
                var lockRect = offscreenSurface.LockRectangle(LockFlags.None);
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
        public BitmapSource CaptureCurrentFrame()
        {
            var d3d9Device = _d3d9DeviceEx;
            var d3d9RTSurface = _d3d9RTSurface;
            if (d3d9Device == null || d3d9Device.IsDisposed) return null;
            if (d3d9RTSurface == null || d3d9RTSurface.IsDisposed) return null;

            var width = RenderTargetWidth;
            var height = RenderTargetHeight;
            if (width < 1 || height < 1) return null;

            using (var offscreenSurface = Surface.CreateOffscreenPlainEx(d3d9Device, width, height, Format.A8R8G8B8, Pool.SystemMemory, Usage.None))
            {
                d3d9Device.GetRenderTargetData(d3d9RTSurface, offscreenSurface);   // RT → sysmem，同步等待
                var lockRect = offscreenSurface.LockRectangle(LockFlags.ReadOnly);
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
        /// <remarks>调用方需要保证目标目录存在；已存在的同名文件会被覆盖。</remarks>
        public bool SaveCurrentFrame(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentNullException(nameof(fileName));

            var d3d9Device = _d3d9DeviceEx;
            var d3d9RTSurface = _d3d9RTSurface;
            if (d3d9Device == null || d3d9Device.IsDisposed) return false;
            if (d3d9RTSurface == null || d3d9RTSurface.IsDisposed) return false;

            var width = RenderTargetWidth;
            var height = RenderTargetHeight;
            if (width < 1 || height < 1) return false;

            var imageFormat = ImageFileFormat.Png;
            var fileExtension = System.IO.Path.GetExtension(fileName).TrimStart('.');
            if (Enum.TryParse(fileExtension, true, out ImageFileFormat format) && Enum.IsDefined(typeof(ImageFileFormat), format))
            {
                imageFormat = (format == ImageFileFormat.Tga || format == ImageFileFormat.Ppm) ? ImageFileFormat.Png : format;  // ToFile 不支持几种保存格式
            }
            else
            {
                imageFormat = fileExtension.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ? ImageFileFormat.Jpg : ImageFileFormat.Png;
            }

            using (var offscreenSurface = Surface.CreateOffscreenPlainEx(d3d9Device, width, height, Format.A8R8G8B8, Pool.SystemMemory, Usage.None))
            {
                try
                {
                    d3d9Device.GetRenderTargetData(d3d9RTSurface, offscreenSurface);
                    Surface.ToFile(offscreenSurface, fileName, imageFormat);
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
        /// <returns>该适配器的 LUID。</returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="adapterIndex"/> 小于 0 或大于等于适配器数量时抛出。
        /// </exception>
        protected static long GetAdapterLuid(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));
            return _direct3DEx.GetAdapterLuid(adapterIndex);
        }
        /// <summary>根据适配器选择策略返回 D3D9 适配器索引。</summary>
        /// <param name="mode">适配器选择策略。</param>
        /// <returns> 匹配到的适配器索引；未找到指定厂商、默认策略或未知策略时返回 0。</returns>
        /// <remarks>
        /// <para><see cref="AdapterSelectionMode.Auto"/> 的选择顺序为 NVIDIA → AMD → Intel。</para>
        /// <para>本方法仅按 VendorId 判断，不比较显存大小、性能等级、是否连接显示器等因素。</para>
        /// </remarks>
        protected static int GetAdapterIndex(AdapterSelectionMode mode)
        {
            var adapterCount = _direct3DEx.AdapterCount;
            var adapterDetails = new AdapterDetails[adapterCount];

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
        /// <exception cref="SharpDXException">D3D9 设备创建失败时抛出。</exception>
        /// <exception cref="InvalidOperationException">设备协作级别异常时抛出。</exception>
        protected static DeviceEx CreateD3D9DeviceEx(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            var flags = CreateFlags.Multithreaded | CreateFlags.FpuPreserve;
            var displayMode = _direct3DEx.GetAdapterDisplayMode(adapterIndex);

            var parameters = new SharpDX.Direct3D9.PresentParameters
            {
                Windowed = true,
                DeviceWindowHandle = NativeMethods.GetDesktopWindow(),
                SwapEffect = SharpDX.Direct3D9.SwapEffect.Discard,
                PresentFlags = SharpDX.Direct3D9.PresentFlags.Video,
                PresentationInterval = PresentInterval.Immediate,
                EnableAutoDepthStencil = false,
                BackBufferCount = 1,
                BackBufferWidth = displayMode.Width,
                BackBufferHeight = displayMode.Height,
                BackBufferFormat = displayMode.Format,
            };

            SharpDX.Direct3D9.DeviceEx d3d9Device;
            try
            {
                d3d9Device = new DeviceEx(_direct3DEx, adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.HardwareVertexProcessing, parameters);
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"D3D9 Device hardware vertex processing unavailable: {ex.Message}");
                d3d9Device = new DeviceEx(_direct3DEx, adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.SoftwareVertexProcessing, parameters);
            }

            //var state = d3d9Device.CheckDeviceState(parameters.DeviceWindowHandle);            
            return d3d9Device;
        }
        #endregion
    }

    public abstract class D3D11MediaElement : D3D9MediaElement
    {
        //private D3D11.Device _d3d11Device;

        public D3D11MediaElement() 
        { 

        }
    }

    /// <summary>基于 Media Foundation 的媒体播放控件基类。</summary>
    /// <remarks>
    /// <para>线程安全：非线程安全，须在 UI 线程访问。</para>
    /// <para>本类只提供属性和状态重置基础能力；具体播放行为由子类实现
    /// <see cref="UpdateDesignModePreview"/> 与 <see cref="OpenMediaSource"/>。</para>
    /// </remarks>
    public abstract class MFMediaElement : D3D9MediaElement
    {
        #region DependencyProperty.Register
        /// <summary>标识 <see cref="MFSource"/> 依赖属性。</summary>
        /// <remarks>控件已加载时，源变化会立即重新打开媒体；设计模式下会显示设计预览。 </remarks>
        public static readonly DependencyProperty MFSourceProperty = DependencyProperty.Register(nameof(MFSource), typeof(Uri), typeof(MFMediaElement), new PropertyMetadata(null, (d, e) =>
        {
            var mediaElement = (MFMediaElement)d;
            if (DesignerProperties.GetIsInDesignMode(mediaElement))
            {
                mediaElement.UpdateDesignModePreview();
                return;
            }
            if (mediaElement.IsLoaded) mediaElement.OpenMediaSource();
        }));
        /// <summary>获取或设置媒体源。</summary>
        public Uri MFSource
        {
            get => (Uri)GetValue(MFSourceProperty);
            set => SetValue(MFSourceProperty, value);
        }

        /// <summary>标识 <see cref="AutoPlay"/> 依赖属性。</summary>
        public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(true));
        /// <summary>获取或设置媒体加载完成后是否自动播放。默认值为 <c>true</c>。</summary>
        /// <remarks>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public bool AutoPlay
        {
            get => (bool)GetValue(AutoPlayProperty);
            set => SetValue(AutoPlayProperty, value);
        }
        /// <summary>标识 <see cref="Loop"/> 依赖属性。</summary>
        public static readonly DependencyProperty LoopProperty = DependencyProperty.Register(nameof(Loop), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(true));
        /// <summary>获取或设置是否循环播放。</summary>
        /// <remarks>默认值为 <c>true</c>。循环播放时 MediaEngine 通常不会发送 <see cref="MediaEngineEvent.Ended"/> 事件。</remarks>
        public bool Loop
        {
            get => (bool)GetValue(LoopProperty);
            set => SetValue(LoopProperty, value);
        }
        /// <summary>标识 <see cref="Muted"/> 依赖属性。</summary>
        public static readonly DependencyProperty MutedProperty = DependencyProperty.Register(nameof(Muted), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="PlaybackRate"/> 依赖属性。</summary>
        public static readonly DependencyProperty PlaybackRateProperty = DependencyProperty.Register(nameof(PlaybackRate), typeof(double), typeof(MFMediaElement), new PropertyMetadata(1.0, null, (d, bv) => Math.Max(-3.0, Math.Min(3.0, (double)bv))));
        /// <summary>获取或设置播放速率。</summary>
        /// <remarks>
        /// <para>默认值为 1.0，有效范围为 -3.0~3.0。</para>
        /// <para>负值表示倒放，但是否真正支持倒放取决于媒体格式和系统解码器。</para>
        /// </remarks>
        public double PlaybackRate
        {
            get => (double)GetValue(PlaybackRateProperty);
            set => SetValue(PlaybackRateProperty, value);
        }

        /// <summary>获取或设置媒体是否静音。</summary>
        public bool Muted
        {
            get => (bool)GetValue(MutedProperty);
            set => SetValue(MutedProperty, value);
        }
        /// <summary>标识 <see cref="Volume"/> 依赖属性。</summary>
        public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register(nameof(Volume), typeof(double), typeof(MFMediaElement), new PropertyMetadata(1.0, null, (d, bv) => Math.Max(0.0, Math.Min(1.0, (double)bv))));
        /// <summary>获取或设置媒体音量。</summary>
        /// <remarks>有效范围为 0.0~1.0；赋值时会被自动限制到该范围内。</remarks>
        public double Volume
        {
            get => (double)GetValue(VolumeProperty);
            set => SetValue(VolumeProperty, value);
        }
        /// <summary>标识 <see cref="Balance"/> 依赖属性。</summary>
        public static readonly DependencyProperty BalanceProperty = DependencyProperty.Register(nameof(Balance), typeof(double), typeof(MFMediaElement), new PropertyMetadata(0.0, null, (d, bv) => Math.Max(-1.0, Math.Min(1.0, (double)bv))));
        /// <summary>获取或设置左右声道平衡。</summary>
        /// <remarks>-1 表示左声道满、右声道静音；1 表示右声道满、左声道静音；0 表示均衡。</remarks>
        public double Balance
        {
            get => (double)GetValue(BalanceProperty);
            set => SetValue(BalanceProperty, value);
        }        
        /// <summary>标识 <see cref="AudioEndpointId"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioEndpointIdProperty = DependencyProperty.Register(nameof(AudioEndpointId), typeof(string), typeof(MFMediaElement), new PropertyMetadata(string.Empty));
        /// <summary>获取或设置音频输出设备端点 ID，例如："{0.0.0.00000000}.{0e7d34d4-a4d6-4628-8f21-0949cb3c5c60}"（整串，含前缀，不能截断）。</summary>
        /// <remarks>默认值：<see cref="string.Empty"/> 恢复系统默认音频端点；只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public string AudioEndpointId
        {
            get => (string)GetValue(AudioEndpointIdProperty);
            set => SetValue(AudioEndpointIdProperty, value);
        }
        /// <summary>标识 <see cref="AudioEndpointRole"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioEndpointRoleProperty = DependencyProperty.Register(nameof(AudioEndpointRole), typeof(AudioEndpointRole), typeof(MFMediaElement), new PropertyMetadata(AudioEndpointRole.Multimedia));
        /// <summary>获取或设置音频设备终端角色。默认值为 <see cref="AudioEndpointRole.Multimedia"/>。 </summary>
        /// <remarks>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public AudioEndpointRole AudioEndpointRole
        {
            get => (AudioEndpointRole)GetValue(AudioEndpointRoleProperty);
            set => SetValue(AudioEndpointRoleProperty, value);
        }
        /// <summary>标识 <see cref="AudioStreamCategory"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioStreamCategoryProperty = DependencyProperty.Register(nameof(AudioStreamCategory), typeof(AudioStreamCategory), typeof(MFMediaElement), new PropertyMetadata(AudioStreamCategory.Movie));
        /// <summary>获取或设置音频流类别。默认值为 <see cref="AudioStreamCategory.Movie"/></summary>
        /// <remarks>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public AudioStreamCategory AudioStreamCategory
        {
            get => (AudioStreamCategory)GetValue(AudioStreamCategoryProperty);
            set => SetValue(AudioStreamCategoryProperty, value);
        }
        #endregion

        #region DependencyProperty.RegisterReadOnly
        private static readonly DependencyPropertyKey IsEndedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsEnded), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="IsEnded"/> 只读依赖属性 </summary>
        public static readonly DependencyProperty IsEndedProperty = IsEndedPropertyKey.DependencyProperty;
        /// <summary>获取播放是否已到达媒体末尾。</summary>
        /// <remarks>循环播放时通常不会变为 <c>true</c>；重置或未打开媒体时为 <c>true</c>。</remarks>
        public bool IsEnded
        {
            get => (bool)GetValue(IsEndedProperty);
            protected set => SetValue(IsEndedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPausedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPaused), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="IsPaused"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsPausedProperty = IsPausedPropertyKey.DependencyProperty;
        /// <summary>获取媒体是否处于暂停状态。</summary>
        /// <remarks>未开始播放、暂停、停止或播放结束时通常为 <c>true</c>。</remarks>
        public bool IsPaused
        {
            get => (bool)GetValue(IsPausedProperty);
            protected set => SetValue(IsPausedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPlayingPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPlaying), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="IsPlaying"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsPlayingProperty = IsPlayingPropertyKey.DependencyProperty;
        /// <summary>获取媒体是否正在播放。</summary>
        public bool IsPlaying
        {
            get => (bool)GetValue(IsPlayingProperty);
            protected set => SetValue(IsPlayingPropertyKey, value);
        }
        private static readonly DependencyPropertyKey NumberOfStreamsPropertyKey = DependencyProperty.RegisterReadOnly(nameof(NumberOfStreams), typeof(int), typeof(MFMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="NumberOfStreams"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty NumberOfStreamsProperty = NumberOfStreamsPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体中的流数量。</summary>
        public int NumberOfStreams
        {
            get => (int)GetValue(NumberOfStreamsProperty);
            protected set => SetValue(NumberOfStreamsPropertyKey, value);
        }

        private static readonly DependencyPropertyKey HasVideoPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasVideo), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasVideo"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasVideoProperty = HasVideoPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否包含视频流。</summary>
        /// <remarks>仅在 <see cref="MediaEngineEvent.LoadedMetadata"/> 后能较准确确定。</remarks>
        public bool HasVideo
        {
            get => (bool)GetValue(HasVideoProperty);
            protected set => SetValue(HasVideoPropertyKey, value);
        }
        private static readonly DependencyPropertyKey HasAudioPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasAudio), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasAudio"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasAudioProperty = HasAudioPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否包含音频流。</summary>
        /// <remarks>仅在 <see cref="MediaEngineEvent.LoadedMetadata"/> 后能较准确确定。</remarks>
        public bool HasAudio
        {
            get => (bool)GetValue(HasAudioProperty);
            protected set => SetValue(HasAudioPropertyKey, value);
        }
        private static readonly DependencyPropertyKey CurrentTimePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CurrentTime), typeof(TimeSpan), typeof(MFMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary>标识 <see cref="CurrentTime"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CurrentTimeProperty = CurrentTimePropertyKey.DependencyProperty;
        /// <summary>获取当前播放位置。</summary>
        public TimeSpan CurrentTime
        {
            get => (TimeSpan)GetValue(CurrentTimeProperty);
            protected set => SetValue(CurrentTimePropertyKey, value);
        }
        private static readonly DependencyPropertyKey DurationPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Duration), typeof(TimeSpan), typeof(MFMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary>标识 <see cref="Duration"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty DurationProperty = DurationPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体时长。</summary>
        /// <remarks>元数据未加载或时长无效时为 <see cref="TimeSpan.Zero"/>。</remarks>
        public TimeSpan Duration
        {
            get => (TimeSpan)GetValue(DurationProperty);
            protected set => SetValue(DurationPropertyKey, value);
        }

        private static readonly DependencyPropertyKey PixelWidthPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelWidth), typeof(int), typeof(MFMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="PixelWidth"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty PixelWidthProperty = PixelWidthPropertyKey.DependencyProperty;
        /// <summary>获取媒体源或图片的像素宽度。</summary>
        public int PixelWidth
        {
            get => (int)GetValue(PixelWidthProperty);
            protected set => SetValue(PixelWidthPropertyKey, value);
        }
        private static readonly DependencyPropertyKey PixelHeightPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelHeight), typeof(int), typeof(MFMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="PixelHeight"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty PixelHeightProperty = PixelHeightPropertyKey.DependencyProperty;
        /// <summary>获取媒体源或图片的像素高度。</summary>
        public int PixelHeight
        {
            get => (int)GetValue(PixelHeightProperty);
            protected set => SetValue(PixelHeightPropertyKey, value);
        }        
        private static readonly DependencyPropertyKey FrameRatePropertyKey = DependencyProperty.RegisterReadOnly(nameof(FrameRate), typeof(double), typeof(MFMediaElement), new PropertyMetadata(0.0));
        /// <summary>标识 <see cref="FrameRate"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty FrameRateProperty = FrameRatePropertyKey.DependencyProperty;
        /// <summary>获取当前视频流的帧率。</summary>
        /// <remarks>无视频流或无法获取帧率时为 0。</remarks>
        public double FrameRate
        {
            get => (double)GetValue(FrameRateProperty);
            protected set => SetValue(FrameRatePropertyKey, value);
        }
        private static readonly DependencyPropertyKey VideoAvgBitratePropertyKey = DependencyProperty.RegisterReadOnly(nameof(VideoAvgBitrate), typeof(int), typeof(MFMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="VideoAvgBitrate"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty VideoAvgBitrateProperty = VideoAvgBitratePropertyKey.DependencyProperty;
        /// <summary>获取当前视频流的平均码率(bit/s)。</summary>
        /// <remarks>无视频流或无法获取平均码时为 0。</remarks>
        public int VideoAvgBitrate
        {
            get => (int)GetValue(VideoAvgBitrateProperty);
            protected set => SetValue(VideoAvgBitratePropertyKey, value);
        }

        private static readonly DependencyPropertyKey AudioChannelsPropertyKey = DependencyProperty.RegisterReadOnly(nameof(AudioChannels), typeof(int), typeof(MFMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="AudioChannels"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty AudioChannelsProperty = AudioChannelsPropertyKey.DependencyProperty;
        /// <summary>获取当前音频流的通道数。无音频流时通道数为 0。</summary>
        public int AudioChannels
        {
            get => (int)GetValue(AudioChannelsProperty);
            protected set => SetValue(AudioChannelsPropertyKey, value);
        }
        private static readonly DependencyPropertyKey AudioBitsPerSamplePropertyKey = DependencyProperty.RegisterReadOnly(nameof(AudioBitsPerSample), typeof(int), typeof(MFMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="AudioBitsPerSample"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty AudioBitsPerSampleProperty = AudioBitsPerSamplePropertyKey.DependencyProperty;
        /// <summary>获取当前音频流的每样本位数（位深），无音频流时为 0。</summary>
        public int AudioBitsPerSample
        {
            get => (int)GetValue(AudioBitsPerSampleProperty);
            protected set => SetValue(AudioBitsPerSamplePropertyKey, value);
        }
        private static readonly DependencyPropertyKey AudioSampleRatePropertyKey = DependencyProperty.RegisterReadOnly(nameof(AudioSampleRate), typeof(int), typeof(MFMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="AudioSampleRate"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty AudioSampleRateProperty = AudioSampleRatePropertyKey.DependencyProperty;
        /// <summary>获取当前音频流的音频采样率(AudioSamplesPerSecond)，单位 Hz，无音频流时为 0。</summary>
        public int AudioSampleRate
        {
            get => (int)GetValue(AudioSampleRateProperty);
            protected set => SetValue(AudioSampleRatePropertyKey, value);
        }

        private static readonly DependencyPropertyKey CanSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanSeek), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="CanSeek"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CanSeekProperty = CanSeekPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否支持定位。</summary>
        public bool CanSeek
        {
            get => (bool)GetValue(CanSeekProperty);
            protected set => SetValue(CanSeekPropertyKey, value);
        }
        private static readonly DependencyPropertyKey CanPausePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanPause), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="CanPause"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CanPauseProperty = CanPausePropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否支持暂停。</summary>
        public bool CanPause
        {
            get => (bool)GetValue(CanPauseProperty);
            protected set => SetValue(CanPausePropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsLiveSourcePropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsLiveSource), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="IsLiveSource"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsLiveSourceProperty = IsLiveSourcePropertyKey.DependencyProperty;
        /// <summary>获取当前媒体源是否为实时源，例如直播流。</summary>
        public bool IsLiveSource
        {
            get => (bool)GetValue(IsLiveSourceProperty);
            protected set => SetValue(IsLiveSourcePropertyKey, value);
        }
        private static readonly DependencyPropertyKey HasSlowSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasSlowSeek), typeof(bool), typeof(MFMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasSlowSeek"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasSlowSeekProperty = HasSlowSeekPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否可能存在慢速定位。</summary>
        /// <remarks>边下边播时，定位到尚未下载的部分可能耗时较长。</remarks>
        public bool HasSlowSeek
        {
            get => (bool)GetValue(HasSlowSeekProperty);
            protected set => SetValue(HasSlowSeekPropertyKey, value);
        }

        private static readonly DependencyPropertyKey ErrorCodePropertyKey = DependencyProperty.RegisterReadOnly(nameof(ErrorCode), typeof(MediaEngineErr), typeof(MFMediaElement), new PropertyMetadata(MediaEngineErr.Noerror));
        /// <summary>标识 <see cref="ErrorCode"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty ErrorCodeProperty = ErrorCodePropertyKey.DependencyProperty;
        /// <summary>获取最近一次 MediaEngine 错误事件对应的错误码。</summary>
        public MediaEngineErr ErrorCode
        {
            get => (MediaEngineErr)GetValue(ErrorCodeProperty);
            protected set => SetValue(ErrorCodePropertyKey, value);
        }
        #endregion

        /// <summary>
        /// 需要重置的只读媒体状态属性 Key 列表
        /// </summary>
        private static readonly DependencyPropertyKey[] MediaStateKeys =
        {
            IsEndedPropertyKey, IsPausedPropertyKey, IsPlayingPropertyKey,
            NumberOfStreamsPropertyKey, HasAudioPropertyKey, HasVideoPropertyKey,
            DurationPropertyKey, CurrentTimePropertyKey,
            CanSeekPropertyKey, CanPausePropertyKey, IsLiveSourcePropertyKey, HasSlowSeekPropertyKey,
            FrameRatePropertyKey, PixelWidthPropertyKey, PixelHeightPropertyKey, VideoAvgBitratePropertyKey,
            AudioChannelsPropertyKey, AudioSampleRatePropertyKey, AudioBitsPerSamplePropertyKey,
            ErrorCodePropertyKey,
        };

        static MFMediaElement()
        {
            MediaManager.Startup();
            if (Application.Current != null)
            {
                Application.Current.Exit += (s, e) => { MediaManager.Shutdown(); };
            }
            else
            {
                AppDomain.CurrentDomain.ProcessExit += (s, e) => { MediaManager.Shutdown(); };
            }

            var audioDevices = AudioEndpointEnumerator.GetRenderEndpoints(AudioDeviceState.Active);
            for (var i = 0; i < audioDevices.Count; i++)
                Trace.TraceInformation($"AudioDevice({i}) {audioDevices[i]}");
        }

        /// <summary>将所有只读依赖属性状态重置为默认状态。</summary>
        /// <remarks>按各依赖属性 DefaultMetadata.DefaultValue 重置</remarks>
        protected virtual void ResetMediaState()
        {
            //var forType = typeof(MFMediaElement);
            for (var i = 0; i < MediaStateKeys.Length; i++)
            {
                var key = MediaStateKeys[i];
                var property = key.DependencyProperty;
                SetValue(key, property.DefaultMetadata.DefaultValue);
                //SetValue(key, property.GetMetadata(forType).DefaultValue);
            }
        }

        /// <summary>设计模式下根据 <see cref="MFSource"/> 显示轻量预览。</summary>
        /// <remarks>图片显示首帧；视频尝试创建 MediaEngine 并解码一帧。文件不存在或为音频时显示占位图。</remarks>
        protected abstract void UpdateDesignModePreview();

        /// <summary>打开当前 <see cref="MFSource"/>。</summary>
        protected abstract void OpenMediaSource();
    }
}
