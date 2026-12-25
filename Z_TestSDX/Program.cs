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

// SharpDX 4.2.0 把部分 IMF* 方法编译成 assembly(internal)，这里只补这几个入口
internal static class MfInternal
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

    public static Result GetStatus(MediaEvent evt)
    {
        return (Result)Call(typeof(MediaEvent), "GetStatus", evt, new object[0]);
    }
}

internal sealed class MediaSessionPlayer : IDisposable
{
    private readonly Action<IntPtr, int, long, int, long> _onVideoFrame;
    private readonly ManualResetEvent _ended = new ManualResetEvent(false);
    private readonly ManualResetEvent _closed = new ManualResetEvent(false);
    private readonly List<object> _keepAlive = new List<object>();
    private readonly bool _passthrough;

    private MediaSession _session;
    private MediaSessionCallback _sessionCallback;
    private MediaSource _source;
    private PresentationDescriptor _pd;
    private Topology _topology;
    private Clock _clock;
    private bool _disposed;
    private volatile bool _loop;

    private long _videoFrames;
    private long _firstVideoSize;
    private long _firstVideoTime = -1;
    private long _lastClockTime;
    private long _lastVideoTime;
    private long _endedCount;

    public event Action<string> Log;

    public ManualResetEvent Ended { get { return _ended; } }
    public long VideoFrames { get { return Interlocked.Read(ref _videoFrames); } }
    public long FirstVideoSize { get { return Interlocked.Read(ref _firstVideoSize); } }
    public long FirstVideoTime { get { return Interlocked.Read(ref _firstVideoTime); } }
    public long LastClockTime { get { return Interlocked.Read(ref _lastClockTime); } }
    public long LastVideoTime { get { return Interlocked.Read(ref _lastVideoTime); } }
    public int EndedCount { get { return (int)Interlocked.Read(ref _endedCount); } }
    public long Duration { get; private set; }
    public bool Loop { get { return _loop; } set { _loop = value; } }

    // 会话表现时钟，100ns；音频由 MF 自带 SAR 驱动
    public long CurrentTime
    {
        get
        {
            if (_clock == null) return 0;
            try { long t, sys; _clock.GetCorrelatedTime(0, out t, out sys); return t; }
            catch (SharpDXException) { return 0; }
        }
    }

    public MediaSessionPlayer(string path, Action<IntPtr, int, long, int, long> onVideoFrame, Action<string> log, bool passthrough)
    {
        _onVideoFrame = onVideoFrame;
        _passthrough = passthrough;
        Log += log;
        MediaManager.Startup();
        try { Build(path); }
        catch { Dispose(); throw; }
    }

    private void Build(string path)
    {
        MediaFactory.CreateMediaSession(null, out _session);
        _clock = _session.Clock;
        _sessionCallback = new MediaSessionCallback(_session, OnSessionEvent);

        using (var resolver = new SourceResolver())
        using (var obj = resolver.CreateObjectFromURL(path, SourceResolverFlags.MediaSource, out ObjectType type))
        {
            Guid iid = typeof(MediaSource).GUID;
            Result hr = obj.QueryInterface(ref iid, out IntPtr ptr);
            if (!hr.Success) throw new SharpDXException(hr);
            _source = new MediaSource(ptr);
        }

        _source.CreatePresentationDescriptor(out _pd);
        try { Duration = _pd.Get(PresentationDescriptionAttributeKeys.Duration); }
        catch (SharpDXException) { Duration = 0; }
        MediaFactory.CreateTopology(out _topology);
        // 强制软件解码，SampleGrabberSink 才能拿到系统内存帧
        _topology.Set(TopologyAttributeKeys.DXVAMode, (int)TopologyDxvaMode.None);

        int count = _pd.StreamDescriptorCount;
        for (int i = 0; i < count; i++)
        {
            RawBool selected;
            StreamDescriptor sd = _pd.GetStreamDescriptorByIndex(i, out selected);
            if (!selected) continue;

            using (sd)
            using (var handler = sd.MediaTypeHandler)
            using (var cur = MfInternal.GetCurrentMediaType(handler))
            {
                Guid major = cur.Get(MediaTypeAttributeKeys.MajorType);
                Guid sub = cur.Get(MediaTypeAttributeKeys.Subtype);
                Emit("stream[" + i + "] major=" + major.ToString("N").Substring(0, 8) + " sub=" + sub.ToString("N").Substring(0, 8));
                if (major == MediaTypeGuids.Video)
                    AddVideoBranch(sd, sub);
                else if (major == MediaTypeGuids.Audio)
                    AddAudioBranch(sd);
            }
        }

        _session.SetTopology(SessionSetTopologyFlags.None, _topology);
        _session.Start(Guid.Empty, new Variant());
    }

