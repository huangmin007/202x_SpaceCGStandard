// MSMediaEngine：用 MediaSession 封装、与 SharpDX.MediaFoundation.MediaEngine 接口对齐的播放引擎。
//
// 设计要点：
//   1. 音频：MF 自带 SAR（MediaFactory.CreateAudioRendererActivate），由 PresentationClock 驱动；
//   2. 普通视频（H264/HEVC 等）：D3D11 设备 + DXGIDeviceManager 挂到 MediaSourceEx，拓扑 DXVA Auto，
//      解码后由拓扑加载器自动插转换输出 YUY2 系统内存帧 → SampleGrabber；不可硬解时默认自动回落软解；
//   3. 特殊格式（MOV 内 PNG / HAP / rle ）：输出节点 ConnectMethod.Direct + 输出 subtype=源 subtype，
//      拿到原始压缩块，再交给 SpaceCG.Renderer 下对应渲染器（PngRenderer / HapRenderer / RleRenderer）；
//   4. 取帧模型对齐 MediaEngine 帧服务器：OnVideoStreamTick(out pts) + TransferVideoFrame(dstSurface)，
//      渲染统一在调用方线程执行（D3D9 资源不跨线程）；
//   5. 依赖：SharpDX.MediaFoundation 4.2.0、SharpDX.Direct3D9、SpaceCG.Renderer.*、SpaceCG.Extensions.NativeMethods。
//
// 线程约定：PlaybackEvent 在 MF 工作线程或内部计时器线程触发，回调内不要阻塞过久；
// 所有公开属性/方法可由任意线程调用，但 TransferVideoFrame 必须由持有 D3D9 设备的线程（或自行加锁）调用。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX;
using SharpDX.Direct3D9;
using SpaceCG.Renderer;
using SharpDX.Mathematics.Interop;
using SharpDX.MediaFoundation;
using SharpDX.Win32;

namespace SpaceCG.Media
{
    /// <summary>
    /// 基于 MediaFoundation MediaSession 的播放引擎，接口尽量对齐 <see cref="SharpDX.MediaFoundation.MediaEngine"/> / MediaEngineEx。
    /// <para>支持：音视频播放、暂停/恢复、seek、循环、倍速、音量/静音/左右平衡、流属性查询、时间轴标记、
    /// 硬件解码（自动回落软件解码）与 MOV 内 PNG/HAP/rle 自定义格式直通渲染。</para>
    /// <para>范围：仅面向本地媒体文件，不考虑网络流（http/rtsp 等）与流式缓冲。</para>
    /// </summary>
    public sealed class MSMediaEngine : IDisposable
    {
        // 源 subtype（与 SRMediaElement 中常量一致）
        private static readonly Guid SubtypePng = new Guid("706e6720-767a-494d-b478-f29d25dc9037");
        private static readonly Guid SubtypeRle = new Guid("726c6520-767a-494d-b478-f29d25dc9037");

        private enum RenderKind
        {
            None,
            Yuy2,
            Rgb32,
            Png,
            Rle,
            Hap
        }

        private static int _instanceCount;

        private readonly object _sync = new object();       // Load / Cleanup / Dispose 串行
        private readonly object _frameSync = new object();  // 帧缓冲与渲染器

        // ---- 会话对象 ----
        private int _generation;
        private volatile bool _disposed;
        private MediaSession _session;
        private MediaSessionCallback _sessionCallback;
        private MediaSource _source;
        private MediaSourceEx _sourceEx;
        private PresentationDescriptor _pd;
        private Topology _topology;
        private Clock _clock;
        private ManualResetEvent _sessionClosed;
        private readonly List<IDisposable> _keepAlive = new List<IDisposable>();
        private readonly List<StreamDescriptor> _streamDescriptors = new List<StreamDescriptor>();
        private readonly List<MediaType> _streamTypes = new List<MediaType>();
        private readonly List<Guid> _streamMajorTypes = new List<Guid>();

        // ---- D3D11 / DXGI（硬件解码，跨 Load 复用） ----
        private SharpDX.Direct3D11.Device _d3d11Device;
        private DXGIDeviceManager _dxgiManager;
        private bool _hardwareInUse;
        private int _hardwareConfirmed;     // 0=未判定(或未请求) 1=解析后的拓扑里确有硬件解码 MFT -1=实际为软件解码

        // ---- 音频服务（随会话创建/释放） ----
        private SimpleAudioVolume _simpleVolume;
        private AudioStreamVolume _streamVolume;
        private RateControl _rateControl;
        private RateSupport _rateSupport;

        // ---- 媒体信息 ----
        private string _sourcePath;
        private long _durationTicks;
        private bool _hasVideo;
        private bool _hasAudio;
        private int _numberOfStreams;
        private int _videoStreamIndex = -1;
        private int _audioStreamIndex = -1;
        private int _videoWidth;
        private int _videoHeight;
        private double _videoFrameRate;
        private int _videoDefaultStride;
        private Guid _videoSubtype;
        private RenderKind _renderKind;
        private HapVideoFormat _hapFormat;

        // ---- 播放状态 ----
        private volatile bool _isPlaying;
        private volatile bool _isPaused;
        private volatile bool _isEnded;
        private volatile bool _isSeeking;
        private volatile bool _userPaused;
        private volatile bool _loop;
        private volatile bool _autoPlay = true;
        private int _metadataRaised;
        private int _hasFirstFrame;
        private int _frameStepPending;
        private int _sessionPausedState;    // 1=会话已处于 Paused 状态（由 SessionPaused/Started 事件维护，发出 Start 前需手动清 0）
        private int _pausePending;          // 0=无 1=等待目标帧 2=已排队暂停
        private long _pauseTargetTicks;     // 触发暂停的 PTS 门限（100ns）
        private int _scrubMute;             // 1=抢帧期间临时静音（不动用户的 Muted 状态）
        private volatile bool _fallbackTried;
        private MediaEngineErr _errorCode;
        private MediaEngineNetwork _networkState;
        private ResourceCharacteristics _resourceCharacteristics;

        // ---- 可配置项 ----
        private volatile bool _hardwareDecode = true;
        private double _volume = 1.0;
        private bool _muted;
        private double _balance;
        private double _playbackRate = 1.0;
        private double _defaultPlaybackRate = 1.0;
        private int _audioEndpointRole = -1;
        private int _audioStreamCategory = -1;
        private string _audioEndpointId;
        private bool _realTimeMode;
        private readonly Dictionary<int, bool> _streamSelection = new Dictionary<int, bool>();

        // ---- 帧缓冲（pull 模型） ----
        private IntPtr _frameBuffer;
        private int _frameCapacity;
        private int _frameSize;
        private long _framePts;
        private long _frameDuration;
        private int _frameVersion;
        private int _frameReadVersion;
        private int _frameFlags;
        private bool _hasFrame;
        private D3D9Renderer _renderer;
        private IntPtr _rendererTargetPtr;

        // ---- 统计 ----
        private long _videoFrames;
        private long _renderedFrames;
        private double _fps;
        private long _fpsWindowStartTicks;
        private long _fpsWindowFrames;

        // ---- 时间范围对象工厂（IMFMediaTimeRange） ----
        private MediaEngineClassFactory _timeRangeFactory;

        // ---- 计时器：TimeUpdate / TimelineMarker ----
        private System.Threading.Timer _timer;
        private int _enableTimeUpdate;
        private long _lastTimeUpdateTicks;
        private volatile bool _markerArmed;
        private double _markerTime;

        // =====================================================================================
        // 事件
        // =====================================================================================

        /// <summary>播放事件回调，语义与 <see cref="MediaEngine.PlaybackEvent"/> 一致；在 MF 工作线程/计时器线程触发。</summary>
        public event MediaEngineNotifyDelegate PlaybackEvent;

        /// <summary>诊断日志（可选订阅）。</summary>
        public event Action<string> Log;

        // =====================================================================================
        // 构造 / 释放
        // =====================================================================================

        public MSMediaEngine()
        {
            if (Interlocked.Increment(ref _instanceCount) == 1)
                MediaManager.Startup();
            _networkState = MediaEngineNetwork.Empty;
        }

        public MSMediaEngine(string source) : this()
        {
            Source = source;
        }

        public bool IsDisposed { get { return _disposed; } }

        /// <summary>已收到的视频帧数（本类扩展，诊断/统计用）。</summary>
        public long VideoFrames { get { return Interlocked.Read(ref _videoFrames); } }

        /// <summary>已通过 TransferVideoFrame 渲染的帧数（本类扩展，诊断/统计用）。</summary>
        public long RenderedFrames { get { return Interlocked.Read(ref _renderedFrames); } }

        // =====================================================================================
        // 公开属性（对齐 MediaEngine / MediaEngineEx）
        // =====================================================================================

        /// <summary>本地媒体文件路径；设置后需调用 <see cref="Load"/>（与 MediaEngine 相同）。</summary>
        public string Source
        {
            get { return _sourcePath; }
            set
            {
                lock (_sync)
                {
                    if (_disposed) throw new ObjectDisposedException(GetType().Name);
                    if (_sourcePath == value) return;
                    _sourcePath = value;
                    CleanupSession();
                    ResetLoadState();
                    _networkState = string.IsNullOrEmpty(value) ? MediaEngineNetwork.Empty : MediaEngineNetwork.Idle;
                }
            }
        }

