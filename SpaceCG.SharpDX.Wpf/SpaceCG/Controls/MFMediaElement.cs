using System;
using System.Windows;
using System.ComponentModel;
using System.Diagnostics;
using SharpDX.MediaFoundation;
using SharpDX.Multimedia;

namespace SpaceCG.Controls
{
    /// <summary>MF Source Type </summary>
    public enum MFSourceType
    {
        /// <summary>未知类型。</summary>
        Unknown = 0,

        /// <summary>图像类型。</summary>
        Image,

        /// <summary>视频类型（可能包括音频）。</summary>
        Video,

        /// <summary>纯音频类型（无 Video 流）。</summary>
        Audio,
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
        protected abstract void UpdateDesignModePreview();

        /// <summary>打开当前 <see cref="MFSource"/>。</summary>
        protected abstract void OpenMediaSource();
    }

}
