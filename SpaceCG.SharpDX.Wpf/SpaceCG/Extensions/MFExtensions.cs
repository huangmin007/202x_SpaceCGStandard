using System;
using SharpDX.MediaFoundation;
using SpaceCG.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows;
using System.IO;
using SharpDX.Direct3D9;
using SharpDX.DXGI;
using SharpDX;
using System.Diagnostics;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.Win32;
using System.Text;
using System.Runtime.InteropServices;
using SpaceCG.Renderer;

namespace SpaceCG.Extensions
{
    /// <summary>
    /// MediaFoundation Extensions
    /// </summary>
    public static class MFExtensions
    {
        /// <summary>
        /// 全局共享的 D3D9Ex 对象，仅用于适配器枚举、索引和 LUID 查询。
        /// </summary>
        /// <remarks>
        /// 该对象由类型自身持有，不应在外部释放。
        /// </remarks>
        internal static readonly Direct3DEx _direct3DEx = new Direct3DEx();


        #region GetAdapterIndex
        /// <summary>
        /// 按适配器 LUID 查找对应的 D3D9 适配器索引。
        /// </summary>
        /// <param name="adapterLuid">适配器 LUID，通常由 DXGI AdapterDescription.Luid 或 D3D9Ex.GetAdapterLuid 获取。</param>
        /// <returns>找到时返回 D3D9 适配器索引；未找到时返回 -1。</returns>
        public static int GetAdapterIndex(long adapterLuid)
        {
            var adapterCount = _direct3DEx.AdapterCount;
            for (var i = 0; i < adapterCount; i++)
            {
                if (_direct3DEx.GetAdapterLuid(i) == adapterLuid) return i;
            }
            return -1;
        }
        /// <summary>
        /// 获取 D3D9 设备所在适配器的索引。
        /// </summary>
        /// <param name="d3d9Device">D3D9 设备。</param>
        /// <returns>设备创建时使用的 AdapterOrdinal。</returns>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="d3d9Device"/> 为 null 或已释放时抛出。
        /// </exception>
        public static int GetAdapterIndex(SharpDX.Direct3D9.Device d3d9Device)
        {
            if (d3d9Device == null || d3d9Device.IsDisposed)
                throw new ArgumentNullException(nameof(d3d9Device));
            return d3d9Device.CreationParameters.AdapterOrdinal;
        }
        /// <summary>
        /// 获取 D3D11 设备所在适配器对应的 D3D9 适配器索引。
        /// </summary>
        /// <param name="d3d11Device">D3D11 设备。</param>
        /// <returns>根据 D3D11 设备 LUID 查找到的 D3D9 适配器索引；未找到时返回 -1。</returns>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="d3d11Device"/> 为 null 或已释放时抛出。
        /// </exception>
        public static int GetAdapterIndex(SharpDX.Direct3D11.Device d3d11Device)
        {
            return GetAdapterIndex(GetAdapterLuid(d3d11Device));
        }
        /// <summary>
        /// 根据适配器选择策略返回 D3D9 适配器索引。
        /// </summary>
        /// <param name="mode">适配器选择策略。</param>
        /// <returns>
        /// 匹配到的适配器索引；未找到指定厂商、默认策略或未知策略时返回 0。
        /// </returns>
        /// <remarks>
        /// <para><see cref="AdapterSelectionMode.Auto"/> 的选择顺序为 NVIDIA → AMD → Intel。</para>
        /// <para>本方法仅按 VendorId 判断，不比较显存大小、性能等级、是否连接显示器等因素。</para>
        /// </remarks>
        public static int GetAdapterIndex(this AdapterSelectionMode mode)
        {
            var adapterCount = _direct3DEx.AdapterCount;
            var adapterDetails = new AdapterDetails[adapterCount];

            for (int i = 0; i < adapterCount; i++)
            {
                var adapterIdentifier = _direct3DEx.GetAdapterIdentifier(i);
                adapterDetails[i] = adapterIdentifier;
                Trace.TraceInformation($"Adapter({i}) DeviceName:{adapterIdentifier.DeviceName} DeviceId:{adapterIdentifier.DeviceId} VendorId:0x{adapterIdentifier.VendorId:X4} ");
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
        #endregion

        #region GetAdapterLuid
        /// <summary>
        /// 获取 D3D9 适配器索引对应的 LUID。
        /// </summary>
        /// <param name="adapterIndex">D3D9 适配器索引。</param>
        /// <returns>该适配器的 LUID。</returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="adapterIndex"/> 小于 0 或大于等于适配器数量时抛出。
        /// </exception>
        public static long GetAdapterLuid(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));
            return _direct3DEx.GetAdapterLuid(adapterIndex);
        }
        /// <summary>
        /// 获取 D3D9 设备所在适配器的 LUID。
        /// </summary>
        /// <param name="d3d9Device">D3D9 设备。</param>
        /// <returns>设备所在适配器的 LUID。</returns>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="d3d9Device"/> 为 null 或已释放时抛出。
        /// </exception>
        public static long GetAdapterLuid(SharpDX.Direct3D9.Device d3d9Device)
        {
            return GetAdapterLuid(GetAdapterIndex(d3d9Device));
        }
        /// <summary>
        /// 获取 D3D11 设备所在适配器的 LUID。
        /// </summary>
        /// <param name="d3d11Device">D3D11 设备。</param>
        /// <returns>DXGI 适配器描述中的 LUID。</returns>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="d3d11Device"/> 为 null 或已释放时抛出。
        /// </exception>
        /// <remarks>
        /// 通过 D3D11.Device → DXGI.Device → DXGI.Adapter 获取 <c>AdapterDescription.Luid</c>。
        /// </remarks>
        public static long GetAdapterLuid(SharpDX.Direct3D11.Device d3d11Device)
        {
            if (d3d11Device == null || d3d11Device.IsDisposed)
                throw new ArgumentNullException(nameof(d3d11Device));

            using (var dxgiDevice = d3d11Device.QueryInterface<SharpDX.DXGI.Device>())
            using (var adapter = dxgiDevice.GetParent<Adapter>())
            {
                return adapter.Description.Luid;
            }
        }
        #endregion

