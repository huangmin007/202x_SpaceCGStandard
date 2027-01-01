using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Win32;
using SharpDX.Multimedia;
using SharpDX.MediaFoundation;
using SharpDX.Mathematics.Interop;
using D3D11 = SharpDX.Direct3D11;
using SpaceCG.Extensions;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 MediaFoundation <see cref="SharpDX.MediaFoundation.MediaEngine"/> 帧服务器模式的 WPF 多媒体播放控件。(注意：网络媒体资源暂时还没有测试完善！！！)
    /// </summary>
    /// <remarks>
    /// <para>渲染链路：MediaEngine → D3D11 BGRA8 共享纹理 → D3D9Ex A8R8G8B8 RenderTarget → D3DImage。</para>
    /// <para>支持媒体：持本地图片、本地媒体文件和网络媒体源；实际解码能力取决于系统安装的 MediaFoundation 解码器。</para>
    /// <para>图片源使用 WPF 解码后写入 D3D9 RenderTarget；音视频源使用 MediaEngine 解码，并通过独立渲染线程送帧。</para>
    /// <para>注意：<see cref="MediaEngineEvent.TimeUpdate"/> 事件频率较高，建议通过 <see cref="EnableTimeUpdate"/> 控制，并在事件处理中做节流。</para>
    /// </remarks>
    public sealed class MEMediaElement : AVMediaElement
    {
        #region DependencyProperty.Register        
        /// <summary>标识 <see cref="TimelineMarkerTimer"/> 依赖属性。</summary>
        public static readonly DependencyProperty TimelineMarkerTimerProperty = DependencyProperty.Register(nameof(TimelineMarkerTimer), typeof(double), typeof(MEMediaElement), new PropertyMetadata(double.NaN, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            var markerTimer = (double)e.NewValue;
            try
            {
                if (element.Duration > TimeSpan.Zero && !double.IsNaN(markerTimer) && markerTimer > 0)
                    mediaEngine.TimelineMarkerTimer = (double)e.NewValue;
                else
                    mediaEngine.CancelTimelineMarkerTimer();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(MEMediaElement)} TimelineMarkerTimer Exception: {ex.Message}");
            }
        }));
        /// <summary>获取或设置时间线下一个标记的触发时间。</summary>
        /// <remarks>
        /// <para>单位为秒；<see cref="double.NaN"/> 表示未设置标记。</para>
        /// <para>播放位置到达标记时间时，MediaEngine 会发送 <see cref="MediaEngineEvent.TimelineMarker"/> 事件。</para>
        /// </remarks>
        public double TimelineMarkerTimer
        {
            get => (double)GetValue(TimelineMarkerTimerProperty);
            set => SetValue(TimelineMarkerTimerProperty, value);
        }

        /// <summary>标识 <see cref="RealTimeMode"/> 依赖属性。</summary>
        public static readonly DependencyProperty RealTimeModeProperty = DependencyProperty.Register(nameof(RealTimeMode), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>获取或设置媒体引擎是否使用实时模式。</summary>
        /// <remarks>
        /// <para>该属性主要面向低延迟网络流。</para>
        /// <para>只对下一次设置 <see cref="AVMediaElement.MediaSource"/> 或加载媒体时生效。</para>
        /// </remarks>
        public bool RealTimeMode
        {
            get => (bool)GetValue(RealTimeModeProperty);
            set => SetValue(RealTimeModeProperty, value);
        }
        /// <summary>标识 <see cref="EnableTimeUpdate"/> 依赖属性。</summary>
        public static readonly DependencyProperty EnableTimeUpdateProperty = DependencyProperty.Register(nameof(EnableTimeUpdate), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.EnableTimeUpdateTimer(new RawBool((bool)e.NewValue));
        }));
        /// <summary>获取或设置是否启用 MediaEngine 的 TimeUpdate 定时器。默认值为 <c>false</c>。</summary>
        /// <remarks>为 <c>false</c> 时，控件仍会在 UI 合成周期中合成 TimeUpdate 通知。</remarks>
        public bool EnableTimeUpdate
        {
            get => (bool)GetValue(EnableTimeUpdateProperty);
            set => SetValue(EnableTimeUpdateProperty, value);
        }

        /// <summary>标识 <see cref="AudioEndpointRole"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioEndpointRoleProperty = DependencyProperty.Register(nameof(AudioEndpointRole), typeof(AudioEndpointRole), typeof(AVMediaElement), new PropertyMetadata(AudioEndpointRole.Multimedia));
        /// <summary>获取或设置音频设备终端角色。默认值为 <see cref="AudioEndpointRole.Multimedia"/>。 </summary>
        /// <remarks>只对下一次设置 <see cref="MediaSource"/> 或加载媒体时生效。</remarks>
        public AudioEndpointRole AudioEndpointRole
        {
            get => (AudioEndpointRole)GetValue(AudioEndpointRoleProperty);
            set => SetValue(AudioEndpointRoleProperty, value);
        }
        /// <summary>标识 <see cref="AudioStreamCategory"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioStreamCategoryProperty = DependencyProperty.Register(nameof(AudioStreamCategory), typeof(AudioStreamCategory), typeof(AVMediaElement), new PropertyMetadata(AudioStreamCategory.Movie));
        /// <summary>获取或设置音频流类别。默认值为 <see cref="AudioStreamCategory.Movie"/></summary>
        /// <remarks>只对下一次设置 <see cref="MediaSource"/> 或加载媒体时生效。</remarks>
        public AudioStreamCategory AudioStreamCategory
        {
            get => (AudioStreamCategory)GetValue(AudioStreamCategoryProperty);
            set => SetValue(AudioStreamCategoryProperty, value);
        }
        #endregion

        #region DependencyProperty.RegisterReadOnly
        private static readonly DependencyPropertyKey HasSlowSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasSlowSeek), typeof(bool), typeof(AVMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasSlowSeek"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasSlowSeekProperty = HasSlowSeekPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否可能存在慢速定位。</summary>
        /// <remarks>边下边播时，定位到尚未下载的部分可能耗时较长。</remarks>
        public bool HasSlowSeek
        {
            get => (bool)GetValue(HasSlowSeekProperty);
            private set => SetValue(HasSlowSeekPropertyKey, value);
        }

        private static readonly DependencyPropertyKey ErrorCodePropertyKey = DependencyProperty.RegisterReadOnly(nameof(ErrorCode), typeof(MediaEngineErr), typeof(AVMediaElement), new PropertyMetadata(MediaEngineErr.Noerror));
        /// <summary>标识 <see cref="ErrorCode"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty ErrorCodeProperty = ErrorCodePropertyKey.DependencyProperty;
        /// <summary>获取最近一次 MediaEngine 错误事件对应的错误码。</summary>
        public MediaEngineErr ErrorCode
        {
            get => (MediaEngineErr)GetValue(ErrorCodeProperty);
            private set => SetValue(ErrorCodePropertyKey, value);
        }
        #endregion

        #region 事件        
        /// <summary>MediaEngine 回调事件或控件合成的时间更新事件到达时发生。</summary>
        /// <remarks>
        /// <para>该事件由 UI 线程触发。参数中的事件码为 <see cref="SharpDX.MediaFoundation.MediaEngineEvent"/>。</para>
        /// <para><see cref="MediaEngineEvent.TimeUpdate"/> 频率较高，处理时建议做节流。</para>
        /// </remarks>
        public event EventHandler<MediaChangedEventArgs> MediaEventChanged;
        #endregion

        #region private
        private D3D11.Device _d3d11Device;

        private D3D11.Texture2D _d3d11SharedTexture;
        private SharpDX.DXGI.Surface _dxgiSurface;

        private MediaEngineEx _mediaEngineEx;
        private DXGIDeviceManager _dxgiManager;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;

        /// <summary>待触发的 <see cref="TimelineMarkerTimer"/> 集合。</summary>
        public readonly List<double> MarkerTimes = new List<double>(16);
        #endregion

        static MEMediaElement()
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

            MediaPropertyKeys.AddRange(new[] {HasSlowSeekPropertyKey, ErrorCodePropertyKey });

            LoopProperty.OverrideMetadata(typeof(MEMediaElement), new PropertyMetadata(OnPropertyChangedCallback));
            MutedProperty.OverrideMetadata(typeof(MEMediaElement), new PropertyMetadata(OnPropertyChangedCallback));
            VolumeProperty.OverrideMetadata(typeof(MEMediaElement), new PropertyMetadata(OnPropertyChangedCallback));
            BalanceProperty.OverrideMetadata(typeof(MEMediaElement), new PropertyMetadata(OnPropertyChangedCallback));
            PlaybackRateProperty.OverrideMetadata(typeof(MEMediaElement), new PropertyMetadata(OnPropertyChangedCallback));
        }
        private static void OnPropertyChangedCallback(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var element = (MEMediaElement)d;
            if (element.Duration <= TimeSpan.Zero) return;
            if (element.ErrorCode == MediaEngineErr.Decode) return;
            if (element.ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var engine = element._mediaEngineEx;
            if (engine == null || engine.IsDisposed) return;

            engine.Loop = element.Loop;
            engine.Muted = element.Muted;
            engine.Volume = element.Volume;
            engine.Balance = element.Balance;
            engine.PlaybackRate = element.PlaybackRate;
        }
        /// <summary>初始化 <see cref="MEMediaElement"/> 的新实例。</summary>
        public MEMediaElement() : base()
        {
        }        

        /// <remarks>设计模式下不创建 D3D 设备和 MediaEngine。</remarks>
        protected override void OnLoaded(RoutedEventArgs e)
        {
            CompositionTarget.Rendering += CompositionTarget_Rendering;
            if (!DesignerProperties.GetIsInDesignMode(this))
            {
                CreateD3D11Device();
                OpenMediaSource();
            }
        }
        /// <summary>控件卸载时退订事件、停止渲染线程并释放 D3D 资源。</summary>
        protected override void OnUnloaded(RoutedEventArgs e)
        {
            CompositionTarget.Rendering -= CompositionTarget_Rendering;

            Stop();
            base.OnUnloaded(e);
            DisposeD3D11Device();
        }
        /// <summary>UI 合成前更新 D3DImage 脏矩形，并同步播放时间。</summary>
        /// <remarks>该方法运行在 UI 线程；EnableTimeUpdate 为 false 时，会在此处合成 TimeUpdate 通知。</remarks>
        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            var engine = _mediaEngineEx;
            if (engine == null || engine.IsDisposed) return;
            if (ErrorCode != MediaEngineErr.Noerror) return;

            if (HasVideo)  UpdateDisplay();

            if (IsPlaying)
            {
                var currentTime = engine.CurrentTime;
                if (!double.IsNaN(currentTime) && currentTime > 0)
                {
                    CurrentTime = TimeSpan.FromSeconds(currentTime);
                    //CurrentTime = TimeSpan.FromTicks((long)Math.Round(currentTime * TimeSpan.TicksPerSecond));  // 高精度 TimeSpan
                    if (!EnableTimeUpdate && MediaEventChanged != null)
                        MediaEventChanged.Invoke(this, MediaChangedEventArgs.TimeUpdateArgs);
                }
                //Trace.WriteLine($"ReadyState:{engine.ReadyState}({(MediaEngineReady)engine.ReadyState})  NetworkState:{engine.NetworkState}({(MediaEngineNetwork)engine.NetworkState})  ErrorCode:{ErrorCode}");
            }
        }

        #region CreateD3D11Devices/CreateRenderTextures/StartRenderThread & DisposeResources
        /// <summary>确保创建指定适配器上的 D3D9/D3D11 设备、DXGI 管理器和 MediaEngine。</summary>
        /// <remarks>如果当前设备已位于同一适配器，则直接返回；切换适配器时会先释放旧设备。</remarks>
        private void CreateD3D11Device()
        {
            var adapterLuid = GetAdapterLuid(AdapterIndex);            
            if (_d3d11Device != null && !_d3d11Device.IsDisposed)
            {
                using (var dxgiDevice = _d3d11Device.QueryInterface<SharpDX.DXGI.Device>())
                using (var adapter = dxgiDevice.Adapter)
                {
                    if (adapterLuid == adapter.Description.Luid) return;
                }
            }

            DisposeD3D11Device();
            CreateD3D9Device();

            _d3d11Device = D3D11MediaElement.CreateD3D11Device(adapterLuid);
            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_d3d11Device);

            var attributes = new MediaEngineAttributes
            {
                DxgiManager = _dxgiManager,
                VideoOutputFormat = (int)SharpDX.DXGI.Format.B8G8R8A8_UNorm,
            };
            using (var meFactory = new MediaEngineClassFactory())
            {
                using (var mediaEngine = new MediaEngine(meFactory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent))
                {
                    _mediaEngineEx = mediaEngine.QueryInterface<MediaEngineEx>();
                }
            }
            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(CreateD3D11Device)} Adapter={AdapterIndex}, LUID=0x{adapterLuid:X8}, MaxTextureSize:{MaxTextureWidth}x{MaxTextureHeight}");
        }
        /// <summary>释放纹理、MediaEngine、DXGI 管理器以及 D3D 设备。</summary>
        private void DisposeD3D11Device()
        {
            DisposeD3D9Device();
            DisposeD3D11Texture();
            if (_dxgiManager == null && _d3d11Device == null && _mediaEngineEx == null) return;

            try { _mediaEngineEx?.Shutdown(); } catch { }
            try { _mediaEngineEx?.Dispose(); } finally { _mediaEngineEx = null; }

            try { _dxgiManager?.Dispose(); } finally { _dxgiManager = null; }
            try { _d3d11Device?.Dispose(); } finally { _d3d11Device = null; }

            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(DisposeD3D11Device)}");
        }
        /// <summary>创建或复用视频渲染所需的 D3D11 共享纹理和 D3D9 RenderTarget 纹理。</summary>
        /// <remarks>尺寸一致时直接复用；尺寸变化时先释放旧纹理再创建新的共享纹理。</remarks>
        private void CreateD3D11Texture(int width, int height)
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
            _dxgiSurface = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Surface>();

            IntPtr sharedHandle = IntPtr.Zero;
            using (var dxgiResource = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                sharedHandle = dxgiResource.SharedHandle;
            }
            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(CreateD3D11Texture)} SharedHanlde:0x{sharedHandle.ToInt64():X8} TextureSize:{width}x{height}");

            // 创建 D3D9 RenderTarget 纹理
            CreateD3D9Texture(width, height, ref sharedHandle);
        }
        /// <summary>释放 D3D11 共享纹理、DXGI Surface 和 D3D9 RenderTarget 纹理。</summary>
        private void DisposeD3D11Texture()
        {
            DisposeD3D9Texture();
            if (_dxgiSurface == null && _d3d11SharedTexture == null) return;

            try { _dxgiSurface?.Dispose(); } finally { _dxgiSurface = null; }
            try { _d3d11SharedTexture?.Dispose(); } finally { _d3d11SharedTexture = null; }
            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(DisposeD3D11Texture)}");
        }
        /// <summary>启动视频渲染线程；若已有正在运行的线程则不重复创建。 </summary>
        private void StartRenderThread()
        {
            if (_renderTask != null && !_renderTask.IsCompleted) return;

            StopRenderThread();
            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(StartRenderThread)} Ready.");

            _renderCts = new CancellationTokenSource();
            var cancellationToken = _renderCts.Token;
            _renderTask = Task.Factory.StartNew(() => RunVideoRenderLoop(cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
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

        #region UpdateDesignModePreview/ResetMediaState/ApplyEngineSettings
        /// <summary>设计模式下根据 <see cref="AVMediaElement.MediaSource"/> 显示轻量预览。</summary>
        /// <remarks>图片显示首帧；视频尝试创建 MediaEngine 并解码一帧。文件不存在或为音频时显示占位图。</remarks>
        protected override void UpdateDesignModePreview()
        {
            if (!DesignerProperties.GetIsInDesignMode(this)) return;
            if (MediaSource == null || string.IsNullOrWhiteSpace(MediaSource.OriginalString))
            {
                this.Source = MediaElementExtensions.CreateDesignPlaceholder(nameof(MEMediaElement));
                return;
            }
            // 不是本地文件
            if (!MediaSource.IsFile)
            {
                this.Source = MediaElementExtensions.CreateDesignPlaceholder(nameof(MEMediaElement), MediaSource.OriginalString);                
                return;
            }
            // 检查文件是否存在，或者是音频文件(不预览音频)
            var filePath = Path.GetFullPath(MediaSource.LocalPath);
            if (!File.Exists(filePath) || filePath.IsAudioExtension())
            {
                this.Source = MediaElementExtensions.CreateDesignPlaceholder(nameof(MEMediaElement), filePath);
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
                CreateD3D11Device();
                ApplyEngineSettings(filePath);

                _mediaEngineEx.AutoPlay = false;
                _mediaEngineEx.Load();

                var maxCount = 8;
                //_mediaEngineEx.CurrentTime = 5.0;
                while (maxCount > 0)
                {
                    if (RenderVideoFrame()) break;

                    maxCount--;
                    Thread.Sleep(40);
                }
            }
        }
        /// <inheritdoc />
        protected override void ResetMediaState()
        {
            base.ResetMediaState();
            TimelineMarkerTimer = double.NaN;
            if (_mediaEngineEx != null && !_mediaEngineEx.IsDisposed)
            {
                _mediaEngineEx.Tag = false;
            }
        }
        /// <summary>将控件的播放参数应用到 MediaEngine，并设置源字符串。</summary>
        /// <remarks>RealTimeMode 只对下一次 Source/Load 生效；本方法调用后仍需显式调用 Load。</remarks>
        private void ApplyEngineSettings(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;

            // 启用/禁用时间更新计时器（影响 TimeUpdate 事件）
            _mediaEngineEx.EnableTimeUpdateTimer(EnableTimeUpdate);

            // 只对下一次 SetSource/Load 生效的属性
            _mediaEngineEx.AutoPlay = AutoPlay;
            _mediaEngineEx.RealTimeMode = RealTimeMode;
            _mediaEngineEx.AudioEndpointRole = (int)AudioEndpointRole;
            _mediaEngineEx.AudioStreamCategory = (int)AudioStreamCategory;
            
            try
            {
                Guid iid = typeof(IMFMediaEngineAudioEndpointId).GUID;
                int result = Marshal.QueryInterface(_mediaEngineEx.NativePointer, ref iid, out IntPtr ppv);
                if (result == 0 && ppv != IntPtr.Zero)
                {
                    var ep = (IMFMediaEngineAudioEndpointId)Marshal.GetObjectForIUnknown(ppv);
                    Marshal.Release(ppv);

                    var endpointId = string.IsNullOrWhiteSpace(AudioEndpointId) ? null : AudioEndpointId;
                    result = ep.SetAudioEndpointId(endpointId);   // 传 null 恢复默认设备
                    if (result < 0) Trace.TraceWarning($"{nameof(MEMediaElement)} 设置音频端点 ID 失败：HRESULT 0x{result:X8}");
                }
                else
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} 设置音频端点 ID 失败：HRESULT 0x{result:X8}");
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(MEMediaElement)} 设置音频端点 ID 异常：{ex.Message}");
            }

            _mediaEngineEx.Loop = Loop;
            _mediaEngineEx.Muted = Muted;
            _mediaEngineEx.Volume = Volume;
            _mediaEngineEx.Balance = Balance;
            _mediaEngineEx.PlaybackRate = PlaybackRate;
            _mediaEngineEx.Source = source;   // Set Source
        }
        #endregion

        #region OpenMediaSource/OnMediaEngineEvent/OnLoadedMetadata
        /// <summary>打开当前 <see cref="AVMediaElement.MediaSource"/>。</summary>
        /// <remarks>
        /// <para>本地图片使用 WPF 解码后写入 D3D9 RenderTarget。</para>
        /// <para>其它媒体源交由 MediaEngine.Load 处理。</para>
        /// <para>本地文件不存在时直接返回。</para>
        /// </remarks>
        protected override void OpenMediaSource()
        {
            if (MediaSource == null || string.IsNullOrWhiteSpace(MediaSource.OriginalString)) return;

            // 源路径 Uri → MediaEngine 源字符串：本地文件取 LocalPath（避开 file:// 转义），其余取 AbsoluteUri。
            var source = MediaSource.IsFile ? MediaSource.LocalPath : MediaSource.IsAbsoluteUri ? MediaSource.AbsoluteUri : MediaSource.OriginalString;
            Trace.TraceInformation($"{nameof(OpenMediaSource)}:\"{source}\"");

            CreateD3D11Device();
            if (_mediaEngineEx != null && !_mediaEngineEx.IsDisposed) _mediaEngineEx.Pause();

            // 本地文件
            if (MediaSource.IsFile)
            {
                var filePath = Path.GetFullPath(source);
                if (!File.Exists(filePath)) return;

                // 本地图片文件
                if (filePath.IsImageExtension())
                {
                    using (var bitmapStream = File.OpenRead(filePath))
                    {
                        var decoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        var bitmapFrame = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
                        bitmapFrame.Freeze();

                        ResetMediaState();
                        
                        VideoWidth = bitmapFrame.PixelWidth;
                        VideoHeight = bitmapFrame.PixelHeight;
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(MediaEngineEvent.LoadedMetadata, 0, 0));

                        RenderBitmapSource(bitmapFrame);
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(MediaEngineEvent.FirstFrameReady, 0, 0));
                    }
                    return;
                }
            }

            // 网络文件，怎么区分是图片还是视频呢？
            // 网络源：交由 MediaEngine 处理（此处不按扩展名分流图片/视频）
            // 网络源先由图片解码试试？

            ResetMediaState();
            ApplyEngineSettings(source);

            _mediaEngineEx.Load();
        }
        /// <summary>处理 LoadedMetadata 事件，读取流信息、能力标记并初始化播放状态。</summary>
        /// <remarks>该方法运行在 UI 线程。若 AutoPlay 为 true 且存在视频流，会启动渲染线程。</remarks>
        private void OnLoadedMetadata()
        {
            var engine = _mediaEngineEx;
            if (engine == null || engine.IsDisposed) return;

            bool hasVideo = false, hasAudio = false;
            int width = 0, height = 0, numberOfStreams = 0;

            try { hasVideo = engine.HasVideo(); } catch { }
            try { hasAudio = engine.HasAudio(); } catch { }
            try { numberOfStreams = engine.NumberOfStreams; } catch { }
            if (hasVideo)
            {
                try { engine.GetNativeVideoSize(out width, out height); } catch { }
            }

            VideoWidth = width;
            VideoHeight = height;
            NumberOfStreams = numberOfStreams;            

            IsEnded = false;
            IsPaused = true;
            IsPlaying = !IsPaused;
            CurrentTime = TimeSpan.Zero;
            ErrorCode = MediaEngineErr.Noerror;

            var duration = engine.Duration;
            Duration = double.IsNaN(duration) || duration < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(duration);

            try
            {
                var characteristics = (MediaSourceCharacteristics)engine.ResourceCharacteristics;

                IsLiveSource = (characteristics & MediaSourceCharacteristics.IsLive) != 0;
                CanSeek = (characteristics & MediaSourceCharacteristics.CanSeek) != 0;
                CanPause = (characteristics & MediaSourceCharacteristics.CanPause) != 0;
                HasSlowSeek = (characteristics & MediaSourceCharacteristics.HasSlowSeek) != 0;
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"{nameof(MEMediaElement)} {nameof(OnLoadedMetadata)}.ResourceCharacteristics Exception:{ex.Message}");
            }

            for (var i = 0; i < numberOfStreams; i++)
            {
                try
                {
                    engine.GetStreamSelection(i, out var selected);
                    if (!selected) continue;
                }
                catch (SharpDXException ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} {nameof(OnLoadedMetadata)}.GetStreamSelection({i}) Exception:{ex.Message}");
                    continue;
                }

                if (!engine.TryGetStreamAttributeClsid(i, MediaTypeAttributeKeys.MajorType.Guid, out Guid major)) continue;

                if (major == MediaTypeGuids.Video) //(hasVideo)
                {
                    if (engine.TryGetStreamAttributeValue(i, MediaTypeAttributeKeys.FrameRate.Guid, out ulong frameRate))
                    {
                        int num = (int)(frameRate >> 32);            // 高 32 位分子
                        int den = (int)(frameRate & 0xFFFFFFFF);     // 低 32 位分母
                        VideoFrameRate = num > 0 && den > 0 ? (double)num / den : 0.0;
                    }
                    if (engine.TryGetStreamAttributeValue(i, MediaTypeAttributeKeys.AvgBitrate.Guid, out uint avgBitrate))
                    {
                        VideoAvgBitrate = (int)avgBitrate;
                    }
                }
                if (major == MediaTypeGuids.Audio)//(hasAudio)
                {
                    if (engine.TryGetStreamAttributeValue(i, MediaTypeAttributeKeys.AudioNumChannels.Guid, out uint audioNumChannels))
                    {
                        AudioChannels = (int)audioNumChannels;
                    }
                    if (engine.TryGetStreamAttributeValue(i, MediaTypeAttributeKeys.AudioBitsPerSample.Guid, out uint audioBitsPerSample))
                    {
                        AudioBitsPerSample = (int)audioBitsPerSample;
                    }
                    if (engine.TryGetStreamAttributeValue(i, MediaTypeAttributeKeys.AudioSamplesPerSecond.Guid, out uint audioSamplesPerSecond))
                    {
                        AudioSampleRate = (int)audioSamplesPerSecond;
                    }
                }
            }

            HasAudio = hasAudio;
            HasVideo = hasVideo; 
            // 检查是否启动渲染线程
            engine.Tag = hasVideo;  // 允许渲染
            if (hasVideo) StartRenderThread(); // Opened 情况下可以 Seek
        }
        /// <summary>MediaEngine 回调入口。</summary>
        /// <remarks>
        /// <para>该方法运行在 MediaEngine 回调线程。</para>
        /// <para>状态更新和 MediaEventChanged 事件都会切到 UI 线程执行。</para>
        /// <para>高频事件如 TimeUpdate 不建议在此处做重处理。</para>
        /// </remarks>
        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            var duration = _mediaEngineEx.Duration;
            var currentTime = _mediaEngineEx.CurrentTime;
