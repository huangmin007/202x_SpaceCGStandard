using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX;
using SharpDX.MediaFoundation;
using D3D9 = SharpDX.Direct3D9;

namespace SpaceCG.Controls
{
    // ---- COM 接口：vtable 顺序按 Windows SDK 10.0.22621 平铺，禁止接口继承 ----

    [ComImport, Guid("6EF2A660-47C0-4666-B13D-CBB717F2FA2C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaSinkRaw
    {
        [PreserveSig] int GetCharacteristics(out uint pdwCharacteristics);
        [PreserveSig] int AddStreamSink(uint id, IntPtr pMediaType, out IntPtr ppStreamSink);
        [PreserveSig] int RemoveStreamSink(uint id);
        [PreserveSig] int GetStreamSinkCount(out uint pc);
        [PreserveSig] int GetStreamSinkByIndex(uint index, out IntPtr pp);
        [PreserveSig] int GetStreamSinkById(uint id, out IntPtr pp);
        [PreserveSig] int SetPresentationClock(IntPtr pClock);
        [PreserveSig] int GetPresentationClock(out IntPtr ppClock);
        [PreserveSig] int Shutdown();
    }

    [ComImport, Guid("F6696E82-74F7-4F3D-A178-8A5E09C3659F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFClockStateSinkRaw
    {
        [PreserveSig] int OnClockStart(long hnsSystemTime, long llClockStartOffset);
        [PreserveSig] int OnClockStop(long hnsSystemTime);
        [PreserveSig] int OnClockPause(long hnsSystemTime);
        [PreserveSig] int OnClockRestart(long hnsSystemTime);
        [PreserveSig] int OnClockSetRate(long hnsSystemTime, float flRate);
    }

    [ComImport, Guid("0A97B3CF-8E7C-4A3D-8F8C-0C843DC247FB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFStreamSinkRaw
    {
        // IMFMediaEventGenerator 的 4 个方法平铺在前
        [PreserveSig] int GetEvent(uint dwFlags, out IntPtr ppEvent);
        [PreserveSig] int BeginGetEvent(IntPtr pCallback, IntPtr pState);
        [PreserveSig] int EndGetEvent(IntPtr pResult, out IntPtr ppEvent);
        [PreserveSig] int QueueEvent(int met, ref Guid guidExtendedType, int hrStatus, IntPtr pvValue);
        // IMFStreamSink
        [PreserveSig] int GetMediaSink(out IntPtr ppMediaSink);
        [PreserveSig] int GetIdentifier(out uint pdwIdentifier);
        [PreserveSig] int GetMediaTypeHandler(out IntPtr ppHandler);
        [PreserveSig] int ProcessSample(IntPtr pSample);
        [PreserveSig] int PlaceMarker(int eMarkerType, IntPtr pvarMarkerValue, IntPtr pvarContextValue);
        [PreserveSig] int Flush();
    }

    [ComImport, Guid("E93DCF6C-4B07-4E1E-8123-AA16ED6EADF5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaTypeHandlerRaw
    {
        [PreserveSig] int IsMediaTypeSupported(IntPtr pMediaType, IntPtr ppClosest);
        [PreserveSig] int GetMediaTypeCount(out uint pdwTypeCount);
        [PreserveSig] int GetMediaTypeByIndex(uint dwIndex, out IntPtr ppType);
        [PreserveSig] int SetCurrentMediaType(IntPtr pMediaType);
        [PreserveSig] int GetCurrentMediaType(out IntPtr ppMediaType);
        [PreserveSig] int GetMajorType(out Guid pguidMajorType);
    }

    [ComImport, Guid("FA993888-4383-415A-A930-DD472A8CF6F7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFGetServiceRaw
    {
        [PreserveSig] int GetService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    /// <summary>单独声明，仅用于让 QI(IMFMediaEventGenerator) 成功（方法已平铺在 IMFStreamSinkRaw 前 4 槽）。</summary>
    [ComImport, Guid("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaEventGeneratorRaw
    {
        [PreserveSig] int GetEvent(uint dwFlags, out IntPtr ppEvent);
        [PreserveSig] int BeginGetEvent(IntPtr pCallback, IntPtr pState);
        [PreserveSig] int EndGetEvent(IntPtr pResult, out IntPtr ppEvent);
        [PreserveSig] int QueueEvent(int met, ref Guid guidExtendedType, int hrStatus, IntPtr pvValue);
    }

    /// <summary>仅底层 vtable 转发；常量核对自 Windows SDK 10.0.22621。</summary>
    internal static class D3D9SinkNative
    {
        public const uint MEDIASINK_FIXED_STREAMS = 0x1;
        public const int E_NOTIMPL = unchecked((int)0x80004001);
        public const int E_FAIL = unchecked((int)0x80004005);
        public const int E_INVALIDARG = unchecked((int)0x80070057);
        public const int E_NOINTERFACE = unchecked((int)0x80004002);

        public static readonly int MF_E_SHUTDOWN = ResultCode.Shutdown.Result.Code;
        public static readonly int MF_E_INVALIDMEDIATYPE = ResultCode.InvalidMediaType.Result.Code;
        public static readonly int MF_E_NOT_INITIALIZED = ResultCode.NotInitializeD.Result.Code;
        public static readonly int MF_E_NO_MORE_TYPES = ResultCode.NoMoreTypes.Result.Code;

        public static readonly Guid MR_VIDEO_ACCELERATION_SERVICE = new Guid("efef5175-5c7d-4ce2-bbbd-34ff8bca6554");
        public static readonly Guid MR_VIDEO_RENDER_SERVICE = new Guid("1092a86c-ab1a-459a-a336-831fbc4d11ff");
        public static readonly Guid IID_IDirect3DDeviceManager9 = new Guid("a0cade0f-06d5-4cf4-a1c7-f3cdd725aa75");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int QueueEventParamVarDelegate(IntPtr self, int met, ref Guid ext, int status, IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetEventDelegate(IntPtr self, uint flags, out IntPtr ppEvent);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int BeginGetEventDelegate(IntPtr self, IntPtr cb, IntPtr state);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EndGetEventDelegate(IntPtr self, IntPtr result, out IntPtr ppEvent);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ShutdownDelegate(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ClockStateSinkDelegate(IntPtr self, IntPtr sink);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetTimeDelegate(IntPtr self, out long phnsTime);

        private static T VTable<T>(IntPtr instance, int slot) where T : Delegate
        {
            IntPtr vt = Marshal.ReadIntPtr(instance);
            return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vt, slot * IntPtr.Size));
        }
        public static int QueueEventParamVar(IntPtr queue, int met, ref Guid ext, int status, IntPtr value)
        { 
            return VTable<QueueEventParamVarDelegate>(queue, 7)(queue, met, ref ext, status, value);
        }


        // IMFMediaEventQueue: GetEvent=3, Begin=4, End=5, QueueEventParamVar=7, Shutdown=9
        public static int QueueEvent(IntPtr queue, MediaEventTypes type)
        {
            Guid ext = Guid.Empty;
            return VTable<QueueEventParamVarDelegate>(queue, 7)(queue, (int)type, ref ext, 0, IntPtr.Zero);
        }
        public static int GetEvent(IntPtr queue, uint flags, out IntPtr ppEvent) => VTable<GetEventDelegate>(queue, 3)(queue, flags, out ppEvent);
        public static int BeginGetEvent(IntPtr queue, IntPtr cb, IntPtr state) => VTable<BeginGetEventDelegate>(queue, 4)(queue, cb, state);
        public static int EndGetEvent(IntPtr queue, IntPtr result, out IntPtr ppEvent) => VTable<EndGetEventDelegate>(queue, 5)(queue, result, out ppEvent);
        public static int ShutdownQueue(IntPtr queue) => VTable<ShutdownDelegate>(queue, 9)(queue);

        // IMFPresentationClock: GetTime=10, AddClockStateSink=11, RemoveClockStateSink=12
        public static int GetPresentationTime(IntPtr clock, out long time100ns) => VTable<GetTimeDelegate>(clock, 10)(clock, out time100ns);
        public static int AddClockStateSink(IntPtr clock, IntPtr sink) => VTable<ClockStateSinkDelegate>(clock, 11)(clock, sink);
        public static int RemoveClockStateSink(IntPtr clock, IntPtr sink) => VTable<ClockStateSinkDelegate>(clock, 12)(clock, sink);

        public static bool TryGetAttr<T>(IntPtr pAttrs, MediaAttributeKey<T> key, out T value)
        {
            value = default(T);
            if (pAttrs == IntPtr.Zero) return false;
            Marshal.AddRef(pAttrs);
            try { using (var a = new MediaType(pAttrs)) { value = a.Get(key); return true; } }
            catch (SharpDXException) { return false; }
        }
    }

    /// <summary>普通托管共享状态（不是 COM 对象）。</summary>
    public sealed class D3D9SinkState
    {
        public readonly MSMediaElement Owner;
        public readonly uint Width, Height;
        public readonly IntPtr DeviceManager;        // IDirect3DDeviceManager9*
        public readonly Guid[] Preferred = { VideoFormatGuids.NV12, VideoFormatGuids.YUY2, VideoFormatGuids.Rgb32 };

        public readonly MediaEventQueue QueueWrapper;
        public readonly IntPtr Queue;
        public IntPtr Clock;
        public IntPtr CurrentType;
        public volatile bool Shutdown;

        /// <summary>时钟等待取消信号：暂停/停止/Flush/Shutdown 时置位，时钟 Start/Restart 时复位。</summary>
        public readonly ManualResetEvent WaitCancel = new ManualResetEvent(true);
        /// <summary>每次 Flush 递增，用于在等待被取消后丢弃旧帧。</summary>
        public int FlushGeneration;

        public D3D9SinkState(MSMediaElement owner, uint width, uint height, IntPtr deviceManager)
        {
            Owner = owner; Width = width; Height = height; DeviceManager = deviceManager;
            MediaFactory.CreateEventQueue(out QueueWrapper);
            Queue = QueueWrapper.NativePointer;
        }
        public void Post(MediaEventTypes t) => D3D9SinkNative.QueueEvent(Queue, t);
        public IntPtr CreatePreferredType(int index)
        {
            using (var mt = new MediaType())
            {
                mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                mt.Set(MediaTypeAttributeKeys.Subtype, Preferred[index]);
                mt.Set(MediaTypeAttributeKeys.FrameSize, ((long)Width << 32) | Height);
                IntPtr p = mt.NativePointer;
                Marshal.AddRef(p);
                return p;
            }
        }
    }

    /// <summary>IMFMediaSink + IMFClockStateSink + IMFGetService（独立 CCW）。</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class D3D9VideoSink : IMFMediaSinkRaw, IMFClockStateSinkRaw, IMFGetServiceRaw
    {
        private readonly D3D9SinkState _s;
        public readonly D3D9VideoStreamSink Stream;

        public D3D9VideoSink(D3D9SinkState shared)
        {
            _s = shared;
            Stream = new D3D9VideoStreamSink(shared) 
            { 
                Sink = this 
            };
        }

        public int GetCharacteristics(out uint c) { c = D3D9SinkNative.MEDIASINK_FIXED_STREAMS; return 0; }
        public int AddStreamSink(uint id, IntPtr mt, out IntPtr pp) { pp = IntPtr.Zero; return D3D9SinkNative.E_NOTIMPL; }
        public int RemoveStreamSink(uint id) => D3D9SinkNative.E_NOTIMPL;
        public int GetStreamSinkCount(out uint c) { c = 1; return 0; }
        public int GetStreamSinkByIndex(uint index, out IntPtr pp)
        {
            pp = index == 0 ? Marshal.GetComInterfaceForObject(Stream, typeof(IMFStreamSinkRaw)) : IntPtr.Zero;
            return index == 0 ? 0 : D3D9SinkNative.E_INVALIDARG;
        }
        public int GetStreamSinkById(uint id, out IntPtr pp) => GetStreamSinkByIndex(0, out pp);

        public int SetPresentationClock(IntPtr pClock)
        {
            DetachClock();
            if (pClock != IntPtr.Zero)
            {
                _s.Clock = pClock;
                Marshal.AddRef(pClock);
                IntPtr self = Marshal.GetComInterfaceForObject(this, typeof(IMFClockStateSinkRaw));
                int hr = D3D9SinkNative.AddClockStateSink(pClock, self);
                Marshal.Release(self);
                if (hr != 0) return hr;
            }
            return 0;
        }
        public int GetPresentationClock(out IntPtr ppClock)
        {
            if (_s.Clock == IntPtr.Zero) { ppClock = IntPtr.Zero; return D3D9SinkNative.E_FAIL; }
            Marshal.AddRef(_s.Clock); ppClock = _s.Clock; return 0;
        }
        private void DetachClock()
        {
            if (_s.Clock == IntPtr.Zero) return;
            IntPtr self = Marshal.GetComInterfaceForObject(this, typeof(IMFClockStateSinkRaw));
            D3D9SinkNative.RemoveClockStateSink(_s.Clock, self);
            Marshal.Release(self);
            Marshal.Release(_s.Clock);
            _s.Clock = IntPtr.Zero;
        }

        // IMFGetService —— 硬解的关键开关：把 D3D9 设备管理器交给拓扑加载器
        public int GetService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (_s.DeviceManager == IntPtr.Zero) return D3D9SinkNative.E_NOINTERFACE;
            if (guidService != D3D9SinkNative.MR_VIDEO_ACCELERATION_SERVICE &&
                guidService != D3D9SinkNative.MR_VIDEO_RENDER_SERVICE) return D3D9SinkNative.E_NOINTERFACE;
            return Marshal.QueryInterface(_s.DeviceManager, ref riid, out ppvObject) == 0 ? 0 : D3D9SinkNative.E_NOINTERFACE;
        }

        // IMFClockStateSink
        public int OnClockStart(long t, long off)
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            _s.WaitCancel.Reset();
            _s.Post(MediaEventTypes.StreamSinkStarted);
            Stream.RequestNextSample();
            return 0;
        }
        public int OnClockStop(long t)
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            Interlocked.Increment(ref _s.FlushGeneration);
            _s.WaitCancel.Set();
            Stream.ResetRequestPending();
            _s.Post(MediaEventTypes.StreamSinkStopped);
            return 0;
        }
        public int OnClockPause(long t)
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            Interlocked.Increment(ref _s.FlushGeneration);
            _s.WaitCancel.Set();
            Stream.ResetRequestPending();
            _s.Post(MediaEventTypes.StreamSinkPaused);
            return 0;
        }
        public int OnClockRestart(long t)
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            _s.WaitCancel.Reset();
            _s.Post(MediaEventTypes.StreamSinkStarted);
            Stream.RequestNextSample();
            return 0;
        }
        public int OnClockSetRate(long t, float rate) => 0;

        public int Shutdown()
        {
            if (_s.Shutdown) return 0;
            _s.Shutdown = true;
            Interlocked.Increment(ref _s.FlushGeneration);
            _s.WaitCancel.Set();
            DetachClock();
            D3D9SinkNative.ShutdownQueue(_s.Queue);
            if (_s.CurrentType != IntPtr.Zero) { Marshal.Release(_s.CurrentType); _s.CurrentType = IntPtr.Zero; }
            return 0;
        }
    }

    /// <summary>IMFStreamSink + IMFMediaTypeHandler + IMFMediaEventGenerator + IMFGetService（独立 CCW）。</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class D3D9VideoStreamSink : IMFStreamSinkRaw, IMFMediaTypeHandlerRaw, IMFMediaEventGeneratorRaw, IMFGetServiceRaw
    {
        private readonly D3D9SinkState _s;
        internal D3D9VideoSink Sink;
        private int _requestPending;

        public D3D9VideoStreamSink(D3D9SinkState shared) { _s = shared; }

        // IMFMediaEventGenerator
        public int GetEvent(uint flags, out IntPtr ppEvent)
        { 
            ppEvent = IntPtr.Zero;
            return _s.Shutdown? D3D9SinkNative.MF_E_SHUTDOWN: D3D9SinkNative.GetEvent(_s.Queue, flags, out ppEvent);
        }
        public int BeginGetEvent(IntPtr cb, IntPtr state)
        {            
            return _s.Shutdown? D3D9SinkNative.MF_E_SHUTDOWN: D3D9SinkNative.BeginGetEvent(_s.Queue, cb, state);
        }
        public int EndGetEvent(IntPtr result, out IntPtr ppEvent)
        { 
            ppEvent = IntPtr.Zero;
            return _s.Shutdown? D3D9SinkNative.MF_E_SHUTDOWN: D3D9SinkNative.EndGetEvent(_s.Queue, result, out ppEvent);
        }
        public int QueueEvent(int met, ref Guid ext, int status, IntPtr value)
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            return D3D9SinkNative.QueueEventParamVar(_s.Queue, met, ref ext, status, value);
        }

        // IMFStreamSink
        public int GetMediaSink(out IntPtr pp) { pp = Marshal.GetComInterfaceForObject(Sink, typeof(IMFMediaSinkRaw)); return 0; }
        public int GetIdentifier(out uint id) { id = 0; return 0; }
        public int GetMediaTypeHandler(out IntPtr pp) { pp = Marshal.GetComInterfaceForObject(this, typeof(IMFMediaTypeHandlerRaw)); return 0; }

        public int ProcessSample(IntPtr pSample)
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            if (pSample == IntPtr.Zero) return D3D9SinkNative.E_INVALIDARG;
            Interlocked.Exchange(ref _requestPending, 0);

            int generation = Volatile.Read(ref _s.FlushGeneration);
            Marshal.AddRef(pSample);
            using (var sample = new Sample(pSample))
            {
                long pts = 0;
                try { pts = sample.SampleTime; } catch (SharpDXException) { }
                if (!WaitForPresentationTime(pts, generation))
                    return 0;   // 被暂停/seek/Shutdown 打断，丢弃这一帧

                RenderSample(sample);
            }
            if (generation != Volatile.Read(ref _s.FlushGeneration)) return 0;
            RequestNextSample();
            return 0;
        }

        /// <summary>
        /// 按 IMFPresentationClock 等待到样本 PTS 再呈现；返回 false 表示等待被取消，应丢弃该帧。
        /// </summary>
        private bool WaitForPresentationTime(long pts, int generation)
        {
            if (pts < 0 || _s.Clock == IntPtr.Zero) return true;
            for (;;)
            {
                if (_s.Shutdown || generation != Volatile.Read(ref _s.FlushGeneration)) return false;

                long clockTime;
                int hr = D3D9SinkNative.GetPresentationTime(_s.Clock, out clockTime);
                if (hr != 0) return true;   // 时钟非 simple 等情况，退化为不等待

                long remain = pts - clockTime;   // 100ns
                if (remain <= 0) return true;    // 已到点（或过期），立即呈现

                // 最多等 50ms 一段，期间可被 Flush/Pause/Stop 的 WaitCancel 唤醒
                int waitMs = (int)Math.Min(remain / 10000L + 1, 50L);
                if (waitMs < 1) waitMs = 1;
                if (_s.WaitCancel.WaitOne(waitMs)) return false;
            }
        }

        private void RenderSample(Sample sample)
        {
            if (sample.BufferCount <= 0) return;
            using (MediaBuffer buffer = sample.GetBufferByIndex(0))
            {
                IntPtr surface = IntPtr.Zero;
                try
                {
                    MediaFactory.GetService(buffer, MediaServiceKeys.Buffer, typeof(D3D9.Surface).GUID, out surface);
                    Trace.WriteLine($"SurfacePtr:{surface}");
                    if (surface != IntPtr.Zero)
                    {
                        // RenderD3D9Surface 内部 FromPointer + using 会 Release 这一次 AddRef，此处不可再 Release
                        _s.Owner.RenderD3D9Surface(surface);   // StretchRectangle + UpdateDisplay
                        surface = IntPtr.Zero;
                    }
                }
                catch (SharpDXException) { }
                finally { if (surface != IntPtr.Zero) Marshal.Release(surface); }
            }
        }

        public void RequestNextSample()
        {
            if (_s.Shutdown) return;
            if (Interlocked.Exchange(ref _requestPending, 1) == 0)
                _s.Post(MediaEventTypes.StreamSinkRequestSample);
        }
        internal void ResetRequestPending() => Interlocked.Exchange(ref _requestPending, 0);
        public int PlaceMarker(int type, IntPtr v1, IntPtr v2)
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            return D3D9SinkNative.QueueEvent(_s.Queue, MediaEventTypes.StreamSinkMarker);
        }
        public int Flush()
        {
            if (_s.Shutdown) return D3D9SinkNative.MF_E_SHUTDOWN;
            Interlocked.Increment(ref _s.FlushGeneration);
            _s.WaitCancel.Set();
            ResetRequestPending();
            return 0;
        }

        // IMFMediaTypeHandler
        public int IsMediaTypeSupported(IntPtr pMediaType, IntPtr ppClosest)
        {
            if (ppClosest != IntPtr.Zero) Marshal.WriteIntPtr(ppClosest, IntPtr.Zero);
            Guid major, subtype;
            if (!D3D9SinkNative.TryGetAttr(pMediaType, MediaTypeAttributeKeys.MajorType, out major) ||
                !D3D9SinkNative.TryGetAttr(pMediaType, MediaTypeAttributeKeys.Subtype, out subtype))
                return D3D9SinkNative.MF_E_INVALIDMEDIATYPE;
            return major == MediaTypeGuids.Video && Array.IndexOf(_s.Preferred, subtype) >= 0 ? 0 : D3D9SinkNative.MF_E_INVALIDMEDIATYPE;
        }
        public int GetMediaTypeCount(out uint count) { count = (uint)_s.Preferred.Length; return 0; }
        public int GetMediaTypeByIndex(uint index, out IntPtr ppType)
        {
            ppType = IntPtr.Zero;
            if (index >= (uint)_s.Preferred.Length) return D3D9SinkNative.MF_E_NO_MORE_TYPES;
            ppType = _s.CreatePreferredType((int)index);
            return 0;
        }
        public int SetCurrentMediaType(IntPtr pMediaType)
        {
            Guid major, subtype;
            if (!D3D9SinkNative.TryGetAttr(pMediaType, MediaTypeAttributeKeys.MajorType, out major) || major != MediaTypeGuids.Video)
                return D3D9SinkNative.MF_E_INVALIDMEDIATYPE;
            if (!D3D9SinkNative.TryGetAttr(pMediaType, MediaTypeAttributeKeys.Subtype, out subtype) || Array.IndexOf(_s.Preferred, subtype) < 0)
                return D3D9SinkNative.MF_E_INVALIDMEDIATYPE;

            long frameSize;
            D3D9SinkNative.TryGetAttr(pMediaType, MediaTypeAttributeKeys.FrameSize, out frameSize);
            int w = frameSize != 0 ? (int)(frameSize >> 32) : (int)_s.Width;
            int h = frameSize != 0 ? (int)(frameSize & 0xFFFFFFFFL) : (int)_s.Height;
            _s.Owner.EnsureRenderTarget(w, h);   // 同步创建 D3D9 RT（D3DImage 后台缓冲）

            if (_s.CurrentType != IntPtr.Zero) Marshal.Release(_s.CurrentType);
            Marshal.AddRef(pMediaType);
            _s.CurrentType = pMediaType;
            return 0;
        }
        public int GetCurrentMediaType(out IntPtr ppType)
        {
            if (_s.CurrentType == IntPtr.Zero) { ppType = IntPtr.Zero; return D3D9SinkNative.MF_E_NOT_INITIALIZED; }
            Marshal.AddRef(_s.CurrentType); ppType = _s.CurrentType; return 0;
        }
        public int GetMajorType(out Guid major) { major = MediaTypeGuids.Video; return 0; }

        // IMFGetService —— 同样实现，确保拓扑加载器无论 QI 哪个对象都能拿到设备管理器
        public int GetService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (_s.DeviceManager == IntPtr.Zero) return D3D9SinkNative.E_NOINTERFACE;
            if (guidService != D3D9SinkNative.MR_VIDEO_ACCELERATION_SERVICE &&
                guidService != D3D9SinkNative.MR_VIDEO_RENDER_SERVICE) return D3D9SinkNative.E_NOINTERFACE;
            return Marshal.QueryInterface(_s.DeviceManager, ref riid, out ppvObject) == 0 ? 0 : D3D9SinkNative.E_NOINTERFACE;
        }
    }
}