        #region Create D3D Device
        /// <summary>
        /// 根据 D3D9 适配器索引创建窗口模式 D3D9Ex 设备。
        /// </summary>
        /// <param name="adapterIndex">D3D9 适配器索引。</param>
        /// <returns>创建成功的 <see cref="SharpDX.Direct3D9.DeviceEx"/> 实例。</returns>
        /// <remarks>
        /// <para>创建参数启用多线程和 FPU 保留，并使用桌面窗口句柄作为设备窗口。</para>
        /// <para>优先使用硬件顶点处理；失败时回退到软件顶点处理。</para>
        /// <para>返回的 D3D9 设备由调用方负责释放。</para>
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="adapterIndex"/> 越界时抛出。
        /// </exception>
        /// <exception cref="SharpDXException">D3D9 设备创建失败时抛出。</exception>
        /// <exception cref="InvalidOperationException">设备协作级别异常时抛出。</exception>
        public static SharpDX.Direct3D9.DeviceEx CreateD3D9Device(int adapterIndex)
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

        /// <summary>
        /// 根据适配器 LUID 创建 D3D11 设备。
        /// </summary>
        /// <param name="adapterLuid">DXGI 适配器 LUID。</param>
        /// <returns>创建成功的 D3D11 设备。</returns>
        /// <remarks>
        /// <para>设备启用 <see cref="DeviceCreationFlags.BgraSupport"/> 和 <see cref="DeviceCreationFlags.VideoSupport"/>。</para>
        /// <para>依次尝试 11.x、10.x、9.x Feature Level，直到创建成功。</para>
        /// <para>创建成功后会尝试启用多线程保护，返回的 D3D11 设备由调用方负责释放。</para>
        /// </remarks>
        /// <exception cref="ArgumentException">
        /// <paramref name="adapterLuid"/> 小于等于 0 时抛出。
        /// </exception>
        /// <exception cref="InvalidOperationException">没有任何可用 Feature Level 时抛出。</exception>
        public static SharpDX.Direct3D11.Device CreateD3D11Device(long adapterLuid)
        {
            if (adapterLuid <= 0) throw new ArgumentException(nameof(adapterLuid));

            var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
            FeatureLevel[][] levelGroups =
            {
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
            };

            SharpDX.Direct3D11.Device d3d11device = null;

            using (var factory = new Factory4())
            using (var adapter = factory.GetAdapterByLuid(adapterLuid))
            {
                foreach (var levels in levelGroups)
                {
                    try
                    {
                        d3d11device = new SharpDX.Direct3D11.Device(adapter, flags, levels);
                        //d3d11device = new SharpDX.Direct3D11.Device(DriverType.Hardware, flags, levels);
                        break;
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"D3D11 Device feature level {levels[0]} unavailable: {ex.Message}");
                    }
                }

                if (d3d11device == null)
                    throw new InvalidOperationException("无法创建任何可用 feature level 的 D3D11 硬件设备。");

                using (var multithread = d3d11device.QueryInterface<Multithread>())
                {
                    multithread.SetMultithreadProtected(true);
                }
            }