        /// <summary>是否启用硬件解码（D3D11 + DXGI DeviceManager + DXVA Auto）。默认 true；失败/报错时自动回落软件解码。</summary>
        public bool HardwareDecode
        {
            get { return _hardwareDecode; }
            set { _hardwareDecode = value; }
        }

        /// <summary>
        /// 当前会话是否真的在使用硬件解码：已设置 D3D 管理器且解析后的拓扑里选中的是硬件解码 MFT。
        /// 若本机未注册对应格式的硬件解码 MFT，MF 会自动回落软件解码器，此处返回 false。
        /// </summary>
        public bool IsHardwareDecodeInUse
        {
            get
            {
                if (!_hardwareInUse) return false;
                int c = Volatile.Read(ref _hardwareConfirmed);
                return c == 0 || c > 0;   // 拓扑未就绪前按“已请求且启用成功”返回
            }
        }

        /// <summary>当前源是否为自定义直通格式（MOV 内 PNG/HAP/rle）。</summary>
        public bool IsPassthroughFormat { get { return _renderKind != RenderKind.None && _renderKind != RenderKind.Yuy2 && _renderKind != RenderKind.Rgb32; } }

        /// <summary>视频源 subtype（流原始 media type）。</summary>
        public Guid VideoSourceSubtype { get { return _videoSubtype; } }

        /// <summary>错误码（对齐 MediaEngine.ErrorCode）。</summary>
        public MediaEngineErr ErrorCode { get { return _errorCode; } }

        public MediaEngineNetwork NetworkState { get { return _networkState; } }

        public MediaEngineReady ReadyState
        {
            get
            {
                if (_session == null) return MediaEngineReady.HaveNothing;
                if (Volatile.Read(ref _metadataRaised) == 0) return MediaEngineReady.HaveMetadata;
                if (Volatile.Read(ref _hasFirstFrame) == 0) return MediaEngineReady.HaveCurrentData;
                return MediaEngineReady.HaveCurrentData;
            }
        }

        /// <summary>当前时间（秒，对齐 MediaEngine 的双精度秒）。设置即 seek。</summary>
        public double CurrentTime
        {
            get { return CurrentTimeTicks / 1e7; }
            set { SetCurrentTimeEx(value, MediaEngineSeekMode.Normal); }
        }

        private long CurrentTimeTicks
        {
            get
            {
                Clock clock = _clock;
                if (clock == null) return 0;
                try
                {
                    long t, sys;
                    clock.GetCorrelatedTime(0, out t, out sys);
                    return t;
                }
                catch { return 0; }
            }
        }

        public double StartTime { get { return 0.0; } }

        /// <summary>总时长（秒）。</summary>
        public double Duration { get { return _durationTicks / 1e7; } }

        public bool IsPaused { get { return _isPaused; } }

        /// <summary>是否正在播放（本类扩展，等价 !IsPaused && !IsEnded）。</summary>
        public bool IsPlaying { get { return _isPlaying; } }

        public bool IsEnded { get { return _isEnded; } }

        public bool IsSeeking { get { return _isSeeking; } }

        public bool AutoPlay
        {
            get { return _autoPlay; }
            set { _autoPlay = value; }
        }

        public bool Loop
        {
            get { return _loop; }
            set { _loop = value; }
        }

        /// <summary>静音（SimpleAudioVolume）。</summary>
        public bool Muted
        {
            get { return _muted; }
            set
            {
                _muted = value;
                ApplyVolumeState();
            }
        }

        /// <summary>主音量 0~1（SimpleAudioVolume）。</summary>
        public double Volume
        {
            get { return _volume; }
            set
            {
                if (double.IsNaN(value)) return;
                _volume = Math.Max(0.0, Math.Min(1.0, value));
                ApplyVolumeState();
            }
        }

        /// <summary>左右声道平衡 -1（全左）~ +1（全右），0 为居中（AudioStreamVolume 声道增益）。</summary>
        public double Balance
        {
            get { return _balance; }
            set
            {
                if (double.IsNaN(value)) return;
                _balance = Math.Max(-1.0, Math.Min(1.0, value));
                ApplyVolumeState();
            }
        }

        /// <summary>播放速率，1.0 为正常速度（RateControl）。</summary>
        public double PlaybackRate
        {
            get { return _playbackRate; }
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
                    throw new ArgumentOutOfRangeException(nameof(value));
                _playbackRate = value;
                ApplyRate();
            }
        }

        public double DefaultPlaybackRate
        {
            get { return _defaultPlaybackRate; }
            set { _defaultPlaybackRate = value; }
        }

        /// <summary>已缓冲区间（本地文件按整段处理）。返回新建的 IMFMediaTimeRange 对象，调用方负责 Dispose。</summary>
        public MediaTimeRange Buffered
        {
            get
            {
                double d = Duration;
                return CreateTimeRange(0, d > 0 ? d : 0);
            }
        }

        /// <summary>已播放区间（近似：0 → 当前位置）。返回新建的 IMFMediaTimeRange 对象，调用方负责 Dispose。</summary>
        public MediaTimeRange Played
        {
            get
            {
                double t = CurrentTime;
                return CreateTimeRange(0, t > 0 ? t : 0);
            }
        }

        /// <summary>可跳转区间（本地文件按整段处理）。返回新建的 IMFMediaTimeRange 对象，调用方负责 Dispose。</summary>
        public MediaTimeRange Seekable
        {
            get
            {
                double d = Duration;
                return CreateTimeRange(0, d > 0 ? d : 0);
            }
        }

        // SharpDX 4.2 的 MediaEngineClassFactory.CreateTimeRange 是 internal（签名接收已构造的 MediaTimeRange 并回填指针）
        private static readonly MethodInfo CreateTimeRangeMethod = typeof(MediaEngineClassFactory).GetMethod(
            "CreateTimeRange", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        /// <summary>创建 IMFMediaTimeRange：end &gt; start 时写入一个区间，否则为空集合。</summary>
        private MediaTimeRange CreateTimeRange(double start, double end)
        {
            if (CreateTimeRangeMethod == null)
                throw new NotSupportedException("当前 SharpDX.MediaFoundation 版本缺少 CreateTimeRange。");

            MediaEngineClassFactory factory = _timeRangeFactory;
            if (factory == null)
            {
                var created = new MediaEngineClassFactory();
                factory = Interlocked.CompareExchange(ref _timeRangeFactory, created, null) ?? created;
                if (!ReferenceEquals(factory, created)) created.Dispose();
            }

            var range = new MediaTimeRange(IntPtr.Zero);
            try
            {
                CreateTimeRangeMethod.Invoke(factory, new object[] { range });
                if (end > start) range.AddRange(start, end);
                return range;
            }
            catch
            {
                range.Dispose();
                throw;
            }
        }

        // ---- MediaEngineEx 属性 ----

        public int NumberOfStreams { get { return _numberOfStreams; } }

        public ResourceCharacteristics ResourceCharacteristics { get { return _resourceCharacteristics; } }

        public bool IsProtected { get { return false; } }

        public bool IsStereo3D { get { return false; } }

        /// <summary>时间轴标记时间（秒），NaN 或 <=0 表示取消。</summary>
        public double TimelineMarkerTimer
        {
            get { return _markerArmed ? _markerTime : double.NaN; }
            set
            {
                if (double.IsNaN(value) || value <= 0)
                {
                    _markerArmed = false;
                    _markerTime = 0;
                }
                else
                {
                    _markerTime = value;
                    _markerArmed = true;
                }
            }
        }

        /// <summary>仅记录，下一次 Load 生效（本引擎无队列延迟丢帧逻辑）。</summary>
        public bool RealTimeMode
        {
            get { return _realTimeMode; }
            set { _realTimeMode = value; }
        }

        /// <summary>音频端点角色（eConsole=0/eMultimedia=1/eCommunications=2），下一次 Load 生效。</summary>
        public int AudioEndpointRole
        {
            get { return _audioEndpointRole; }
            set { _audioEndpointRole = value; }
        }

        /// <summary>音频流类别（AudioStreamCategory），下一次 Load 生效。</summary>
        public int AudioStreamCategory
        {
            get { return _audioStreamCategory; }
            set { _audioStreamCategory = value; }
        }

        /// <summary>音频输出端点 ID，下一次 Load 生效。</summary>
        public string AudioEndpointId
        {
            get { return _audioEndpointId; }
            set { _audioEndpointId = value; }
        }

        // =====================================================================================
        // 公开方法
        // =====================================================================================

        /// <summary>加载 <see cref="Source"/>：解析媒体源、建立拓扑（音频 SAR + 视频分支）并开始/暂停。</summary>
        public void Load()
        {
            Exception error = null;
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(GetType().Name);
                CleanupSession();
                ResetLoadState();
                _networkState = MediaEngineNetwork.Loading;

                if (string.IsNullOrEmpty(_sourcePath))
                {
                    _networkState = MediaEngineNetwork.NoSource;
                    _errorCode = MediaEngineErr.SourceNotSupported;
                    return;
                }

                string path = NormalizeSourcePath(_sourcePath);
                try
                {
                    try
                    {
                        BuildSession(path, _hardwareDecode, 0, !_autoPlay);
                    }
                    catch (Exception e)
                    {
                        if (_hardwareInUse && _hardwareDecode)
                        {
                            Log?.Invoke("硬件解码会话建立失败，回落软件解码: " + e.Message);
                            CleanupSession();
                            ResetLoadState();
                            _fallbackTried = true;
                            BuildSession(path, false, 0, !_autoPlay);
                        }
                        else throw;
                    }
                }
                catch (Exception e)
                {
                    error = e;
                    CleanupSession();
                }
            }
            if (error != null) ReportLoadError(error);
        }

