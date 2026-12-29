// ============================================================================
// MediaSession 最小示例：音视频同步播放
//
// 流程（6 步）：
//   1. MediaManager.Startup      —— 初始化 MF
//   2. SourceResolver → MediaSource —— 打开本地媒体文件（MediaSource 只负责解封装）
//   3. 读 PresentationDescriptor —— 枚举流，读流信息（视频帧率/尺寸、音频采样率/声道）
//   4. 建 Topology              —— 每条选中的流：SourceNode + OutputNode
//                                  音频输出：MediaFactory.CreateAudioRendererActivate()（SAR，直接出声）
//                                  视频输出：SampleGrabberSinkActivate（先转 YUY2 系统内存，再由回调收帧）
//                                  中间的 H264/AAC 解码器、YUY2 颜色转换器由拓扑加载器自动插入
//   5. session.SetTopology + Start —— 启动会话；Start 必须紧跟 SetTopology
//   6. Stop → Close → 等 SessionClosed → 释放回调 → Shutdown → Dispose（顺序不能乱，否则退出时崩溃）
//
// 音视频同步是怎么来的（本示例的重点）：
//   MediaSession 自带一个 PresentationClock（session.Clock）。
//   - 音频流交给 SAR：SAR 直接按这个时钟的时间戳把 PCM 写声卡，时钟就是音频时间轴；
//   - 视频流交给 SampleGrabberSink：它也是"时钟驱动的 sink"，样本只有到自己的 PTS 时刻
//     才会被 Present 给 OnProcessSample 回调（不是解码完就回调）；
//   - 所以视频回调里读到的时间点与 session.Clock 的当前时间基本一致（偏差在一帧内），
//     即音画同步。无音频时由系统时钟作为时间源。
//   本示例在每帧回调里记 (样本 PTS - 当前时钟)，播放完打印统计。
//
// 运行：MediaSessionMini.exe [视频路径]    默认 D:\Videos\TestVideo\01.mp4（有声有画）
// ============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX;
using SharpDX.Mathematics.Interop;
using SharpDX.MediaFoundation;
using SharpDX.Win32;