    private void AddVideoBranch(StreamDescriptor sd, Guid sourceSubtype)
    {
        using (var srcNode = CreateSourceNode(sd))
        using (var mt = new MediaType())
        {
            mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            mt.Set(MediaTypeAttributeKeys.Subtype, _passthrough ? sourceSubtype : VideoFormatGuids.YUY2);

            var grabber = new GrabberCallback(this);
            _keepAlive.Add(grabber);
            Activate activate;
            MfInternal.CreateGrabber(mt, grabber, out activate);
            _keepAlive.Add(activate);

            using (var outNode = CreateOutputNode(activate))
            {
                if (_passthrough)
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
        MfInternal.SetObject(node, activate);
        return node;
    }

    // 暂停：会话和 SAR 一起停
    public void Pause()
    {
        _session.Pause();
    }

    // 恢复：VT_EMPTY 表示从当前位置继续；传 null 会 E_POINTER
    public void Resume()
    {
        _session.Start(Guid.Empty, new Variant());
    }

    // 跳转：100ns 位置（Start + VT_I8 即 MF 的 seek）
    public void Seek(long time100ns)
    {
        _session.Start(Guid.Empty, TimeVariant(time100ns));
    }

    private static Variant TimeVariant(long time100ns)
    {
        var v = new Variant();
        v.Value = time100ns;
        return v;
    }

    private void OnVideoSample(long sampleTime, int sampleSize, IntPtr data, int flags, long duration)
    {
        if (Interlocked.CompareExchange(ref _firstVideoTime, sampleTime, -1) == -1)
            Interlocked.Exchange(ref _firstVideoSize, sampleSize);
        Interlocked.Exchange(ref _lastVideoTime, sampleTime);
        long n = Interlocked.Increment(ref _videoFrames);
        if (n % 30 == 0) Interlocked.Exchange(ref _lastClockTime, CurrentTime);
        if (_onVideoFrame != null)
            _onVideoFrame(data, sampleSize, sampleTime, flags, duration);
    }

    private void OnSessionEvent(MediaEvent evt)
    {
        MediaEventTypes type;
        Result status = new Result();
        try
        {
            type = evt.TypeInfo;
            if (type == MediaEventTypes.Error) status = MfInternal.GetStatus(evt);
        }
        finally { evt.Dispose(); }

        if (type == MediaEventTypes.Error)
        {
            Emit("MF Error: " + status);
            _ended.Set();
        }
        else if (type == MediaEventTypes.SessionClosed)
            _closed.Set();
        else if (type == MediaEventTypes.SessionStarted)
            Emit("Started");
        else if (type == MediaEventTypes.SessionPaused)
            Emit("Paused");
        else if (type == MediaEventTypes.SessionEnded)
        {
            Interlocked.Increment(ref _endedCount);
            Emit("Ended");
            if (_loop && !_disposed)
            {
                try
                {
                    _session.Start(Guid.Empty, TimeVariant(0));
                    Emit("Loop -> Start(0)");
                }
                catch (Exception e)
                {
                    Emit("Loop restart failed: " + e.Message);
                    _ended.Set();
                }
            }
            else
                _ended.Set();
        }
        else
            Emit("evt=" + type + " hr=" + status);
    }

    private void Emit(string s)
    {
        if (Log != null) Log(s);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loop = false;

        if (_session != null)
        {
            try { _session.Stop(); } catch { }
            try { _session.Close(); } catch { }
            // 等 SessionClosed 事件，MediaSessionCallback 才不会再续订 BeginGetEvent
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

    private sealed class GrabberCallback : CallbackBase, SampleGrabberSinkCallback
    {
        private readonly MediaSessionPlayer _owner;

        public GrabberCallback(MediaSessionPlayer owner)
        {
            _owner = owner;
        }

        public void OnProcessSample(Guid majorMediaType, int sampleFlags, long sampleTime, long sampleDuration, IntPtr sampleBuffer, int sampleSize)
        {
            _owner.OnVideoSample(sampleTime, sampleSize, sampleBuffer, sampleFlags, sampleDuration);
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

// 读默认渲染端点的实时峰值，用来确认 SAR 真的在出声（与 MF 无关，仅测试用）
internal sealed class AudioMeter
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out int count);
        [PreserveSig] int GetChannelsPeakValues(int channelCount, [Out] float[] peaks);
        [PreserveSig] int QueryHardwareSupport(out int mask);
    }

    private readonly IAudioMeterInformation _meter;

    public readonly string EndpointId;
    public readonly string EndpointState;

    public AudioMeter()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        IMMDevice device;
        int hr = enumerator.GetDefaultAudioEndpoint(0, 0, out device); // eRender, eConsole
        if (hr != 0) Marshal.ThrowExceptionForHR(hr);

        hr = device.GetId(out EndpointId);
        if (hr != 0) EndpointId = "(GetId failed: 0x" + hr.ToString("X8") + ")";
        int st;
        EndpointState = device.GetState(out st) == 0 ? st.ToString() : "?";

        Guid iid = typeof(IAudioMeterInformation).GUID;
        object o;
        hr = device.Activate(ref iid, 23, IntPtr.Zero, out o); // CLSCTX_ALL
        if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        _meter = (IAudioMeterInformation)o;
    }

    public float Peak()
    {
        float p;
        return _meter.GetPeakValue(out p) == 0 ? p : -1f;
    }
}

internal static class Program
{
    private static string Sec(long ticks100ns)
    {
        return (ticks100ns / 1e7).ToString("F2");
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }

    private static float PeakOver(AudioMeter meter, int ms)
    {
        if (meter == null) { Thread.Sleep(ms); return -1f; }
        float max = 0f;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            float p = meter.Peak();
            if (p > max) max = p;
            Thread.Sleep(40);
        }
        return max;
    }

    private static void SelfTest(string path)
    {
        using (var player = new MediaSessionPlayer(path, (data, size, ts, flags, dur) => { }, Console.WriteLine, false))
        {
            AudioMeter meter = null;
            try
            {
                meter = new AudioMeter();
                Console.WriteLine("[audio] endpoint=" + meter.EndpointId + " state=" + meter.EndpointState);
            }
            catch (Exception e) { Console.WriteLine("[audio] meter unavailable: " + e.GetType().Name + ": " + e.Message); }

            // T1 播放 1.5s
            float peakPlay = PeakOver(meter, 1500);
            Console.WriteLine("[T1] play 1.5s : clock=" + Sec(player.CurrentTime) + "s frames=" + player.VideoFrames + " peakMax=" + peakPlay.ToString("F4"));

            // T2 暂停 ~1s，时钟/帧都不应前进，峰值应归零
            player.Pause();
            Thread.Sleep(250);
            long p0 = player.CurrentTime;
            long f0 = player.VideoFrames;
            float peakPause = PeakOver(meter, 700);
            long p1 = player.CurrentTime;
            Console.WriteLine("[T2] pause ~1s : clock " + Sec(p0) + "s -> " + Sec(p1) + "s delta=" + Sec(p1 - p0) + "s frames " + f0 + " -> " + player.VideoFrames + " peakMax=" + peakPause.ToString("F4"));

            // T3 恢复
            player.Resume();
            float peakResume = PeakOver(meter, 800);
            Console.WriteLine("[T3] resume 0.8s: clock=" + Sec(player.CurrentTime) + "s frames=" + player.VideoFrames + " peakMax=" + peakResume.ToString("F4"));

            // T4 seek 到 6s，等 seek 后第一帧 PTS 跳到 >= 6s（期间有 preroll）
            player.Seek(6 * 10_000_000L);
            bool seekJumped = WaitUntil(delegate { return player.LastVideoTime >= 6 * 10_000_000L; }, 1500);
            float peakSeek = PeakOver(meter, 500);
            Console.WriteLine("[T4] seek 6.0s : seekJumped=" + seekJumped + " clock=" + Sec(player.CurrentTime) + "s lastFramePts=" + Sec(player.LastVideoTime) + "s frames=" + player.VideoFrames + " peakMax=" + peakSeek.ToString("F4"));

            // T5 开循环：seek 到片尾前 2s，等本轮结束后自动从头重播
            long tail = player.Duration > 3 * 10_000_000L ? player.Duration - 2 * 10_000_000L : 8 * 10_000_000L;
            player.Loop = true;
            long fBefore = player.VideoFrames;
            int eBefore = player.EndedCount;
            player.Seek(tail);
            bool endedFired = WaitUntil(delegate { return player.EndedCount > eBefore; }, 6000);
            bool restarted = WaitUntil(delegate { return player.VideoFrames > fBefore + 10 && player.LastVideoTime < 3 * 10_000_000L; }, 4000);
            float peakLoop = PeakOver(meter, 1600); // 该片头 ~1s 静音，窗口要跨过去
            Console.WriteLine("[T5] loop     : seekTail=" + Sec(tail) + "s endedFired=" + endedFired + " restarted=" + restarted + " endedCount=" + player.EndedCount + " clock=" + Sec(player.CurrentTime) + "s lastFramePts=" + Sec(player.LastVideoTime) + "s frames=+" + (player.VideoFrames - fBefore) + " peakMax=" + peakLoop.ToString("F4"));

            // T6 关循环、seek 到片尾前 1.5s，等最终 Ended
            player.Loop = false;
            player.Seek(player.Duration > 2 * 10_000_000L ? player.Duration - 15_000_000L : 8 * 10_000_000L);
            bool finalEnded = player.Ended.WaitOne(TimeSpan.FromSeconds(6));
            Console.WriteLine("[T6] loop off : finalEnded=" + finalEnded + " endedCount=" + player.EndedCount + " clock=" + Sec(player.CurrentTime) + "s frames=" + player.VideoFrames);

            bool audioOk = peakPlay > 0.0001f || peakResume > 0.0001f || peakSeek > 0.0001f || peakLoop > 0.0001f;
            Console.WriteLine("SELFTEST " + (audioOk ? "AUDIO_OK" : "AUDIO_NOT_DETECTED")
                + " (peak play=" + peakPlay.ToString("F4") + " pause=" + peakPause.ToString("F4") + " resume=" + peakResume.ToString("F4") + " seek=" + peakSeek.ToString("F4") + " loop=" + peakLoop.ToString("F4") + ")");
        }
    }

    private static void Main2(string[] args)
    {
        bool passthrough = Array.IndexOf(args, "--passthrough") >= 0;
        bool selftest = Array.IndexOf(args, "--selftest") >= 0;
        string path = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : @"D:\Videos\TestVideo\1080P_Test.mp4";
        if (selftest)
        {
            SelfTest(path);
            return;
        }
        using (var player = new MediaSessionPlayer(path, (data, size, ts, flags, dur) => { }, Console.WriteLine, passthrough))
        {
            player.Ended.WaitOne(TimeSpan.FromSeconds(12));
            Console.WriteLine("mode = " + (passthrough ? "passthrough" : "yuy2"));
            Console.WriteLine("video frames = " + player.VideoFrames + ", first size = " + player.FirstVideoSize + ", first ts = " + player.FirstVideoTime);
            Console.WriteLine("clock(播放中采样) = " + player.LastClockTime + " (100ns) = " + (player.LastClockTime / 1e7).ToString("F2") + "s");
        }
    }
}
