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
using System.Xml.Linq;
using SharpDX;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SharpDX.MediaFoundation;
using SharpDX.MediaFoundation.DirectX;
using SharpDX.Multimedia;
using SharpDX.Win32;
//using SpaceCG.Controls.SinkRef;
using SpaceCG.Extensions;

namespace SpaceCG.Controls
{
    public sealed class MSMediaElement : MFMediaElement
    {
        internal static readonly Guid ApcnVideoFormat = new Guid("6170636e-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid RleVideoFormat = new Guid("726c6520-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid PngVideoFormat = new Guid("706e6720-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid Hap5VideoFormat = new Guid("48617035-767a-494d-b478-f29d25dc9037");

        private MediaSourceEx _mediaSource;
        private MediaSession _mediaSession;
        private MediaSessionCallback _mediaSessionCallback;

        private Clock _mediaClock;
        private Topology _topology;

        //private TestConsumer _consumer;
        //private NativeComObject _streamRef;
        //private VideoMediaSink _videoMediaSink;

        private readonly List<IDisposable> _keepAlive = new List<IDisposable>();

        private Direct3DDeviceManager _deviceManager;

        public MSMediaElement()
        {
            
        }
        /// <inheritdoc /> 
        protected override void OnLoaded(RoutedEventArgs e)
        {
            if (DesignerProperties.GetIsInDesignMode(this)) return;
            
            base.OnLoaded(e);
            OpenMediaSource();
        }
        /// <inheritdoc /> 
        protected override void OnUnloaded(RoutedEventArgs e)
        {
            Close();
            base.OnUnloaded(e);

            try { _deviceManager?.Dispose(); } finally { _deviceManager = null; }

        }

        /// <inheritdoc /> 
        protected override void UpdateDesignModePreview()
        {

        }
        /// <inheritdoc /> 
        protected override void OpenMediaSource()
        {
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString)) return;
            if (!MFSource.IsFile) return;

            var filePath = Path.GetFullPath(MFSource.LocalPath);
            if (!File.Exists(filePath))
            {
                return;
            }

            using (var resolver = new SourceResolver())
            {
                using (var obj = resolver.CreateObjectFromURL(filePath, SourceResolverFlags.MediaSource, out ObjectType objectType))
                {
                    var guid = typeof(MediaSourceEx).GUID;
                    var result = obj.QueryInterface(ref guid, out var comObjectPtr);
                    if (!result.Success) 
                        throw new InvalidOperationException($"从 SourceResolver 获取 MediaSource 对象失败：{result}");

                    _mediaSource = new MediaSourceEx(comObjectPtr);
                }
            }
            
            _deviceManager = new Direct3DDeviceManager();
            _deviceManager.ResetDevice(D3D9DeviceEx, _deviceManager.CreationToken);


            MediaFactory.CreateMediaSession(null, out _mediaSession);
            _mediaClock = _mediaSession.Clock;
            _mediaSessionCallback = new MediaSessionCallback(_mediaSession, OnMediaSessionEvent);

            MediaFactory.CreateTopology(out _topology);
            _topology.Set(TopologyAttributeKeys.DXVAMode, (int)TopologyDxvaMode.None);

            // 查看媒体源的特性（MFMEDIASOURCE_CAN_SEEK / CAN_PAUSE / IS_LIVE 等）
            var characteristics = (MediaSourceCharacteristics)_mediaSource.Characteristics;
            CanSeek = (characteristics & MediaSourceCharacteristics.CanSeek) != 0;
            CanPause = (characteristics & MediaSourceCharacteristics.CanPause) != 0;
            HasSlowSeek = (characteristics & MediaSourceCharacteristics.HasSlowSeek) != 0;
            IsLiveSource = (characteristics & MediaSourceCharacteristics.IsLive) != 0;

            // 查看媒体源的演示描述符副本（选流、查时长/分辨率）
            _mediaSource.CreatePresentationDescriptor(out PresentationDescriptor pDescriptor);
            using (pDescriptor)
            {
                try
                {
                    var duration = pDescriptor.Get(PresentationDescriptionAttributeKeys.Duration);  // 100 ns
                    Duration = duration > 0 ? TimeSpan.FromTicks(duration) : TimeSpan.Zero;
                }
                catch (SharpDXException ex)
                {
                    Duration = TimeSpan.Zero;
                    Trace.TraceWarning($"PresentationDescriptor Get Duration Exception :{ex.Message}");
                }

                NumberOfStreams = pDescriptor.StreamDescriptorCount;
                for (int i = 0; i < NumberOfStreams; i++)
                {
                    pDescriptor.GetStreamDescriptorByIndex(i, out RawBool selected, out StreamDescriptor sDescriptor);
                    if (!selected) continue;

                    using (sDescriptor)
                    {
                        using (var mtHandler = sDescriptor.MediaTypeHandler)
                        {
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

                                    #region 从这里开始定义 Video Topolog
                                    TopologyNode srcNode;
                                    MediaFactory.CreateTopologyNode(TopologyType.SourceStreamNode, out srcNode);
                                    using (srcNode)
                                    {
                                        srcNode.Set(TopologyNodeAttributeKeys.Source.Guid, _mediaSource);
                                        srcNode.Set(TopologyNodeAttributeKeys.PresentationDescriptor.Guid, pDescriptor);
                                        srcNode.Set(TopologyNodeAttributeKeys.StreamDescriptor.Guid, sDescriptor);

                                        TopologyNode outNode;
                                        /*
                                        if (sub == PngVideoFormat)
                                        {
                                            var grabber = new GrabberCallback(this);
                                            _keepAlive.Add(grabber);
                                            Activate activate;
                                            MediaFactoryExtensions.CreateSampleGrabberSinkActivate(native, grabber, out activate);
                                            _keepAlive.Add(activate);

                                            MediaFactory.CreateTopologyNode(TopologyType.OutputNode, out outNode);
                                            outNode.Object = activate;
                                        }
                                        else
                                        */
                                        {
                                            var shared = new D3D9SinkState(this, (uint)PixelWidth, (uint)PixelHeight, _deviceManager.NativePointer);
                                            _videoSink = new D3D9VideoSink(shared);
                                            IntPtr streamPtr = Marshal.GetComInterfaceForObject(_videoSink.Stream, typeof(IMFStreamSinkRaw));
                                            _streamRef = new ComObject(streamPtr);

                                            MediaFactory.CreateTopologyNode(TopologyType.OutputNode, out outNode);
                                            outNode.Object = _streamRef;
                                        }

                                        using (outNode)
                                        {
                                            srcNode.ConnectOutput(0, outNode, 0);
                                            _topology.AddNode(outNode);
                                        }
                                        _topology.AddNode(srcNode);
                                    }
                                    #endregion
                                }
                                else if (major == MediaTypeGuids.Audio && !HasAudio)
                                {
                                    HasAudio = true;
                                    AudioChannels = native.Get<int>(MediaTypeAttributeKeys.AudioNumChannels);
                                    AudioSampleRate = native.Get<int>(MediaTypeAttributeKeys.AudioSamplesPerSecond);
                                    AudioBitsPerSample = native.Get<int>(MediaTypeAttributeKeys.AudioBitsPerSample);
                                    Trace.WriteLine($"Audio bits:{AudioBitsPerSample} sampleRate:{AudioSampleRate} channels:{AudioChannels}");

                                    #region 从这里开始定义 Audio Topolog
                                    TopologyNode srcNode;
                                    MediaFactory.CreateTopologyNode(TopologyType.SourceStreamNode, out srcNode);
                                    using (srcNode)
                                    {
                                        srcNode.Set(TopologyNodeAttributeKeys.Source.Guid, _mediaSource);
                                        srcNode.Set(TopologyNodeAttributeKeys.PresentationDescriptor.Guid, pDescriptor);
                                        srcNode.Set(TopologyNodeAttributeKeys.StreamDescriptor.Guid, sDescriptor);

                                        MediaFactory.CreateAudioRendererActivate(out Activate activate);
                                        //activate.Set(AudioRendererAttributeKeys.EndpointId, AudioEndpointId);
                                        activate.Set(AudioRendererAttributeKeys.EndpointRole, (int)AudioEndpointRole);
                                        activate.Set(AudioRendererAttributeKeys.StreamCategory, (int)AudioStreamCategory);
                                        MediaFactory.CreateTopologyNode(TopologyType.OutputNode, out TopologyNode outNode);

                                        _keepAlive.Add(activate);
                                        outNode.Object = activate;

                                        using (outNode)
                                        {
                                            srcNode.ConnectOutput(0, outNode, 0);
                                            _topology.AddNode(outNode);
                                        }
                                        _topology.AddNode(srcNode);
                                    }
                                    #endregion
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

            // 提交拓扑并启动；SetTopology 后必须立刻 Start（延迟会 C00D9C41）
            _mediaSession.SetTopology(SessionSetTopologyFlags.None, _topology);
            _mediaSession.Start(Guid.Empty, new Variant());   // VT_EMPTY = 从当前位置播放

        }
        private readonly ManualResetEvent Ended = new ManualResetEvent(false);
        private void OnMediaSessionEvent(MediaEvent evt)
        {
            Trace.WriteLine($"OnMediaSessionEvent:{evt}  {evt.TypeInfo}");

            //Result status;
            MediaEventTypes type;

            try
            {
                type = evt.TypeInfo;
                if (type == MediaEventTypes.Error)// status = evt.Status;   // 公开属性 IMFMediaEvent::GetStatus 的封装
                {

                }
            }
            finally 
            { 
                evt.Dispose(); 
            }

        }

        internal void EnsureRenderTarget(int width, int height)
        {
            if (Dispatcher.CheckAccess()) CreateD3D9Texture(width, height);
            else Dispatcher.Invoke(() => CreateD3D9Texture(width, height));
        }

        internal void RenderD3D9Surface(IntPtr surfacePtr)
        {
            var rt = D3D9RTSurface;
            if (rt == null || rt.IsDisposed || D3D9DeviceEx == null) return;
            using (var surface = SharpDX.Direct3D9.Surface.FromPointer<SharpDX.Direct3D9.Surface>(surfacePtr))
            {
                D3D9DeviceEx.StretchRectangle(surface, rt, SharpDX.Direct3D9.TextureFilter.None);
            }
            BeginInvokeOnUIThread(UpdateDisplay);
        }

        private D3D9VideoSink _videoSink;
        private ComObject _streamRef;   // 包装 IMFStreamSinkRaw，保活到会话关闭
        private void Close()
        {
            try { _mediaSession?.Stop(); _mediaSession?.Close(); } catch { }

            try { _mediaClock?.Dispose(); } catch { }
            

            try { _videoSink?.Shutdown(); } catch (Exception ex) { Trace.WriteLine("[fin] ex sink " + ex.Message); }
            try { _streamRef?.Dispose(); } catch { }

            // keepAlive 里的 SAR Activate 随会话/进程回收即可，会话关闭后逐个 Dispose 不稳定
            foreach (var obj in _keepAlive)
            {
                obj?.Dispose();
            }
            _keepAlive.Clear();

            try { _topology?.Dispose(); } catch { }
            try { _mediaSessionCallback?.Dispose(); } catch { }

            try { _mediaSource?.Shutdown(); _mediaSource?.Dispose(); } catch { }
            try { _mediaSession?.Shutdown(); _mediaSession?.Dispose(); }
            catch (Exception ex) { Trace.WriteLine("[fin] ex session " + ex.Message); }
        }

        internal void OnProcessSample(Guid majorMediaType, int sampleFlags, long sampleTime, long sampleDuration, IntPtr sampleBuffer, int sampleSize)
        {
            
            Trace.WriteLine($"OnProcessSample {majorMediaType} {majorMediaType == MediaTypeGuids.Video}, {sampleFlags}, {sampleTime}, {sampleDuration}, {sampleSize}");
        }
    }
    /// <summary>视频帧回调：SampleGrabberSink 在样本 PTS 到点时被调用（MF 工作线程），sampleBuffer 仅回调期间有效。</summary>
    internal sealed class GrabberCallback : CallbackBase, SampleGrabberSinkCallback
    {
        private readonly MSMediaElement _owner;
        public GrabberCallback(MSMediaElement owner) { _owner = owner; }

        public void OnProcessSample(Guid majorMediaType, int sampleFlags, long sampleTime, long sampleDuration, IntPtr sampleBuffer, int sampleSize)
        {
            //_owner.OnProcessSample(sampleTime, sampleSize, sampleFlags, sampleDuration);
            _owner.OnProcessSample(majorMediaType, sampleFlags, sampleTime, sampleDuration, sampleBuffer, sampleSize);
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


}
