using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using SpaceCG.Extensions;
using SharpDX;
using SharpDX.MediaFoundation;
using SharpDX.MediaFoundation.DirectX;
using SharpDX.Mathematics.Interop;
using D3D9 = SharpDX.Direct3D9;
using System.Windows.Media.Imaging;
using System.Collections.Generic;
using SpaceCG.Renderer;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 MediaFoundation <see cref="SharpDX.MediaFoundation.SourceReader"/> 解码模式的 WPF 多媒体播放控件。
    /// <para>定位：本地文件渲染，无音频媒体，带 Alpha 通道的 MOV 视频(png、hap 编码)，本地摄像头，支持无缝循环的视频播放！！！</para>
    /// </summary>
    /// <remarks>
    /// <para>渲染链路：？？？(DXVA2/rgb32/argb) → D3D9Ex A8R8G8B8 RenderTarget → D3DImage。</para>
    /// <para>支持媒体：持本地图片、本地媒体文件、摄像头；实际解码能力取决于系统安装的 MediaFoundation 解码器。</para>
    /// <para>图片源使用 WPF 解码后写入 D3D9 RenderTarget；音视频源使用 SourceReader 解码，并通过独立渲染线程送帧。</para>
    /// </remarks>
    public sealed class SRMediaElement : MFMediaElement
    {
        internal static readonly Guid ApcnVideoFormat = new Guid("6170636e-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid RleVideoFormat = new Guid("726c6520-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid PngVideoFormat = new Guid("706e6720-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid Hap5VideoFormat = new Guid("48617035-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid IID_IDirect3DSurface9 = typeof(D3D9.Surface).GUID;

        #region 事件        
        /// <summary>StateChanged 回调事件或控件合成的时间更新事件到达时发生。</summary>
        /// <remarks>
        /// <para>该事件由 UI 线程触发。参数中的事件码为 <see cref="SharpDX.MediaFoundation.MediaEngineEvent"/>。</para>
        /// <para><see cref="MediaEngineEvent.TimeUpdate"/> 频率较高，处理时建议做节流。</para>
        /// </remarks>
        public event EventHandler<MediaChangedEventArgs> MediaEventChanged;
        #endregion


        #region private
        private SourceReader _sourceReader;
        private Direct3DDeviceManager _deviceManager;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;

        private D3D9Renderer _d3d9Renderer;
        #endregion

        public SRMediaElement()
        {
        }
        
        protected override void OnLoaded(RoutedEventArgs e)
        {
            CompositionTarget.Rendering += CompositionTarget_Rendering;
            if (!DesignerProperties.GetIsInDesignMode(this))
            {
                CreateDeviceManager();
                OpenMediaSource();
            }
        }
        protected override void OnUnloaded(RoutedEventArgs e)
        {
            CompositionTarget.Rendering -= CompositionTarget_Rendering;

            StopRenderThread();
            DisposeD3D9Device();
            base.OnUnloaded(e);
        }
        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            if (ErrorCode != MediaEngineErr.Noerror) return;

            UpdateDisplay();
        }

        protected override void UpdateDesignModePreview()
        {
            if (!DesignerProperties.GetIsInDesignMode(this)) return;
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString))
            {
                this.Source = MFExtensions.CreateDesignPlaceholder(nameof(SRMediaElement));
                return;
            }
            // 不是本地文件
            if (!MFSource.IsFile)
            {
                this.Source = MFExtensions.CreateDesignPlaceholder(nameof(SRMediaElement), MFSource.OriginalString);
                return;
            }
            // 检查文件是否存在，或者是音频文件(不预览音频)
            var filePath = Path.GetFullPath(MFSource.LocalPath);
            if (!File.Exists(filePath) || filePath.IsAudioExtension())
            {
                this.Source = MFExtensions.CreateDesignPlaceholder(nameof(SRMediaElement), filePath);
                return;
            }

            // 预览图片
            if (filePath.IsImageExtension())
            {
                using (var bitmapStream = File.OpenRead(filePath))
                {
                    var decoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    this.Source = decoder.Frames[0];
                }
                return;
            }

            // 预览视频帧
            if (filePath.IsVideoExtension())
            {

            }
        }

        #region StartRenderThread/StopRenderThread

        private void CreateDeviceManager()
        {
            DisposeDeviceManager();

            CreateD3D9Device();

            _deviceManager = new Direct3DDeviceManager();
            _deviceManager.ResetDevice(D3D9DeviceEx, _deviceManager.CreationToken);
        }
        private void DisposeDeviceManager()
        {
            DisposeD3D9Device();
            try { _deviceManager?.Dispose(); } finally { _deviceManager = null; }
        }

        /// <summary>启动视频渲染线程；若已有正在运行的线程则不重复创建。 </summary>
        private void StartRenderThread()
        {
            if (_renderTask != null && !_renderTask.IsCompleted) return;

            StopRenderThread();
            Trace.TraceInformation($"{nameof(SRMediaElement)} {nameof(StartRenderThread)} Ready.");

            _renderCts = new CancellationTokenSource();
            var cancellationToken = _renderCts.Token;
            _renderTask = Task.Factory.StartNew(() => RunVideoDecoderAndRenderLoop(cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        /// <summary>请求取消视频渲染线程并清理任务对象。</summary>
        /// <remarks>当前实现会同步等待最多 100ms。若任务未能在等待时间内退出，强制释放任务对象可能导致异常，后续建议改为等待任务真正完成后再释放相关资源。</remarks>
        private void StopRenderThread()
        {
            try { _renderCts?.Cancel(); } catch { }
            try { _renderTask?.Wait(100); _renderTask?.Dispose(); } finally { _renderTask = null; }
            try { _renderCts?.Dispose(); } finally { _renderCts = null; }
        }
        #endregion

        protected override void OpenMediaSource()
        {
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString)) return;

            var source = MFSource.IsFile ? MFSource.LocalPath : MFSource.IsAbsoluteUri ? MFSource.AbsoluteUri : MFSource.OriginalString;
            Trace.TraceInformation($"{nameof(OpenMediaSource)}:\"{source}\"");

            CreateDeviceManager();

            if (MFSource.IsFile)
            {
#if true
                var filePath = Path.GetFullPath(source);
                if (!File.Exists(filePath)) return;

                ResetMediaState();

                if (filePath.IsImageExtension())
                {
                    using (var bitmapStream = File.OpenRead(filePath))
                    {
                        var decoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        var bitmapFrame = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
                        bitmapFrame.Freeze();

                        ResetMediaState();
                        PixelWidth = bitmapFrame.PixelWidth;
                        PixelHeight = bitmapFrame.PixelHeight;
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(MediaEngineEvent.LoadedMetadata, 0, 0));

                        RenderBitmapSource(bitmapFrame);
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(MediaEngineEvent.FirstFrameReady, 0, 0));
                    }
                    return;
                }
#endif
                #region SourceResolver-MediaSource
                MediaSourceEx mediaSource = null;
                using (MediaAttributes mediaAttributes = new MediaAttributes())
                {
                    var outputMediaType = new MediaType();
                    //mediaAttributes.Set(SourceReaderAttributeKeys.AsyncCallback, callback);
                    using (var resolver = new SourceResolver())
                    {
                        using (var obj = resolver.CreateObjectFromURL(source, SourceResolverFlags.MediaSource, out ObjectType objectType))
                        {
                            var guid = typeof(MediaSourceEx).GUID;
                            var result = obj.QueryInterface(ref guid, out var comObjectPtr);
                            if (!result.Success) throw new InvalidOperationException($"从 SourceResolver 获取 MediaSource 对象失败：{result}");

                            // 创建媒体源
                            mediaSource = new MediaSourceEx(comObjectPtr);
                            // 查看媒体源的特性（MFMEDIASOURCE_CAN_SEEK / CAN_PAUSE / IS_LIVE 等）
                            var characteristics = (MediaSourceCharacteristics)mediaSource.Characteristics;
                            CanSeek = (characteristics & MediaSourceCharacteristics.CanSeek) != 0;
                            CanPause = (characteristics & MediaSourceCharacteristics.CanPause) != 0;
                            HasSlowSeek = (characteristics & MediaSourceCharacteristics.HasSlowSeek) != 0;
                            IsLiveSource = (characteristics & MediaSourceCharacteristics.IsLive) != 0;

                            // 查看媒体源的演示描述符副本（选流、查时长/分辨率）
                            mediaSource.CreatePresentationDescriptor(out var pDescriptor);
                            NumberOfStreams = pDescriptor.StreamDescriptorCount;

                            try
                            {
                                var duration = pDescriptor.Get<long>(PresentationDescriptionAttributeKeys.Duration.Guid);  // 100 ns
                                Duration = duration > 0 ? TimeSpan.FromTicks(duration) : TimeSpan.Zero;
                            }
                            catch (SharpDXException)
                            {
                                Duration = TimeSpan.Zero;
                            }

                            using (pDescriptor)
                            {
                                for (var i = 0; i < pDescriptor.StreamDescriptorCount; i++)
                                {
                                    pDescriptor.GetStreamDescriptorByIndex(i, out RawBool selected, out StreamDescriptor sDescriptor);
                                    Trace.WriteLine($"Selected:{selected}");
                                    if (!selected) continue;

                                    using (sDescriptor)
                                    {
                                        var mtHandler = sDescriptor.MediaTypeHandler;
                                        using (var native = mtHandler.GetMediaTypeByIndex(0))
                                        {
                                            var sub = native.Get(MediaTypeAttributeKeys.Subtype);
                                            var major = native.Get(MediaTypeAttributeKeys.MajorType);

                                            if (major == MediaTypeGuids.Video && !HasVideo)
                                            {
                                                var frameSize = native.Get(MediaTypeAttributeKeys.FrameSize);
                                                var frameRate = native.Get(MediaTypeAttributeKeys.FrameRate);

                                                HasVideo = true;
                                                PixelWidth = (int)(frameSize >> 32);
                                                PixelHeight = (int)(frameSize & 0xFFFFFFFF);
                                                FrameRate = (double)(frameRate >> 32) / (double)(frameRate & 0xFFFFFFFF);
                                                Trace.WriteLine($"Video width:{PixelWidth} height:{PixelHeight} rate:{FrameRate} subType:{sub}");

                                                if (sub == VideoFormatGuids.Rgb32 || sub == VideoFormatGuids.Argb32)
                                                {
                                                    mediaAttributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1);

                                                    outputMediaType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                                                    outputMediaType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                                                    outputMediaType.Set(MediaTypeAttributeKeys.FrameSize, frameSize);
                                                }
                                                else
                                                {
                                                    var fourcc = Encoding.UTF8.GetString(sub.ToByteArray(), 0, 4).Trim().ToUpperInvariant();
                                                    Trace.WriteLine($"Video Custom FourCC:{fourcc}");
                                                    switch (fourcc)
                                                    {
                                                        case "RLE":
                                                        case "ELR":
                                                        case "PNG":
                                                        case "GNP":  // png 编码 软解
                                                            outputMediaType.Dispose();
                                                            outputMediaType = null;
                                                            mediaAttributes.Set(SourceReaderAttributeKeys.DisableDxva, 1);
                                                            break;

                                                        default:
                                                            if (HapRenderer.IsHap(sub))    // Hap 编码 软解
                                                            {
                                                                outputMediaType.Dispose();
                                                                outputMediaType = null;
                                                                mediaAttributes.Set(SourceReaderAttributeKeys.DisableDxva, 1);
                                                            }
                                                            else
                                                            {
                                                                // VideoFormatGuids 默认 GPU  DXVA2 硬解
                                                                mediaAttributes.Set(SourceReaderAttributeKeys.DisableDxva, 0);
                                                                mediaAttributes.Set(SourceReaderAttributeKeys.D3DManager, _deviceManager);

                                                                outputMediaType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                                                                outputMediaType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                                                            }
                                                            break;
                                                    }
                                                }
                                            }
                                            else if (major == MediaTypeGuids.Audio && !HasAudio)
                                            {
                                                HasAudio = true;
                                                AudioChannels = native.Get<int>(MediaTypeAttributeKeys.AudioNumChannels);
                                                AudioSampleRate = native.Get<int>(MediaTypeAttributeKeys.AudioSamplesPerSecond);
                                                AudioBitsPerSample = native.Get<int>(MediaTypeAttributeKeys.AudioBitsPerSample);
                                                Trace.WriteLine($"Audio bits:{AudioBitsPerSample} sampleRate:{AudioSampleRate} channels:{AudioChannels}");
                                            }
                                            else
                                            {
                                                Trace.WriteLine($"~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~????????");
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }

                    _sourceReader = new SourceReader(mediaSource, mediaAttributes);
                    // 选视频流；不用的流应该取消，避免内存增长
                    _sourceReader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
                    _sourceReader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

                    if (outputMediaType != null && HasVideo)
                    {
                        using (outputMediaType)
                        {
                            try
                            {
                                _sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, outputMediaType);
                                ErrorCode = MediaEngineErr.Noerror;
                            }
                            catch (SharpDXException ex)
                            {
                                ErrorCode = MediaEngineErr.SourceNotSupported;
                                Trace.TraceError($"{nameof(SRMediaElement)} SetCurrentMediaType Exception: {ex.Message}");
                                return;
                            }
                        }
                    }
                }
                #endregion
            }

            if (MFSource.Scheme.ToLower() == "device")
            {
                var deviceAttributes = new MediaAttributes();
                switch (MFSource.Host.ToLower())
                {
                    case "camera":
                        deviceAttributes.Set(CaptureDeviceAttributeKeys.SourceType, CaptureDeviceAttributeKeys.SourceTypeVideoCapture.Guid);
                        break;
                }

                MediaSource mediaSource;
                Activate[] devices = MediaFactory.EnumDeviceSources(deviceAttributes);
                foreach (var device in devices)
                {
                    Trace.WriteLine($"Device:{device.Get(CaptureDeviceAttributeKeys.FriendlyName)}");
                }

                var index = int.Parse(MFSource.Segments[1]);
                mediaSource = devices[index].ActivateObject<MediaSource>();

                var attributes = new MediaAttributes();
                attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1);

                _sourceReader = new SourceReader(mediaSource, attributes);
                _sourceReader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
                for (var i = 0; i < 32; i++)
                {
                    try
                    {
                        using (var native = _sourceReader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, i))
                        {
                            var subType = native.Get(MediaTypeAttributeKeys.Subtype);
                            var frameSize = native.Get(MediaTypeAttributeKeys.FrameSize);
                            var frameRate = native.Get(MediaTypeAttributeKeys.FrameRate);

                            var width = (int)(frameSize >> 32);
                            var height = (int)(frameSize & 0xFFFFFFFF);
                            var rate = (double)(frameRate >> 32) / (double)(frameRate & 0xFFFFFFFF);

                            Trace.WriteLine($"{i}. {width}x{height} {rate}fps SubType:{subType}({subType.GetGuidFourCC()})");

                            if (i == 0)
                            {
                                HasVideo = true;
                                HasAudio = false;
                                PixelWidth = (int)(frameSize >> 32);
                                PixelHeight = (int)(frameSize & 0xFFFFFFFF);
                                FrameRate = (double)(frameRate >> 32) / (double)(frameRate & 0xFFFFFFFF);

                                // 协商输出为 RGB32（无 alpha，MF Source Reader 的硬限制）
                                var outputType = new MediaType();
                                outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                                outputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32); // 常量是 Rgb32 不是 RGB32
                                outputType.Set(MediaTypeAttributeKeys.FrameSize, frameSize);
                                //_sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, outputType);
                                _sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, native);
                            }
                        }
                    }
                    catch (SharpDXException) { break; }
                }
            }

            if (AutoPlay & HasVideo & _sourceReader != null) StartRenderThread();
        }

        class VideoFrame
        {
            public Sample sample { get;  }
            public long timestamp { get; }

            public long absPts { get; }

            public VideoFrame(Sample sample, long timestamp, long absPts)
            {
                this.sample = sample;
                this.timestamp = timestamp;
                this.absPts = absPts;
            }
        }
        
        private unsafe void RunVideoDecoderAndRenderLoop(CancellationToken cancellationToken)
        {
            var beginTime = DateTime.Now;
            Trace.TraceInformation($"{nameof(SRMediaElement)} Start Video Decoder & Rende Thread ({Thread.CurrentThread.ManagedThreadId}) BeginTime:{beginTime:yyyy-MM-dd hh:mm:ss.fff}");
            
            var subType = Guid.Empty;
            int width = 0, height = 0, stride = 0;
            using (var mediaType = _sourceReader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                subType = mediaType.Get(MediaTypeAttributeKeys.Subtype);
                if (subType == Guid.Empty) return;

                stride = mediaType.Get(MediaTypeAttributeKeys.DefaultStride);
                var frameSize = mediaType.Get(MediaTypeAttributeKeys.FrameSize);

                width = (int)(frameSize >> 32);
                height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Size:{width}x{height} stride:{stride} Sub:{subType} FourCC:{subType.GetGuidFourCC()}");

                var d3d9RTSurface = D3D9RTSurface;
                if (d3d9RTSurface == null || d3d9RTSurface.IsDisposed)
                {
                    this.Dispatcher.Invoke(() => CreateD3D9Texture(width, height));
                }
                else
                {
                    var rtWidth = d3d9RTSurface.Description.Width;
                    var rtHeight = d3d9RTSurface.Description.Height;
                    if (width != rtWidth || height != rtHeight)
                    {
                        this.Dispatcher.Invoke(() => CreateD3D9Texture(width, height));
                    }
                }
            }

            const int CacheCount = 2;
            var frames = new Queue<VideoFrame>(CacheCount * 2);

            const long MfPerSec = 10000000L;
            double swPerMf = Stopwatch.Frequency / (double)MfPerSec;   // 循环外算一次
            long baseTicks = 0, baseAbsPts = -1, loopOffset = 0, lastAbsPts = 0, delta = 0;

            var clock = Stopwatch.StartNew();
            var stopwatch = Stopwatch.StartNew();

            if (_d3d9Renderer != null)
            {
                _d3d9Renderer.Dispose();
                _d3d9Renderer = null;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                var sourceReader = _sourceReader;
                if (sourceReader == null || sourceReader.IsDisposed) break;
                
                #region 解码
                try
                {
                    while (frames.Count < CacheCount)
                    {
                        var _sample = sourceReader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out var actualStreamIndex, out var streamFlags, out var _timestamp);
                        if (_sample != null)
                        {
                            frames.Enqueue(new VideoFrame(_sample, _timestamp, loopOffset + _timestamp));
                        }
                        Trace.WriteLine($"timestamp:{_timestamp},,,{frames.Count}，，streamFlags:{streamFlags}");
                        if (streamFlags.HasFlag(SourceReaderFlags.Endofstream))
                        {
                            Trace.WriteLine($"EndofStram");
                            loopOffset = lastAbsPts + (delta > 0 ? delta : MfPerSec / 30);
                            sourceReader.SetCurrentPosition(0L);                    // 跳到开始位置
                            sourceReader.Flush(SourceReaderIndex.FirstVideoStream); // 丢弃 seek 前已缓冲的队列
                        }

                        if (baseTicks == 0) break;
                    }
                }
                catch (SharpDXException ex)
                {
                    Trace.TraceWarning($"{nameof(SRMediaElement)} Decoder Thread SharpDXException: {ex.Message}");
                }
                #endregion

                if (frames.Count == 0) continue;

                #region Peek一帧，计算处理时间
                var frame = frames.Peek();
                long absPts = frame.absPts;
                if (baseAbsPts < 0) { baseAbsPts = absPts; baseTicks = clock.ElapsedTicks; }
                if (lastAbsPts >= 0) delta = absPts - lastAbsPts;

                long target = baseTicks + (long)((absPts - baseAbsPts) * swPerMf);
                WaitUntil(clock, target, cancellationToken);
                lastAbsPts = absPts;
                #endregion

                #region 渲染
                Sample sample = null;
                try
                {
                    frame = frames.Dequeue();
                    sample = frame.sample;
                    //timestamp = frame.timestamp;
                    Trace.WriteLine($"BufferCount:{sample.BufferCount},,");
                    
                    var d3d9RTSurface = D3D9RTSurface;
                    var d3d9Device = d3d9RTSurface.Device;

                    // PNG （带 Alpha 通道）
                    if (subType == PngVideoFormat)
                    {
                        if (_d3d9Renderer == null)
                            _d3d9Renderer = new PngRenderer(d3d9RTSurface);
                        stopwatch.Restart();
                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                _d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { currentLength });                                
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }
                        var use = stopwatch.ElapsedMilliseconds;
                        Trace.WriteLine($"Render use: {use}ms");
                        continue;
                    }
                    // RLE （带 Alpha 通道）
                    if (subType == RleVideoFormat)
                    {
                        if (_d3d9Renderer == null)
                            _d3d9Renderer = new RleRenderer(d3d9RTSurface);
                        stopwatch.Restart();
                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                _d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { currentLength });
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }
                        var use = stopwatch.ElapsedMilliseconds;
                        Trace.WriteLine($"Render use: {use}ms");
                        continue;
                    }
                    // HAP5 （带 Alpha 通道）
                    if (subType == Hap5VideoFormat)
                    {
                        if (_d3d9Renderer == null)
                            _d3d9Renderer = new HapRenderer(d3d9RTSurface, HapVideoFormat.Hap5);
                        stopwatch.Restart();
                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                _d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { currentLength });
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }
                        var use = stopwatch.ElapsedMilliseconds;
                        Trace.WriteLine($"Render use: {use}ms");
                        continue;
                    }
                    // YUY2
                    if (subType == VideoFormatGuids.YUY2)
                    {
                        if (_d3d9Renderer == null) 
                            _d3d9Renderer = new Yuy2HardwareRenderer(d3d9RTSurface);

                        //using (var mediaBuffer = sample.GetBufferByIndex(0))
                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                _d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { width * 2 });
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }
                        continue;
                    }

                    // Rgb32
                    if (subType == VideoFormatGuids.Rgb32)
                    {
                        if (_d3d9Renderer == null)
                            _d3d9Renderer = new Rgb32Renderer(d3d9RTSurface);
                        stopwatch.Restart();
                        
                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                _d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { stride });
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }
                        var use = stopwatch.ElapsedMilliseconds;
                        Trace.WriteLine($"Render use: {use}ms RGB32  {stride}");
                        continue;
                    }

                    // NV12
                    if (subType == VideoFormatGuids.NV12)
                    {
                        IntPtr d3d9SurfacePtr = IntPtr.Zero;
                        try
                        {
                            using (var mediaBuffer = sample.GetBufferByIndex(0))
                            {
                                MediaFactory.GetService(mediaBuffer, MediaServiceKeys.Buffer, IID_IDirect3DSurface9, out d3d9SurfacePtr);
                            }
                        }
                        catch (SharpDXException ex)
                        {
                            d3d9SurfacePtr = IntPtr.Zero;
                            Trace.TraceWarning($"获取 D3D9.Surface Exception: {ex.Message}");
                            continue;
                        }
                        if (d3d9SurfacePtr != IntPtr.Zero)
                        {
                            using (var d3d9Surface = D3D9.Surface.FromPointer<D3D9.Surface>(d3d9SurfacePtr))
                            {
                                d3d9Device.StretchRectangle(d3d9Surface, d3d9RTSurface, D3D9.TextureFilter.None);
                            }
                        }
                    }

                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(SRMediaElement)} Render Thread Exception: {ex.Message}");
                }
                finally
                {
                    sample?.Dispose();
                }
                #endregion
            }

            var useTime = DateTime.Now - beginTime;
            Trace.TraceInformation($"{nameof(SRMediaElement)} Exited Video Decoder & Render Thread ({Thread.CurrentThread.ManagedThreadId})，Running {useTime.TotalMinutes} minutes");
        }

        #region Static
        private static void WaitUntil(Stopwatch clock, long targetTicks, CancellationToken ct)
        {
            const double SpinThresholdMs = 8.0;   // 纯用户态收尾，不碰系统时钟
            long freq = Stopwatch.Frequency;
            while (!ct.IsCancellationRequested)
            {
                long remain = targetTicks - clock.ElapsedTicks;
                if (remain <= 0) return;
                double ms = remain * 1000.0 / freq;
                if (ms > SpinThresholdMs)
                    ct.WaitHandle.WaitOne((int)Math.Max(1, Math.Min(ms - SpinThresholdMs, 100)));
                else
                    Thread.SpinWait(50);
            }
        }
        #endregion
    }

    internal sealed class ReaderCallback : SourceReaderCallback2
    {
        public ReaderCallback(IntPtr nativePtr) : base(nativePtr)
        {
        }

        public static explicit operator ReaderCallback(IntPtr nativePtr)
        {
            if (!(nativePtr == IntPtr.Zero))
            {
                return new ReaderCallback(nativePtr);
            }

            return null;
        }

        public ReaderCallback(SRMediaElement mediaElement):base(IntPtr.Zero)
        {
        }
    }
}