        /// <summary>开始/恢复播放；结束后调用会从开头重播。</summary>
        public void Play()
        {
            MediaSession session;
            lock (_sync) { session = _session; if (_disposed || session == null) return; }
            _errorCode = MediaEngineErr.Noerror;
            _userPaused = false;
            _isSeeking = false;
            CancelPendingPause();
            bool wasEnded = _isEnded;
            _isEnded = false;
            Interlocked.Exchange(ref _sessionPausedState, 0);
            try
            {
                // 已播到片尾：从头重新开始；否则从暂停点恢复
                if (wasEnded) session.Start(Guid.Empty, TimeVariant(0));
                else session.Start(Guid.Empty, new Variant());
                _isPaused = false;
                _isPlaying = true;
                Raise(MediaEngineEvent.Play, 0, 0);
            }
            catch (SharpDXException e)
            {
                Log?.Invoke("Play failed: " + e.Message);
            }
        }

        /// <summary>暂停播放。</summary>
        public void Pause()
        {
            MediaSession session;
            lock (_sync) { session = _session; if (_disposed || session == null) return; }
            _userPaused = true;
            CancelPendingPause();
            try
            {
                session.Pause();
                _isPaused = true;
                _isPlaying = false;
                Raise(MediaEngineEvent.Pause, 0, 0);
            }
            catch (SharpDXException e)
            {
                Log?.Invoke("Pause failed: " + e.Message);
            }
        }

        /// <summary>按指定模式设置当前位置（本引擎 Approximate 与 Normal 等价，均走精确 seek）。</summary>
        public void SetCurrentTimeEx(double seconds, MediaEngineSeekMode mode)
        {
            Seek(seconds);
        }

        private void Seek(double seconds)
        {
            MediaSession session;
            lock (_sync) { session = _session; if (_disposed || session == null) return; }
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return;
            if (seconds < 0) seconds = 0;
            double dur = Duration;
            if (dur > 0 && seconds > dur) seconds = dur;

            bool keepPaused = _isPaused && !_isPlaying;
            _isSeeking = true;
            _isEnded = false;
            Raise(MediaEngineEvent.Seeking, (long)(seconds * 1e7), 0);
            try
            {
                long ticks = (long)(seconds * 1e7);
                if (keepPaused && _hasVideo)
                {
                    // 暂停态 MF 不向 sink 送样本：先静音短暂跑起来，收到目标 PTS 的帧后再暂停
                    Interlocked.Exchange(ref _pauseTargetTicks, ticks - 100000);
                    Interlocked.Exchange(ref _scrubMute, 1);
                    Interlocked.Exchange(ref _pausePending, 1);
                    ApplyVolumeState();
                }
                session.Start(Guid.Empty, TimeVariant(ticks));
                if (keepPaused && !_hasVideo) session.Pause();
                _userPaused = keepPaused;
            }
            catch (SharpDXException e)
            {
                _isSeeking = false;
                Log?.Invoke("Seek failed: " + e.Message);
                throw;
            }
        }

        /// <summary>查询是否支持指定倍速。</summary>
        public bool IsPlaybackRateSupported(double rate)
        {
            if (rate <= 0) return false;
            EnsureAudioServices();
            RateSupport rs = _rateSupport;
            if (rs == null) return rate >= 0.25 && rate <= 4.0;
            IntPtr p = Marshal.AllocHGlobal(sizeof(float));
            try
            {
                Marshal.WriteInt32(p, 0);
                rs.IsRateSupported(false, (float)rate, p);
                return true;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(p); }
        }

        /// <summary>单帧步进（近似实现：暂停 + 按 1/帧率 seek 到相邻帧时间）。</summary>
        public void FrameStep(bool forward)
        {
            if (_session == null) return;
            double fps = _videoFrameRate > 0 ? _videoFrameRate : 30.0;
            double cur = _hasFrame ? _framePts / 1e7 : CurrentTime;
            double step = 1.0 / fps;
            double target = forward ? cur + step : Math.Max(0.0, cur - step);
            _frameStepPending = 1;
            Seek(target);
        }

        /// <summary>是否包含视频流。</summary>
        public bool HasVideo() { return _hasVideo; }

        /// <summary>是否包含音频流。</summary>
        public bool HasAudio() { return _hasAudio; }

        /// <summary>视频原生像素尺寸。</summary>
        public void GetNativeVideoSize(out int width, out int height)
        {
            width = _videoWidth;
            height = _videoHeight;
        }

        /// <summary>像素宽高比（x:y）。</summary>
        public void GetVideoAspectRatio(out int x, out int y)
        {
            x = 1;
            y = 1;
            MediaType mt = GetStreamMediaType(_videoStreamIndex);
            if (mt == null) return;
            try
            {
                long par = mt.Get(MediaTypeAttributeKeys.PixelAspectRatio);
                int num = (int)(par >> 32);
                int den = (int)(par & 0xFFFFFFFFL);
                if (num > 0 && den > 0) { x = num; y = den; }
            }
            catch { }
        }

        /// <summary>简单能力查询（按 MIME/扩展名粗判）。</summary>
        public MediaEngineCanPlay CanPlayType(string type)
        {
            if (string.IsNullOrEmpty(type)) return MediaEngineCanPlay.NotSupported;
            string s = type.ToLowerInvariant();
            if (s.Contains("mp4") || s.Contains("mov") || s.Contains("h264") || s.Contains("h265") ||
                s.Contains("hevc") || s.Contains("avc") || s.Contains("png") || s.Contains("hap") ||
                s.Contains("rle") || s.Contains("qtrle") || s.Contains("m4v") || s.Contains("aac") || s.Contains("mp3"))
                return MediaEngineCanPlay.Probably;
            if (s.StartsWith("video/") || s.StartsWith("audio/")) return MediaEngineCanPlay.Maybe;
            return MediaEngineCanPlay.NotSupported;
        }

        // ---- 帧服务器接口（对齐 MediaEngine / MediaEngineEx） ----

        /// <summary>
        /// 是否有一帧新画面可取。返回 true 时 <paramref name="pts"/> 为该帧 100ns PTS；
        /// 与 <see cref="TransferVideoFrame"/> 配套：先 tick 再画，也可直接重复调用 Transfer 重绘当前帧。
        /// </summary>
        public bool OnVideoStreamTick(out long pts)
        {
            lock (_frameSync)
            {
                pts = _framePts;
                if (!_hasFrame || _frameVersion == _frameReadVersion) return false;
                _frameReadVersion = _frameVersion;
                return true;
            }
        }

        /// <summary>
        /// 把当前画面绘制到 D3D9 RenderTarget（要求 A8R8G8B8、Usage.RenderTarget，且尺寸等于视频原生尺寸）。
        /// 内部按源 subtype 懒创建/复用对应渲染器（PNG/HAP/RLE/YUY2/RGB32）。
        /// </summary>
        public void TransferVideoFrame(Surface destination)
        {
            if (destination == null || destination.IsDisposed)
                throw new ArgumentNullException(nameof(destination));

            lock (_frameSync)
            {
                if (!_hasFrame || _frameBuffer == IntPtr.Zero || _frameSize <= 0) return;

                SurfaceDescription desc = destination.Description;
                if (_videoWidth > 0 && _videoHeight > 0 &&
                    (desc.Width != _videoWidth || desc.Height != _videoHeight))
                    throw new ArgumentException("目标 RT 尺寸(" + desc.Width + "x" + desc.Height +
                        ")必须与视频原生尺寸(" + _videoWidth + "x" + _videoHeight + ")一致", nameof(destination));

                if (_renderer == null || _renderer.IsDisposed || _rendererTargetPtr != destination.NativePointer)
                {
                    DisposeRenderer();
                    _renderer = CreateRenderer(destination);
                    _rendererTargetPtr = destination.NativePointer;
                }

                int value;
                switch (_renderKind)
                {
                    case RenderKind.Yuy2:
                        // 防御：若拿到的不是完整解码帧（如意外收到压缩块），直接跳过，避免越界读崩溃
                        if (_videoWidth > 0 && _videoHeight > 0 &&
                            _frameSize < _videoWidth * 2 * _videoHeight) return;
                        value = _videoWidth * 2;
                        break;
                    case RenderKind.Rgb32:
                        if (_videoWidth > 0 && _videoHeight > 0 &&
                            _frameSize < _videoWidth * 4 * _videoHeight) return;
                        value = _videoDefaultStride > 0 ? _videoDefaultStride : _videoWidth * 4;
                        break;
                    default:
                        value = _frameSize;
                        break;
                }
                _renderer.Render(new IntPtr[] { _frameBuffer }, new int[] { value });
                Interlocked.Increment(ref _renderedFrames);
            }
        }

        // ---- 流选择与属性查询 ----

        /// <summary>流是否处于选中状态。</summary>
        public bool GetStreamSelection(int index)
        {
            PresentationDescriptor pd = _pd;
            if (pd == null || index < 0 || index >= _numberOfStreams) return false;
            try
            {
                RawBool selected;
                using (StreamDescriptor sd = pd.GetStreamDescriptorByIndex(index, out selected))
                    return selected;
            }
            catch { return false; }
        }