#if DEBUG
            Trace.WriteLine($"[{DateTime.Now:hh:mm:ss.fff}] OnMediaEngineEvent: {mediaEvent} param1:{param1} param2:{param2} Time:{currentTime}/{duration} ThreadId:{Thread.CurrentThread.ManagedThreadId}");
#endif
            switch (mediaEvent)
            {
                case MediaEngineEvent.Error:    // 发生错误 param1=MediaEngineErr 枚举值 param2=Result错误
                    var errorCode = (MediaEngineErr)param1;
                    Trace.TraceError($"({nameof(MEMediaElement)}) MediaEngineEvent Error: param1={errorCode}({param1}), param2=0x{param2:X8} ThreadId:{Thread.CurrentThread.ManagedThreadId}");
                    BeginInvokeOnUIThread(() =>
                    {
                        ErrorCode = errorCode;
                        if (errorCode == MediaEngineErr.Decode || errorCode == MediaEngineErr.SourceNotSupported)
                        {
                            var width = (int)this.ActualWidth;
                            var height = (int)this.ActualHeight;
                            if (width < 1 || height < 1)
                            {
                                width = 1024;
                                height = 1024;
                            }
                            var description = $"MediaSource: {MediaSource.OriginalString}\r\nMediaEngine Error: {errorCode}({(int)errorCode}) param2=0x{param2:X8}";

                            RenderBitmapSource(MediaElementExtensions.CreateTextBitmap(width, height, description));
                        }
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.LoadedMetadata:   // 已加载足够数据，可确定时长与尺寸
                    BeginInvokeOnUIThread(() =>
                    {
                        OnLoadedMetadata();
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.Play:     // 正在切换到播放状态
                case MediaEngineEvent.Playing:  // 播放已开始
                case MediaEngineEvent.Pause:    // 已暂停
                    var isPaused = _mediaEngineEx.IsPaused;
                    BeginInvokeOnUIThread(() =>
                    {
                        IsEnded = false;
                        IsPaused = isPaused;
                        IsPlaying = !isPaused;
                        if (mediaEvent == MediaEngineEvent.Play)
                        {
                            TimelineMarkerTimer = GetNextMarkerTime(currentTime, duration);
                            //Trace.WriteLine($"[{DateTime.Now:hh:mm:ss.fff}]>>{TimelineMarkerTimer} >>> {_mediaEngineEx.TimelineMarkerTimer}");
                        }
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.Ended:    // 播放到末尾；Loop == true 时不发
                    BeginInvokeOnUIThread(() =>
                    {
                        IsEnded = true;
                        IsPaused = true;
                        IsPlaying = false;
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.FirstFrameReady:  // 首帧就绪，可呈现
                    var autoPlay = _mediaEngineEx.AutoPlay;
                    BeginInvokeOnUIThread(() =>
                    {
                        //if (!autoPlay) RenderVideoFrame();                        
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.DurationChange:
                    BeginInvokeOnUIThread(() =>
                    {                        
                        Duration = double.IsNaN(duration) || duration < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(duration);
                        //Duration = double.IsNaN(duration) || duration < 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)Math.Round(duration * TimeSpan.TicksPerSecond));
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.Seeked:
                case MediaEngineEvent.TimelineMarker:
                    BeginInvokeOnUIThread(() =>
                    {                        
                        if (mediaEvent == MediaEngineEvent.TimelineMarker)  // 获取下一个标识时间
                        {
                            var markerTime = TimelineMarkerTimer;  // 如果提前了几帧或是几十毫秒触发时，修正计算时间
                            if (!double.IsNaN(markerTime) && currentTime < markerTime)
                                currentTime = markerTime;
                        }

                        TimelineMarkerTimer = GetNextMarkerTime(currentTime, duration);
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;
            }

            var mediaEventChanged = MediaEventChanged;
            if (mediaEventChanged != null)
                BeginInvokeOnUIThread(() => mediaEventChanged.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2)));
        }

        /// <summary>从 MediaEngine 获取当前视频帧并写入 D3D11 共享纹理。</summary>
        /// <returns>成功返回 <c>true</c>；尺寸无效、设备不可用或传输失败返回 <c>false</c>。</returns>
        /// <exception cref="InvalidOperationException">D3D11 设备或 MediaEngine 尚未创建、已释放时抛出。</exception>
        private bool RenderVideoFrame()
        {
            var device = _d3d11Device;
            var engine = _mediaEngineEx;
            if (device == null || device.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 D3D11.Device 对象。");
            if (engine == null || engine.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 MediaEngine 对象。");

            var dstRawRect = new RawRectangle();
            var srcNorRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };

            #region 获取、检查视频尺寸，创建纹理，或是重用纹理
            try
            {
                engine.GetNativeVideoSize(out var width, out var height);
                //Trace.WriteLine($"GetNativeVideoSize: {width}x{height}");
                if (width < 1 || height < 1) return false;
                dstRawRect = new RawRectangle(0, 0, width, height);

                var dxgiSurface = _dxgiSurface;
                var d3d9Surface = D3D9RTSurface;
                // 纹理未创建，则直接创建。注意：这里需要同步创建，在执行渲染
                if (dxgiSurface == null || d3d9Surface == null || dxgiSurface.IsDisposed || d3d9Surface.IsDisposed)
                {
                    this.Dispatcher.Invoke(() => CreateD3D11Texture(width, height));
                }
                else
                {
                    // 检查与纹理的尺寸是否一致，不一致就重新创建
                    var dgxiDes = dxgiSurface.Description;
                    int dxgiWidth = dgxiDes.Width, dxgiHeight = dgxiDes.Height;
                    int rtWidth = TextrueWidth, rtHeight = TextrueWidth;
                    if (dxgiWidth != width || dxgiHeight != height || rtWidth != width || rtHeight != height || SharedHandle <= 0)
                    {
                        this.Dispatcher.Invoke(() => CreateD3D11Texture(width, height));
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"({nameof(MEMediaElement)}) {nameof(RenderVideoFrame)} GetNativeVideoSize: ({ex.GetType().Name}){ex.Message}");
                return false;
            }
            #endregion

            #region 把当前帧 blit 到 DXGI Surface
            try
            {
                var dxgiSurface = _dxgiSurface;
                if (dxgiSurface == null || dxgiSurface.IsDisposed) return false;

                engine.TransferVideoFrame(dxgiSurface, srcNorRect, dstRawRect, null);
                device.ImmediateContext.Flush();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(MEMediaElement)} {nameof(RenderVideoFrame)} TransferVideoFrame {dstRawRect.Right}x{dstRawRect.Bottom}: {ex.Message}");
                return false;
            }
            #endregion

            return true;
        }
        /// <summary>视频渲染循环入口：在后台持续检查新帧，并将 MediaEngine 视频帧写入共享纹理。</summary>
        /// <remarks>
        /// <para>该循环由 Task(LongRunning) 启动，通过 <see cref="CancellationToken"/> 结束。</para>
        /// <para>渲染线程生命周期与媒体源切换解耦，换源时不立即销毁线程，等待新源就绪后继续复用。</para>
        /// <para>纯音频源、设备长期不可用或无有效渲染帧时，空闲超过阈值后自动退出，避免线程空转。</para>
        /// </remarks>
        private void RunVideoRenderLoop(CancellationToken cancellationToken)
        {
            var beginTime = DateTime.Now;
            Trace.TraceInformation($"{nameof(MEMediaElement)} Start Video Render Thread ({Thread.CurrentThread.ManagedThreadId}) BeginTime:{beginTime:yyyy-MM-dd hh:mm:ss.fff}");
            
            const int WaitMilliseconds = 4;                  // 帧渲染间隔等待时间 ms
            const int ThreadIdleMilliseconds = 180 * 1000;   // 渲染线程工作空闲时间 ms

            var stopwatch = new Stopwatch();
            long pts = 0, lastPts = long.MinValue;

            // 0. 渲染设备或 MediaEngine 不可用：
            //    当 D3D11 设备或 MediaEngine 尚未创建、已释放时，启动空闲计时并继续等待；
            //    若长时间没有恢复可用状态，则退出渲染线程，避免控件卸载或设备释放后线程常驻空转。
            // 1. 媒体尚未就绪或没有视频流：
            //    Duration 无效时仅短等待，等待元数据加载；
            //    若媒体源没有视频流（如纯音频），则启动空闲计时，超过阈值后退出。
            // 2. 媒体源切换期间不销毁渲染线程：
            //    换源时会先停止旧播放并重置状态，Tag 会被置为 false，渲染循环暂不送帧；
            //    新源 LoadedMetadata 完成后，根据 HasVideo 重新设置 Tag，线程可继续复用。
            // 3. 渲染尺寸变化的复用策略：
            //    每帧通过 MediaEngine.GetNativeVideoSize 获取原生视频尺寸；
            //    若尺寸与当前 DXGI Surface 不一致，则重建共享纹理和 D3D9 RenderTarget；
            //    尺寸一致时直接复用现有纹理，避免重复创建资源。
            while (!cancellationToken.IsCancellationRequested)
            {
                if (stopwatch.IsRunning && stopwatch.ElapsedMilliseconds > ThreadIdleMilliseconds) break;

                var device = _d3d11Device;
                var engine = _mediaEngineEx;
                if (device == null || device.IsDisposed || engine == null || engine.IsDisposed)
                {
                    lastPts = long.MinValue;
                    if (!stopwatch.IsRunning) stopwatch.Restart();
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds * 2);
                    continue;
                }

                // 检查渲染前置条件：1.Loading 2.没有 Video 流，则让渲染线程在指定时间后退出
                // 这里不能把暂停做为前置条件，暂停后 FrameStep 功能会受影响，暂停状态下 Seek 时渲染会受影响
                // Tag 属性用于最后一次控制是否渲染
                var duration = engine.Duration;
                if (double.IsNaN(duration) || duration <= 0.0 || !engine.HasVideo() || (engine.Tag is bool enabledRender && enabledRender == false)) // || engine.IsPaused)
                {
                    lastPts = long.MinValue;
                    if (!stopwatch.IsRunning) stopwatch.Restart();
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }

                #region 获取、检查 Video Pts 是否有推进                
                try
                {                    
                    if (!engine.OnVideoStreamTick(out pts) || pts < 0 || pts == lastPts)  // 没有新帧就等待
                    {
                        cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                        continue;
                    }
                    lastPts = pts;
                    //Trace.WriteLine($"Pts:{pts}");
                }
                catch (SharpDX.SharpDXException ex)
                {
                    // 无新帧（MF_E_NO_SAMPLE）属正常，静默等待即可
                    // Debug.WriteLine($"{nameof(MEMediaElement)} OnVideoStreamTick Exception: {ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }               
                #endregion

                #region 渲染视频帧
                try
                {
                    if (!RenderVideoFrame())
                    {
                        cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                        continue;
                    }

                    if (stopwatch.IsRunning)
                    {
                        stopwatch.Stop();
                        stopwatch.Reset();
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} {nameof(RenderVideoFrame)} Exception: {ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                }
                #endregion
            }

            var useTime = DateTime.Now - beginTime;
            Trace.TraceInformation($"{nameof(MEMediaElement)} Exited Video Render Thread ({Thread.CurrentThread.ManagedThreadId})，Running {useTime.TotalMinutes} minutes");
        }
        #endregion

        #region Public Method
        /// <summary>开始或继续播放当前媒体，并确保视频渲染线程已启动。</summary>
        /// <remarks>图片源、已错误媒体源或尚未创建 MediaEngine 时，调用会被忽略。</remarks>
        public void Play()
        {
            if (MediaSource == null || string.IsNullOrWhiteSpace(MediaSource.OriginalString)) return;
            if (MediaSource.IsFile && MediaSource.LocalPath.IsImageExtension()) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            mediaEngine.Play();
            StartRenderThread();
        }
        /// <summary>暂停当前播放。</summary>
        /// <remarks>仅当当前媒体支持暂停时生效。最终暂停状态由 MediaEngine 的 Pause 事件异步更新到 <see cref="IsPaused"/>。</remarks>
        public void Pause()
        {
            if (!CanPause) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            mediaEngine.Pause();
        }
        /// <summary>停止播放、停止渲染线程，并将播放位置重置到起点。</summary>
        /// <remarks>若当前媒体支持定位，会同时将 MediaEngine 的位置重置为 0；否则仅重置控件侧的 <see cref="CurrentTime"/>。</remarks>
        public void Stop()
        {
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            mediaEngine.Pause();
            StopRenderThread();

            CurrentTime = TimeSpan.Zero;
            if (CanSeek) mediaEngine.SetCurrentTimeEx(0.0, MediaEngineSeekMode.Approximate); // 快速模式
            //try { _mediaEngineEx.CurrentTime = 0; }
            //catch (Exception ex) { Trace.TraceWarning($"{nameof(MEMediaElement)} Stop Exception: {ex.Message}");  }
        }
        /// <summary>将播放位置定位到指定时间点。</summary>
        /// <param name="position">目标时间点。小于 0 时会修正为 0；大于 <see cref="Duration"/> 时会修正为 <see cref="Duration"/>。</param>
        /// <param name="seekMode">定位模式，例如精确模式或近似模式。</param>
        /// <remarks>仅当 <see cref="Duration"/> 大于 0 且 <see cref="CanSeek"/> 为 <c>true</c> 时生效。</remarks>
        public void Seek(TimeSpan position, MediaEngineSeekMode seekMode = MediaEngineSeekMode.Normal)
        {
            if (Duration <= TimeSpan.Zero || !CanSeek) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            if (position > Duration) position = Duration;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;

            mediaEngine.SetCurrentTimeEx(position.TotalSeconds, seekMode);
        }
        /// <summary>向前或向后逐帧移动一帧。</summary>
        /// <param name="forward"><c>true</c> 表示前进一帧，<c>false</c> 表示后退一帧。</param>
        /// <remarks>
        /// <para>仅当时长有效、媒体支持暂停和定位时生效。</para>
        /// <para>若当前未暂停，本方法会先请求 MediaEngine 暂停；但 Pause 是异步操作，更稳妥的方式是先等待 Pause 事件后再逐帧。</para>
        /// <para>操作完成后，MediaEngine 会发送 <see cref="MediaEngineEvent.FrameStepCompleted"/> 事件并进入暂停状态。</para>
        /// </remarks>
        public void FrameStep(bool forward)
        {
            if (Duration <= TimeSpan.Zero || !CanPause || !CanSeek) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            if (!mediaEngine.IsPaused) mediaEngine.Pause();
            mediaEngine.FrameStep(forward);
        }

        /// <summary>查找 <see cref="MarkerTimes"/> 中落在 (currentTime, duration] 区间内的最近一个时间线标记时刻（秒）。</summary>
        /// <param name="currentTime">参考播放位置（秒）；只返回严格晚于该值的标记，传入 <see cref="double.NaN"/> 或负值返回 <see cref="double.NaN"/>。</param>
        /// <param name="duration">媒体时长上界（秒）；超过该值的标记不会触发而被忽略，传入 <see cref="double.NaN"/> 或非正值返回 <see cref="double.NaN"/>。</param>
        /// <returns>满足 <c>currentTime &lt; value &lt;= duration</c> 的最小有效标记时刻（单位：秒）；集合为空、区间内无有效标记或入参无效时返回 <see cref="double.NaN"/>。</returns>
        /// <remarks>
        /// <para>时间复杂度 O(n)，n 为 <see cref="MarkerTimes"/> 的元素个数；不要求集合有序，遍历时忽略 <see cref="double.NaN"/> 及负值。</para>
        /// <para>本方法只做纯查找，不访问 MediaEngine、不修改集合，也不设置 <see cref="TimelineMarkerTimer"/>；结果完全由入参决定。</para>
        /// <para>用于 <see cref="MediaEngineEvent.TimelineMarker"/> 事件后的标记推进时，调用方需先把参考位置抬到刚触发的标记值（见 <c>OnMediaEngineEvent</c> 中对 <c>currentTime</c> 的修正），否则事件回调略早的播放位置会再次选中同一标记。</para>
        /// <para><see cref="MarkerTimes"/> 为公开的非线程安全集合，跨线程访问需由调用方自行同步。</para>
        /// </remarks>
        public double GetNextMarkerTime(double currentTime, double duration)
        {
            if (MarkerTimes.Count == 0) return double.NaN;
            if (double.IsNaN(duration) || duration <= 0) return double.NaN;
            if (double.IsNaN(currentTime) || currentTime < 0 || currentTime >= duration) return double.NaN;

            var best = double.NaN;
            foreach (var value in MarkerTimes)
            {
                if (double.IsNaN(value) || value < 0) continue;
                if (value > currentTime && value <= duration && (double.IsNaN(best) || value < best))
                    best = value;
            }

            return best;
        }

        /// <summary>取消 MediaEngine 中下一个待触发的时间线标记。</summary>
        /// <remarks>
        /// <para>只取消引擎侧待触发的单个标记，不影响 <see cref="MarkerTimes"/> 集合；集合内容需由调用方自行维护。</para>
        /// <para>将 <see cref="TimelineMarkerTimer"/> 设为 <see cref="double.NaN"/>（或非正值、时长无效）时，其属性变更回调会自动取消引擎标记。</para>
        /// <para>取消后不再发送 <see cref="MediaEngineEvent.TimelineMarker"/> 事件；当 <see cref="Duration"/> 无效、媒体处于错误状态或引擎未创建/已释放时静默返回。</para>
        /// </remarks>
        public void CancelTimelineMarkerTimer()
        {
            if (Duration <= TimeSpan.Zero) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            TimelineMarkerTimer = double.NaN;
            mediaEngine.CancelTimelineMarkerTimer();
        }
        /// <summary>尝试获取 MediaEngine 播放统计信息。</summary>
        /// <param name="statisticId">要查询的统计项。</param>
        /// <param name="value">查询成功后返回的统计值。</param>
        /// <returns>查询成功返回 <c>true</c>；媒体引擎不可用或查询失败返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>结果类型随 <paramref name="statisticId"/> 不同而变化。</para>
        /// <para>返回的 <see cref="SharpDX.Win32.Variant"/> 对应底层 PROPVARIANT。若统计项返回字符串、数组或 COM 对象等非标量类型，调用方应在读取后按 PROPVARIANT 规则清理。</para>
        /// </remarks>
        public bool TryGetStatistics<T>(MediaEngineStatistic statisticId, out T value)
        {
            value = default;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return false;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return false;

            try
            {
                mediaEngine.GetStatistics(statisticId, out Variant statistic);
                try
                {
                    if (statistic.Value == null) return false;
                    if (statistic.Value is T v)
                    {
                        value = v;
                        return true;
                    }
                    return false;
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref statistic);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"({nameof(MEMediaElement)}) GetStatistics Exception: {ex.Message}");
                return false;
            }
        }
        #endregion

    }

}