// SharpDX 4.2 只把 MFCreateSampleGrabberSinkActivate 这个封装做成了 internal，
// 模板里没有别的公开路径创建 SampleGrabberSinkActivate，所以全文件只保留这一处反射。
// （GetMediaTypeByIndex / TopologyNode.Object / MediaEvent.Status 都是公开 API，不需要反射）
internal static class MfInternal
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    public static void CreateGrabber(MediaType type, SampleGrabberSinkCallback callback, out Activate activate)
    {
        MethodInfo m = null;
        foreach (MethodInfo candidate in typeof(MediaFactory).GetMethods(Flags))
        {
            if (candidate.Name == "CreateSampleGrabberSinkActivate" && candidate.GetParameters().Length == 3)
            {
                m = candidate;
                break;
            }
        }
        if (m == null) throw new MissingMethodException(typeof(MediaFactory).FullName, "CreateSampleGrabberSinkActivate");

        object[] args = { type, callback, null };
        try { m.Invoke(null, args); }
        catch (TargetInvocationException e) { if (e.InnerException != null) throw e.InnerException; throw; }
        activate = (Activate)args[2];
    }


    [DllImport("mf.dll", CallingConvention = CallingConvention.StdCall, EntryPoint = "MFCreateSampleGrabberSinkActivate")]
    private unsafe static extern int MFCreateSampleGrabberSinkActivate_(void* param0, void* param1, void* param2);

    internal unsafe static void CreateSampleGrabberSinkActivate(MediaType iMFMediaTypeRef, SampleGrabberSinkCallback iMFSampleGrabberSinkCallbackRef, out Activate iActivateOut)
    {
        _ = IntPtr.Zero;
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

/// <summary>视频帧回调：SampleGrabberSink 在样本 PTS 到点时被调用（MF 工作线程），sampleBuffer 仅回调期间有效。</summary>
internal sealed class GrabberCallback : CallbackBase, SampleGrabberSinkCallback
{
    private readonly MiniPlayer _owner;
    public GrabberCallback(MiniPlayer owner) { _owner = owner; }

    public void OnProcessSample(Guid majorMediaType, int sampleFlags, long sampleTime, long sampleDuration, IntPtr sampleBuffer, int sampleSize)
    {
        _owner.OnVideoSample(sampleTime, sampleSize, sampleFlags, sampleDuration);
    }

    // 下面这些由 sink 的时钟通知触发，本示例不用，留空实现即可
    public void OnSetPresentationClock(PresentationClock presentationClockRef) { }
    public void OnShutdown() { }
    public void OnClockStart(long hnsSystemTime, long llClockStartOffset) { }
    public void OnClockStop(long hnsSystemTime) { }
    public void OnClockPause(long hnsSystemTime) { }
    public void OnClockRestart(long hnsSystemTime) { }
    public void OnClockSetRate(long hnsSystemTime, float flRate) { }
}



internal sealed class MiniPlayer : IDisposable
{
    private readonly ManualResetEvent _ended = new ManualResetEvent(false);
    private readonly ManualResetEvent _closed = new ManualResetEvent(false);
    private readonly List<object> _keepAlive = new List<object>();

    private MediaSession _session;
    private MediaSessionCallback _sessionCallback;
    private MediaSource _source;
    private PresentationDescriptor _pd;
    private Topology _topology;
    private Clock _clock;
    private bool _disposed;

    // ---- 视频同步统计（OnVideoSample 在 MF 线程，用 Interlocked 访问） ----
    private long _videoFrames;
    private long _firstVideoPts = -1;
    private long _lastVideoPts;
    private long _driftSum;      // Σ(样本 PTS - 回调时刻的演示时钟)，单位 100ns
    private long _driftAbsMax;   // 最大偏差绝对值，单位 100ns
    private long _sampleSize;

    public ManualResetEvent Ended { get { return _ended; } }
    public long DurationTicks { get; private set; }
    public long VideoFrames { get { return Interlocked.Read(ref _videoFrames); } }
    public long FirstVideoPts { get { return Interlocked.Read(ref _firstVideoPts); } }
    public long LastVideoPts { get { return Interlocked.Read(ref _lastVideoPts); } }

    /// <summary>演示时钟当前时间（秒）——音频由 SAR 按它播放，视频 sink 由它调度。</summary>
    public double ClockSeconds
    {
        get
        {
            long t, sys;
            try { _clock.GetCorrelatedTime(0, out t, out sys); return t / 1e7; }
            catch { return 0; }
        }
    }

    public double DriftAvgMs
    {
        get { long n = VideoFrames; return n > 0 ? Interlocked.Read(ref _driftSum) / 1e4 / n : 0; }
    }

    public double DriftMaxAbsMs { get { return Interlocked.Read(ref _driftAbsMax) / 1e4; } }

    public MiniPlayer(string path)
    {
        MediaManager.Startup();
        try { Build(path); }
        catch { Dispose(); throw; }
    }

    private void Build(string path)
    {
        // 1) 会话 + 演示时钟（时钟由会话创建，音频/视频 sink 都挂到它上面）
        MediaFactory.CreateMediaSession(null, out _session);
        _clock = _session.Clock;
        _sessionCallback = new MediaSessionCallback(_session, OnSessionEvent);

        // 2) SourceResolver：按 URL/路径创建 MediaSource（MP4/MOV 解封装器）
        using (var resolver = new SourceResolver())
        using (var obj = resolver.CreateObjectFromURL(path, SourceResolverFlags.MediaSource, out ObjectType type))
        {
            Guid iid = typeof(MediaSource).GUID;
            Result hr = obj.QueryInterface(ref iid, out IntPtr ptr);
            if (!hr.Success) throw new SharpDXException(hr);
            _source = new MediaSource(ptr);
        }

        // 3) 读流：PresentationDescriptor 是"有哪些流、哪些被选中"的清单
        _source.CreatePresentationDescriptor(out _pd);
        try { DurationTicks = _pd.Get(PresentationDescriptionAttributeKeys.Duration); }
        catch (SharpDXException) { DurationTicks = 0; }

        // 4) 手工建拓扑：每路流一个 SourceStreamNode + 一个 OutputNode
        MediaFactory.CreateTopology(out _topology);
        // 教学示例强制软解：解码器输出直接转 YUY2 系统内存帧给 SampleGrabber。
        // （硬解需要给 MediaSource 设 D3D11 设备管理器 + DXVAMode.Default，见 ms-media-engine 工程）
        _topology.Set(TopologyAttributeKeys.DXVAMode, (int)TopologyDxvaMode.None);

        int count = _pd.StreamDescriptorCount;
        for (int i = 0; i < count; i++)
        {
            RawBool selected;
            StreamDescriptor sd = _pd.GetStreamDescriptorByIndex(i, out selected);
            if (!selected) continue;

            using (sd)
            using (var handler = sd.MediaTypeHandler)
            using (var cur = handler.GetMediaTypeByIndex(0))   // 公开 API；第 0 个即当前已选类型的 MediaType
            {
                Guid major = cur.Get(MediaTypeAttributeKeys.MajorType);
                Guid sub = cur.Get(MediaTypeAttributeKeys.Subtype);
                Console.WriteLine("stream[" + i + "] " + MajorName(major) + " subtype=" + sub.ToString("N").Substring(0, 8));
                if (major == MediaTypeGuids.Video)
                {
                    DumpVideoInfo(cur);
                    AddVideoBranch(sd, sub);
                }
                else if (major == MediaTypeGuids.Audio)
                {
                    DumpAudioInfo(cur);
                    AddAudioBranch(sd);
                }
            }
        }

        // 5) 提交拓扑并启动；SetTopology 后必须立刻 Start（延迟会 C00D9C41）
        _session.SetTopology(SessionSetTopologyFlags.None, _topology);
        _session.Start(Guid.Empty, new Variant());   // VT_EMPTY = 从当前位置播放
    }

    private void AddVideoBranch(StreamDescriptor sd, Guid sourceSubtype)
    {
        using (var srcNode = CreateSourceNode(sd))
        using (var mt = new MediaType())
        {
            // 只写"我要什么"：YUY2。拓扑加载器发现源是 H264 而 sink 要 YUY2 时，
            // 会自动插入 H264 解码器 + YUY2 颜色转换器
            mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            mt.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.YUY2);

            var grabber = new GrabberCallback(this);
            _keepAlive.Add(grabber);            // 回调对象必须保活，否则 MF 拿到悬空接口
            Activate activate;
            MfInternal.CreateGrabber(mt, grabber, out activate);
            _keepAlive.Add(activate);

            using (var outNode = CreateOutputNode(activate))
            {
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
            // SAR（Streaming Audio Renderer）：MF 自带的音频输出节点，自己管理音频设备并按演示时钟出声
            Activate activate;
            MediaFactory.CreateAudioRendererActivate(out activate);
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
        node.Object = activate;   // 输出节点绑定 sink（Activate：SAR 或 SampleGrabber），对应 IMFAttributes::SetUnknown(MF_TOPONODE_OBJECT)
        return node;
    }

    // ---- 播放控制：MediaSession 的暂停/恢复/seek 都是 Start/Pause 的变体 ----

    /// <summary>暂停：演示时钟与 SAR 一起停。</summary>
    public void Pause() { _session.Pause(); }

    /// <summary>恢复：VT_EMPTY 表示从当前位置继续（传 null 会报 E_POINTER）。</summary>
    public void Resume() { _session.Start(Guid.Empty, new Variant()); }

    /// <summary>跳转：Start(..., VT_I8=100ns) 即 MF 的 seek。</summary>
    public void Seek(long time100ns)
    {
        var v = new Variant();
        v.Value = time100ns;
        _session.Start(Guid.Empty, v);
    }

    // ---- 视频回调：由 SampleGrabberSink 在样本到期时调用 ----

    internal void OnVideoSample(long sampleTime, int sampleSize, int flags, long sampleDuration)
    {
        Interlocked.CompareExchange(ref _firstVideoPts, sampleTime, -1);
        Interlocked.Exchange(ref _lastVideoPts, sampleTime);
        Interlocked.Exchange(ref _sampleSize, sampleSize);
        long n = Interlocked.Increment(ref _videoFrames);

        // 与演示时钟比较：样本 PTS 应≈回调时刻的时钟（偏差 < 一帧间隔），这就是音画同步的直接证据。
        // 第 1 帧是启动瞬态（解码器/音频流初始化），不计入稳态偏差统计。
        long clockTime = 0, sysTime = 0;
        try { _clock.GetCorrelatedTime(0, out clockTime, out sysTime); } catch { }
        if (clockTime > 0 && n > 1)
        {
            long drift = sampleTime - clockTime;
            Interlocked.Add(ref _driftSum, drift);
            long abs = Math.Abs(drift);
            long old;
            while (abs > (old = Interlocked.Read(ref _driftAbsMax)) &&
                   Interlocked.CompareExchange(ref _driftAbsMax, abs, old) != old) { }
        }

        if (n <= 3)
            Console.WriteLine("  [视频帧#" + n + "] pts=" + (sampleTime / 1e7).ToString("F3") + "s clock=" +
                              (clockTime / 1e7).ToString("F3") + "s size=" + sampleSize + "B flags=" + flags);
    }

    // ---- 会话事件（MF 工作线程回调，evt 用完必须 Dispose） ----

    private void OnSessionEvent(MediaEvent evt)
    {
        MediaEventTypes type;
        Result status = new Result();
        try
        {
            type = evt.TypeInfo;
            if (type == MediaEventTypes.Error) status = evt.Status;   // 公开属性 IMFMediaEvent::GetStatus 的封装
        }
        finally { evt.Dispose(); }

        if (type == MediaEventTypes.Error)
        {
            Console.WriteLine("[事件] Error: " + status);
            _ended.Set();
        }
        else if (type == MediaEventTypes.SessionEnded)
        {
            Console.WriteLine("[事件] SessionEnded");
            _ended.Set();
        }
        else if (type == MediaEventTypes.SessionClosed)
        {
            Console.WriteLine("[事件] SessionClosed");
            _closed.Set();
        }
        else
        {
            Console.WriteLine("[事件] " + type);   // SessionTopologySet / SessionTopologyStatus / SessionStarted ...
        }
    }

    public void PrintSummary()
    {
        long frames = VideoFrames;
        double span = (LastVideoPts - FirstVideoPts) / 1e7;
        Console.WriteLine();
        Console.WriteLine("==== 播放结束 ====");
        Console.WriteLine("媒体时长   = " + (DurationTicks / 1e7).ToString("F2") + "s");
        Console.WriteLine("视频帧数   = " + frames + "（YUY2 每帧 " + Interlocked.Read(ref _sampleSize) + "B）");
        Console.WriteLine("首/末帧PTS = " + (FirstVideoPts / 1e7).ToString("F2") + "s / " + (LastVideoPts / 1e7).ToString("F2") + "s");
        if (frames > 1 && span > 0)
            Console.WriteLine("平均帧率   = " + ((frames - 1) / span).ToString("F2") + " fps");
        Console.WriteLine("同步偏差   = 平均 " + DriftAvgMs.ToString("F1") + "ms，最大 " + DriftMaxAbsMs.ToString("F1") + "ms" +
                          "（样本 PTS - 回调时刻的演示时钟；一个帧间隔量级属正常）");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_session != null)
        {
            // 6) 关闭顺序：Stop → Close → 等 SessionClosed → 释放回调 → Shutdown → Dispose
            //    不等 SessionClosed 就释放 callback，退出时会 0xC0000005
            try { _session.Stop(); } catch { }
            try { _session.Close(); } catch { }
            _closed.WaitOne(TimeSpan.FromSeconds(2));
            try { _sessionCallback.Dispose(); } catch { }
            try { _session.Shutdown(); } catch { }
            _session.Dispose();
        }
        foreach (object o in _keepAlive)
        {
            IDisposable d = o as IDisposable;
            if (d != null) d.Dispose();
        }
        _keepAlive.Clear();
        if (_source != null) { _source.Shutdown(); _source.Dispose(); }
        if (_pd != null) _pd.Dispose();
        if (_topology != null) _topology.Dispose();
        if (_clock != null) _clock.Dispose();
        MediaManager.Shutdown();
    }

    // ---- 流信息打印（属性的存在与否由封装器决定，读不到就跳过） ----

    private static string MajorName(Guid major)
    {
        if (major == MediaTypeGuids.Video) return "video";
        if (major == MediaTypeGuids.Audio) return "audio";
        return major.ToString("N").Substring(0, 8);
    }

    private static void DumpVideoInfo(MediaType cur)
    {
        try
        {
            long fs = cur.Get(MediaTypeAttributeKeys.FrameSize);
            long fr = cur.Get(MediaTypeAttributeKeys.FrameRate);
            int w = (int)(fs >> 32), h = (int)(fs & 0xFFFFFFFFL);
            int num = (int)(fr >> 32), den = (int)(fr & 0xFFFFFFFFL);
            Console.WriteLine("          " + w + "x" + h + " @ " + (den > 0 ? (num / (double)den).ToString("F2") : "?") + " fps");
        }
        catch { }
    }

    private static void DumpAudioInfo(MediaType cur)
    {
        try
        {
            int rate = cur.Get(MediaTypeAttributeKeys.AudioSamplesPerSecond);
            int ch = cur.Get(MediaTypeAttributeKeys.AudioNumChannels);
            Console.WriteLine("          音频 " + rate + " Hz, " + ch + " 声道");
        }
        catch { }
    }
}

internal static class Program
{
    private static void Main_(string[] args)
    {
        string path = args.Length > 0 ? args[0] : @"D:\Videos\TestVideo\01.mp4";
        Console.WriteLine("播放: " + path);
        using (var player = new MiniPlayer(path))
        {
            Console.WriteLine();
            double limit = player.DurationTicks > 0 ? player.DurationTicks / 1e7 + 5 : 120;
            Console.WriteLine("播放中（每 500ms 打印一次进度，等待自然结束，超时 " + limit.ToString("F0") + "s）...");
            var sw = Stopwatch.StartNew();
            while (!player.Ended.WaitOne(500))
            {
                if (sw.Elapsed.TotalSeconds > limit) { Console.WriteLine("等待超时，退出"); break; }
                Console.WriteLine("  t=" + sw.Elapsed.TotalSeconds.ToString("F2") + "s  clock=" + player.ClockSeconds.ToString("F2") +
                                  "s  frames=" + player.VideoFrames + "  drift(avg/max)=" +
                                  player.DriftAvgMs.ToString("F1") + "/" + player.DriftMaxAbsMs.ToString("F1") + "ms");
            }
            player.PrintSummary();
        }
    }
}
