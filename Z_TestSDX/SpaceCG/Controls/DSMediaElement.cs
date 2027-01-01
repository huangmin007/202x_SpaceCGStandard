using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using DirectShowLib;
using SharpDX;
using SharpDX.Direct3D9;
using SpaceCG.Extensions;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 DirectShow 
    /// </summary>
    public sealed class DSMediaElement : AVMediaElement
    {
        private FilterGraph __filterGraph;
        private SampleGrabber __sampleGrabber;

        private IGraphBuilder _graphBuilder;
        private IMediaControl _mediaControl;
        private IMediaEventEx _mediaEventEx;
        private IMediaSeeking _mediaSeeking;
        private IMediaPosition _mediaPosition;

        private bool _canGetCurrentPos;

        internal Int32Rect _dirtyRect;
        internal WriteableBitmap _writeableBitmap;

        private HwndSource _hwndSource;
        private const int WM_GRAPHNOTIFY = 0x8001; // WM_APP + 1

        protected override void OnLoaded(RoutedEventArgs e)
        {
            if (DesignerProperties.GetIsInDesignMode(this)) return;

            var window = Window.GetWindow(this);
            var hwnd = new WindowInteropHelper(window).Handle;
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource.AddHook(WndProc);
            CompositionTarget.Rendering += CompositionTarget_Rendering;

            base.OnLoaded(e);
            OpenMediaSource();
        }
        protected override void OnUnloaded(RoutedEventArgs e)
        {
            CompositionTarget.Rendering -= CompositionTarget_Rendering;

            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource.Dispose();
                _hwndSource = null;
            }

            if (_mediaEventEx != null)
            {
                _mediaEventEx.SetNotifyWindow(IntPtr.Zero, 0, IntPtr.Zero);
                _mediaEventEx.SetNotifyFlags(NotifyFlags.NoNotify);
            }

            _graphBuilder = null;
            _mediaControl = null;
            _mediaEventEx = null;
            _mediaSeeking = null;
            _mediaPosition = null;

            if (__filterGraph != null)
            {
                if (__filterGraph is IMediaControl control) control.Stop();
                Marshal.ReleaseComObject(__filterGraph);
                __filterGraph = null;
            }

            if (__sampleGrabber != null)
            {
                Marshal.ReleaseComObject(__sampleGrabber);
                __sampleGrabber = null;
            }

            base.OnUnloaded(e);
        }

        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            UpdateDisplay();
        }

        protected override void OpenMediaSource()
        {
            if (MediaSource == null || string.IsNullOrWhiteSpace(MediaSource.OriginalString)) return;
            if (!MediaSource.IsFile) return;

            var filePath = Path.GetFullPath(MediaSource.LocalPath);
            if (!File.Exists(filePath))
            {
                return;
            }
#if false
            Guid iid = new Guid("FC51A551-D5E7-11D9-AF55-00054E43FF02");
            DirectShowExtensions.DXVA2CreateVideoService(D3D9DeviceEx.NativePointer, ref iid, out IntPtr svcPtr);

            // 3) 枚举模式 GUID，再查该模式的渲染目标格式
            var svc = (IDirectXVideoDecoderService)Marshal.GetObjectForIUnknown(svcPtr);
            svc.GetDecoderDeviceGuids(out uint count, out IntPtr guidsPtr);
            for (int i = 0; i < count; i++)
            {
                Guid g = (Guid)Marshal.PtrToStructure(IntPtr.Add(guidsPtr, i * 16), typeof(Guid));
                svc.GetDecoderRenderTargets(ref g, out uint rtCount, out IntPtr fmtsPtr);
                // fmtsPtr 是 uint 数组，如 0x3231564E -> 'NV12'；最后 FreeCoTaskMem
            }
#endif
            __filterGraph = new FilterGraph();
            _graphBuilder = __filterGraph as IGraphBuilder;
            _mediaControl = __filterGraph as IMediaControl;
            _mediaEventEx = __filterGraph as IMediaEventEx;
            _mediaSeeking = __filterGraph as IMediaSeeking;

            var hr = _graphBuilder.AddSourceFilter(filePath, "Source", out IBaseFilter sourceFilter);
            DsError.ThrowExceptionForHR(hr);

            hr = sourceFilter.EnumPins(out IEnumPins enumPins);
            DsError.ThrowExceptionForHR(hr);
            try
            {
                var pins = new IPin[1];
                var mediaTypes = new AMMediaType[1];
                while (enumPins.Next(1, pins, IntPtr.Zero) == 0)
                {
                    if (pins[0].EnumMediaTypes(out IEnumMediaTypes enumTypes) != 0)
                    {
                        Marshal.ReleaseComObject(pins[0]);
                        continue;
                    }

                    try
                    {
                        while (enumTypes.Next(1, mediaTypes, IntPtr.Zero) == 0)
                        {
                            var majorType = mediaTypes[0].majorType;
                            var formatType = mediaTypes[0].formatType;

                            var subType = mediaTypes[0].subType;

                            Trace.WriteLine($"MajorType:{majorType}({DsToString.MediaTypeToString(majorType)}) SubType:{subType}({DsToString.MediaSubTypeToString(subType)}) FormatType:{formatType}({DsToString.MediaFormatTypeToString(formatType)})");
                            if (majorType == MediaType.Video)
                            {
                                HasVideo = true;
                                if (formatType == FormatType.VideoInfo)
                                {
                                    var info = Marshal.PtrToStructure<VideoInfoHeader>(mediaTypes[0].formatPtr);
                                    VideoWidth = info.BmiHeader.Width;
                                    VideoHeight = Math.Abs(info.BmiHeader.Height);
                                    VideoFrameRate = info.AvgTimePerFrame > 0 ? 10000000.0 / info.AvgTimePerFrame : 0;
                                }
                                else if (formatType == FormatType.VideoInfo2 || formatType == FormatType.Mpeg2Video)
                                {
                                    var info = Marshal.PtrToStructure<VideoInfoHeader2>(mediaTypes[0].formatPtr);
                                    VideoWidth = info.BmiHeader.Width;
                                    VideoHeight = Math.Abs(info.BmiHeader.Height);
                                    VideoFrameRate = info.AvgTimePerFrame > 0 ? 10000000.0 / info.AvgTimePerFrame : 0;
                                }
                            }
                            else if (majorType == MediaType.Audio && formatType == FormatType.WaveEx)
                            {
                                HasAudio = true;
                                var info = Marshal.PtrToStructure<WaveFormatEx>(mediaTypes[0].formatPtr);
                                AudioChannels = info.nChannels;
                                AudioSampleRate = info.nSamplesPerSec;
                                if (info.wFormatTag == 1)
                                {
                                    AudioBitsPerSample = info.wBitsPerSample;
                                }
                                else if ((ushort)info.wFormatTag == 0xFFFE)
                                {
                                    AudioBitsPerSample = mediaTypes[0].formatSize >= 40 ? Marshal.ReadInt16(mediaTypes[0].formatPtr, 18) : info.wBitsPerSample;
                                }
                                else
                                {
                                    AudioBitsPerSample = 0;
                                }
                            }

                            DsUtils.FreeAMMediaType(mediaTypes[0]);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(enumTypes);
                    }

                    Marshal.ReleaseComObject(pins[0]);
                }
            }
            finally
            {
                enumPins.Release();
            }

            Trace.WriteLine($"PixelWidth:{VideoWidth} PixelHeight:{VideoHeight} FrameRate:{VideoFrameRate} AudioChannels:{AudioChannels} AudioSampleRate:{AudioSampleRate} AudioBitsPerSample:{AudioBitsPerSample}");
            var videoPins = new List<IPin>();
            var audioPins = new List<IPin>();
            var outputPins = sourceFilter.GetPins(PinDirection.Output);
            foreach (var pin in outputPins)
            {
                var hasVideo = pin.HasMediaType(MediaType.Video);
                var hasAudio = pin.HasMediaType(MediaType.Audio);

                if (hasVideo) videoPins.Add(pin);
                else if (hasAudio) audioPins.Add(pin);
                else Marshal.ReleaseComObject(pin);
            }

            HasVideo = videoPins.Count > 0;
            HasAudio = audioPins.Count > 0;
            if (!HasVideo)
            {
                throw new Exception("未找到视频流");
            }

            hr = _mediaSeeking.GetCapabilities(out AMSeekingSeekingCapabilities pCapabilities);
            DsError.ThrowExceptionForHR(hr);
            CanSeek = (pCapabilities & AMSeekingSeekingCapabilities.CanSeekAbsolute) == 0;
            var canGetDuration = (pCapabilities & AMSeekingSeekingCapabilities.CanGetDuration) == 0;
            _canGetCurrentPos = (pCapabilities & AMSeekingSeekingCapabilities.CanGetCurrentPos) == 0;

            if (canGetDuration)
            {
                DsError.ThrowExceptionForHR(_mediaSeeking.SetTimeFormat(TimeFormat.MediaTime));
                DsError.ThrowExceptionForHR(_mediaSeeking.GetDuration(out long duration));
                Duration = TimeSpan.FromTicks(duration); // 100ns == 1 tick
            }
            else
            {
                Duration = TimeSpan.Zero;
            }                       

            __sampleGrabber = new SampleGrabber();
            if (__sampleGrabber is IBaseFilter grabberF)
            {
                hr = _graphBuilder.AddFilter(grabberF, "SampleGrabber");
                DsError.ThrowExceptionForHR(hr);

                var grabberIn = grabberF.GetFirstPin(PinDirection.Input);

                var mediaType = new AMMediaType()
                {
                    majorType = MediaType.Video,
                    subType = MediaSubType.RGB32,
                    formatType = FormatType.VideoInfo,
                };

                try
                {
                    if (__sampleGrabber is ISampleGrabber _grabber)
                    {
                        hr = _grabber.SetMediaType(mediaType);
                        DsError.ThrowExceptionForHR(hr);

                        hr = _graphBuilder.Connect(videoPins[0], grabberIn);
                        DsError.ThrowExceptionForHR(hr);

                        hr = _grabber.SetCallback(new GrabberCallback2(this), 1);
                        DsError.ThrowExceptionForHR(hr);

                        var nullF = (IBaseFilter)new NullRenderer();
                        _graphBuilder.AddFilter(nullF, "NullRenderer");
                        _graphBuilder.Connect(grabberF.GetFirstPin(PinDirection.Output), nullF.GetFirstPin(PinDirection.Input));

                        // 获取连接后的属性
                        var connectedType = new AMMediaType();
                        hr = _grabber.GetConnectedMediaType(connectedType);
                        DsError.ThrowExceptionForHR(hr);
                        try
                        {
                            if (connectedType.formatType == FormatType.VideoInfo && connectedType.formatPtr != IntPtr.Zero)
                            {
                                var info = Marshal.PtrToStructure<VideoInfoHeader>(connectedType.formatPtr);
                                VideoWidth = info.BmiHeader.Width;
                                VideoHeight = Math.Abs(info.BmiHeader.Height);
                                VideoFrameRate = info.AvgTimePerFrame > 0 ? 10000000.0 / info.AvgTimePerFrame : 0;
                                int stride = ((VideoWidth * info.BmiHeader.BitCount + 31) / 32) * 4;
                            }

                            CreateD3D9Texture(VideoWidth, VideoHeight);
                            _dirtyRect = new Int32Rect(0, 0, VideoWidth, VideoHeight);
                            //_writeableBitmap = new WriteableBitmap(PixelWidth, PixelHeight, 96, 96, PixelFormats.Bgra32, null);
                            //this.Source = _writeableBitmap;
                        }
                        finally
                        {
                            DsUtils.FreeAMMediaType(connectedType);
                        }
                    }
                }
                finally
                {
                    DsUtils.FreeAMMediaType(mediaType);
                }
            }



            // 音频链路：智能连接到 Default DirectSound Device。
            // 该 filter 提供 IReferenceClock，Graph Manager 会自动选它做参考时钟 -> 音视频同步以音频为准。
            foreach (var audioPin in audioPins)
            {
                hr = _graphBuilder.Render(audioPin);
                if (hr < 0) Trace.TraceWarning("警告：音频渲染连接失败，将退回系统时钟（hr=0x" + hr.ToString("X8") + "）");
            }

            // 释放本方法枚举出来的 pin 引用（graph 已持有自己的引用）
            foreach (var pin in videoPins) Marshal.ReleaseComObject(pin);
            foreach (var pin in audioPins) Marshal.ReleaseComObject(pin);
            Marshal.ReleaseComObject(sourceFilter);

            _mediaEventEx.SetNotifyFlags(NotifyFlags.None);
            _mediaEventEx.SetNotifyWindow(_hwndSource.Handle, WM_GRAPHNOTIFY, IntPtr.Zero);

            _mediaControl.Run();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_GRAPHNOTIFY) return IntPtr.Zero;

            Trace.WriteLine($"msg::{msg} Thread:{Thread.CurrentThread.ManagedThreadId}");

            var mediaEvent = __filterGraph as IMediaEventEx;
            while (mediaEvent.GetEvent(out EventCode code, out IntPtr p1, out IntPtr p2, 0) == 0)
            {
                try
                {
                    Trace.WriteLine($"EventCode:{code}({(int)code})");
                    if (code == EventCode.Complete)
                    {
                        _mediaSeeking.SetPositions(DsLong.FromInt64(0), AMSeekingSeekingFlags.AbsolutePositioning, null, AMSeekingSeekingFlags.NoPositioning);
                        _mediaControl.Run();
                    }
                }
                finally
                {
                    mediaEvent.FreeEventParams(code, p1, p2);
                }
            }

            Trace.WriteLine($"com~");
            handled = true;
            return IntPtr.Zero;
        }

        protected override void UpdateDesignModePreview()
        {
            
        }

        Stopwatch _stopwatch = new Stopwatch();
        private Surface _offscreenSurface;

        internal void RenderBuffer(double sampleTime, IntPtr buffer, int bufferLength)
        {
            int stride = _dirtyRect.Width * 4;
            _stopwatch.Restart();
#if false
            _writeableBitmap.WritePixels(_dirtyRect, buffer, bufferLength, stride);

            _writeableBitmap.Lock();
            _writeableBitmap.AddDirtyRect(_dirtyRect);
            _writeableBitmap.Unlock();

            if (_canGetCurrentPos)
            {
                DsError.ThrowExceptionForHR(_mediaSeeking.SetTimeFormat(TimeFormat.MediaTime));
                DsError.ThrowExceptionForHR(_mediaSeeking.GetCurrentPosition(out long pos));
                CurrentTime = TimeSpan.FromTicks(pos);
            }
#else
#if true
            IntPtr pSrc = buffer;
            int srcStride = stride;
            if (true) // bottom-up 源：从内存最后一行起用负 stride 倒序读
            {
                pSrc = IntPtr.Add(buffer, (_dirtyRect.Height - 1) * stride);
                srcStride = -stride;
            }

            if (_offscreenSurface == null)
                _offscreenSurface = Surface.CreateOffscreenPlainEx(D3D9DeviceEx, _dirtyRect.Width, _dirtyRect.Height, Format.A8R8G8B8, Pool.Default, Usage.None);
            //using (var _offscreenSurface = Surface.CreateOffscreenPlainEx(D3D9DeviceEx, _dirtyRect.Width, _dirtyRect.Height, Format.A8R8G8B8, Pool.Default, Usage.None))
            {
                var lockRect = _offscreenSurface.LockRectangle(LockFlags.None);

                try
                {
                    int hr = NativeMethods.MFCopyImage(lockRect.DataPointer, lockRect.Pitch, pSrc, srcStride, stride, _dirtyRect.Height);
                    //NativeMethods.MFCopyImage(lockRect.DataPointer, lockRect.Pitch, buffer, stride, stride, _dirtyRect.Height);
                }
                finally
                {
                    _offscreenSurface.UnlockRectangle();
                }

                D3D9DeviceEx.StretchRectangle(_offscreenSurface, D3D9RTSurface, TextureFilter.None);                
            }
#else
           
#endif

            //UpdateDisplay();
#endif

            var ms = _stopwatch.ElapsedMilliseconds;
            Trace.WriteLine($"use:::{ms}");
        }
    }

    /// <summary>
    /// DirectShow 常用操作扩展方法（遍历 Pin、按方向筛选 Pin、检测媒体类型）。
    /// </summary>
    /// <remarks>
    /// <para>线程安全级别：<b>线程不安全</b>。所有方法均直接操作 COM 对象（IBaseFilter / IPin / IEnumPins），
    /// 调用方必须保证同一过滤器/引脚不在多线程中并发访问，并遵守 COM 单元线程（STA/MTA）模型。</para>
    /// <para>资源所有权约定：方法内部获取的枚举器 <c>IEnumPins</c>/<c>IEnumMediaTypes</c> 与
    /// <c>AMMediaType</c> 在方法返回前均已释放；<b>返回给调用方的 <c>IPin</c> 归调用方所有</b>，
    /// 需在不再使用时调用 <see cref="Marshal.ReleaseComObject(object)"/> 释放引用计数。</para>
    /// </remarks>
    internal static class DirectShowExtensions
    {
        // 2) 用无窗口 D3D9Ex 设备拿服务（不需要 HWND）
        [DllImport("dxva2.dll")]
        public static extern int DXVA2CreateVideoService(IntPtr pDD, ref Guid riid, out IntPtr ppService);

        /// <summary>安全释放通过 out 参数或 QI 获得的 COM 对象。</summary>
        public static void ReleaseComObject(ref object comObject)
        {
            if (comObject == null) return;

            if (Marshal.IsComObject(comObject))
            {
                try { Marshal.ReleaseComObject(comObject); }
                catch (ArgumentException) { }
            }
            comObject = null;
        }

        /// <summary>
        /// 遍历指定过滤器上所有指定方向的 Pin，并逐个执行回调。
        /// </summary>
        /// <param name="filter">要遍历的目标过滤器（COM 对象，由调用方持有）。</param>
        /// <param name="direction">筛选方向：<see cref="PinDirection.Input"/> 只处理输入 Pin，<see cref="PinDirection.Output"/> 只处理输出 Pin。</param>
        /// <param name="action">对每个匹配 Pin 执行的委托。回调内不要调用 <see cref="Marshal.ReleaseComObject(object)"/> 释放该 Pin，方法内部会统一处理。</param>
        /// <exception cref="COMException">枚举 Pin 或查询 Pin 信息返回失败 HRESULT 时由 <see cref="DsError.ThrowExceptionForHR"/> 抛出。</exception>
        /// <exception cref="NullReferenceException"><paramref name="filter"/> 或 <paramref name="action"/> 为 <c>null</c>。</exception>
        /// <remarks>
        /// 复杂度：O(N)，N 为过滤器的全部 Pin 数量（方向不匹配的 Pin 同样会被枚举并释放）。
        /// 实现细节：方向匹配的 Pin 交给 <paramref name="action"/> 后<b>不</b>降低引用计数，由回调方最终释放；
        /// 方向不匹配的 Pin 在内部立即释放。枚举器本身保证在 <c>finally</c> 中释放。
        /// </remarks>
        public static void ForEachPin(this IBaseFilter filter, PinDirection direction, Action<IPin> callback)
        {
            var hr = filter.EnumPins(out IEnumPins ppEnum);
            DsError.ThrowExceptionForHR(hr);

            var pins = new IPin[1];
            try
            {
                while (ppEnum.Next(1, pins, IntPtr.Zero) == 0)
                {
                    hr = pins[0].QueryPinInfo(out PinInfo pInfo);
                    DsError.ThrowExceptionForHR(hr);

                    var dir = pInfo.dir;
                    DsUtils.FreePinInfo(pInfo);

                    if (dir == direction) callback(pins[0]);
                    else Marshal.ReleaseComObject(pins[0]);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(ppEnum);
            }
        }

        /// <summary>
        /// 获取指定过滤器上所有指定方向的 Pin 列表。
        /// </summary>
        /// <param name="filter">要查询的目标过滤器（COM 对象，由调用方持有）。</param>
        /// <param name="direction">筛选方向：<see cref="PinDirection.Input"/> 只返回输入 Pin，<see cref="PinDirection.Output"/> 只返回输出 Pin。</param>
        /// <returns>匹配方向的 Pin 集合（可能为空集合，不会返回 <c>null</c>）；<b>集合中的 <c>IPin</c> 归调用方所有</b>，使用完毕后需逐一释放。</returns>
        /// <exception cref="COMException">枚举 Pin 或查询 Pin 信息失败时抛出。</exception>
        /// <exception cref="NullReferenceException"><paramref name="filter"/> 为 <c>null</c>。</exception>
        /// <remarks>
        /// 复杂度：O(N)，N 为过滤器的全部 Pin 数量。
        /// 返回值已物化为 <see cref="List{T}"/>（非延迟枚举），
        /// 因此方法返回后枚举器已释放，不会因调用方未及时遍历造成 COM 资源泄漏。
        /// </remarks>
        public static IEnumerable<IPin> GetPins(this IBaseFilter filter, PinDirection direction)
        {
            var hr = filter.EnumPins(out IEnumPins ppEnum);
            DsError.ThrowExceptionForHR(hr);

            var pins = new IPin[1];
            var result = new List<IPin>();
            try
            {
                while (ppEnum.Next(1, pins, IntPtr.Zero) == 0)
                {
                    hr = pins[0].QueryPinInfo(out PinInfo pInfo);
                    DsError.ThrowExceptionForHR(hr);

                    var dir = pInfo.dir;
                    DsUtils.FreePinInfo(pInfo);

                    if (dir == direction) result.Add(pins[0]);
                    else Marshal.ReleaseComObject(pins[0]);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(ppEnum);
            }

            return result;
        }

        /// <summary>
        /// 获取指定过滤器上第一个指定方向的 Pin（按过滤器枚举顺序）。
        /// </summary>
        /// <param name="filter">要查询的目标过滤器（COM 对象，由调用方持有）。</param>
        /// <param name="direction">筛选方向：<see cref="PinDirection.Input"/> 只找输入 Pin，<see cref="PinDirection.Output"/> 只找输出 Pin。</param>
        /// <returns>找到的第一个匹配 Pin；调用方拥有其引用计数，用完需释放。</returns>
        /// <exception cref="COMException">枚举 Pin 或查询 Pin 信息失败时抛出。</exception>
        /// <exception cref="Exception">找不到指定方向的 Pin 时抛出（当前为通用异常，建议改为 <see cref="COMException"/> 或返回 <c>null</c> 的 Try 模式）。</exception>
        /// <exception cref="NullReferenceException"><paramref name="filter"/> 为 <c>null</c>。</exception>
        /// <remarks>
        /// 复杂度：最坏 O(N)，N 为过滤器的全部 Pin 数量；命中后立即停止枚举。
        /// 命中后不再继续遍历，但在 <c>finally</c> 中仍会释放枚举器。
        /// </remarks>
        public static IPin GetFirstPin(this IBaseFilter filter, PinDirection direction)
        {
            var hr = filter.EnumPins(out IEnumPins ppEnum);
            DsError.ThrowExceptionForHR(hr);

            var pins = new IPin[1];            
            try
            {
                while (ppEnum.Next(1, pins, IntPtr.Zero) == 0)
                {
                    hr = pins[0].QueryPinInfo(out PinInfo pInfo);
                    DsError.ThrowExceptionForHR(hr);

                    var dir = pInfo.dir;
                    DsUtils.FreePinInfo(pInfo);

                    if (dir == direction) return pins[0];
                    else Marshal.ReleaseComObject(pins[0]);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(ppEnum);
            }

            throw new Exception("找不到指定方向的 Pin");
            return null;
        }

        /// <summary>
        /// 判断指定 Pin 是否支持指定的主媒体类型（Major Type）。
        /// </summary>
        /// <param name="pin">要检查的目标引脚（COM 对象，由调用方持有）。</param>
        /// <param name="majorType">主媒体类型 GUID，例如 <c>MediaType.Video</c>、<c>MediaType.Audio</c>。</param>
        /// <returns>Pin 的媒体类型列表中包含 <paramref name="majorType"/> 则返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <exception cref="COMException">枚举媒体类型失败时抛出。</exception>
        /// <exception cref="NullReferenceException"><paramref name="pin"/> 为 <c>null</c>。</exception>
        /// <remarks>
        /// 复杂度：O(M)，M 为该 Pin 支持的媒体类型数量；命中后立即返回，剩余类型不再枚举（枚举器在 <c>finally</c> 中释放）。
        /// 每个 <c>AMMediaType</c> 的 <c>majorType</c> 比较后都会调用 <see cref="DsUtils.FreeAMMediaType"/> 释放。
        /// </remarks>
        public static bool HasMediaType(this IPin pin, Guid majorType)
        {
            var hr = pin.EnumMediaTypes(out IEnumMediaTypes ppEnum);
            DsError.ThrowExceptionForHR(hr);

            var types = new AMMediaType[1];

            try
            {
                while (ppEnum.Next(1, types, IntPtr.Zero) == 0)
                {
                    bool match = types[0].majorType == majorType;
                    DsUtils.FreeAMMediaType(types[0]);
                    if (match) return true;
                }
            }
            finally
            {
                Marshal.ReleaseComObject(ppEnum);
            }

            return false;
        }

        public static void Release(this IPin pin)
        {
            if (pin == null) return;
            Marshal.ReleaseComObject(pin);
        }
        public static void Release(this IUnknown unknown)
        {
            if (unknown == null) return;
            Marshal.ReleaseComObject(unknown);
        }

        public static void Release(this IEnumPins unknown)
        {
            if (unknown == null) return;
            Marshal.ReleaseComObject(unknown);
        }

        
    }

    /// <summary>ISampleGrabberCB 回调运行在 DirectShow 工作线程，只做拷贝入队，不碰 WPF 对象。</summary>
    internal sealed class GrabberCallback2 : ISampleGrabberCB
    {
        private readonly DSMediaElement _owner;
        public GrabberCallback2(DSMediaElement owner) => _owner = owner;

        public int SampleCB(double sampleTime, IMediaSample pSample)
        {
            return 0;
        }

        public int BufferCB(double sampleTime, IntPtr pBuffer, int bufferLen)
        {
            try
            {
                //Trace.WriteLine($"[{DateTime.Now:hh:mm:ss.fff}] SampleTime:{sampleTime},,,{Thread.CurrentThread.ManagedThreadId}");
                //if (_owner._pending.Count >= MaxQueueFrames) return 0;
                //var copy = new byte[BufferLen];
                //Marshal.Copy(pBuffer, copy, 0, BufferLen);
                //_owner._pending.Enqueue((SampleTime, copy));

                //_owner.Dispatcher.BeginInvoke((Action)(() =>
                //{
                    _owner.RenderBuffer(sampleTime, pBuffer, bufferLen);
                //}));
            }
            catch { /* 绝不把异常抛过 COM 边界 */ }
            return 0;
        }
    }

    [ComImport, Guid("FC51A551-D5E7-11D9-AF55-00054E43FF02"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirectXVideoDecoderService
    {
        [PreserveSig] int CreateSurface(uint W, uint H, uint BackBuffers, uint Format, uint Pool, uint Usage, uint DxvaType, out IntPtr ppSurface, IntPtr pSharedHandle);
        [PreserveSig] int GetDecoderDeviceGuids(out uint pCount, out IntPtr pGuids);
        [PreserveSig] int GetDecoderRenderTargets(ref Guid Guid, out uint pCount, out IntPtr pFormats);
        [PreserveSig] int GetDecoderConfigurations(ref Guid Guid, IntPtr pVideoDesc, IntPtr pReserved, out uint pCount, out IntPtr ppConfigs);
        [PreserveSig] int CreateVideoDecoder(ref Guid Guid, IntPtr pVideoDesc, IntPtr pConfig, IntPtr ppDecoderRenderTargets, uint n, out IntPtr ppDec);
    }


}