        /// <summary>设置流选择（记录偏好；调用 ApplyStreamSelections 或下一次 Load 生效）。</summary>
        public void SetStreamSelection(int index, bool selected)
        {
            _streamSelection[index] = selected;
        }

        /// <summary>应用流选择（若已加载则按当前时间与暂停状态重建会话）。</summary>
        public void ApplyStreamSelections()
        {
            lock (_sync)
            {
                if (_disposed || _session == null || string.IsNullOrEmpty(_sourcePath)) return;
                double pos = CurrentTime;
                bool wasPaused = _isPaused && !_isPlaying;
                string path = NormalizeSourcePath(_sourcePath);
                bool hw = _hardwareInUse;
                CleanupSession();
                ResetLoadState();
                _userPaused = wasPaused;
                try { BuildSession(path, hw, (long)(pos * 1e7), wasPaused); }
                catch (Exception e)
                {
                    Log?.Invoke("ApplyStreamSelections failed: " + e.Message);
                    ReportLoadError(e);
                }
            }
        }

        /// <summary>读取流属性（MajorType / FrameSize / FrameRate / AvgBitrate / Audio* 等）。</summary>
        public bool TryGetStreamAttribute(int streamIndex, Guid key, out Guid value)
        {
            value = Guid.Empty;
            object o;
            if (!TryGetRawAttribute(GetStreamMediaType(streamIndex), key, out o)) return false;
            if (o is Guid) { value = (Guid)o; return true; }
            return false;
        }

        public bool TryGetStreamAttribute(int streamIndex, Guid key, out uint value)
        {
            value = 0;
            object o;
            if (!TryGetRawAttribute(GetStreamMediaType(streamIndex), key, out o)) return false;
            try { value = Convert.ToUInt32(o); return true; } catch { return false; }
        }

        public bool TryGetStreamAttribute(int streamIndex, Guid key, out int value)
        {
            value = 0;
            object o;
            if (!TryGetRawAttribute(GetStreamMediaType(streamIndex), key, out o)) return false;
            try { value = Convert.ToInt32(o); return true; } catch { return false; }
        }

        public bool TryGetStreamAttribute(int streamIndex, Guid key, out ulong value)
        {
            value = 0;
            object o;
            if (!TryGetRawAttribute(GetStreamMediaType(streamIndex), key, out o)) return false;
            try { value = Convert.ToUInt64(o); return true; } catch { return false; }
        }

        public bool TryGetStreamAttribute(int streamIndex, Guid key, out double value)
        {
            value = 0;
            object o;
            if (!TryGetRawAttribute(GetStreamMediaType(streamIndex), key, out o)) return false;
            try { value = Convert.ToDouble(o); return true; } catch { return false; }
        }

        /// <summary>读取展示层属性（PresentationDescriptor 属性，如 Duration）。</summary>
        public bool TryGetPresentationAttribute(Guid key, out Guid value)
        {
            value = Guid.Empty;
            object o;
            if (!TryGetRawAttribute(_pd, key, out o)) return false;
            if (o is Guid) { value = (Guid)o; return true; }
            return false;
        }

        public bool TryGetPresentationAttribute(Guid key, out uint value)
        {
            value = 0;
            object o;
            if (!TryGetRawAttribute(_pd, key, out o)) return false;
            try { value = Convert.ToUInt32(o); return true; } catch { return false; }
        }

        public bool TryGetPresentationAttribute(Guid key, out ulong value)
        {
            value = 0;
            object o;
            if (!TryGetRawAttribute(_pd, key, out o)) return false;
            try { value = Convert.ToUInt64(o); return true; } catch { return false; }
        }