            return d3d11device;
        }
        /// <summary>
        /// 根据 D3D9 适配器索引创建 D3D11 设备。
        /// </summary>
        /// <param name="adapterIndex">D3D9 适配器索引。</param>
        /// <returns>创建成功的 D3D11 设备。</returns>
        /// <remarks>
        /// 先将 D3D9 适配器索引转换为 LUID，再调用 <see cref="CreateD3D11Device(long)"/> 创建设备。
        /// </remarks>
        public static SharpDX.Direct3D11.Device CreateD3D11Device(int adapterIndex)
        {
            if (adapterIndex < 0 && adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            var adapterLuid = GetAdapterLuid(adapterIndex);
            return CreateD3D11Device(adapterLuid);
        }
        #endregion


        /// <summary>从打开后的 MediaEngineEx 获取流属性的值。</summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="engine"></param>
        /// <param name="streamIndex"></param>
        /// <param name="attribute"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        public static bool TryGetStreamAttributeValue<T>(this MediaEngineEx engine, int streamIndex, Guid attribute, out T value)
        {
            value = default;
            if (engine == null || engine.IsDisposed) return false;

            try
            {
                engine.GetStreamAttribute(streamIndex, attribute, out Variant variant);

                try
                {
                    if (variant.Value == null) return false;
                    if (variant.Value is T v)
                    {
                        value = v;
                        return true;
                    }
                    return false;
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref variant);   // 释放 COM 分配的 LPCLSID
                }
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"{nameof(TryGetStreamAttributeValue)} StreamIndex:({streamIndex}) Atttibute:({attribute}) Exception: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 读取 <see cref="VariantElementType.Clsid"/> 类标识符（class ID），型流属性（如 MajorType / Subtype）。
        /// </summary>
        public static bool TryGetStreamAttributeClsid<T>(this MediaEngineEx engine, int streamIndex, Guid attribute, out T clsid)
        {
            clsid = default;
            if (engine == null || engine.IsDisposed) return false;

            try
            {
                engine.GetStreamAttribute(streamIndex, attribute, out Variant variant);
                try
                {
                    var handle = GCHandle.Alloc(variant, GCHandleType.Pinned);   // Variant 是 blittable 结构
                    try
                    {
                        IntPtr ptr = handle.AddrOfPinnedObject();
                        if (Marshal.ReadInt16(ptr) != (int)VariantElementType.Clsid) return false;   /*VT_CLSID*/

                        IntPtr lpClsid = Marshal.ReadIntPtr(ptr, 8);     // PROPVARIANT union 起始，x86/x64 同偏移
                        if (lpClsid == IntPtr.Zero) return false;

                        clsid = (T)Marshal.PtrToStructure(lpClsid, typeof(T));
                        return true;
                    }
                    finally
                    {
                        handle.Free();
                    }
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref variant);   // 释放 COM 分配的 LPCLSID
                }
            }
            catch (SharpDXException)
            {
                return false; // MF_E_ATTRIBUTENOTFOUND 等
            }
        }

        public static string GetGuidFourCC(this Guid guid)
        {
            var byteArray = guid.ToByteArray();
            return Encoding.UTF8.GetString(byteArray, 0, 4);
        }

        #region String Extensions
        /// <summary>
        /// 判断文件名或路径的扩展名是否属于常见视频格式。
        /// </summary>
        /// <param name="fileName">文件名或文件路径。</param>
        /// <returns>属于支持的视频扩展名时返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>扩展名比较忽略大小写。</para>
        /// <para>支持：mp4、mkv、m4v、mov、avi、webm、ts、mts、m2ts、flv、wmv。</para>
        /// <para>本方法只判断扩展名，不验证文件是否存在，也不保证系统解码器一定支持该格式。</para>
        /// </remarks>
        public static bool IsVideoExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".mp4":
                case ".mkv":
                case ".m4v":
                case ".mov":
                case ".avi":
                case ".webm":
                case ".ts":
                case ".mts":
                case ".m2ts":
                case ".flv":
                case ".wmv":
                    return true;
            }