        /// <summary>读取统计项（帧计数/FPS 为真实值，缓冲/下载类为近似值）。</summary>
        public bool TryGetStatistics(MediaEngineStatistic statistic, out Variant value)
        {
            value = new Variant();
            switch (statistic)
            {
                case MediaEngineStatistic.FramesRendered:
                    value.Value = (uint)Math.Min(uint.MaxValue, (ulong)Interlocked.Read(ref _renderedFrames));
                    return true;
                case MediaEngineStatistic.FramesDropped:
                    value.Value = 0u;
                    return true;
                case MediaEngineStatistic.BytesDownloaded:
                    value.Value = 0u;
                    return true;
                case MediaEngineStatistic.BufferProgress:
                    value.Value = Volatile.Read(ref _metadataRaised) != 0 ? 1.0 : 0.0;
                    return true;
                case MediaEngineStatistic.FramesPerSecond:
                    value.Value = _fps;
                    return true;
                case MediaEngineStatistic.PlaybackJitter:
                    value.Value = 0.0;
                    return true;
                case MediaEngineStatistic.FramesCorrupted:
                    value.Value = 0u;
                    return true;
                case MediaEngineStatistic.TotalFrameDelay:
                    value.Value = 0u;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>开启/关闭 TimeUpdate 定时事件（约 250ms 一次，对齐 MediaEngine 的 EnableTimeUpdateTimer）。</summary>
        public void EnableTimeUpdateTimer(bool enabled)
        {
            Volatile.Write(ref _enableTimeUpdate, enabled ? 1 : 0);
            Interlocked.Exchange(ref _lastTimeUpdateTicks, 0);
            if (enabled) StartTimer();
        }

        public void CancelTimelineMarkerTimer()
        {
            _markerArmed = false;
        }

        /// <summary>关闭引擎：停止会话并释放媒体相关资源（引擎对象仍可再次 Load）。</summary>
        public void Shutdown()
        {
            lock (_sync)
            {
                CleanupSession();
                ResetLoadState();
                _networkState = MediaEngineNetwork.Empty;
                ReleaseD3D11();
            }
            lock (_frameSync)
            {
                DisposeRenderer();
                if (_frameBuffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_frameBuffer);
                    _frameBuffer = IntPtr.Zero;
                    _frameCapacity = 0;
                }
                _hasFrame = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { Shutdown(); } catch (Exception e) { Log?.Invoke("Shutdown exception: " + e.Message); }
            System.Threading.Timer t = _timer;
            _timer = null;
            if (t != null) { try { t.Dispose(); } catch { } }
            MediaEngineClassFactory trf = Interlocked.Exchange(ref _timeRangeFactory, null);
            if (trf != null) { try { trf.Dispose(); } catch { } }
            if (Interlocked.Decrement(ref _instanceCount) == 0)
            {
                try { MediaManager.Shutdown(); } catch { }
            }
        }

        // =====================================================================================
        // 会话建立
        // =====================================================================================

        private void BuildSession(string path, bool useHardware, long startTicks, bool startPaused)
        {
            int gen = Interlocked.Increment(ref _generation);
            var closed = new ManualResetEvent(false);
            _sessionClosed = closed;

            MediaFactory.CreateMediaSession(null, out _session);
            _clock = _session.Clock;
            _sessionCallback = new MediaSessionCallback(_session, evt => OnSessionEvent(gen, evt));

            using (var resolver = new SourceResolver())
            using (var obj = resolver.CreateObjectFromURL(path, SourceResolverFlags.MediaSource, out ObjectType type))
            {
                Guid iid = typeof(MediaSource).GUID;
                Result hr = obj.QueryInterface(ref iid, out IntPtr srcPtr);
                if (!hr.Success) throw new SharpDXException(hr);
                _source = new MediaSource(srcPtr);
            }
            _resourceCharacteristics = (ResourceCharacteristics)_source.Characteristics;

            _hardwareInUse = false;
            Interlocked.Exchange(ref _hardwareConfirmed, 0);
            if (useHardware)
            {
                try
                {
                    EnsureD3D11();
                    _sourceEx = _source.QueryInterface<MediaSourceEx>();
                    MSMediaEngineNative.SetD3DManager(_sourceEx, _dxgiManager);
                    _hardwareInUse = true;
                }
                catch (Exception e)
                {
                    Log?.Invoke("启用硬件解码失败（回落软件解码）: " + e.Message);
                    if (_sourceEx != null) { try { _sourceEx.Dispose(); } catch { } _sourceEx = null; }
                    _hardwareInUse = false;
                }
            }

            _source.CreatePresentationDescriptor(out _pd);
            try { _durationTicks = _pd.Get(PresentationDescriptionAttributeKeys.Duration); }
            catch { _durationTicks = 0; }

            MediaFactory.CreateTopology(out _topology);
            _topology.Set(TopologyAttributeKeys.DXVAMode,
                (int)(_hardwareInUse ? TopologyDxvaMode.Default : TopologyDxvaMode.None));

            _numberOfStreams = _pd.StreamDescriptorCount;
            for (int i = 0; i < _numberOfStreams; i++)
            {
                RawBool selected;
                StreamDescriptor sd = _pd.GetStreamDescriptorByIndex(i, out selected);
                _streamDescriptors.Add(sd);

                MediaTypeHandler handler = sd.MediaTypeHandler;
                MediaType cur = MSMediaEngineNative.GetCurrentMediaType(handler);
                _streamTypes.Add(cur);
                handler.Dispose();

                Guid major = cur.Get(MediaTypeAttributeKeys.MajorType);
                Guid sub = cur.Get(MediaTypeAttributeKeys.Subtype);
                _streamMajorTypes.Add(major);

                bool want = selected;
                bool overrideFlag;
                if (_streamSelection.TryGetValue(i, out overrideFlag)) want = overrideFlag;
                if (!want) continue;

                if (major == MediaTypeGuids.Video)
                {
                    if (_videoStreamIndex < 0)
                    {
                        _videoStreamIndex = i;
                        _hasVideo = true;
                        ReadVideoInfo(i, cur, sub);
                        AddVideoBranch(sd, sub);
                    }
                }
                else if (major == MediaTypeGuids.Audio)
                {
                    if (_audioStreamIndex < 0)
                    {
                        _audioStreamIndex = i;
                        _hasAudio = true;
                        AddAudioBranch(sd);
                    }
                }
            }

            _session.SetTopology(SessionSetTopologyFlags.None, _topology);

            // SetTopology 后须立即 Start。AutoPlay=false（或带位置暂停加载）时：
            // 有视频则先静音抢跑到目标帧，在 OnVideoSample 拿到该帧后再 Pause（暂停态 MF 不出帧）；
            // 纯音频没有“首帧”可等，直接 Start 后立即 Pause。
            if (startPaused)
            {
                _userPaused = true;
                _isPaused = true;
                _isPlaying = false;
                if (_hasVideo)
                {
                    Interlocked.Exchange(ref _pauseTargetTicks, startTicks - 100000);
                    Interlocked.Exchange(ref _scrubMute, 1);
                    Interlocked.Exchange(ref _pausePending, 1);
                }
            }

            if (startTicks > 0)
                _session.Start(Guid.Empty, TimeVariant(startTicks));
            else
                _session.Start(Guid.Empty, new Variant());

            if (startPaused && !_hasVideo)
                _session.Pause();
            else if (!startPaused)
            {
                _userPaused = false;
                _isPlaying = true;
            }

            _networkState = MediaEngineNetwork.Idle;
            StartTimer();
        }

        private void ReadVideoInfo(int streamIndex, MediaType cur, Guid sub)
        {
            _videoSubtype = sub;
            _renderKind = RenderKind.None;
            _hapFormat = HapVideoFormat.Unknown;

            if (sub == SubtypePng) _renderKind = RenderKind.Png;
            else if (sub == SubtypeRle || RleRenderer.IsQtrle(sub)) _renderKind = RenderKind.Rle;
            else if (HapRenderer.IsHap(sub))
            {
                _renderKind = RenderKind.Hap;
                _hapFormat = HapRenderer.FormatFromSubtype(sub);
            }
            else _renderKind = RenderKind.Yuy2;   // 普通压缩流：解码输出统一为 YUY2

            try
            {
                long fs = cur.Get(MediaTypeAttributeKeys.FrameSize);
                _videoWidth = (int)(fs >> 32);
                _videoHeight = (int)(fs & 0xFFFFFFFFL);
            }
            catch { _videoWidth = 0; _videoHeight = 0; }

            try
            {
                long fr = cur.Get(MediaTypeAttributeKeys.FrameRate);
                int num = (int)(fr >> 32);
                int den = (int)(fr & 0xFFFFFFFFL);
                _videoFrameRate = den > 0 ? num / (double)den : 0;
            }
            catch { _videoFrameRate = 0; }

            try { _videoDefaultStride = cur.Get(MediaTypeAttributeKeys.DefaultStride); }
            catch { _videoDefaultStride = 0; }
        }

        private void AddVideoBranch(StreamDescriptor sd, Guid sourceSubtype)
        {
            // 仅 PNG / RLE(QTRLE) / HAP 这类 MF 没有硬件/软件解码器的格式才直通原始压缩帧；
            // 普通 H264/HEVC 等必须让拓扑自动插入解码 + 颜色转换，以 YUY2 输出到 grabber。
            bool passthrough = IsPassthroughFormat;
            using (var srcNode = CreateSourceNode(sd))
            using (var mt = new MediaType())
            {
                mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                mt.Set(MediaTypeAttributeKeys.Subtype, passthrough ? sourceSubtype : VideoFormatGuids.YUY2);

                var grabber = new GrabberCallback(this, _generation);
                _keepAlive.Add(grabber);
                Activate activate;
                MSMediaEngineNative.CreateGrabber(mt, grabber, out activate);
                _keepAlive.Add(activate);

                using (var outNode = CreateOutputNode(activate))
                {
                    if (passthrough)
                        outNode.Set(TopologyNodeAttributeKeys.ConnectMethod, (int)ConnectMethod.Direct);
                    srcNode.ConnectOutput(0, outNode, 0);
                    _topology.AddNode(outNode);
                }
                _topology.AddNode(srcNode);
            }
        }

        private void AddAudioBranch(StreamDescriptor sd)
        {
            using (var srcNode = CreateSourceNode(sd))
            {
                Activate activate;
                MediaFactory.CreateAudioRendererActivate(out activate);
                try
                {
                    if (_audioEndpointRole >= 0)
                        activate.Set(AudioRendererAttributeKeys.EndpointRole, _audioEndpointRole);
                    if (_audioStreamCategory >= 0)
                        activate.Set(AudioRendererAttributeKeys.StreamCategory, _audioStreamCategory);
                    if (!string.IsNullOrEmpty(_audioEndpointId))
                        MSMediaEngineNative.SetAudioEndpointId(activate, _audioEndpointId);
                }
                catch (Exception e) { Log?.Invoke("音频渲染器属性设置失败: " + e.Message); }
                _keepAlive.Add(activate);

                using (var outNode = CreateOutputNode(activate))
                {
                    srcNode.ConnectOutput(0, outNode, 0);
                    _topology.AddNode(outNode);
                }
                _topology.AddNode(srcNode);
            }
        }

        private TopologyNode CreateSourceNode(StreamDescriptor sd)
        {
            TopologyNode node;
            MediaFactory.CreateTopologyNode(TopologyType.SourceStreamNode, out node);
            node.Set(TopologyNodeAttributeKeys.Source.Guid, _source);
            node.Set(TopologyNodeAttributeKeys.PresentationDescriptor.Guid, _pd);
            node.Set(TopologyNodeAttributeKeys.StreamDescriptor.Guid, sd);
            return node;
        }

        private TopologyNode CreateOutputNode(Activate activate)
        {
            TopologyNode node;
            MediaFactory.CreateTopologyNode(TopologyType.OutputNode, out node);
            MSMediaEngineNative.SetObject(node, activate);
            return node;
        }

        private void EnsureD3D11()
        {
            if (_d3d11Device != null && _dxgiManager != null) return;
            try
            {
                _d3d11Device = new SharpDX.Direct3D11.Device(
                    SharpDX.Direct3D.DriverType.Hardware,
                    SharpDX.Direct3D11.DeviceCreationFlags.BgraSupport | SharpDX.Direct3D11.DeviceCreationFlags.VideoSupport);
                _dxgiManager = new DXGIDeviceManager();
                _dxgiManager.ResetDevice(_d3d11Device);
            }
            catch
            {
                ReleaseD3D11();
                throw;
            }
        }

        private void ReleaseD3D11()
        {
            if (_dxgiManager != null) { try { _dxgiManager.Dispose(); } catch { } _dxgiManager = null; }
            if (_d3d11Device != null) { try { _d3d11Device.Dispose(); } catch { } _d3d11Device = null; }
            _hardwareInUse = false;
            Interlocked.Exchange(ref _hardwareConfirmed, 0);
        }

        // =====================================================================================
        // 会话清理 / 状态复位
        // =====================================================================================

        private void CleanupSession()
        {
            Interlocked.Increment(ref _generation); // 先让旧会话的事件回调失效

            MediaSession session = _session;
            _session = null;
            if (session != null)
            {
                try { session.Stop(); } catch { }
                try { session.Close(); } catch { }
                ManualResetEvent closed = _sessionClosed;
                if (closed != null) { try { closed.WaitOne(2000); } catch { } }
                MediaSessionCallback cb = _sessionCallback;
                _sessionCallback = null;
                if (cb != null) { try { cb.Dispose(); } catch { } }
                try { session.Shutdown(); } catch { }
                try { session.Dispose(); } catch { }
            }
            ManualResetEvent ev = _sessionClosed;
            _sessionClosed = null;
            if (ev != null) { try { ev.Dispose(); } catch { } }

            for (int i = 0; i < _keepAlive.Count; i++)
            {
                try { _keepAlive[i].Dispose(); } catch { }
            }
            _keepAlive.Clear();

            DisposeAudioServices();

            if (_sourceEx != null) { try { _sourceEx.Dispose(); } catch { } _sourceEx = null; }
            if (_source != null)
            {
                try { _source.Shutdown(); } catch { }
                try { _source.Dispose(); } catch { }
                _source = null;
            }
            for (int i = 0; i < _streamTypes.Count; i++) { try { _streamTypes[i].Dispose(); } catch { } }
            _streamTypes.Clear();
            _streamMajorTypes.Clear();
            for (int i = 0; i < _streamDescriptors.Count; i++) { try { _streamDescriptors[i].Dispose(); } catch { } }
            _streamDescriptors.Clear();
            if (_pd != null) { try { _pd.Dispose(); } catch { } _pd = null; }
            if (_topology != null) { try { _topology.Dispose(); } catch { } _topology = null; }
            if (_clock != null) { try { _clock.Dispose(); } catch { } _clock = null; }

            StopTimer();

            lock (_frameSync) { DisposeRenderer(); }
            _hardwareInUse = false;
        }

        private void ResetLoadState()
        {
            _durationTicks = 0;
            _hasVideo = false;
            _hasAudio = false;
            _numberOfStreams = 0;
            _videoStreamIndex = -1;
            _audioStreamIndex = -1;
            _videoWidth = 0;
            _videoHeight = 0;
            _videoFrameRate = 0;
            _videoDefaultStride = 0;
            _videoSubtype = Guid.Empty;
            _renderKind = RenderKind.None;
            _hapFormat = HapVideoFormat.Unknown;
            _resourceCharacteristics = ResourceCharacteristics.None;

            _isPlaying = false;
            _isPaused = false;
            _isEnded = false;
            _isSeeking = false;
            _userPaused = false;
            _metadataRaised = 0;
            _hasFirstFrame = 0;
            _frameStepPending = 0;
            _pausePending = 0;
            _pauseTargetTicks = 0;
            _scrubMute = 0;
            _sessionPausedState = 0;
            _fallbackTried = false;
            _errorCode = MediaEngineErr.Noerror;

            _videoFrames = 0;
            _renderedFrames = 0;
            _fps = 0;
            _fpsWindowStartTicks = 0;
            _fpsWindowFrames = 0;
            _markerArmed = false;
            _markerTime = 0;

            lock (_frameSync)
            {
                _hasFrame = false;
                _frameSize = 0;
                _framePts = 0;
                _frameDuration = 0;
                _frameFlags = 0;
                _frameVersion++;
                _frameReadVersion = _frameVersion;
            }
        }

        private void ReportLoadError(Exception e)
        {
            int hr = e.HResult;
            _errorCode = MediaEngineErr.SourceNotSupported;
            _networkState = MediaEngineNetwork.NoSource;
            Log?.Invoke("Load failed: 0x" + hr.ToString("X8") + " " + e.Message);
            Raise(MediaEngineEvent.Error, (long)_errorCode, hr);
        }

        // =====================================================================================
        // 会话事件
        // =====================================================================================

        private void OnSessionEvent(int gen, MediaEvent evt)
        {
            MediaEventTypes type = MediaEventTypes.Unknown;
            Result status = default(Result);
            try
            {
                type = evt.TypeInfo;
                status = evt.Status;
            }
            catch { }
            finally { try { evt.Dispose(); } catch { } }

            if (_disposed || gen != Volatile.Read(ref _generation)) return;

            try
            {
                switch (type)
                {
                    case MediaEventTypes.SessionTopologyStatus:
                        // 首个 TopologyStatus 即 MF_TOPOSTATUS_READY(100)，随后才 Started / 出帧
                        OnTopologyReady();
                        break;

                    case MediaEventTypes.SessionStarted:
                        Interlocked.Exchange(ref _sessionPausedState, 0);
                        OnSessionStarted();
                        break;

                    case MediaEventTypes.SessionPaused:
                        Interlocked.Exchange(ref _sessionPausedState, 1);
                        _isPaused = true;
                        _isPlaying = false;
                        break;

                    case MediaEventTypes.SessionEnded:
                        OnSessionEnded();
                        break;

                    case MediaEventTypes.SessionRateChanged:
                        SyncRateFromSession();
                        Raise(MediaEngineEvent.RateChange, 0, 0);
                        break;

                    case MediaEventTypes.SessionClosed:
                        ManualResetEvent closed = _sessionClosed;
                        if (closed != null) { try { closed.Set(); } catch { } }
                        break;

                    case MediaEventTypes.Error:
                        OnSessionError(gen, status.Code);
                        break;
                }
            }
            catch (Exception e)
            {
                Log?.Invoke("OnSessionEvent(" + type + ") exception: " + e.Message);
            }
        }

        private void OnTopologyReady()
        {
            if (Interlocked.Exchange(ref _metadataRaised, 1) != 0) return;
            ConfirmHardwareDecoder();
            EnsureAudioServices();
            ApplyVolumeState();
            ApplyRate();
            Raise(MediaEngineEvent.DurationChange, 0, 0);
            Raise(MediaEngineEvent.LoadedMetadata, 0, 0);
            Raise(MediaEngineEvent.CanPlay, 0, 0);
        }

        /// <summary>
        /// 解析后的拓扑落到实际所选解码器：枚举本机该 subtype 的硬件解码 MFT 的 CLSID，
        /// 与拓扑中 TransformNode 的 TransformObjectid 比对，确认硬件解码是否真的生效。
        /// </summary>
        private void ConfirmHardwareDecoder()
        {
            if (!_hardwareInUse)
            {
                Interlocked.Exchange(ref _hardwareConfirmed, -1);
                return;
            }
            try
            {
                HashSet<Guid> hwClsids = new HashSet<Guid>();
                if (_renderKind == RenderKind.Yuy2 && _videoSubtype != Guid.Empty)
                {
                    var input = new TRegisterTypeInformation
                    {
                        GuidMajorType = MediaTypeGuids.Video,
                        GuidSubtype = _videoSubtype
                    };
                    Activate[] acts = MediaFactory.FindTransform(TransformCategoryGuids.VideoDecoder,
                        TransformEnumFlag.Hardware, input, null);
                    if (acts != null)
                    {
                        foreach (Activate a in acts)
                        {
                            using (a)
                            {
                                try
                                {
                                    object v = a.Get(TransformAttributeKeys.MftTransformClsidAttribute.Guid);
                                    if (v is Guid) hwClsids.Add((Guid)v);
                                }
                                catch { }
                            }
                        }
                    }
                }

                bool found = false;
                if (hwClsids.Count > 0)
                {
                    Topology full;
                    _session.GetFullTopology((int)SessionGetFullTopologyFlags.Current, 0, out full);
                    if (full != null)
                    {
                        using (full)
                        {
                            MethodInfo mi = typeof(Topology).GetMethod("GetNodeCount",
                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            if (mi != null)
                            {
                                object[] argc = { null };
                                mi.Invoke(full, argc);
                                int count = Convert.ToInt32(argc[0]);
                                for (short i = 0; i < count && !found; i++)
                                {
                                    TopologyNode node;
                                    full.GetNode(i, out node);
                                    using (node)
                                    {
                                        if (node.NodeType != TopologyType.TransformNode) continue;
                                        try
                                        {
                                            object v = ((MediaAttributes)node).Get(TopologyNodeAttributeKeys.TransformObjectid.Guid);
                                            if (v is Guid && hwClsids.Contains((Guid)v)) found = true;
                                        }
                                        catch { }
                                    }
                                }
                            }
                        }
                    }
                }

                Interlocked.Exchange(ref _hardwareConfirmed, found ? 1 : -1);
                if (!found)
                    Log?.Invoke("未使用硬件解码器：本机未注册该格式(subtype " + _videoSubtype.ToString("N").Substring(0, 8) +
                                ")的硬件解码 MFT，或拓扑选择了软件解码器，MF 已自动回落软件解码");
            }
            catch (Exception e)
            {
                Log?.Invoke("确认硬件解码器失败: " + e.Message);
            }
        }

        private void OnSessionStarted()
        {
            EnsureAudioServices();
            ApplyVolumeState();
            ApplyRate();

            bool wasSeeking = _isSeeking;
            _isSeeking = false;
            if (_userPaused)
            {
                _isPaused = true;
                _isPlaying = false;
            }
            else
            {
                _isPaused = false;
                _isPlaying = true;
            }

            if (wasSeeking)
            {
                Raise(MediaEngineEvent.Seeked, 0, 0);
                if (Interlocked.Exchange(ref _frameStepPending, 0) != 0)
                    Raise(MediaEngineEvent.FrameStepCompleted, 0, 0);
            }
            if (!_userPaused)
                Raise(MediaEngineEvent.Playing, 0, 0);
        }

        private void OnSessionEnded()
        {
            if (_loop && !_disposed)
            {
                try
                {
                    _isEnded = false;
                    _session.Start(Guid.Empty, TimeVariant(0));
                    return;
                }
                catch (Exception e)
                {
                    Log?.Invoke("循环重播失败: " + e.Message);
                }
            }
            _isEnded = true;
            _isPlaying = false;
            Raise(MediaEngineEvent.Ended, 0, 0);
        }

        private void OnSessionError(int gen, int hr)
        {
            // 硬件解码会话失败且尚未出帧：自动回落软件解码重试一次
            if (_hardwareInUse && _hardwareDecode && !_fallbackTried &&
                Volatile.Read(ref _videoFrames) == 0 && !string.IsNullOrEmpty(_sourcePath))
            {
                _fallbackTried = true;
                int capturedGen = gen;
                ThreadPool.QueueUserWorkItem(delegate { FallbackToSoftware(capturedGen); });
                return;
            }

            MediaEngineErr code;
            if (hr == unchecked((int)0xC00D36C4) || hr == unchecked((int)0xC00D36B4) ||
                hr == unchecked((int)0xC00D36C0) || hr == unchecked((int)0x80070002) ||
                hr == unchecked((int)0xC00D36FA))
                code = MediaEngineErr.SourceNotSupported;
            else if (Volatile.Read(ref _metadataRaised) == 0)
                code = MediaEngineErr.SourceNotSupported;
            else
                code = MediaEngineErr.Decode;

            _errorCode = code;
            Log?.Invoke("MF session error: 0x" + hr.ToString("X8"));
            Raise(MediaEngineEvent.Error, (long)code, hr);
        }

        private void FallbackToSoftware(int capturedGen)
        {
            Exception error = null;
            lock (_sync)
            {
                if (_disposed || capturedGen != Volatile.Read(ref _generation)) return;
                if (string.IsNullOrEmpty(_sourcePath)) return;

                string path = NormalizeSourcePath(_sourcePath);
                bool wasPaused = _userPaused || !_autoPlay;
                double rate = _playbackRate;
                Log?.Invoke("检测到硬件解码失败，自动回落软件解码重试");

                CleanupSession();
                ResetLoadState();
                _fallbackTried = true;
                _playbackRate = rate;
                try
                {
                    BuildSession(path, false, 0, wasPaused);
                }
                catch (Exception e)
                {
                    error = e;
                    CleanupSession();
                }
            }
            if (error != null) ReportLoadError(error);
        }

        // =====================================================================================
        // “抢帧后暂停”辅助（暂停态取帧 / AutoPlay=false 首帧）
        // =====================================================================================

        private void CancelPendingPause()
        {
            Interlocked.Exchange(ref _pausePending, 0);
            if (Interlocked.Exchange(ref _scrubMute, 0) != 0)
                ApplyVolumeState();
        }

        /// <summary>
        /// 发出 Pause 并等到“会话状态确实回到 Paused（SessionPaused 事件）且时钟停住”再返回；
        /// 异步命令在 seek/preroll 期间可能被吞掉或被稍后到达的 Started 重新拉起，故带重试与二次确认。
        /// </summary>
        private void WaitSessionPaused(MediaSession session)
        {
            for (int i = 0; i < 6; i++)
            {
                try { session.Pause(); } catch { }
                var sw = Stopwatch.StartNew();
                bool paused = false;
                while (sw.ElapsedMilliseconds < 500)
                {
                    if (Volatile.Read(ref _sessionPausedState) == 1) { paused = true; break; }
                    Thread.Sleep(10);
                }
                if (paused && WaitClockStopped(150))
                {
                    // 再观察一小段，确认没被稍后到达的异步命令重新拉起
                    Thread.Sleep(40);
                    if (WaitClockStopped(150)) return;
                    Interlocked.Exchange(ref _sessionPausedState, 0);
                }
            }
        }

        /// <summary>等待演示时钟读数停止变化（已暂停）最多 timeoutMs 毫秒。</summary>
        private bool WaitClockStopped(int timeoutMs)
        {
            long prev = CurrentTimeTicks;
            int stable = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Thread.Sleep(15);
                long cur = CurrentTimeTicks;
                if (cur == prev)
                {
                    if (++stable >= 2) return true;
                }
                else
                {
                    stable = 0;
                    prev = cur;
                }
            }
            return false;
        }

        private void FinishPendingPause(int gen)
        {
            lock (_sync)
            {
                if (_disposed || gen != Volatile.Read(ref _generation)) return;
                MediaSession session = _session;
                bool queued = Interlocked.Exchange(ref _pausePending, 0) != 0;
                bool unmute = Interlocked.Exchange(ref _scrubMute, 0) != 0;
                if (queued && session != null && _userPaused)
                {
                    long framePts;
                    lock (_frameSync) { framePts = _framePts; }
                    _isPaused = true;
                    _isPlaying = false;

                    // 先让抢跑的会话确实回到 Paused 状态
                    WaitSessionPaused(session);

                    // 抢跑期间时钟随 seek 准备耗时一起前进（可能多走数百 ms）。
                    // 再用“暂停态 seek”把位置拉回已到手那一帧的 PTS（暂停态 seek 不向 sink 送帧，只校准位置）；
                    // 若校准后的 Pause 又被异步命令吞掉导致再次跑偏，则再校一次（最多 3 轮）。
                    for (int refine = 0; refine < 3; refine++)
                    {
                        long cur = CurrentTimeTicks;
                        if (Math.Abs(cur - framePts) <= 500000L) break;
                        Interlocked.Exchange(ref _sessionPausedState, 0);
                        try { session.Start(Guid.Empty, TimeVariant(framePts)); } catch { }
                        WaitSessionPaused(session);
                        long now = CurrentTimeTicks;
                        if (Math.Abs(now - framePts) <= 500000L) break;
                    }
                    if (Math.Abs(CurrentTimeTicks - framePts) > 1500000L)
                        Log?.Invoke("暂停校准后时钟仍偏离帧 PTS: clock=" + (CurrentTimeTicks / 1e7).ToString("F3") +
                                    " frame=" + (framePts / 1e7).ToString("F3"));
                }
                if (unmute) ApplyVolumeState();
            }
        }

        // =====================================================================================
        // 视频帧回调与渲染
        // =====================================================================================

        private void OnVideoSample(int gen, long pts, long duration, IntPtr data, int size, int flags)
        {
            if (_disposed || gen != Volatile.Read(ref _generation)) return;
            if (data == IntPtr.Zero || size <= 0) return;

            lock (_frameSync)
            {
                if (_frameBuffer == IntPtr.Zero || _frameCapacity < size)
                {
                    if (_frameBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_frameBuffer);
                    _frameBuffer = Marshal.AllocHGlobal(size);
                    _frameCapacity = size;
                }
                unsafe { Buffer.MemoryCopy((void*)data, (void*)_frameBuffer, _frameCapacity, size); }
                _frameSize = size;
                _framePts = pts;
                _frameDuration = duration;
                _frameFlags = flags;
                _frameVersion++;
                _hasFrame = true;
            }

            long n = Interlocked.Increment(ref _videoFrames);
            UpdateFps(n);

            // AutoPlay=false / 暂停中 seek：收到目标 PTS 的帧后挂起会话
            if (Volatile.Read(ref _pausePending) == 1 &&
                pts >= Interlocked.Read(ref _pauseTargetTicks))
            {
                if (Interlocked.CompareExchange(ref _pausePending, 2, 1) == 1)
                {
                    int capturedGen = gen;
                    ThreadPool.QueueUserWorkItem(delegate { FinishPendingPause(capturedGen); });
                }
            }

            if (n == 1)
            {
                Volatile.Write(ref _hasFirstFrame, 1);
                Raise(MediaEngineEvent.FirstFrameReady, pts, 0);
            }
        }

        private void UpdateFps(long frames)
        {
            long now = Stopwatch.GetTimestamp();
            long start = Interlocked.Read(ref _fpsWindowStartTicks);
            if (start == 0)
            {
                Interlocked.Exchange(ref _fpsWindowStartTicks, now);
                Interlocked.Exchange(ref _fpsWindowFrames, frames);
                return;
            }
            long n0 = Interlocked.Read(ref _fpsWindowFrames);
            double sec = (now - start) / (double)Stopwatch.Frequency;
            if (sec >= 1.0 && frames > n0)
            {
                _fps = (frames - n0) / sec;
                Interlocked.Exchange(ref _fpsWindowStartTicks, now);
                Interlocked.Exchange(ref _fpsWindowFrames, frames);
            }
        }

        private D3D9Renderer CreateRenderer(Surface rt)
        {
            switch (_renderKind)
            {
                case RenderKind.Yuy2: return new Yuy2HardwareRenderer(rt);
                case RenderKind.Rgb32: return new Rgb32Renderer(rt);
                case RenderKind.Png: return new PngRenderer(rt);
                case RenderKind.Rle: return new RleRenderer(rt);
                case RenderKind.Hap:
                    return new HapRenderer(rt, _hapFormat != HapVideoFormat.Unknown ? _hapFormat : HapRenderer.FormatFromSubtype(_videoSubtype));
                default:
                    throw new NotSupportedException("不支持的视频 subtype: " + _videoSubtype);
            }
        }

        private void DisposeRenderer()
        {
            if (_renderer != null)
            {
                try { _renderer.Dispose(); } catch { }
                _renderer = null;
            }
            _rendererTargetPtr = IntPtr.Zero;
        }

        // =====================================================================================
        // 音频服务与属性
        // =====================================================================================

        private void EnsureAudioServices()
        {
            MediaSession session = _session;
            if (session == null || session.IsDisposed) return;

            if (_simpleVolume == null)
            {
                try
                {
                    IntPtr ptr;
                    MediaFactory.GetService(session, MediaServiceKeys.PolicyVolume,
                        typeof(SimpleAudioVolume).GUID, out ptr);
                    if (ptr != IntPtr.Zero)
                    {
                        _simpleVolume = new SimpleAudioVolume(ptr);
                    }
                }
                catch { }
            }
            if (_streamVolume == null)
            {
                try
                {
                    IntPtr ptr;
                    MediaFactory.GetService(session, MediaServiceKeys.StreamVolume,
                        typeof(AudioStreamVolume).GUID, out ptr);
                    if (ptr != IntPtr.Zero)
                    {
                        _streamVolume = new AudioStreamVolume(ptr);
                    }
                }
                catch { }
            }
            if (_rateControl == null)
            {
                try
                {
                    IntPtr ptr;
                    MediaFactory.GetService(session, MediaServiceKeys.RateControl,
                        typeof(RateControl).GUID, out ptr);
                    if (ptr != IntPtr.Zero)
                        _rateControl = new RateControl(ptr);
                }
                catch { }
            }
            if (_rateSupport == null)
            {
                try
                {
                    IntPtr ptr;
                    MediaFactory.GetService(session, MediaServiceKeys.RateControl,
                        typeof(RateSupport).GUID, out ptr);
                    if (ptr != IntPtr.Zero)
                        _rateSupport = new RateSupport(ptr);
                }
                catch { }
            }

            ApplyVolumeState();
        }

        private void ApplyVolumeState()
        {
            SimpleAudioVolume sv = _simpleVolume;
            if (sv != null)
            {
                try
                {
                    sv.MasterVolume = (float)_volume;
                    sv.Mute = _muted || Volatile.Read(ref _scrubMute) != 0;
                }
                catch (Exception e) { Log?.Invoke("设置音量/静音失败: " + e.Message); }
            }
            AudioStreamVolume av = _streamVolume;
            if (av != null)
            {
                try
                {
                    int channels = av.ChannelCount;
                    if (channels >= 2)
                    {
                        double b = Math.Max(-1.0, Math.Min(1.0, _balance));
                        float left = (float)(b > 0 ? 1.0 - b : 1.0);
                        float right = (float)(b < 0 ? 1.0 + b : 1.0);
                        av.SetChannelVolume(0, left);
                        av.SetChannelVolume(1, right);
                    }
                }
                catch (Exception e) { Log?.Invoke("设置声道平衡失败: " + e.Message); }
            }
        }

        private void ApplyRate()
        {
            RateControl rc = _rateControl;
            if (rc == null) return;
            try
            {
                rc.SetRate(false, (float)_playbackRate);
            }
            catch (Exception e)
            {
                Log?.Invoke("设置倍速失败: " + e.Message);
            }
        }

        private void SyncRateFromSession()
        {
            RateControl rc = _rateControl;
            if (rc == null) return;
            try
            {
                float rate;
                rc.GetRate(out rate);
                if (rate > 0) _playbackRate = rate;
            }
            catch { }
        }

        private void DisposeAudioServices()
        {
            if (_simpleVolume != null) { try { _simpleVolume.Dispose(); } catch { } _simpleVolume = null; }
            if (_streamVolume != null) { try { _streamVolume.Dispose(); } catch { } _streamVolume = null; }
            if (_rateControl != null) { try { _rateControl.Dispose(); } catch { } _rateControl = null; }
            if (_rateSupport != null) { try { _rateSupport.Dispose(); } catch { } _rateSupport = null; }
        }

        // =====================================================================================
        // 计时器（TimeUpdate / TimelineMarker）与工具
        // =====================================================================================

        private void StartTimer()
        {
            if (_disposed) return;
            System.Threading.Timer t = _timer;
            if (t == null)
            {
                t = new System.Threading.Timer(OnTimerTick, null, 100, 100);
                _timer = t;
            }
            else
            {
                try { t.Change(100, 100); } catch { }
            }
        }

        private void StopTimer()
        {
            System.Threading.Timer t = _timer;
            if (t != null) { try { t.Change(Timeout.Infinite, Timeout.Infinite); } catch { } }
        }

        private void OnTimerTick(object state)
        {
            if (_disposed) return;
            try
            {
                if (_markerArmed && _isPlaying && !_isPaused)
                {
                    double t = CurrentTime;
                    if (t >= _markerTime)
                    {
                        _markerArmed = false;
                        Raise(MediaEngineEvent.TimelineMarker, (long)(_markerTime * 1e7), 0);
                    }
                }
                if (Volatile.Read(ref _enableTimeUpdate) != 0 && _isPlaying)
                {
                    long now = Stopwatch.GetTimestamp();
                    long last = Interlocked.Read(ref _lastTimeUpdateTicks);
                    if (last == 0 || (now - last) * 1000.0 / Stopwatch.Frequency >= 250.0)
                    {
                        Interlocked.Exchange(ref _lastTimeUpdateTicks, now);
                        Raise(MediaEngineEvent.TimeUpdate, 0, 0);
                    }
                }
            }
            catch { }
        }

        private void Raise(MediaEngineEvent evt, long param1, int param2)
        {
            MediaEngineNotifyDelegate handler = PlaybackEvent;
            if (handler == null) return;
            try { handler(evt, param1, param2); }
            catch (Exception e) { Log?.Invoke("PlaybackEvent handler(" + evt + ") exception: " + e.Message); }
        }

        private static Variant TimeVariant(long ticks100ns)
        {
            var v = new Variant();
            v.Value = ticks100ns;
            return v;
        }

        private MediaType GetStreamMediaType(int index)
        {
            if (index < 0 || index >= _streamTypes.Count) return null;
            return _streamTypes[index];
        }

        private static bool TryGetRawAttribute(MediaAttributes attrs, Guid key, out object value)
        {
            value = null;
            if (attrs == null) return false;
            try
            {
                value = attrs.Get(key);
                return value != null;
            }
            catch { return false; }
        }

        private static string NormalizeSourcePath(string source)
        {
            if (string.IsNullOrEmpty(source)) return source;
            if (source.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try { return new Uri(source).LocalPath; } catch { return source; }
            }
            return source;
        }

        // =====================================================================================
        // 回调与反射补全（SharpDX 4.2.0 中为 internal 的少量入口）
        // =====================================================================================

        private sealed class GrabberCallback : CallbackBase, SampleGrabberSinkCallback
        {
            private readonly MSMediaEngine _owner;
            private readonly int _generation;

            public GrabberCallback(MSMediaEngine owner, int generation)
            {
                _owner = owner;
                _generation = generation;
            }

            public void OnProcessSample(Guid majorMediaType, int sampleFlags, long sampleTime, long sampleDuration,
                IntPtr sampleBuffer, int sampleSize)
            {
                _owner.OnVideoSample(_generation, sampleTime, sampleDuration, sampleBuffer, sampleSize, sampleFlags);
            }

            public void OnSetPresentationClock(PresentationClock presentationClockRef) { }
            public void OnShutdown() { }
            public void OnClockStart(long hnsSystemTime, long llClockStartOffset) { }
            public void OnClockStop(long hnsSystemTime) { }
            public void OnClockPause(long hnsSystemTime) { }
            public void OnClockRestart(long hnsSystemTime) { }
            public void OnClockSetRate(long hnsSystemTime, float flRate) { }
        }
    }

    /// <summary>MSMediaEngine 用到的少量 SharpDX 4.2.0 internal 入口（反射补齐）。</summary>
    internal static class MSMediaEngineNative
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static MethodInfo Find(Type type, string name, int argc)
        {
            foreach (MethodInfo m in type.GetMethods(Flags))
                if (m.Name == name && m.GetParameters().Length == argc) return m;
            throw new MissingMethodException(type.FullName, name);
        }

        private static object Call(Type type, string name, object target, object[] args)
        {
            try { return Find(type, name, args.Length).Invoke(target, args); }
            catch (TargetInvocationException e) { if (e.InnerException != null) throw e.InnerException; throw; }
        }

        public static void CreateGrabber(MediaType type, SampleGrabberSinkCallback callback, out Activate activate)
        {
            object[] args = { type, callback, null };
            Call(typeof(MediaFactory), "CreateSampleGrabberSinkActivate", null, args);
            activate = (Activate)args[2];
            // 注意：不能设 MF_SAMPLEGRABBERSINK_IGNORE_CLOCK=true —— sink 会无视演示时钟按最快速度狂吐样本，
            // 破坏音画同步节拍。暂停态取帧改用“静音抢跑到目标 PTS 帧再暂停”的方案（见 _pausePending）。
        }

        public static void SetObject(TopologyNode node, IUnknown obj)
        {
            Call(typeof(TopologyNode), "SetObject", node, new object[] { obj });
        }

        public static MediaType GetCurrentMediaType(MediaTypeHandler handler)
        {
            object[] args = { null };
            Call(typeof(MediaTypeHandler), "GetCurrentMediaType", handler, args);
            return (MediaType)args[0];
        }

        public static void SetD3DManager(MediaSourceEx source, IUnknown manager)
        {
            foreach (string name in new[] { "set_D3DManager", "SetD3DManager" })
            {
                foreach (MethodInfo m in typeof(MediaSourceEx).GetMethods(Flags))
                {
                    if (m.Name != name || m.GetParameters().Length != 1) continue;
                    try { m.Invoke(source, new object[] { manager }); return; }
                    catch (TargetInvocationException e) { if (e.InnerException != null) throw e.InnerException; throw; }
                }
            }
            throw new MissingMethodException("MediaSourceEx", "set_D3DManager");
        }

        public static void SetAudioEndpointId(Activate activate, string endpointId)
        {
            // MF_AUDIO_RENDERER_ATTRIBUTE_ENDPOINT_ID 是宽字符串 blob（含结尾 0）
            byte[] bytes = System.Text.Encoding.Unicode.GetBytes(endpointId + "\0");
            foreach (MethodInfo m in typeof(MediaAttributes).GetMethods(Flags))
            {
                if (m.Name != "SetBlob" || m.GetParameters().Length != 2) continue;
                var p0 = m.GetParameters()[0];
                if (p0.ParameterType != typeof(Guid)) continue;
                m.Invoke(activate, new object[] { AudioRendererAttributeKeys.EndpointId.Guid, bytes });
                return;
            }
            throw new MissingMethodException("MediaAttributes", "SetBlob");
        }
    }
}