            return false;
        }
        /// <summary>
        /// 判断文件名或路径的扩展名是否属于常见图片格式。
        /// </summary>
        /// <param name="fileName">文件名或文件路径。</param>
        /// <returns>属于支持的图片扩展名时返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>扩展名比较忽略大小写。</para>
        /// <para>支持：jpg、jpeg、png、bmp、webp、gif、tif、tiff、ico、heic、heif。</para>
        /// <para>gif 可能是动画格式，但当前控件路径通常只使用 <c>Frames[0]</c>，即首帧。</para>
        /// </remarks>
        public static bool IsImageExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".jpg":
                case ".jpeg":
                case ".png":
                case ".bmp":
                case ".webp":
                case ".gif":   // 虽然支持动画，但大量还是单帧
                case ".tif":
                case ".tiff":
                case ".ico":
                case ".heic":
                case ".heif":
                    return true;
            }

            return false;
        }        
        /// <summary>
        /// 判断文件名或路径的扩展名是否属于常见音频格式。
        /// </summary>
        /// <param name="fileName">文件名或文件路径。</param>
        /// <returns>属于支持的音频扩展名时返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>扩展名比较忽略大小写。</para>
        /// <para>支持：ape、mp3、wav、aac、ogg、flac、alac。</para>
        /// </remarks>
        public static bool IsAudioExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".ape":
                case ".mp3":
                case ".wav":
                case ".aac":
                case ".ogg":
                case ".flac":
                case ".alac":
                    return true;
            }

            return false;
        }
        #endregion

        #region BitmapSource Extensions
        /// <summary>
        /// 将 <see cref="BitmapSource"/> 保存为本地图片文件。
        /// </summary>
        /// <param name="bitmapSource">要保存的位图源。</param>
        /// <param name="filePath">目标文件路径。</param>
        /// <remarks>
        /// <para>文件扩展名决定使用的编码器：</para>
        /// <para>.jpg / .jpeg 使用 JPEG 编码器，质量为 90；.bmp 使用 BMP 编码器；其它扩展名默认使用 PNG 编码器。</para>
        /// <para>如果目标文件已存在，将被覆盖；调用方需要保证目标目录存在。</para>
        /// </remarks>
        public static void Save(this BitmapSource bitmapSource, string filePath)
        {
            BitmapEncoder encoder;
            switch (Path.GetExtension(filePath).ToLowerInvariant())
            {
                case ".jpg":
                case ".jpeg":
                    encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                    break;

                case ".bmp":
                    encoder = new BmpBitmapEncoder();
                    break;

                default:
                    encoder = new PngBitmapEncoder();
                    break;
            }

            encoder.Frames.Add(BitmapFrame.Create(bitmapSource));
            using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write))
            {
                encoder.Save(fileStream);
            }
        }

        /// <see cref="CreateDesignPlaceholder(int, int, string, string)"/>
        public static ImageSource CreateDesignPlaceholder(string text, string description = null) => CreateDesignPlaceholder(640, 360, text, description);

        /// <summary>
        /// 创建设计器使用的占位图(矢量)。
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="text">占位图底部显示的文本，通常传入控件名称或简短说明。</param>
        /// <param name="description">其它说明或描述信息。</param>
        /// <returns>返回矢量占位图。</returns>
        /// <remarks>
        /// <para>占位图包含深色背景、边框、播放三角形和说明文本。</para>
        /// <para>返回的是矢量 <see cref="DrawingImage"/>，适合设计器中轻量显示和缩放。</para>
        /// <para>文本过长时不会自动换行；如果需要显示较长错误信息，请使用 <see cref="CreateTextBitmap"/>。</para>
        /// </remarks>
        public static ImageSource CreateDesignPlaceholder(int width, int height, string text, string description = null)
        {
            if (string.IsNullOrEmpty(text)) throw new ArgumentNullException(nameof(text));

            if (width <= 0 || height <= 0)
            {
                width = 640;
                height = 360;
            }

            const int triangleWidth = 90;
            const int triangleHeight = 100;

            var centerX = width / 2.0;
            var centerY = height / 2.0;
            var group = new DrawingGroup();

            using (DrawingContext dc = group.Open())
            {
                var pen = new Pen(Brushes.GreenYellow, 2.0);
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xA0, 0x20, 0x20, 0x20)), pen, new Rect(0, 0, width, height));

                // 以画布中心推导三角形包围盒，保证任意尺寸下自动居中
                var left = centerX - triangleWidth / 2.0;
                var top = centerY - triangleHeight / 2.0;
                var triangle = new StreamGeometry();
                using (var g = triangle.Open())
                {
                    g.BeginFigure(new System.Windows.Point(left, top), true, true);
                    g.LineTo(new System.Windows.Point(left, top + triangleHeight), true, true);
                    g.LineTo(new System.Windows.Point(left + triangleWidth, centerY), true, true);
                }
                triangle.Freeze();
                dc.DrawGeometry(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xC0, 0xD3, 0xD3, 0xD3)), pen, triangle);

                var typeface = new Typeface("Segoe UI");
                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 24, Brushes.GreenYellow, 1.0);
                dc.DrawText(formattedText, new System.Windows.Point(8, height - 36));

                if (!string.IsNullOrWhiteSpace(description))
                {
                    var desText = new FormattedText(description, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, Brushes.GreenYellow, 1.0);
                    dc.DrawText(desText, new System.Windows.Point(8, 8));
                }
            }

            group.Freeze();
            return new DrawingImage(group);
        }

        /// <summary>
        /// 创建用于渲染到 D3D9 纹理中的错误提示位图。
        /// </summary>
        /// <param name="width">位图宽度，通常与 D3D9 渲染目标纹理宽度一致。</param>
        /// <param name="height">位图高度，通常与 D3D9 渲染目标纹理高度一致。</param>
        /// <param name="text">要显示的文本，可以包含换行。</param>
        /// <returns>已冻结的 <see cref="PixelFormats.Pbgra32"/> 格式 <see cref="BitmapSource"/>。</returns>
        /// <remarks>
        /// <para>返回的位图可直接传给 <c>RenderBitmapSource</c> 写入 D3D9 RenderTarget 纹理。</para>
        /// <para>文本使用 <see cref="FormattedText"/> 绘制，并设置最大宽高、居中和字符省略，避免长文本被裁剪。</para>
        /// <para>当文本超过可用区域时，尾部会显示省略号。</para>
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="width"/> 或 <paramref name="height"/> 小于等于 0 时抛出。
        /// </exception>
        public static BitmapSource CreateTextBitmap(int width, int height, string text)
        {
            if (width < 1 || height < 1) throw new ArgumentOutOfRangeException("size");
            if (string.IsNullOrEmpty(text)) throw new ArgumentNullException(nameof(text));

            // 1. 用 WPF 画文字到 Pbgra32 位图
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xA0, 0x20, 0x20, 0x20)), new Pen(Brushes.Red, 3.0), new Rect(0, 0, width, height));
                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24.0, Brushes.Red, 1.0);
                formattedText.MaxTextWidth = width - 24;
                formattedText.MaxTextHeight = height - 24;
                formattedText.Trimming = TextTrimming.CharacterEllipsis;
                formattedText.TextAlignment = TextAlignment.Center;

                dc.DrawText(formattedText, new System.Windows.Point(0, 24));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();

            return bitmap;
        }
        #endregion
    }

    /// <summary>
    /// BitmapSource Extensions
    /// </summary>
    public static class BitmapSourceExtensions
    {
        
    }

    public static class D3D9RendererExtensions
    {
        public static void Render(this D3D9Renderer d3d9Renderer, Sample sample)
        {
            using (var mediaBuffer = sample.ConvertToContiguousBuffer())
            {
                var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                try
                {
                    d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { currentLength });
                }
                finally
                {
                    mediaBuffer.Unlock();
                }
            }
        }

        public static void Render(this D3D9Renderer d3d9Renderer, Sample sample, int stride)
        {
            using (var mediaBuffer = sample.ConvertToContiguousBuffer())
            {
                var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                try
                {
                    d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { stride });
                }
                finally
                {
                    mediaBuffer.Unlock();
                }
            }
        }
    }



    public static class MediaFactoryExtensions
    {

        [DllImport("mf.dll", CallingConvention = CallingConvention.StdCall, EntryPoint = "MFCreateSampleGrabberSinkActivate")]
        private unsafe static extern int MFCreateSampleGrabberSinkActivate_(void* param0, void* param1, void* param2);

        public unsafe static void CreateSampleGrabberSinkActivate(MediaType iMFMediaTypeRef, SampleGrabberSinkCallback iMFSampleGrabberSinkCallbackRef, out Activate iActivateOut)
        {
            //_ = IntPtr.Zero;
            IntPtr zero = IntPtr.Zero;
            IntPtr zero2 = IntPtr.Zero;
            IntPtr intPtr = CppObject.ToCallbackPtr<MediaType>(iMFMediaTypeRef);
            Result result = MFCreateSampleGrabberSinkActivate_(param1: (void*)CppObject.ToCallbackPtr<SampleGrabberSinkCallback>(iMFSampleGrabberSinkCallbackRef), param0: (void*)intPtr, param2: &zero2);
            if (zero2 != IntPtr.Zero)
            {
                iActivateOut = new Activate(zero2);
            }
            else
            {
                iActivateOut = null;
            }

            result.CheckError();
        }
    }
}
