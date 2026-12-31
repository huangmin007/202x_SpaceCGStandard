# DirectShowLib API 参考与示例

| 项 | 值 |
|---|---|
| 程序集 | `DirectShowLib.dll`（NuGet 包 `DirectShowLib.Standard` **2.1.0**，AssemblyVersion 2.1.0.0） |
| 命名空间 | `DirectShowLib`（核心，464 个类型）；扩展：`DirectShowLib.Dvd`、`DirectShowLib.DES`、`DirectShowLib.BDA`、`DirectShowLib.DMO`、`DirectShowLib.MultimediaStreaming`、`DirectShowLib.SBE` |
| 目标框架 | 包内提供 net45 / netstandard2.0 两个版本（本项目 net48 使用 net45） |
| 公开类型 | 821 个（接口 305、类 227、静态类 25、枚举 201、结构体 63） |
| 适用环境 | .NET Framework 4.8 / C# 7.3 / Windows |
| 最后更新 | 2026-12-31 |

> 本文档基于程序集反射（类型清单、成员签名、枚举数值）与仓库现有代码 `Z_TestSDX/SpaceCG/Controls/DSMediaElement.cs` 整理。
> 所有示例均为 **C# 7.3 / .NET Framework 4.8** 语法，可直接拷贝进项目改编译。

---

## 目录

1. [概述](#1-概述)
2. [核心概念](#2-核心概念)
3. [类型分组总览](#3-类型分组总览)
4. [核心接口参考](#4-核心接口参考)
5. [工具类与数据结构](#5-工具类与数据结构)
6. [枚举与常量速查](#6-枚举与常量速查)
7. [使用示例](#7-使用示例)
8. [常见 HRESULT 与排查](#8-常见-hresult-与排查)
9. [注意事项与陷阱](#9-注意事项与陷阱)
10. [本仓库实践](#10-本仓库实践)
11. [参考资料](#11-参考资料)
12. [附录 A：类型索引](#附录-a类型索引)
13. [附录 B：Renderless 渲染示例（无 Airspace、无需 HWND）](#附录-brenderless-渲染示例无-airspace无需-hwnd)

---

## 1. 概述

### 1.1 引用方式

`packages.config`（本项目方式，旧式 csproj）：

```xml
<package id="DirectShowLib.Standard" version="2.1.0" targetFramework="net48" />
```

```xml
<Reference Include="DirectShowLib, Version=2.1.0.0, Culture=neutral, processorArchitecture=MSIL">
  <HintPath>..\packages\DirectShowLib.Standard.2.1.0\lib\net45\DirectShowLib.dll</HintPath>
</Reference>
```

代码文件统一 `using DirectShowLib;`。

### 1.2 设计约定（必读）

DirectShowLib 是对 Windows DirectShow COM 接口的**手工 Interop 封装**，理解以下 7 条约定可避免 90% 的误用：

1. **所有 COM 方法返回 `int`（HRESULT），不自动抛异常**
   - `hr < 0`：失败（`E_*`）；`hr >= 0`：成功（含 `S_FALSE = 1`、`S_OK = 0`）。
   - 推荐统一写 `DsError.ThrowExceptionForHR(hr);`，失败时抛出带 DirectShow 错误描述的 `COMException`。
   - 判断失败必须用 `hr < 0`，不要用 `hr != 0`（`S_FALSE` 是成功）。
2. **属性访问器保留 COM 双接口命名**：是 `get_XXX()` / `put_XXX()` **方法**，不是 C# 属性。例如 `videoWindow.put_Owner(hwnd)`、`audio.get_Volume(out int v)`。
3. **CoClass 是 `[ComImport]` 类**：`new FilterGraph()` 直接创建 COM 对象，再用强制转换（内部 QueryInterface）得到各接口。同一 COM 对象上的多个接口共享**同一个 RCW**。
4. **接口名与 DirectShow SDK 完全一致**：`IGraphBuilder`、`IMediaControl`、`IMediaEventEx`、`IMediaSeeking`、`IVideoWindow`、`IBasicVideo`、`IBasicAudio`、`IPin`、`IBaseFilter`、`ICaptureGraphBuilder2`、`ISampleGrabber` 等，对照 MSDN 即可。
5. **特殊封装类型**：
   - `AMMediaType`（**class**）↔ `AM_MEDIA_TYPE`
   - `DsRect`（**class**）↔ `RECT`，带 `Rectangle` 隐式互转
   - `DsLong` / `DsInt` / `DsShort`（**class**，引用类型）→ 映射 `LONGLONG*` / `int*` / `short*`，可传 `null`（如 `SetPositions` 的 stop 参数）
   - `DsGuid`（**class**）↔ `GUID`，带 `Guid` 隐式互转，可传 `null`
   - `VideoInfoHeader` / `VideoInfoHeader2` / `BitmapInfoHeader` / `WaveFormatEx` / `PinInfo` / `FilterInfo` / `DsCAUUID` 等是**struct**，通过 `Marshal.PtrToStructure<T>()` 从指针反序列化
6. **COM 资源生命周期**：`out` 出来的接口（`IBaseFilter`、`IPin`、`IEnumPins`、`IEnumMediaTypes`…）归调用方所有，需 `Marshal.ReleaseComObject`；`AMMediaType.formatPtr` 由 `CoTaskMem` 分配，需 `DsUtils.FreeAMMediaType`；`PinInfo.filter` / `FilterInfo.pGraph` 需 `DsUtils.FreePinInfo` / `DsUtils.FreeFilterInfo`。
7. **线程模型**：图对象建议在 UI（STA）线程创建；改写图（`AddFilter` / `Connect` / `RemoveFilter`）前必须先 `Stop()`；`ISampleGrabberCB` 回调运行在 DirectShow 工作线程，**禁止直接碰 WPF 对象**。

### 1.3 常用接口的获取方式（速查）

| 需求 | 接口 | 获取方式 |
|---|---|---|
| 构建/连接图 | `IGraphBuilder`、`IFilterGraph2` | `(IGraphBuilder)new FilterGraph()` 后强转 |
| 播放控制（Run/Pause/Stop） | `IMediaControl` | `(IMediaControl)_graph` |
| 事件/播放结束通知 | `IMediaEventEx` | `(IMediaEventEx)_graph` |
| 定位/倍速/时长 | `IMediaSeeking`（100ns） / `IMediaPosition`（秒） | `(IMediaSeeking)_graph` / `(IMediaPosition)_graph` |
| 视频显示到窗口 | `IVideoWindow` | `(IVideoWindow)_graph`（图中须已有视频渲染器） |
| 视频尺寸/截图 | `IBasicVideo` | `(IBasicVideo)_graph`（图中的渲染器须实现该接口） |
| 音量/声道平衡 | `IBasicAudio` | `(IBasicAudio)_graph` |
| 抓帧 | `ISampleGrabber` | `(ISampleGrabber)new SampleGrabber()` |
| 采集/录制 | `ICaptureGraphBuilder2` | `(ICaptureGraphBuilder2)new CaptureGraphBuilder2()` |
| 摄像头输出格式 | `IAMStreamConfig` | `cgb.FindInterface(PinCategory.Capture, MediaType.Video, filter, typeof(IAMStreamConfig).GUID, out object o)` |
| 图像属性（亮度/对比度…） | `IAMVideoProcAmp` | `captureFilter as IAMVideoProcAmp` |
| 云台/曝光/聚焦 | `IAMCameraControl` | `captureFilter as IAMCameraControl` |
| 音频输入调音 | `IAMAudioInputMixer` | 音频采集滤镜或其输入 Pin 上 `as IAMAudioInputMixer` |
| 设备枚举 | `DsDevice` | `DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice)` |
| VMR9 无窗口渲染 | `IVMRWindowlessControl9`、`IVMRFilterConfig9`、`IVMRMixerControl9` | `(IVMRWindowlessControl9)vmr9Filter` |
| 属性页 GUID | `ISpecifyPropertyPages` | `filter as ISpecifyPropertyPages` |

---

## 2. 核心概念

### 2.1 Filter Graph 模型

```
                   MediaType（连接前协商）
 [Source Filter] ──Pin(Output)──▶ [Transform/Sink Filter] ──Pin(Output)──▶ [Renderer Filter]
   文件源/摄像头                   解码器/格式转换/SampleGrabber          VideoRenderer / VMR9 / NullRenderer / DSoundRender
```

| 术语 | 说明 |
|---|---|
| Filter | 处理单元，实现 `IBaseFilter`（继承 `IMediaFilter`、`IPersist`） |
| Pin | 过滤器的输入/输出端口，实现 `IPin`；枚举用 `IBaseFilter.EnumPins` / `FindPin` |
| MediaType | `majorType`（`MediaType.Video`/`Audio`…）+ `subType`（`MediaSubType.RGB24`/`YUY2`…）+ `formatType`（`FormatType.VideoInfo`/`WaveEx`…）+ 格式块指针 |
| 参考时钟 | 图按参考时钟驱动渲染时间戳；音频渲染器（Default DirectSound Device）通常提供参考时钟，实现音视频同步 |
| Filter Graph Manager | 由 `FilterGraph` 对象实现，对同一 COM 对象暴露 `IGraphBuilder` / `IMediaControl` / `IMediaEventEx` / `IMediaSeeking` / `IVideoWindow` 等 |

### 2.2 状态机

```
Stopped(0) ⇄ Paused(1) ⇄ Running(2)
```

- `IMediaControl.Run()` 异步返回，可用 `GetState(msTimeout, out FilterState)` 确认到达状态；
- **运行中禁止改动图结构**（会返回 `VFW_E_FILTER_ACTIVE = 0x80040205`）；改图前先 `Stop()`；
- 采集参数（`IAMStreamConfig.SetFormat` 等）也应在 `Run()` 之前设置。

### 2.3 三种构图粒度

| 粒度 | 方法 | 说明 |
|---|---|---|
| 全自动 | `IGraphBuilder.RenderFile(file, null)` | 自动找源滤镜、解码器、渲染器并全部连接 |
| 半自动 | `IGraphBuilder.Render(pin)` / `Connect(outPin, inPin)` | 从指定 Pin 出发智能连接，自动插入中间解码/转换滤镜 |
| 手动 | `ConnectDirect(outPin, inPin, mt)` / `IPin.Connect(inPin, mt)` | 不插任何滤镜；`mt` 为 `null` 时由双方协商 |

> 采集场景推荐用 `ICaptureGraphBuilder2.RenderStream(...)`，它按「Pin 类别 + 媒体类型」自动完成预览/采集/录制连接。

### 2.4 典型使用流程

1. `new FilterGraph()` → 强转为所需接口
2. 构图：`RenderFile` / `AddSourceFilter` + `Connect` / `RenderStream`
3. 配置：定位、音量、视频窗口、采集格式等
4. `IMediaControl.Run()`
5. 事件循环（`IMediaEventEx`）
6. 释放：`Stop()` → 释放 SampleGrabber / Filter → 释放图对象（见 [7.16](#716-com-资源释放模板)）

---

## 3. 类型分组总览

| 功能域 | 主要接口 | 实现类（CoClass） | 辅助类型 |
|---|---|---|---|
| 图构建与管理 | `IGraphBuilder`、`IFilterGraph`、`IFilterGraph2`、`IFilterGraph3`、`IFilterMapper2` | `FilterGraph`、`FilterGraphNoThread`、`FilterGraphPrivateThread` | `FilterState`、`FilterInfo`、`DsROTEntry` |
| 播放控制 | `IMediaControl`、`IMediaFilter` | （同上） | — |
| 事件 | `IMediaEvent`、`IMediaEventEx` | （同上） | `EventCode`、`NotifyFlags` |
| 定位与播放速率 | `IMediaSeeking`、`IMediaPosition`、`IMediaClockAdjust` | （同上） | `TimeFormat`、`AMSeekingSeekingFlags`、`AMSeekingSeekingCapabilities`、`DsLong` |
| 视频/音频输出控制 | `IVideoWindow`、`IBasicVideo`、`IBasicVideo2`、`IBasicAudio` | （同上） | `WindowStyle`、`OABool`、`DsRect` |
| 过滤器/引脚枚举 | `IBaseFilter`、`IPin`、`IEnumPins`、`IEnumFilters`、`IEnumMediaTypes`、`IPinConnection`、`IPinFlowControl` | — | `PinInfo`、`PinDirection`、`PinConnectedStatus`、`DsFindPin` |
| 媒体类型与格式 | — | — | `AMMediaType`、`MediaType`、`MediaSubType`、`FormatType`、`VideoInfoHeader`、`VideoInfoHeader2`、`BitmapInfoHeader`、`WaveFormatEx`、`VideoStreamConfigCaps`、`AudioStreamConfigCaps` |
| 抓帧 | `ISampleGrabber`、`ISampleGrabberCB` | `SampleGrabber`、`NullRenderer` | 见示例 [7.8](#78-samplegrabber-抓帧到-wpf) |
| 设备枚举 | `ICreateDevEnum` | `CreateDevEnum` | `DsDevice`、`FilterCategory`、`PinCategory` |
| 采集与录制 | `ICaptureGraphBuilder2`、`IAMStreamConfig`、`IAMVideoProcAmp`、`IAMCameraControl`、`IAMCrossbar`、`IAMBufferNegotiation`、`IAMVideoControl`、`IAMGraphBuilderCallback` | `CaptureGraphBuilder`、`CaptureGraphBuilder2` | `FilterInfo`、`PhysicalConnectorType`、`AllocatorProperties` |
| 渲染器（VMR/EVR） | `IVMRWindowlessControl9`、`IVMRFilterConfig9`、`IVMRMixerControl9`、`IVMRMixerBitmap9`、`IVMRSurfaceAllocator9`、`IVMRWindowlessControl` | `VideoMixingRenderer`、`VideoMixingRenderer9`、`EnhancedVideoRenderer`、`VideoRendererDefault`、`VideoRenderer`、`DSoundRender` | `VMR9Mode`、`VMR9MixerPrefs`、`VMR9AllocationInfo`、`VMR9AlphaBitmap`、`NormalizedRect`、`DsRect` |
| 音频控制 | `IBasicAudio`、`IAMAudioInputMixer`、`IAMAudioRendererStats`、`IAMDirectSound` | `DSoundRender`、`AudioRender`、`AudioRecord` | `AMAudioRendererStatParam` |
| 文件读写/编码 | `IFileSinkFilter`、`IFileSinkFilter2`、`IFileSourceFilter`、`IConfigAviMux`、`IConfigAsfWriter`、`IConfigAsfWriter2` | `AviDest`、`FileWriter`、`WMAsfWriter`、`FileSource`、`AsyncReader` | `MediaSubType.Avi`、`MediaSubType.Asf`、`AMFileSinkFlags`、`ASFWriterConfig` |
| 样本/分配器/时钟 | `IMediaSample`、`IMediaSample2`、`IMemAllocator`、`IReferenceClock`、`IQualityControl`、`IQualProp`、`IAMDroppedFrames` | `SystemClock`、`SeekingPassThru` | `Quality`、`AllocatorProperties` |
| 属性与注册表 | `IKsPropertySet`、`ISpecifyPropertyPages`、`IAMStats`、`IAMOpenProgress` | `PropertyPages`（属性页 CLSID 常量） | `DsCAUUID`、`PropSetID` |
| 工具类 | 静态类 | `DsError`、`DsUtils`、`DsDevice`、`DsFindPin`、`DsROTEntry`、`DsToString`、`DsResults`、`DsGuid`、`DsRect`、`DsLong`/`DsInt`/`DsShort` | — |

> 扩展命名空间：`DirectShowLib.Dvd`（DVD 导航/播放，48 类型）、`DirectShowLib.DES`（DirectShow Editing Services，55 类型）、`DirectShowLib.BDA`（数字电视广播，165 类型）、`DirectShowLib.DMO`（DirectX Media Objects，31 类型）、`DirectShowLib.MultimediaStreaming`（25 类型）、`DirectShowLib.SBE`（Stream Buffer Engine，33 类型）。日常播放/采集基本只用到根命名空间。

---

## 4. 核心接口参考

> 以下签名均按反射结果整理为「调用形态」（`out` 已标明）。所有方法返回 `int` HRESULT，除特别说明。

### 4.1 IGraphBuilder / IFilterGraph / IFilterGraph2 / IFilterGraph3

接口继承链：`IGraphBuilder : IFilterGraph`，`IFilterGraph2 : IGraphBuilder`，`IFilterGraph3 : IFilterGraph2`。

| 方法 | 说明 |
|---|---|
| `RenderFile(string file, string playlist)` | 全自动构建并渲染文件/流；`playlist` 传 `null`。最常用 |
| `AddSourceFilter(string fileName, string filterName, out IBaseFilter ppFilter)` | 为文件/URL 添加源滤镜；`out` 的过滤器具独立引用需释放 |
| `AddFilter(IBaseFilter pFilter, string pName)` | 把自定义滤镜（SampleGrabber、转码器等）加入图 |
| `RemoveFilter(IBaseFilter pFilter)` | 移除滤镜（图须处于停止状态） |
| `EnumFilters(out IEnumFilters ppEnum)` | 枚举图中所有滤镜 |
| `FindFilterByName(string pName, out IBaseFilter ppFilter)` | 按名称查找滤镜 |
| `Connect(IPin outPin, IPin inPin)` | 智能连接两个 Pin（自动协商媒体类型并插入必要滤镜） |
| `ConnectDirect(IPin outPin, IPin inPin, AMMediaType pmt)` | 直接连接，不插滤镜；`pmt` 为 `null` 表示用默认协商 |
| `Render(IPin outPin)` | 从 Pin 出发智能连接到默认渲染器（自动插入解码器） |
| `Disconnect(IPin pin)` | 断开 Pin |
| `Reconnect(IPin pin)` / `ReconnectEx(IPin pin, AMMediaType pmt)` | 重新连接 `pin`（`IFilterGraph2` 有 `ReconnectEx`） |
| `SetLogFile(IntPtr hFile)` / `Abort()` / `ShouldOperationContinue()` | 调试日志/中止构图 |
| `IFilterGraph2.AddSourceFilterForMoniker(IMoniker mon, IBindCtx ctx, string name, out IBaseFilter filter)` | 从设备 Moniker 添加源滤镜（采集设备常用），`ctx` 传 `null` |
| `IFilterGraph2.RenderEx(IPin outPin, AMRenderExFlags flags, IntPtr context)` | 扩展渲染（`RenderToExistingRenderers`） |

> `IMoniker` / `IBindCtx` 类型来自 `System.Runtime.InteropServices.ComTypes`，`using System.Runtime.InteropServices.ComTypes;` 后直接配合 `DsDevice.Mon` 使用。

### 4.2 IMediaControl（播放控制）

| 方法 | 说明 |
|---|---|
| `Run()` | 启动播放（异步，立即返回） |
| `Pause()` | 暂停：第一帧就绪后完成，适合 `Start` 前预处理 |
| `Stop()` | 停止（异步），重新 `Run()` 从头开始 |
| `StopWhenReady()` | 等待当前操作完成后停止（避免直接 `Stop` 的状态切换问题） |
| `GetState(int msTimeout, out FilterState pfs)` | 获取当前状态；`msTimeout=0` 时立刻返回，未到位返回 `S_FALSE` 相关状态码 |
| `RenderFile(string file)` | 同 `IGraphBuilder.RenderFile` |
| `AddSourceFilter(string file, out object ppUnk)` | 同 `IGraphBuilder.AddSourceFilter`（返回 `object`） |
| `get_FilterCollection(out object)` / `get_RegFilterCollection(out object)` | 滤镜集合（供属性页等使用） |

### 4.3 IMediaEvent / IMediaEventEx（事件）

接口继承：`IMediaEventEx : IMediaEvent`。

| 方法 | 说明 |
|---|---|
| `GetEvent(out EventCode evCode, out IntPtr param1, out IntPtr param2, int msTimeout)` | 取一个事件；返回 `0` 表示取到，无事件返回 `E_ABORT(0x80004004)`。**每次取出后必须 `FreeEventParams`** |
| `WaitForCompletion(int msTimeout, out EventCode evCode)` | 阻塞等待完成事件（同步方法，勿在 UI 线程调用）；超时返回 `E_ABORT` |
| `FreeEventParams(EventCode evCode, IntPtr param1, IntPtr param2)` | 释放事件参数（可能含 COM 对象/字符串） |
| `GetEventHandle(out IntPtr hEvent)` | 取得 Win32 事件句柄，可配合 `WaitForSingleObject` |
| `CancelDefaultHandling(EventCode)` / `RestoreDefaultHandling(EventCode)` | 取消/恢复图对某事件的默认处理 |
| `SetNotifyWindow(IntPtr hwnd, int msg, IntPtr lInstanceData)` | 窗口消息通知：事件到达时向 `hwnd` 发送 `msg`（常用 `WM_APP+1`） |
| `SetNotifyFlags(NotifyFlags)` | `NotifyFlags.None (0)` 允许通知；`NotifyFlags.NoNotify (1)` 禁止 |
| `GetNotifyFlags(out NotifyFlags)` | 查询当前通知标志 |

常用事件码（`EventCode`）：`Complete`（自然播完）、`UserAbort`（`Stop()` 等中止）、`ErrorAbort`、`Paused`、`StateChange`、`StepComplete`（逐帧）、`WindowDestroyed`、`DeviceLost`、`DisplayChanged`、`Repaint`。

### 4.4 IMediaSeeking / IMediaPosition（定位与倍速）

**IMediaSeeking**（默认时间格式 `TimeFormat.MediaTime`，单位 100ns，1 秒 = 10,000,000）：

| 方法 | 说明 |
|---|---|
| `SetTimeFormat(Guid format)` | 设置时间格式（`TimeFormat.MediaTime` 等） |
| `GetTimeFormat(out Guid)` / `QueryPreferredFormat(out Guid)` / `IsFormatSupported(Guid)` / `IsUsingTimeFormat(Guid)` | 时间格式查询 |
| `GetDuration(out long duration)` | 总时长（100ns） |
| `GetCurrentPosition(out long pos)` / `GetStopPosition(out long stop)` / `GetPositions(out long cur, out long stop)` | 当前/停止位置 |
| `GetAvailable(out long earliest, out long latest)` | 可定位范围 |
| `SetPositions(DsLong current, AMSeekingSeekingFlags currentFlags, DsLong stop, AMSeekingSeekingFlags stopFlags)` | 定位；`stop` 无意义时可传 `null` + `NoPositioning` |
| `GetCapabilities(out AMSeekingSeekingCapabilities)` / `CheckCapabilities(ref AMSeekingSeekingCapabilities)` | 是否支持定位/回退/取时长 |
| `SetRate(double rate)` / `GetRate(out double rate)` | 倍速（负数倒放，取决于滤镜支持） |
| `ConvertTimeFormat(out long target, DsGuid targetFmt, long source, DsGuid sourceFmt)` | 格式换算 |
| `GetPreroll(out long)` | 预滚时长 |

`AMSeekingSeekingFlags`：`NoPositioning`、`AbsolutePositioning`、`RelativePositioning`、`IncrementalPositioning`、`SeekToKeyFrame`、`ReturnTime`、`Segment`、`NoFlush`。
`AMSeekingSeekingCapabilities`：`None`、`CanSeekAbsolute`、`CanSeekForwards`、`CanSeekBackwards`、`CanGetCurrentPos`、`CanGetStopPos`、`CanGetDuration`、`CanPlayBackwards`、`CanDoSegments`、`Source`。

**IMediaPosition**（兼容旧接口，单位**秒**）：

| 方法 | 说明 |
|---|---|
| `get_Duration(out double)` | 总时长（秒） |
| `put_CurrentPosition(double)` / `get_CurrentPosition(out double)` | 当前播放位置（秒） |
| `put_StopTime(double)` / `get_StopTime(out double)` | 停止时间（秒） |
| `put_PrerollTime(double)` / `get_PrerollTime(out double)` | 预滚（秒） |
| `put_Rate(double)` / `get_Rate(out double)` | 播放速率 |
| `CanSeekForward(out OABool)` / `CanSeekBackward(out OABool)` | 可否向前/向后定位 |

### 4.5 IVideoWindow / IBasicVideo / IBasicAudio

**IVideoWindow**（把视频渲染到指定 HWND）：

| 方法 | 说明 |
|---|---|
| `put_Owner(IntPtr hwnd)` / `get_Owner(out IntPtr)` | 设置/取得宿主窗口句柄（子窗口父 HWND） |
| `put_WindowStyle(WindowStyle)` / `put_WindowStyleEx(WindowStyleEx)` | 窗口样式（常用 `WindowStyle.Child \| WindowStyle.ClipChildren`） |
| `put_Visible(OABool)` / `put_AutoShow(OABool)` | 可见性；建议先 `put_AutoShow(OABool.False)` 防止位置未设置时闪现 |
| `put_FullScreenMode(OABool)` | 全屏模式（会创建独立全屏窗口） |
| `SetWindowPosition(int left, int top, int width, int height)` / `GetWindowPosition(out ...)` | 在宿主窗口内的位置（客户区坐标） |
| `put_MessageDrain(IntPtr hwnd)` | 把视频窗口的鼠标/键盘消息转发给指定窗口 |
| `NotifyOwnerMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)` | 向视频窗口转发消息 |
| `put_Caption(string)` / `put_BorderColor(int)` / `HideCursor(OABool)` | 标题、边框色、隐藏光标 |
| `GetMinIdealImageSize(out int, out int)` / `GetMaxIdealImageSize(out int, out int)` / `GetRestorePosition(out int, out int, out int, out int)` | 尺寸约束/还原位置 |

**IBasicVideo**（视频尺寸、源/目标矩形、截图）：

| 方法 | 说明 |
|---|---|
| `get_VideoWidth(out int)` / `get_VideoHeight(out int)` / `GetVideoSize(out int, out int)` | 原始视频宽高 |
| `get_AvgTimePerFrame(out double)` / `get_BitRate(out int)` / `get_BitErrorRate(out int)` | 帧间隔/码率 |
| `put_SourceLeft/Top/Width/Height` 等 / `SetSourcePosition(l, t, w, h)` / `SetDefaultSourcePosition()` | 源裁剪矩形 |
| `put_DestinationLeft/Top/Width/Height` 等 / `SetDestinationPosition(l, t, w, h)` / `SetDefaultDestinationPosition()` | 目标绘制矩形 |
| `GetCurrentImage(ref int pBufferSize, IntPtr pDIBImage)` | 抓当前帧 DIB；`pDIBImage = IntPtr.Zero` 时返回所需字节数 |
| `GetVideoPaletteEntries(int, int, out int, IntPtr)` | 调色板（8 位格式） |
| `IsUsingDefaultSource()` / `IsUsingDefaultDestination()` | 是否使用默认矩形 |

**IBasicAudio**（音量、声道平衡）：

| 方法 | 说明 |
|---|---|
| `put_Volume(int)` / `get_Volume(out int)` | 音量：`-10000`（静音）~ `0`（最大），单位 0.01 dB（线性音量换算需 `10^(dB/2000)`） |
| `put_Balance(int)` / `get_Balance(out int)` | 声道平衡：`-10000`（全左）~ `10000`（全右），`0` 居中 |

### 4.6 IBaseFilter / IPin / 枚举接口

**IBaseFilter**（继承 `IMediaFilter`、`IPersist`）：

| 方法 | 说明 |
|---|---|
| `EnumPins(out IEnumPins ppEnum)` | 枚举所有 Pin（枚举器需释放） |
| `FindPin(string id, out IPin ppPin)` | 按 Pin 的 Id 查找（如 `"Output"`、`"Capture"`） |
| `QueryFilterInfo(out FilterInfo pInfo)` | 取滤镜名/所属图；返回后必须 `DsUtils.FreeFilterInfo(pInfo)` |
| `GetClassID(out Guid)` | 滤镜 CLSID |
| `Stop()` / `Pause()` / `Run(long tStart)` / `GetState(int ms, out FilterState)` | 单滤镜状态 |
| `SetSyncSource(IReferenceClock)` / `GetSyncSource(out IReferenceClock)` | 同步时钟 |
| `JoinFilterGraph(IFilterGraph, string)` / `QueryVendorInfo(out string)` | 图管理/厂商信息 |

**IPin**：

| 方法 | 说明 |
|---|---|
| `Connect(IPin receivePin, AMMediaType mt)` | 直接连接并协商（本 Pin → 对端） |
| `Disconnect()` / `ConnectedTo(out IPin ppPin)` | 断开 / 取得对端 Pin |
| `ConnectionMediaType(out AMMediaType pmt)` | 取当前已连接的媒体类型（需 `FreeAMMediaType`） |
| `QueryPinInfo(out PinInfo pInfo)` | Pin 名/方向/所属滤镜；返回后必须 `DsUtils.FreePinInfo(pInfo)` |
| `QueryDirection(out PinDirection pDir)` | 方向（`Input`/`Output`） |
| `QueryId(out string id)` | Pin 标识符 |
| `QueryAccept(AMMediaType pmt)` | 该媒体类型是否可接受（不实际连接） |
| `EnumMediaTypes(out IEnumMediaTypes ppEnum)` | 枚举支持的媒体类型（每个 `AMMediaType` 需 `FreeAMMediaType`） |
| `ReceiveConnection(IPin, AMMediaType)` | 接受上游连接请求 |
| `EndOfStream()` / `BeginFlush()` / `EndFlush()` / `NewSegment(long, long, double)` | 流控制（渲染器/解码器侧常用） |

**枚举接口**（`IEnumPins` / `IEnumMediaTypes` / `IEnumFilters`）：
`Next(int count, T[] items, IntPtr pcFetched)` 返回 `0` 表示取满（继续循环），`1`（`S_FALSE`）表示已到末尾；循环写法固定为 `while (enum.Next(1, buf, IntPtr.Zero) == 0)`。数组元素类型分别为 `IPin[]`、`AMMediaType[]`、`IBaseFilter[]`。另有 `Reset()`、`Skip(int)`、`Clone(out ...)`。

### 4.7 SampleGrabber（抓帧）

实现类：`SampleGrabber`（CLSID `C1F400A0-3F08-11D3-9F0B-006008039E37`），同时可强转为 `IBaseFilter` 与 `ISampleGrabber`。

**ISampleGrabber**：

| 方法 | 说明 |
|---|---|
| `SetMediaType(AMMediaType pmt)` | **连接前**指定协商格式；通常 `majorType=Video`、`subType=RGB24/RGB32/ARGB32`、`formatType=VideoInfo`，图会自动插入色彩转换器/解码器 |
| `GetConnectedMediaType(AMMediaType pmt)` | 连接完成后取**实际**格式（宽高、位深等）；先 `new AMMediaType()` 传入，方法会填充其字段与 `formatPtr`，用毕 `FreeAMMediaType` |
| `SetCallback(ISampleGrabberCB cb, int whichMethod)` | `0` → 调 `SampleCB`（`IMediaSample`）；`1` → 调 `BufferCB`（`IntPtr`+长度，最常用） |
| `SetOneShot(bool)` | 只抓一帧后停止接收 |
| `SetBufferSamples(bool)` | `true` 时过滤内部缓存样本（供 `GetCurrentSample`/`GetCurrentBuffer` 用）；`false` 时回调直接拿指针 |
| `GetCurrentBuffer(ref int pBufferSize, IntPtr pBuffer)` | 主线程轮询最新一帧（无需回调）；先传 `pBufferSize` + `IntPtr.Zero` 取大小 |
| `GetCurrentSample(out IMediaSample ppSample)` | 取当前 `IMediaSample` |

**ISampleGrabberCB**（由调用方实现，建议标注 `[ComVisible(true)]`）：

| 方法 | 说明 |
|---|---|
| `SampleCB(double sampleTime, IMediaSample pSample)` | 返回 `0`；用 `IMediaSample` 可访问时间戳/同步点等 |
| `BufferCB(double sampleTime, IntPtr pBuffer, int bufferLen)` | 返回 `0`；**pBuffer 仅在回调期间有效**，必须当场 `Marshal.Copy`；`sampleTime` 单位为秒 |

> 使用约束：SampleGrabber 后必须再接一个渲染器（常用 `NullRenderer`，只驱动数据流不显示，或直接接默认视频渲染器）；回调运行在工作线程，**只拷贝/入队、不抛异常、不碰 WPF 对象**；`BufferCB` 返回非 0 会中止数据流。

### 4.8 采集与设备

**ICaptureGraphBuilder2**（实现类 `CaptureGraphBuilder2`）：

| 方法 | 说明 |
|---|---|
| `SetFiltergraph(IGraphBuilder pfg)` / `GetFiltergraph(out IGraphBuilder)` | 绑定/获取目标图 |
| `RenderStream(DsGuid pinCategory, DsGuid mediaType, object pSource, IBaseFilter compressor, IBaseFilter renderer)` | 按 Pin 类别+媒体类型自动连接（自动插解码器/解析器）；`compressor`/`renderer` 传 `null` 表示自动；录制时传 `muxFilter` |
| `FindInterface(DsGuid pinCategory, DsGuid mediaType, IBaseFilter filter, Guid riid, out object ppint)` | 取滤镜上的接口（如 `IAMStreamConfig`）；`pinCategory`/`mediaType` 传 `null` 表示任意 |
| `FindPin(object pSource, PinDirection dir, DsGuid pinCategory, DsGuid mediaType, bool unconnectedOnly, int index, out IPin ppPin)` | 按条件找 Pin |
| `SetOutputFileName(Guid type, string file, out IBaseFilter mux, out IFileSinkFilter sink)` | 创建录制输出（`MediaSubType.Avi`、`MediaSubType.Asf` 等）并加入图 |
| `ControlStream(...)` / `AllocCapFile(...)` / `CopyCaptureFile(...)` | 流控制、预留采集文件大小、拷贝采集文件 |

**IAMStreamConfig**（摄像头/编码器输出格式）：

| 方法 | 说明 |
|---|---|
| `GetNumberOfCapabilities(out int count, out int size)` | 能力项数量与每项 SCC 结构体大小 |
| `GetStreamCaps(int index, out AMMediaType pmt, IntPtr pSCC)` | 取第 index 项能力；`pSCC` 需分配 `size` 字节；返回的 `pmt` 需 `FreeAMMediaType` |
| `GetFormat(out AMMediaType pmt)` / `SetFormat(AMMediaType pmt)` | 读取/设置当前输出格式（设置需在图 `Run()` 之前） |

**IAMVideoProcAmp**（图像属性）：
`GetRange(VideoProcAmpProperty, out int min, out int max, out int step, out int def, out VideoProcAmpFlags)`、`Get(prop, out int value, out VideoProcAmpFlags)`、`Set(prop, int value, VideoProcAmpFlags)`。
属性：`Brightness`、`Contrast`、`Hue`、`Saturation`、`Sharpness`、`Gamma`、`ColorEnable`、`WhiteBalance`、`BacklightCompensation`、`Gain`。标志：`Manual`、`Auto`。

**IAMCameraControl**（相机机械/曝光控制）：
`GetRange(CameraControlProperty, out min, out max, out step, out def, out CameraControlFlags)`、`Get(...)`、`Set(...)`。
属性：`Pan`、`Tilt`、`Roll`、`Zoom`、`Exposure`、`Iris`、`Focus`。

**IAMCrossbar**（多路输入切换）：
`get_PinCounts(out int outCount, out int inCount)`、`CanRoute(outIndex, inIndex)`、`Route(outIndex, inIndex)`、`get_IsRoutedTo(outIndex, out inIndex)`、`get_CrossbarPinInfo(bool isInput, int pinIndex, out int related, out PhysicalConnectorType type)`。

**IAMBufferNegotiation**（缓冲区协商，降采集丢帧）：
`SuggestAllocatorProperties(AllocatorProperties)`、`GetAllocatorProperties(AllocatorProperties)`；在 `RenderStream`/连接前调用。

**IAMVideoControl**（采集帧率/翻转/模式）：
`GetCaps(IPin, out VideoControlFlags)`、`SetMode(IPin, VideoControlFlags)`、`GetMode(IPin, out VideoControlFlags)`、`GetCurrentActualFrameRate(IPin, out long)`、`GetMaxAvailableFrameRate(...)`、`GetFrameRateList(...)`。
`VideoControlFlags` 常用：`FlipHorizontal`、`FlipVertical`、`ExternalTrigger`、`TriggerEnable`、`TriggerDelay`（视设备支持）。

**IAMGraphBuilderCallback**（构图钩子，高级）：
`SelectedFilter(IMoniker)`、`CreatedFilter(IBaseFilter)` — 在 Filter Graph Manager 自动构图的"选择滤镜/创建滤镜"阶段回调，可用于拒绝某些编解码器。

**DsDevice 与设备枚举**：

| 成员 | 说明 |
|---|---|
| `static DsDevice[] GetDevicesOfCat(Guid FilterCategory)` | 枚举某类设备（返回数组，元素需 `Dispose()`） |
| `string Name` | 设备友好名（如 `"Integrated Camera"`） |
| `IMoniker Mon` | 设备 Moniker，用于 `BindToObject` / `AddSourceFilterForMoniker` |
| `string DevicePath` | 设备路径（USB 摄像头的 `\\?\usb#...` / 采集卡的 `@device:...`） |
| `Guid ClassID` | 设备滤镜 CLSID |
| `string GetPropBagValue(string name)` | 读取设备属性（如 `"FriendlyName"`、`"DevicePath"`） |
| `Dispose()` | 释放内部 COM 引用（`IDisposable`） |

常用 `FilterCategory`：`VideoInputDevice`、`AudioInputDevice`、`AudioRendererCategory`、`VideoCompressorCategory`、`AudioCompressorCategory`、`LegacyAmFilterCategory`（通用 directshow 滤镜）。

### 4.9 渲染器：VMR9 / EVR / 传统渲染器

| 类 / 接口 | 说明 |
|---|---|
| `VideoRendererDefault`、`VideoRenderer` | 系统默认/传统视频渲染器，支持 `IVideoWindow`、`IBasicVideo` |
| `VideoMixingRenderer9`（VMR9） | 支持无窗口混合、多流合成、Alpha 混合、截图 |
| `EnhancedVideoRenderer`（EVR） | 现代渲染器，需通过 `IMFGetService` 等 Media Foundation 相关接口访问；DirectShowLib 中主要表现为 CoClass |
| `NullRenderer` | 空渲染器，接受任意媒体类型，只消费数据流（SampleGrabber 链路标配） |
| `DSoundRender` | DirectSound 音频渲染器（默认音频设备） |
| `AviDest`、`WMAsfWriter` | AVI Mux、ASF/WMV Writer（录制用） |

VMR9 接口：

| 接口 | 关键成员 |
|---|---|
| `IVMRFilterConfig9` | `SetRenderingMode(VMR9Mode 枚举)`（`Windowless` 无窗口/`Renderless` 自绘）、`SetNumberOfStreams(int)`、`SetRenderingPrefs(VMR9RenderPrefs)`、`GetRenderingMode(out VMR9Mode)` |
| `IVMRWindowlessControl9` | `SetVideoClippingWindow(IntPtr hwnd)`、`SetVideoPosition(DsRect src, DsRect dst)`、`GetVideoPosition(DsRect src, DsRect dst)`、`GetNativeVideoSize(out w, out h, out arWidth, out arHeight)`、`SetAspectRatioMode(VMR9AspectRatioMode)`、`RepaintVideo(IntPtr hwnd, IntPtr hdc)`、`DisplayModeChanged()`、`GetCurrentImage(out IntPtr dib)`、`SetBorderColor(int)` |
| `IVMRMixerControl9` | `SetAlpha(int streamId, float alpha)`、`SetZOrder(int streamId, int z)`、`SetOutputRect(int streamId, NormalizedRect rect)`、`SetBackgroundClr(int)`、`SetMixingPrefs(VMR9MixerPrefs)`、`SetProcAmpControl(...)` |
| `IVMRMixerBitmap9` | `SetAlphaBitmap(VMR9AlphaBitmap)`、`UpdateAlphaBitmapParameters(...)` — 叠加水印/Logo |

`VMR9Mode`：`None`、`Windowed`、`Windowless`、`Renderless`、`Mask`。
`VMR9AspectRatioMode`：`None`、`LetterBox`。

> WPF 集成提示：`IVideoWindow` / VMR9 有窗口模式都会创建原生 Win32 子窗口，在 WPF 中受 **airspace** 限制（永远压在 WPF 元素之上）。常见做法是 `WindowsFormsHost` / `HwndHost` 托管，或改用 SampleGrabber 抓帧绘制到 `Image`（见 [7.8](#78-samplegrabber-抓帧到-wpf)）。

### 4.10 其它常用接口

| 接口 | 关键成员 | 用途 |
|---|---|---|
| `IVideoFrameStep` | `Step(int frames, object stepObject)`、`CanStep(int, object)`、`CancelStep()` | 逐帧步进（须 `Paused`；完成后触发 `EventCode.StepComplete`） |
| `IFileSinkFilter` | `SetFileName(string, AMMediaType)`、`GetCurFile(out string, AMMediaType)` | 文件输出（录制） |
| `IFileSourceFilter` | `Load(string file, AMMediaType mt)`、`GetCurFile(out string, AMMediaType)` | 文件源（切换文件） |
| `IAMAudioInputMixer` | `put_Enable(bool)`、`put_Mute`、`put_MixLevel(double 0~1)`、`put_Pan(double -1~1)`、`put_Mono(bool)`、`put_Bass`/`put_Treble`/`put_Loudness` + `get_*` | 音频采集输入混音控制 |
| `IQualProp` | `get_AvgFrameRate(out int)`、`get_FramesDroppedInRenderer(out int)`、`get_FramesDrawn(out int)`、`get_Jitter(out int)`、`get_AvgSyncOffset(out int)`、`get_DevSyncOffset(out int)` | 渲染性能统计（从渲染器滤镜 QI） |
| `IAMDroppedFrames` | `GetNumDropped(out int)`、`GetNumNotDropped(out int)`、`GetAverageFrameSize(out int)` | 采集丢帧统计 |
| `IAMAudioRendererStats` | `GetStatParam(AMAudioRendererStatParam, out int, out int)` | 音频渲染统计 |
| `IKsPropertySet` | `Set/Get/QuerySupported(...)` | KS 属性（码率、编码器参数等） |
| `ISpecifyPropertyPages` | `GetPages(out DsCAUUID pages)` | 滤镜属性页 GUID 列表（配合 `PropertyPages.*PropertyPage` 常量） |
| `IMediaSample` | `GetPointer(out IntPtr)`、`GetSize()`、`GetTime(out long start, out long end)`、`GetActualDataLength()`、`IsSyncPoint()`、`GetMediaType(out AMMediaType)` | SampleGrabber `SampleCB` 中操作样本 |
| `IMemAllocator` | `SetProperties(AllocatorProperties, out ...)`、`GetProperties(out ...)`、`Commit()`、`GetBuffer(out IMediaSample, ...)` | 自定义样本分配 |
| `IReferenceClock` | `GetTime(out long)`、`AdviseTime(...)`、`AdvisePeriodic(...)`、`Unadvise(int)` | 参考时钟（100ns） |

---

## 5. 工具类与数据结构

### 5.1 DsError（错误处理）

| 成员 | 说明 |
|---|---|
| `static void ThrowExceptionForHR(int hr)` | `hr < 0` 时抛出 `COMException`，消息取自 DirectShow 错误文本资源（quartz.dll），否则回退通用 COM 错误文本 |
| `static string GetErrorText(int hr)` | 返回错误文本（不抛异常） |
| `static int AMGetErrorText(int hr, StringBuilder buf, int max)` | 写入错误文本到 `StringBuilder`（底层封装） |

```csharp
int hr = graphBuilder.RenderFile(filePath, null);
if (hr < 0)
{
    Trace.WriteLine("RenderFile 失败：" + DsError.GetErrorText(hr) + " hr=0x" + hr.ToString("X8"));
    DsError.ThrowExceptionForHR(hr);
}
```

### 5.2 DsUtils（资源释放/工具）

| 成员 | 说明 |
|---|---|
| `static void FreeAMMediaType(AMMediaType mediaType)` | 释放 `AMMediaType` 的 `formatPtr`（CoTaskMem）与 `unkPtr`（COM 引用），并清零（`formatSize` 判 0 时才释放，局部 `new AMMediaType()` 亦可安全调用） |
| `static void FreePinInfo(PinInfo pinInfo)` | 释放 `QueryPinInfo` 返回的 `filter` 引用 |
| `static void FreeFilterInfo(FilterInfo filterInfo)` | 释放 `QueryFilterInfo` 返回的 `pGraph` 引用 |
| `static void ReleaseComObject(object obj)` | `obj != null` 时 `Marshal.ReleaseComObject(obj)` |
| `static Guid GetPinCategory(IPin pin)` | 读取 Pin 的 `PIN_CATEGORY`（如 Capture/Preview） |

### 5.3 DsFindPin（按条件找 Pin，返回值归调用方）

| 成员 | 说明 |
|---|---|
| `static IPin ByDirection(IBaseFilter filter, PinDirection dir, int index)` | 第 index 个指定方向的 Pin |
| `static IPin ByName(IBaseFilter filter, string name)` | 按 Pin 名（Id）查找 |
| `static IPin ByCategory(IBaseFilter filter, Guid pinCategory, int index)` | 按 `PinCategory`（`Guid`）查找 |
| `static IPin ByConnectionStatus(IBaseFilter filter, PinConnectedStatus status, int index)` | 按已连接/未连接查找 |

### 5.4 DsROTEntry（调试）

`new DsROTEntry(IFilterGraph graph)` 把图注册到 Running Object Table，GraphEdit / GraphStudioNext 的 "Connect to remote graph" 可查看实时图；`Dispose()` 注销。需要 `using (var rot = new DsROTEntry(graphBuilder)) { ... }`。

### 5.5 DsToString（调试打印）

| 成员 | 说明 |
|---|---|
| `static string MediaTypeToString(Guid)` | majorType → 名称 |
| `static string MediaSubTypeToString(Guid)` | subType → 名称 |
| `static string MediaFormatTypeToString(Guid)` | formatType → 名称 |
| `static string AMMediaTypeToString(AMMediaType)` | 组合信息字符串 |

### 5.6 封装类型

| 类型 | 性质 | 说明 |
|---|---|---|
| `DsGuid` | class | `GUID` 包装；`new DsGuid(string)` / `new DsGuid(Guid)`；与 `Guid` 隐式互转；`ToGuid()` / `FromGuid(Guid)`；静态字段 `Empty`；`null` 可表示「无约束」 |
| `DsRect` | class | `RECT` 包装（字段 `left/top/right/bottom`）；与 `System.Drawing.Rectangle` 隐式互转；`ToRectangle()` / `FromRectangle()` |
| `DsLong` | class | `LONGLONG*` 包装；`DsLong.FromInt64(long)`、`ToInt64()`；与 `long` 隐式互转；**引用类型，可传 `null`** |
| `DsInt` / `DsShort` | class | `int*` / `short*` 包装；同上 |
| `DsCAUUID` | struct | `{ int cElems; IntPtr pElems; }`；`ToGuidArray()` 转为 `Guid[]`；`pElems` 用后 `Marshal.FreeCoTaskMem` |
| `DsResults` | 静态类 | 常见错误码常量（`E_*`、`S_*`），见 [第 8 节](#8-常见-hresult-与排查) |

### 5.7 媒体类型与格式结构

**AMMediaType**（class，映射 `AM_MEDIA_TYPE`）：

| 字段 | 说明 |
|---|---|
| `Guid majorType` | 主类型：`MediaType.Video` / `Audio` 等 |
| `Guid subType` | 子类型：`MediaSubType.RGB24` / `RGB32` / `ARGB32` / `YUY2` / `NV12` / `MediaSubType.Video.H264` / `MediaSubType.Audio.Aac` … |
| `bool fixedSizeSamples` / `bool temporalCompression` / `int sampleSize` | 样本属性 |
| `Guid formatType` | 格式块类型：`FormatType.VideoInfo` / `VideoInfo2` / `WaveEx` / `MpegVideo` / `Mpeg2Video` … |
| `int formatSize` / `IntPtr formatPtr` | 格式块大小与指针（CoTaskMem，需 `DsUtils.FreeAMMediaType`） |
| `IntPtr unkPtr` | 私有数据 COM 接口指针 |

**VideoInfoHeader**（struct，`FormatType.VideoInfo` 的格式块）：

| 字段 | 说明 |
|---|---|
| `DsRect SrcRect` / `DsRect TargetRect` | 源/目标矩形（`DsRect` 是 class；结构体字段内嵌为引用，反序列化时 marshaler 自动处理） |
| `int BitRate` / `int BitErrorRate` | 码率（可能为 0） |
| `long AvgTimePerFrame` | 平均帧间隔（100ns）；`fps = 10000000.0 / AvgTimePerFrame` |
| `BitmapInfoHeader BmiHeader` | 位图头（宽、高、位深、压缩、图像大小、stride 信息） |

**VideoInfoHeader2**（struct，`FormatType.VideoInfo2` / `FormatType.Mpeg2Video` 及部分编码器输出）：字段在 `VideoInfoHeader` 基础上增加 `AMInterlace InterlaceFlags`、`AMCopyProtect CopyProtectFlags`、`int PictAspectRatioX/Y`、`AMControl ControlFlags`、`int Reserved2`；仍含 `BmiHeader`、`AvgTimePerFrame`。

**BitmapInfoHeader**（struct）：`Size`、`Width`、`Height`（正数表示 bottom-up DIB，负数表示 top-down）、`Planes`、`BitCount`、`Compression`、`ImageSize`、`XPelsPerMeter`、`YPelsPerMeter`、`ClrUsed`、`ClrImportant`。

**WaveFormatEx**（struct，`FormatType.WaveEx` 的格式块）：

| 字段 | 说明 |
|---|---|
| `short wFormatTag` | 1 = PCM；`0xFFFE` = WAVE_FORMAT_EXTENSIBLE（实际位深取扩展块） |
| `short nChannels` | 声道数 |
| `int nSamplesPerSec` | 采样率 |
| `int nAvgBytesPerSec` | 平均字节率 |
| `short nBlockAlign` | 块对齐（单帧字节数） |
| `short wBitsPerSample` | 位深 |
| `short cbSize` | 扩展块大小 |

**其它结构**：
- `PinInfo`：`field IBaseFilter filter; PinDirection dir; string name;`
- `FilterInfo`：`string achName; IFilterGraph pGraph;`
- `AllocatorProperties`（class）：`cBuffers`、`cbBuffer`、`cbAlign`、`cbPrefix`
- `VideoStreamConfigCaps`（struct）：采集能力（`MinOutputSize`/`MaxOutputSize`/`MinFrameInterval`/`MaxFrameInterval` 等）
- `AudioStreamConfigCaps`（struct）：`MinimumChannels`/`MaximumChannels`/采样率范围等
- `NormalizedRect`（struct）：`left/top/right/bottom`（0~1 归一化）；`ColorKey`、`Quality`、`AMStreamInfo`、`VMR9AllocationInfo`、`VMR9AlphaBitmap` 等渲染器扩展结构。

---

## 6. 枚举与常量速查

### 6.1 常用枚举值

| 枚举 | 值 |
|---|---|
| `FilterState` | `Stopped=0`、`Paused=1`、`Running=2` |
| `PinDirection` | `Input=0`、`Output=1` |
| `PinConnectedStatus` | `Unconnected`、`Connected` |
| `NotifyFlags` | `None=0`（允许通知）、`NoNotify=1`（禁止通知） |
| `OABool` | `False=0`、`True=-1` |
| `AMFilterMiscFlags` | `None`、`IsRenderer`、`IsSource` |
| `WindowStyle` | `Overlapped`、`Popup`、`Child=0x40000000`、`ClipChildren=0x02000000`、`Caption`、`Border`、`ThickFrame`、`SysMenu`、`Visible`… |
| `VMR9Mode` | `None`、`Windowed`、`Windowless`、`Renderless`、`Mask` |
| `VMR9AspectRatioMode` | `None`、`LetterBox` |
| `VideoProcAmpFlags` / `CameraControlFlags` | `None`、`Auto`、`Manual` |
| `AMSeekingSeekingFlags` | `NoPositioning`、`AbsolutePositioning`、`RelativePositioning`、`IncrementalPositioning`、`SeekToKeyFrame`、`ReturnTime`、`Segment`、`NoFlush` |
| `AMSeekingSeekingCapabilities` | `None`、`CanSeekAbsolute`、`CanSeekForwards`、`CanSeekBackwards`、`CanGetCurrentPos`、`CanGetStopPos`、`CanGetDuration`、`CanPlayBackwards`、`CanDoSegments`、`Source` |
| `EventCode`（常用） | `Complete`、`UserAbort`、`ErrorAbort`、`Paused`、`StateChange`、`StepComplete`、`Repaint`、`WindowDestroyed`、`DeviceLost`、`DisplayChanged`、`ErrorAbortEx` |

### 6.2 媒体类型常量类

| 静态类 | 常见字段 |
|---|---|
| `MediaType` | `Video`、`Audio`、`Interleaved`、`Stream`、`Texts`、`Subtitle`、`File`、`Midi`、`VBI`、`ScriptCommand`、`AuxLine21Data`、`AnalogVideo`、`AnalogAudio`、`Mpeg2Sections`、`DTVCCData`… |
| `FormatType` | `VideoInfo`、`VideoInfo2`、`WaveEx`、`MpegVideo`、`MpegStreams`、`Mpeg2Video`、`Mpeg2Audio`、`DvInfo`、`DolbyAC3`、`AnalogVideo`、`CPFilters_Processed`… |
| `MediaSubType` | `RGB1/4/8`、`RGB565/555`、`RGB24`、`RGB32`、`ARGB32`、`ARGB1555`、`ARGB4444`、`YUY2`、`MJPG`、`NV12`、`NV24`、`Avi`、`Asf`、`Mpeg2Video`、`Mpeg2Audio`、`MPEG1Video`、`DVSD`、`DVCS`、`MPEG1SystemStream`、`FileSourceAsync`…；嵌套类 `MediaSubType.Video`（`H264`、`h264`、`Hevc`、`Hvc1`、`Divx`、`X264`…）、`MediaSubType.Audio`（`Aac`、`Pcm`、`Mp3`、`DolbyAc3`、`Flac`、`Opus`…）、`MediaSubType.Splitter` |
| `PinCategory` | `Capture`、`Preview`、`AnalogVideoIn`、`VBI`、`VideoPort`、`NABTS`、`EDS`、`TeleText`、`CC`、`Still`、`TimeCode`、`VideoPortVBI` |
| `FilterCategory` | `VideoInputDevice`、`AudioInputDevice`、`AudioRendererCategory`、`VideoCompressorCategory`、`AudioCompressorCategory`、`LegacyAmFilterCategory`、`MediaEncoderCategory`、`MediaMultiplexerCategory`、`VideoEffects1Category`、`VideoEffects2Category`、`AudioEffects1Category`、`AudioEffects2Category`、`MidiRendererCategory`… |
| `TimeFormat` | `None`、`Frame`、`Byte`、`Sample`、`Field`、`MediaTime`（默认，100ns） |
| `PropSetID` | `Pin`、`DroppedFrames`、`ENCAPIPARAM_BitRate`、`ENCAPIPARAM_PeakBitRate`、`CODECAPI_*`… |

> `FilterCategory` / `PinCategory` / `MediaType` / `FormatType` / `TimeFormat` / `MediaSubType` 的字段都是 `Guid`（`public static readonly Guid`），可与 `Guid` 变量直接比较；`DsDevice`、`ICaptureGraphBuilder2.FindInterface` 等处的 `DsGuid` 参数可依靠隐式转换直接传这些常量。

### 6.3 PropertyPages 常量类

`PropertyPages`（静态类）提供标准滤镜属性页 CLSID，如 `VideoProcAmpPropertyPage`、`CameraControlPropertyPage`、`VideoStreamConfigPropertyPage`、`Capture`、`CrossbarFilterPropertyPage`、`AviMux`、`AudioProperties` 等，配合 `ISpecifyPropertyPages` 获取的 GUID 数组使用。

---

## 7. 使用示例

> 示例中的 `_graph` / `_graphBuilder` 等字段通常在构造函数或 `Open` 中按以下方式初始化：
>
> ```csharp
> _graph = new FilterGraph();
> _graphBuilder = (IGraphBuilder)_graph;
> _mediaControl = (IMediaControl)_graph;
> _mediaEvent = (IMediaEventEx)_graph;
> _mediaSeeking = (IMediaSeeking)_graph;
> ```

### 7.1 播放本地文件（最小播放器）

```csharp
using System;
using System.IO;
using System.Runtime.InteropServices;
using DirectShowLib;

/// <summary>基于 FilterGraph 的最小文件播放器；线程不安全，建议在 UI 线程创建/使用。</summary>
public sealed class DsFilePlayer : IDisposable
{
    private FilterGraph _graph;
    private IGraphBuilder _graphBuilder;
    private IMediaControl _mediaControl;
    private IMediaEventEx _mediaEvent;
    private IMediaSeeking _mediaSeeking;
    private bool _disposed;

    public void Open(string filePath)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("找不到媒体文件", filePath);

        _graph = new FilterGraph();
        _graphBuilder = (IGraphBuilder)_graph;
        _mediaControl = (IMediaControl)_graph;
        _mediaEvent = (IMediaEventEx)_graph;
        _mediaSeeking = (IMediaSeeking)_graph; // 可选：定位用

        // 全自动构图：源滤镜 -> 解码器 -> 渲染器
        int hr = _graphBuilder.RenderFile(filePath, null);
        DsError.ThrowExceptionForHR(hr);
    }

    public void Play()
    {
        ThrowIfDisposed();
        DsError.ThrowExceptionForHR(_mediaControl.Run());
    }

    public void Pause()
    {
        ThrowIfDisposed();
        DsError.ThrowExceptionForHR(_mediaControl.Pause());
    }

    public void Stop()
    {
        ThrowIfDisposed();
        DsError.ThrowExceptionForHR(_mediaControl.Stop());
    }

    /// <summary>等待播放自然结束（最多 timeoutMs 毫秒）。会阻塞当前线程，不要在 UI 线程调用。</summary>
    public bool WaitForEnd(int timeoutMs)
    {
        ThrowIfDisposed();
        int hr = _mediaEvent.WaitForCompletion(timeoutMs, out EventCode evCode);
        if (hr < 0) return false;
        return evCode == EventCode.Complete;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DsFilePlayer));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_mediaControl != null)
        {
            try { _mediaControl.Stop(); }
            catch (COMException) { }
        }

        // 从同一个 COM 对象 QI 出的接口共享同一个 RCW，释放图对象一次即可
        if (_graph != null)
        {
            Marshal.ReleaseComObject(_graph);
            _graph = null;
        }

        _graphBuilder = null;
        _mediaControl = null;
        _mediaEvent = null;
        _mediaSeeking = null;
    }
}
```

### 7.2 事件循环（窗口消息通知，WPF 版）

```csharp
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using DirectShowLib;

public partial class DsPlaybackWindow : Window
{
    private const int WM_GRAPHNOTIFY = 0x8001; // WM_APP + 1

    private FilterGraph _graph;
    private IGraphBuilder _graphBuilder;
    private IMediaControl _mediaControl;
    private IMediaEventEx _mediaEvent;
    private IntPtr _hwnd;

    public void Play(string filePath)
    {
        _graph = new FilterGraph();
        _graphBuilder = (IGraphBuilder)_graph;
        _mediaControl = (IMediaControl)_graph;
        _mediaEvent = (IMediaEventEx)_graph;

        DsError.ThrowExceptionForHR(_graphBuilder.RenderFile(filePath, null));
        DsError.ThrowExceptionForHR(_mediaControl.Pause());

        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource source = HwndSource.FromHwnd(_hwnd);
        if (source != null) source.AddHook(WndProc);

        // NotifyFlags.None(0) 表示允许事件通知
        DsError.ThrowExceptionForHR(_mediaEvent.SetNotifyFlags(NotifyFlags.None));
        DsError.ThrowExceptionForHR(_mediaEvent.SetNotifyWindow(_hwnd, WM_GRAPHNOTIFY, IntPtr.Zero));

        DsError.ThrowExceptionForHR(_mediaControl.Run());
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GRAPHNOTIFY)
        {
            DrainEvents();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void DrainEvents()
    {
        if (_mediaEvent == null) return;

        // 无事件时 GetEvent 立即返回 E_ABORT(0x80004004)，因此只处理 hr == 0 的情况
        while (_mediaEvent.GetEvent(out EventCode evCode, out IntPtr p1, out IntPtr p2, 0) == 0)
        {
            try
            {
                switch (evCode)
                {
                    case EventCode.Complete:
                    case EventCode.UserAbort:
                    case EventCode.ErrorAbort:
                        // 播放结束（Complete）或中止
                        break;
                    case EventCode.WindowDestroyed:
                        break;
                }
            }
            finally
            {
                _mediaEvent.FreeEventParams(evCode, p1, p2); // 必须调用
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hwnd != IntPtr.Zero)
        {
            HwndSource source = HwndSource.FromHwnd(_hwnd);
            if (source != null) source.RemoveHook(WndProc);
        }
        if (_mediaEvent != null)
        {
            _mediaEvent.SetNotifyWindow(IntPtr.Zero, 0, IntPtr.Zero);
            _mediaEvent.SetNotifyFlags(NotifyFlags.NoNotify);
        }
        if (_mediaControl != null)
        {
            try { _mediaControl.Stop(); }
            catch (COMException) { }
        }
        if (_graph != null)
        {
            Marshal.ReleaseComObject(_graph);
            _graph = null;
        }
        base.OnClosed(e);
    }
}
```

> 同步阻塞写法（仅限后台线程/控制台）：
> ```csharp
> int hr = _mediaEvent.WaitForCompletion(30000, out EventCode evCode);
> if (hr >= 0 && evCode == EventCode.Complete) { /* 自然播完 */ }
> ```

### 7.3 把视频渲染到自定义 HWND（IVideoWindow）

```csharp
private IVideoWindow _videoWindow;

/// <summary>图已包含视频渲染器后调用；hwnd 为宿主窗口句柄。</summary>
public void AttachVideoWindow(IntPtr hwnd, int width, int height)
{
    _videoWindow = (IVideoWindow)_graph;

    // 先禁止自动显示与默认位置，再设置样式和位置
    // 注意：WPF 文件若同时 using System.Windows，WindowStyle 会和 System.Windows.WindowStyle 冲突，需写全名
    DsError.ThrowExceptionForHR(_videoWindow.put_AutoShow(OABool.False));
    DsError.ThrowExceptionForHR(_videoWindow.put_Owner(hwnd));
    DsError.ThrowExceptionForHR(_videoWindow.put_WindowStyle(
        DirectShowLib.WindowStyle.Child | DirectShowLib.WindowStyle.ClipChildren));
    DsError.ThrowExceptionForHR(_videoWindow.SetWindowPosition(0, 0, width, height));
    DsError.ThrowExceptionForHR(_videoWindow.put_Visible(OABool.True));

    // 可选：把视频窗口的鼠标/键盘消息转发给宿主窗口
    DsError.ThrowExceptionForHR(_videoWindow.put_MessageDrain(hwnd));
}

public void DetachVideoWindow()
{
    if (_videoWindow == null) return;
    try
    {
        _videoWindow.put_Visible(OABool.False);
        _videoWindow.put_Owner(IntPtr.Zero);
    }
    catch (COMException) { }
    _videoWindow = null;
}
```

WPF 宿主窗口句柄：`new WindowInteropHelper(window).Handle`（须在 `SourceInitialized` 之后获取）；宿主窗口尺寸变化时重新调用 `SetWindowPosition(0, 0, clientWidth, clientHeight)`。

### 7.4 定位（Seek）、时长、倍速

```csharp
// ---- 使用 IMediaSeeking（100ns）----
public TimeSpan Duration
{
    get
    {
        DsError.ThrowExceptionForHR(_mediaSeeking.SetTimeFormat(TimeFormat.MediaTime));
        DsError.ThrowExceptionForHR(_mediaSeeking.GetDuration(out long duration));
        return TimeSpan.FromTicks(duration); // 100ns == 1 tick
    }
}

public TimeSpan CurrentPosition
{
    get
    {
        DsError.ThrowExceptionForHR(_mediaSeeking.SetTimeFormat(TimeFormat.MediaTime));
        DsError.ThrowExceptionForHR(_mediaSeeking.GetCurrentPosition(out long pos));
        return TimeSpan.FromTicks(pos);
    }
    set
    {
        DsError.ThrowExceptionForHR(_mediaSeeking.GetCapabilities(out AMSeekingSeekingCapabilities caps));
        if ((caps & AMSeekingSeekingCapabilities.CanSeekAbsolute) == 0)
            throw new NotSupportedException("当前媒体不支持绝对定位");

        DsError.ThrowExceptionForHR(_mediaSeeking.SetTimeFormat(TimeFormat.MediaTime));
        int hr = _mediaSeeking.SetPositions(
            DsLong.FromInt64(value.Ticks), AMSeekingSeekingFlags.AbsolutePositioning,
            null, AMSeekingSeekingFlags.NoPositioning);
        DsError.ThrowExceptionForHR(hr);
    }
}

public double PlaybackRate
{
    get
    {
        DsError.ThrowExceptionForHR(_mediaSeeking.GetRate(out double rate));
        return rate;
    }
    set
    {
        DsError.ThrowExceptionForHR(_mediaSeeking.SetRate(value));
    }
}

// ---- 或使用 IMediaPosition（秒）----
IMediaPosition position = (IMediaPosition)_graph;
DsError.ThrowExceptionForHR(position.get_Duration(out double seconds));
DsError.ThrowExceptionForHR(position.put_CurrentPosition(30.0)); // 跳到 30 秒处
DsError.ThrowExceptionForHR(position.put_Rate(2.0));            // 2 倍速
```

### 7.5 音量与声道平衡

```csharp
IBasicAudio audio = (IBasicAudio)_graph;

// 音量：-10000（静音）~ 0（最大），单位 0.01 dB
DsError.ThrowExceptionForHR(audio.put_Volume(-2000)); // -20 dB
DsError.ThrowExceptionForHR(audio.get_Volume(out int currentVolume));

// 声道平衡：-10000（全左）~ 10000（全右），0 居中
DsError.ThrowExceptionForHR(audio.put_Balance(0));
DsError.ThrowExceptionForHR(audio.get_Balance(out int balance));

// 视频信息（IBasicVideo，需要支持该接口的渲染器）
IBasicVideo video = (IBasicVideo)_graph;
DsError.ThrowExceptionForHR(video.GetVideoSize(out int width, out int height));
DsError.ThrowExceptionForHR(video.get_AvgTimePerFrame(out double avg));
double fps = avg > 0 ? 10000000.0 / avg : 0;
```

> 若未调用 `IGraphBuilder.RenderFile` 而是手动构图，确保音频渲染器已连入图；`IBasicAudio` 的调用会转发给音频渲染器。

### 7.6 枚举设备（摄像头 / 音频输入 / 渲染器 / 编解码器）

```csharp
using System;
using DirectShowLib;

private static void DumpDevices(Guid category, string title)
{
    DsDevice[] devices = DsDevice.GetDevicesOfCat(category);
    try
    {
        Console.WriteLine("== {0}（{1} 个）==", title, devices.Length);
        foreach (DsDevice dev in devices)
        {
            if (dev == null) continue;
            Console.WriteLine("Name={0} | ClassID={1} | Path={2}",
                dev.Name, dev.ClassID, dev.DevicePath);
        }
    }
    finally
    {
        foreach (DsDevice dev in devices)
        {
            if (dev != null) dev.Dispose(); // 释放 IMoniker 等 COM 资源
        }
    }
}

DumpDevices(FilterCategory.VideoInputDevice, "视频输入设备");
DumpDevices(FilterCategory.AudioInputDevice, "音频输入设备");
DumpDevices(FilterCategory.AudioRendererCategory, "音频渲染器");
DumpDevices(FilterCategory.VideoCompressorCategory, "视频编码器");
DumpDevices(FilterCategory.AudioCompressorCategory, "音频编码器");
```

### 7.7 手动构图：添加源滤镜 + 遍历 Pin / 媒体类型

以仓库 `DSMediaElement.cs` 的做法为蓝本：

```csharp
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DirectShowLib;

/// <summary>添加文件源滤镜并打印每个输出 Pin 支持的媒体类型格式。</summary>
public static void InspectSourceFilter(IGraphBuilder graphBuilder, string filePath)
{
    int hr = graphBuilder.AddSourceFilter(filePath, "Source", out IBaseFilter sourceFilter);
    DsError.ThrowExceptionForHR(hr);

    try
    {
        List<IPin> outputPins = GetPins(sourceFilter, PinDirection.Output);
        try
        {
            foreach (IPin pin in outputPins)
            {
                hr = pin.EnumMediaTypes(out IEnumMediaTypes enumTypes);
                if (hr < 0) continue;

                try
                {
                    var buffer = new AMMediaType[1];
                    while (enumTypes.Next(1, buffer, IntPtr.Zero) == 0)
                    {
                        AMMediaType mt = buffer[0];
                        try
                        {
                            if (mt.majorType == MediaType.Video)
                            {
                                if (mt.formatType == FormatType.VideoInfo)
                                {
                                    VideoInfoHeader vih = Marshal.PtrToStructure<VideoInfoHeader>(mt.formatPtr);
                                    double fps = vih.AvgTimePerFrame > 0 ? 10000000.0 / vih.AvgTimePerFrame : 0;
                                    Console.WriteLine("Video {0}x{1} @ {2:F2}fps subType={3}",
                                        vih.BmiHeader.Width, Math.Abs(vih.BmiHeader.Height), fps,
                                        DsToString.MediaSubTypeToString(mt.subType));
                                }
                                else if (mt.formatType == FormatType.VideoInfo2 || mt.formatType == FormatType.Mpeg2Video)
                                {
                                    VideoInfoHeader2 vih2 = Marshal.PtrToStructure<VideoInfoHeader2>(mt.formatPtr);
                                    double fps = vih2.AvgTimePerFrame > 0 ? 10000000.0 / vih2.AvgTimePerFrame : 0;
                                    Console.WriteLine("Video2 {0}x{1} @ {2:F2}fps",
                                        vih2.BmiHeader.Width, Math.Abs(vih2.BmiHeader.Height), fps);
                                }
                            }
                            else if (mt.majorType == MediaType.Audio && mt.formatType == FormatType.WaveEx)
                            {
                                WaveFormatEx wfx = Marshal.PtrToStructure<WaveFormatEx>(mt.formatPtr);
                                Console.WriteLine("Audio {0}Hz {1}ch {2}bit tag=0x{3:X4}",
                                    wfx.nSamplesPerSec, wfx.nChannels, wfx.wBitsPerSample, (ushort)wfx.wFormatTag);
                            }
                        }
                        finally
                        {
                            DsUtils.FreeAMMediaType(mt); // 释放 formatPtr（CoTaskMem）等
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(enumTypes);
                }
            }
        }
        finally
        {
            foreach (IPin pin in outputPins)
            {
                if (pin != null) Marshal.ReleaseComObject(pin);
            }
        }
    }
    finally
    {
        Marshal.ReleaseComObject(sourceFilter);
    }
}

/// <summary>返回指定方向的 Pin 列表。列表中的 IPin 归调用方所有，需自行 ReleaseComObject。</summary>
private static List<IPin> GetPins(IBaseFilter filter, PinDirection direction)
{
    int hr = filter.EnumPins(out IEnumPins enumPins);
    DsError.ThrowExceptionForHR(hr);

    var result = new List<IPin>();
    var one = new IPin[1];
    try
    {
        while (enumPins.Next(1, one, IntPtr.Zero) == 0)
        {
            IPin pin = one[0];
            hr = pin.QueryPinInfo(out PinInfo info);
            if (hr < 0)
            {
                Marshal.ReleaseComObject(pin);
                DsError.ThrowExceptionForHR(hr);
            }

            PinDirection dir = info.dir;
            DsUtils.FreePinInfo(info); // 释放 info.filter 引用

            if (dir == direction) result.Add(pin);
            else Marshal.ReleaseComObject(pin);
        }
    }
    finally
    {
        Marshal.ReleaseComObject(enumPins);
    }
    return result;
}
```

> 仓库中已有同样思路的扩展方法（`ForEachPin` / `GetPins` / `GetFirstPin` / `HasMediaType`，见 `DSMediaElement.cs` 内的 `DirectShowExtensions`）；Pin 引用所有权归调用方。

### 7.8 SampleGrabber 抓帧到 WPF

```csharp
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DirectShowLib;

/// <summary>回调运行在 DirectShow 工作线程：只拷贝入队，不碰 WPF 对象，不抛异常。</summary>
[ComVisible(true)]
public sealed class FrameGrabberCallback : ISampleGrabberCB
{
    private readonly ConcurrentQueue<byte[]> _frames = new ConcurrentQueue<byte[]>();

    public int SampleCB(double sampleTime, IMediaSample pSample)
    {
        return 0; // 使用 BufferCB，不处理 SampleCB
    }

    public int BufferCB(double sampleTime, IntPtr pBuffer, int bufferLen)
    {
        try
        {
            byte[] data = new byte[bufferLen];
            Marshal.Copy(pBuffer, data, 0, bufferLen); // pBuffer 只在回调期间有效
            while (_frames.Count > 2) _frames.TryDequeue(out _);
            _frames.Enqueue(data);
        }
        catch
        {
            // 绝不能把托管异常抛过 COM 边界
        }
        return 0; // 非 0 会中止数据流
    }

    public bool TryGetLatestFrame(out byte[] frame)
    {
        frame = null;
        while (_frames.TryDequeue(out byte[] item))
        {
            frame = item;
        }
        return frame != null;
    }
}

public sealed class DsSampleGrabberPlayer : IDisposable
{
    private FilterGraph _graph;
    private IGraphBuilder _graphBuilder;
    private IMediaControl _mediaControl;
    private SampleGrabber _grabber;
    private FrameGrabberCallback _callback;
    private int _width;
    private int _height;
    private bool _bottomUp;

    public int Width { get { return _width; } }
    public int Height { get { return _height; } }

    public void Open(string filePath)
    {
        _graph = new FilterGraph();
        _graphBuilder = (IGraphBuilder)_graph;
        _mediaControl = (IMediaControl)_graph;

        int hr = _graphBuilder.AddSourceFilter(filePath, "Source", out IBaseFilter sourceFilter);
        DsError.ThrowExceptionForHR(hr);

        IPin videoOutPin = null;
        try
        {
            // 简化：取源滤镜第一个输出 Pin（实际项目应筛选支持 Video 的 Pin，见 7.7）
            videoOutPin = DsFindPin.ByDirection(sourceFilter, PinDirection.Output, 0);
            if (videoOutPin == null) throw new InvalidOperationException("源滤镜没有输出 Pin");

            _grabber = new SampleGrabber();
            ISampleGrabber grabberIface = (ISampleGrabber)_grabber;
            IBaseFilter grabberFilter = (IBaseFilter)_grabber;

            // 1) 指定协商成 24 位 RGB（也可用 MediaSubType.RGB32 / ARGB32）
            var desiredType = new AMMediaType
            {
                majorType = MediaType.Video,
                subType = MediaSubType.RGB24,
                formatType = FormatType.VideoInfo
            };
            try
            {
                hr = grabberIface.SetMediaType(desiredType);
                DsError.ThrowExceptionForHR(hr);
            }
            finally
            {
                DsUtils.FreeAMMediaType(desiredType);
            }

            // 2) 加入图并连接：Source OutPin -> SampleGrabber InPin
            hr = _graphBuilder.AddFilter(grabberFilter, "SampleGrabber");
            DsError.ThrowExceptionForHR(hr);

            IPin grabberInPin = DsFindPin.ByDirection(grabberFilter, PinDirection.Input, 0);
            try
            {
                hr = _graphBuilder.Connect(videoOutPin, grabberInPin);
                DsError.ThrowExceptionForHR(hr);
            }
            finally
            {
                if (grabberInPin != null) Marshal.ReleaseComObject(grabberInPin);
            }

            // 3) 回调设置：1 = BufferCB，0 = SampleCB
            _callback = new FrameGrabberCallback();
            DsError.ThrowExceptionForHR(grabberIface.SetOneShot(false));
            DsError.ThrowExceptionForHR(grabberIface.SetBufferSamples(false));
            DsError.ThrowExceptionForHR(grabberIface.SetCallback(_callback, 1));

            // 4) 读取实际协商后的视频格式（宽高用于构造 BitmapSource）
            // 注意：GetConnectedMediaType 的参数是 [In] 类引用（AMMediaType），不是 out 参数
            var connectedType = new AMMediaType();
            hr = grabberIface.GetConnectedMediaType(connectedType);
            DsError.ThrowExceptionForHR(hr);
            try
            {
                if (connectedType.formatType == FormatType.VideoInfo)
                {
                    VideoInfoHeader vih = Marshal.PtrToStructure<VideoInfoHeader>(connectedType.formatPtr);
                    _width = vih.BmiHeader.Width;
                    _height = Math.Abs(vih.BmiHeader.Height);
                    _bottomUp = vih.BmiHeader.Height > 0; // 正 Height = bottom-up DIB
                }
            }
            finally
            {
                DsUtils.FreeAMMediaType(connectedType);
            }

            // 5) SampleGrabber 后必须接渲染器拉数据流；NullRenderer 不显示，只驱动数据流
            var nullRenderer = new NullRenderer();
            IBaseFilter nullFilter = (IBaseFilter)nullRenderer;
            hr = _graphBuilder.AddFilter(nullFilter, "NullRenderer");
            DsError.ThrowExceptionForHR(hr);

            IPin grabberOutPin = DsFindPin.ByDirection(grabberFilter, PinDirection.Output, 0);
            IPin nullInPin = DsFindPin.ByDirection(nullFilter, PinDirection.Input, 0);
            try
            {
                hr = _graphBuilder.Connect(grabberOutPin, nullInPin);
                DsError.ThrowExceptionForHR(hr);
            }
            finally
            {
                if (grabberOutPin != null) Marshal.ReleaseComObject(grabberOutPin);
                if (nullInPin != null) Marshal.ReleaseComObject(nullInPin);
                Marshal.ReleaseComObject(nullRenderer); // 图已持有引用，释放本地创建引用
            }

            DsError.ThrowExceptionForHR(_mediaControl.Run());
        }
        finally
        {
            if (videoOutPin != null) Marshal.ReleaseComObject(videoOutPin);
            Marshal.ReleaseComObject(sourceFilter);
        }
    }

    /// <summary>把最新一帧转换为 Bgr24 BitmapSource；须在 UI 线程调用。</summary>
    public BitmapSource TryUpdateImage()
    {
        byte[] frame;
        if (_callback == null || !_callback.TryGetLatestFrame(out frame)) return null;

        int stride = ((_width * 24 + 31) / 32) * 4; // RGB24 行对齐到 4 字节
        if (frame.Length < stride * _height) return null;

        if (_bottomUp)
        {
            byte[] topDown = new byte[stride * _height];
            for (int y = 0; y < _height; y++)
            {
                Buffer.BlockCopy(frame, (_height - 1 - y) * stride, topDown, y * stride, stride);
            }
            frame = topDown;
        }

        BitmapSource bmp = BitmapSource.Create(
            _width, _height, 96, 96, PixelFormats.Bgr24, null, frame, stride);
        bmp.Freeze();
        return bmp;
    }

    public void Dispose()
    {
        if (_mediaControl != null)
        {
            try { _mediaControl.Stop(); }
            catch (COMException) { }
        }
        if (_grabber != null) { Marshal.ReleaseComObject(_grabber); _grabber = null; }
        if (_graph != null) { Marshal.ReleaseComObject(_graph); _graph = null; }
        _graphBuilder = null;
        _mediaControl = null;
        _callback = null;
    }
}
```

要点：

- `MediaSubType.RGB24` 对应内存字节序 **B、G、R**，WPF 用 `PixelFormats.Bgr24` 匹配；`MediaSubType.RGB32` 对应 `PixelFormats.Bgr32`。
- DirectShow RGB 帧通常是 **bottom-up DIB**（`BmiHeader.Height > 0`），直接显示会上下颠倒，示例里按行倒序处理。
- 也可不用回调，改为在定时器中调用 `ISampleGrabber.GetCurrentBuffer`：

```csharp
int bufferSize = _width * 3 * _height;
IntPtr buffer = Marshal.AllocCoTaskMem(bufferSize);
try
{
    int hr = grabberIface.GetCurrentBuffer(ref bufferSize, buffer);
    if (hr == 0) { /* Marshal.Copy(buffer, frame, 0, bufferSize) */ }
}
finally
{
    Marshal.FreeCoTaskMem(buffer);
}
```

### 7.9 摄像头预览 + 音频（CaptureGraphBuilder2）

```csharp
using System;
using System.Runtime.InteropServices;
using DirectShowLib;

public sealed class DsCameraPreview : IDisposable
{
    private FilterGraph _graph;
    private IGraphBuilder _graphBuilder;
    private IMediaControl _mediaControl;
    private IBaseFilter _captureFilter;
    private CaptureGraphBuilder2 _captureBuilder;
    private DsDevice _device;
    private IVideoWindow _videoWindow;

    public void Start(IntPtr hwnd, int width, int height)
    {
        DsDevice[] devices = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice);
        if (devices.Length == 0) throw new InvalidOperationException("未找到视频输入设备");
        _device = devices[0];
        for (int i = 1; i < devices.Length; i++) devices[i].Dispose();

        _graph = new FilterGraph();
        _graphBuilder = (IGraphBuilder)_graph;
        _mediaControl = (IMediaControl)_graph;
        IFilterGraph2 graph2 = (IFilterGraph2)_graph;

        // 从设备 Moniker 创建源滤镜并加入图
        int hr = graph2.AddSourceFilterForMoniker(_device.Mon, null, _device.Name, out _captureFilter);
        DsError.ThrowExceptionForHR(hr);

        _captureBuilder = new CaptureGraphBuilder2();
        ICaptureGraphBuilder2 cgb = (ICaptureGraphBuilder2)_captureBuilder;
        hr = cgb.SetFiltergraph(_graphBuilder);
        DsError.ThrowExceptionForHR(hr);

        // 预览：CaptureGraphBuilder 自动连接并插入解码/转换滤镜
        hr = cgb.RenderStream(PinCategory.Preview, MediaType.Video, _captureFilter, null, null);
        DsError.ThrowExceptionForHR(hr);

        // 音频：渲染到默认音频设备；摄像头无音频流时返回失败，忽略即可
        cgb.RenderStream(PinCategory.Capture, MediaType.Audio, _captureFilter, null, null);

        // 显示到窗口
        _videoWindow = (IVideoWindow)_graph;
        DsError.ThrowExceptionForHR(_videoWindow.put_AutoShow(OABool.False));
        DsError.ThrowExceptionForHR(_videoWindow.put_Owner(hwnd));
        DsError.ThrowExceptionForHR(_videoWindow.put_WindowStyle(
            DirectShowLib.WindowStyle.Child | DirectShowLib.WindowStyle.ClipChildren));
        DsError.ThrowExceptionForHR(_videoWindow.put_Visible(OABool.True));
        DsError.ThrowExceptionForHR(_videoWindow.SetWindowPosition(0, 0, width, height));

        hr = _mediaControl.Run();
        DsError.ThrowExceptionForHR(hr);
    }

    public void Dispose()
    {
        if (_videoWindow != null)
        {
            try
            {
                _videoWindow.put_Visible(OABool.False);
                _videoWindow.put_Owner(IntPtr.Zero);
            }
            catch (COMException) { }
            _videoWindow = null;
        }
        if (_mediaControl != null)
        {
            try { _mediaControl.Stop(); }
            catch (COMException) { }
        }
        if (_captureFilter != null) { Marshal.ReleaseComObject(_captureFilter); _captureFilter = null; }
        if (_captureBuilder != null) { Marshal.ReleaseComObject(_captureBuilder); _captureBuilder = null; }
        if (_graph != null) { Marshal.ReleaseComObject(_graph); _graph = null; }
        if (_device != null) { _device.Dispose(); _device = null; }
        _graphBuilder = null;
        _mediaControl = null;
    }
}
```

> `AddSourceFilterForMoniker` 的等价写法（不用 `IFilterGraph2`）：
> ```csharp
> Guid iid = typeof(IBaseFilter).GUID;
> _device.Mon.BindToObject(null, null, ref iid, out object filterObj);
> IBaseFilter capFilter = (IBaseFilter)filterObj;
> hr = _graphBuilder.AddFilter(capFilter, _device.Name);
> ```

### 7.10 查询/设置摄像头分辨率与帧率（IAMStreamConfig）

```csharp
using System;
using System.Runtime.InteropServices;
using DirectShowLib;

/// <summary>枚举摄像头的输出格式并按目标宽高/帧率设置；应在 Run() 之前调用。</summary>
public static bool TrySetCameraFormat(ICaptureGraphBuilder2 cgb, IBaseFilter captureFilter,
    int targetWidth, int targetHeight, double targetFps)
{
    int hr = cgb.FindInterface(PinCategory.Capture, MediaType.Video, captureFilter,
        typeof(IAMStreamConfig).GUID, out object configObj);
    if (hr < 0 || configObj == null) return false;

    IAMStreamConfig config = (IAMStreamConfig)configObj;
    try
    {
        hr = config.GetNumberOfCapabilities(out int count, out int capsSize);
        DsError.ThrowExceptionForHR(hr);

        IntPtr capsPtr = Marshal.AllocCoTaskMem(capsSize);
        try
        {
            for (int i = 0; i < count; i++)
            {
                hr = config.GetStreamCaps(i, out AMMediaType mt, capsPtr);
                if (hr < 0) continue;

                try
                {
                    if (mt.formatType != FormatType.VideoInfo && mt.formatType != FormatType.VideoInfo2)
                        continue;

                    int w, h;
                    double fps;
                    if (mt.formatType == FormatType.VideoInfo)
                    {
                        VideoInfoHeader vih = Marshal.PtrToStructure<VideoInfoHeader>(mt.formatPtr);
                        w = vih.BmiHeader.Width;
                        h = Math.Abs(vih.BmiHeader.Height);
                        fps = vih.AvgTimePerFrame > 0 ? 10000000.0 / vih.AvgTimePerFrame : 0;
                    }
                    else
                    {
                        VideoInfoHeader2 vih2 = Marshal.PtrToStructure<VideoInfoHeader2>(mt.formatPtr);
                        w = vih2.BmiHeader.Width;
                        h = Math.Abs(vih2.BmiHeader.Height);
                        fps = vih2.AvgTimePerFrame > 0 ? 10000000.0 / vih2.AvgTimePerFrame : 0;
                    }

                    if (w == targetWidth && h == targetHeight &&
                        (targetFps <= 0 || Math.Abs(fps - targetFps) < 0.5))
                    {
                        return config.SetFormat(mt) == 0;
                    }
                }
                finally
                {
                    DsUtils.FreeAMMediaType(mt);
                }
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(capsPtr);
        }
    }
    finally
    {
        Marshal.ReleaseComObject(config);
    }
    return false;
}
```

> `AMMediaType` 的 `formatType` 在不同驱动上可能是 `VideoInfo` 或 `VideoInfo2`（MJPG 摄像头常见 `VideoInfo2`），读取宽高/帧率时需分别处理。

### 7.11 摄像头图像属性与曝光/聚焦（IAMVideoProcAmp / IAMCameraControl）

```csharp
using System;
using DirectShowLib;

/// <summary>亮度居中、曝光设为手动中间值等示例；实际取值范围由驱动决定。</summary>
public static void TuneCamera(IBaseFilter captureFilter)
{
    IAMVideoProcAmp procAmp = captureFilter as IAMVideoProcAmp;
    if (procAmp != null)
    {
        int hr = procAmp.GetRange(VideoProcAmpProperty.Brightness,
            out int min, out int max, out int step, out int def, out VideoProcAmpFlags flags);
        if (hr == 0)
        {
            int target = (min + max) / 2;
            procAmp.Set(VideoProcAmpProperty.Brightness, target, VideoProcAmpFlags.Manual);
            procAmp.Get(VideoProcAmpProperty.Brightness, out int current, out VideoProcAmpFlags currentFlags);
            Console.WriteLine("Brightness: {0}（范围 {1}~{2}，默认 {3}，步进 {4}，flags={5}）",
                current, min, max, def, step, flags);
        }
    }

    IAMCameraControl camera = captureFilter as IAMCameraControl;
    if (camera != null)
    {
        int hr = camera.GetRange(CameraControlProperty.Exposure,
            out int min, out int max, out int step, out int def, out CameraControlFlags flags);
        if (hr == 0 && max > min)
        {
            int value = (min + max) / 2;
            camera.Set(CameraControlProperty.Exposure, value, CameraControlFlags.Manual);
        }

        // 变焦归零（手动）
        hr = camera.Set(CameraControlProperty.Zoom, 0, CameraControlFlags.Manual);
    }
}

/// <summary>多路输入选择（如采集卡 HDMI/S-Video/CVBS 输入）：遍历输入 Pin 并尝试路由。</summary>
public static void SelectCrossbarInput(IAMCrossbar crossbar, PhysicalConnectorType wanted)
{
    int hr = crossbar.get_PinCounts(out int outCount, out int inCount);
    if (hr < 0) return;

    for (int i = 0; i < inCount; i++)
    {
        hr = crossbar.get_CrossbarPinInfo(true, i, out int related, out PhysicalConnectorType type);
        if (hr < 0) continue;
        if (type != wanted) continue;

        // 输出 Pin 0 是否可路由到该输入
        if (crossbar.CanRoute(0, i) == 0)
        {
            hr = crossbar.Route(0, i);
            Console.WriteLine("Crossbar route: out 0 <- in {0} ({1}) hr=0x{2:X8}", i, type, hr);
            return;
        }
    }
}
```

### 7.12 录制 AVI 文件

```csharp
using System;
using System.Runtime.InteropServices;
using DirectShowLib;

/// <summary>摄像头录制 AVI：CaptureGraphBuilder2.SetOutputFileName + RenderStream 到 Avi Mux。</summary>
public static void RecordToAvi(IGraphBuilder graphBuilder, IBaseFilter captureFilter,
    IMediaControl mediaControl, string outputPath)
{
    var captureBuilder = new CaptureGraphBuilder2();
    ICaptureGraphBuilder2 cgb = (ICaptureGraphBuilder2)captureBuilder;

    int hr = cgb.SetFiltergraph(graphBuilder);
    DsError.ThrowExceptionForHR(hr);

    // 创建 AVI Mux + File Writer 并加入图
    hr = cgb.SetOutputFileName(MediaSubType.Avi, outputPath,
        out IBaseFilter muxFilter, out IFileSinkFilter fileSink);
    DsError.ThrowExceptionForHR(hr);

    try
    {
        hr = cgb.RenderStream(PinCategory.Capture, MediaType.Video, captureFilter, null, muxFilter);
        DsError.ThrowExceptionForHR(hr);

        // 记录音频（设备无音频流时会失败，忽略）
        cgb.RenderStream(PinCategory.Capture, MediaType.Audio, captureFilter, null, muxFilter);

        hr = mediaControl.Run();
        DsError.ThrowExceptionForHR(hr);

        Console.WriteLine("录制中，按 Enter 停止...");
        Console.ReadLine();
        hr = mediaControl.Stop(); // Stop 后 AVI Mux 才写入索引并关闭文件
        DsError.ThrowExceptionForHR(hr);
    }
    finally
    {
        if (muxFilter != null) Marshal.ReleaseComObject(muxFilter);
        if (fileSink != null) Marshal.ReleaseComObject(fileSink);
        Marshal.ReleaseComObject(captureBuilder);
    }
}
```

> 录制 WMV/ASF 时用 `MediaSubType.Asf`，并可通过 `IConfigAsfWriter` 配置编码参数；录制不重编码压缩流时用 `PinCategory.Capture` 直接接 Mux。

### 7.13 抓取当前帧（IBasicVideo / VMR9）

```csharp
using System;
using System.Runtime.InteropServices;
using DirectShowLib;

/// <summary>通过 IBasicVideo 抓取当前帧 DIB（BITMAPINFOHEADER + 像素）。</summary>
public static byte[] CaptureCurrentImage(IBasicVideo basicVideo, out int width, out int height)
{
    DsError.ThrowExceptionForHR(basicVideo.GetVideoSize(out int w, out int h));
    width = w;
    height = h;

    int dibSize = 0;
    int hr = basicVideo.GetCurrentImage(ref dibSize, IntPtr.Zero); // 第一次：取所需字节数
    if (hr < 0) return null; // 例如图中尚无可用帧

    IntPtr pDib = Marshal.AllocCoTaskMem(dibSize);
    try
    {
        hr = basicVideo.GetCurrentImage(ref dibSize, pDib);
        DsError.ThrowExceptionForHR(hr);

        byte[] data = new byte[dibSize];
        Marshal.Copy(pDib, data, 0, dibSize);
        return data;
    }
    finally
    {
        Marshal.FreeCoTaskMem(pDib);
    }
}

/// <summary>通过 VMR9 无窗口控制器抓取当前帧；返回 DIB 指针，用完后 Marshal.FreeCoTaskMem。</summary>
public static IntPtr CaptureCurrentImageVmr9(IVMRWindowlessControl9 windowlessControl)
{
    int hr = windowlessControl.GetCurrentImage(out IntPtr dib);
    DsError.ThrowExceptionForHR(hr);
    return dib; // 布局：BITMAPINFOHEADER(40 字节) + 调色板(如有) + 像素数据
}
```

> `IBasicVideo` 仅由支持它的渲染器（如 `VideoRendererDefault`/VMR7）提供；VMR9/EVR 需用 `IVMRWindowlessControl9.GetCurrentImage` 或改用 SampleGrabber。建议在 `Paused` 状态或刚有帧输出后调用。

### 7.14 逐帧步进（IVideoFrameStep）

```csharp
IVideoFrameStep frameStep = (IVideoFrameStep)_graph;

DsError.ThrowExceptionForHR(_mediaControl.Pause()); // 步进前图必须处于 Paused
int hr = frameStep.CanStep(1, null);
if (hr == 0)
{
    hr = frameStep.Step(1, null); // 前进 1 帧；完成后事件队列会出现 EventCode.StepComplete
    DsError.ThrowExceptionForHR(hr);
}
// 取消待处理的步进（如用户切歌/关闭）
frameStep.CancelStep();
```

### 7.15 调试：DsROTEntry 注册到 ROT

```csharp
IGraphBuilder graphBuilder = (IGraphBuilder)new FilterGraph();
using (DsROTEntry rot = new DsROTEntry(graphBuilder))
{
    // 构建并运行图；此时可用 GraphEdit / GraphStudioNext 的 "Connect to remote graph" 查看实时图
    DsError.ThrowExceptionForHR(graphBuilder.RenderFile(filePath, null));
    // ...
} // Dispose 时从 ROT 注销
```

### 7.16 COM 资源释放模板

```csharp
using System;
using System.Runtime.InteropServices;

/// <summary>安全释放通过 out 参数或 QI 获得的 COM 对象。</summary>
public static void SafeRelease(ref object comObject)
{
    if (comObject != null)
    {
        if (Marshal.IsComObject(comObject))
        {
            try { Marshal.ReleaseComObject(comObject); }
            catch (ArgumentException) { }
        }
        comObject = null;
    }
}
```

资源释放清单（按完成顺序）：

| 资源 | 释放方式 |
|---|---|
| 图控制 | `IMediaControl.Stop()`（`try/catch (COMException)`） |
| `AMMediaType`（来自 `EnumMediaTypes` / `ConnectionMediaType` / `GetFormat` / `GetStreamCaps` / `GetConnectedMediaType`） | `DsUtils.FreeAMMediaType(mt)` |
| `PinInfo` / `FilterInfo` | `DsUtils.FreePinInfo` / `DsUtils.FreeFilterInfo` |
| `out` 得到的 `IBaseFilter` / `IPin` / `IEnumPins` / `IEnumMediaTypes` / `IEnumFilters` / `ISampleGrabber` 实现对象 | `Marshal.ReleaseComObject` |
| `DsDevice` | `Dispose()` |
| 图对象（`FilterGraph` 实例） | `Marshal.ReleaseComObject(_graph)`（与其 QI 接口共享 RCW，只释放一次） |
| `DsCAUUID.pElems` | `Marshal.FreeCoTaskMem` |
| `VMR9.GetCurrentImage` / `GetCurrentBuffer` 分配的缓冲区 | `Marshal.FreeCoTaskMem` |

> 不要对同一个 RCW 重复调用 `ReleaseComObject`；也不要在仍使用接口前释放 `_graph`。

### 7.17 可选：读取滤镜属性页 GUID（ISpecifyPropertyPages）

```csharp
ISpecifyPropertyPages spec = captureFilter as ISpecifyPropertyPages;
if (spec != null)
{
    int hr = spec.GetPages(out DsCAUUID pages);
    DsError.ThrowExceptionForHR(hr);
    try
    {
        Guid[] pageClsids = pages.ToGuidArray();
        // 可配合 PropertyPages.VideoProcAmpPropertyPage / CameraControlPropertyPage 等常量，
        // 通过 oleaut32!OleCreatePropertyFrame 弹出属性页对话框（需自行 P/Invoke）。
        Console.WriteLine("属性页数量: {0}", pageClsids.Length);
    }
    finally
    {
        if (pages.pElems != IntPtr.Zero) Marshal.FreeCoTaskMem(pages.pElems);
    }
}
```

---

## 8. 常见 HRESULT 与排查

| HRESULT | `DsResults` 常量 | 常见原因与处理 |
|---|---|---|
| `0x00000000` | `S_OK` | 成功 |
| `0x00000001` | `S_FALSE` | 成功但未完全满足（如枚举到末尾）——**仍算成功** |
| `0x80004004` | `E_ABORT` | `GetEvent` 无事件 / `WaitForCompletion` 超时 / 操作被中止 |
| `0x80004005` | `E_FAIL` | 通用失败 |
| `0x80040154` | `REGDB_E_CLASSNOTREG` | COM 类未注册：滤镜/编码器缺失（如 SampleGrabber、WMV 编码器）；或平台位数不匹配 |
| `0x80040200` | `E_InvalidMediaType` | 媒体类型无效（majorType 不匹配） |
| `0x80040201` | `E_InvalidSubType` | 子类型不被接受 |
| `0x80040204` | `E_AlreadyConnected` | Pin 已连接，需先 `Disconnect` |
| `0x80040205` | `E_FilterActive` | 图正在运行，先 `Stop()` 再改图 |
| `0x80040209` | `E_NotConnected` | 操作要求 Pin 已连接 |
| `0x8004020A` | `E_NoAllocator` | 分配器未就绪（Pin 未分配内存） |
| `0x8004020E` | `E_BadAlign` | 缓冲区对齐不合法 |
| `0x80040213` | `E_NoClock` | 没有参考时钟（音视频同步失败/仅视频时可能出现） |
| `0x80040215` | `E_NoInterface` | 滤镜不支持请求的接口（如渲染器不实现 `IBasicVideo`） |
| `0x80040217` | `E_CannotConnect` | 两个 Pin 无法连接（格式不匹配/缺中间滤镜） |
| `0x80040218` | `E_CannotRender` | 无法渲染：缺解码器（H.265/Hap/ProRes 等）或缺少音频/视频输出设备 |
| `0x8004022A` | `E_TypeNotAccepted` | 媒体类型不被接受（如 `SetMediaType` 指定了不支持的类型） |
| `0x8004022E` | `E_Timeout` | 操作超时 |
| `0x80040252` | `E_NoTimeFormatSet` | 未设置时间格式（先 `SetTimeFormat`） |
| `0x80040255` | `E_NoDecompressor` | 找不到解码器；安装对应解码器/改用 Media Foundation |
| `0x80040256` | `E_NoAudioHardware` | 无音频输出设备（`Render` 失败）；可只渲染视频或用 `NullRenderer` 替代音频 |
| `0x80040264` | `E_BufferUnderflow` | 缓冲区欠载（采集/渲染抖动，可增大缓冲） |
| `0x80040271` | `E_OutOfVideoMemory` | 显存不足 |
| `0x80040275` | `E_NoCaptureHardware` | 找不到采集硬件（`ICaptureGraphBuilder2` 相关） |

排查步骤建议：

1. 用 `DsError.GetErrorText(hr)` 打印可读文本，同时输出 `hr.ToString("X8")`；
2. 用 GraphStudioNext（或 GraphEdit + `DsROTEntry`）打开图，确认自动插入的滤镜与连接是否缺失（最常见是缺解码器）；
3. `RenderFile` 失败时，尝试手动 `AddSourceFilter` + 枚举媒体类型（见 [7.7](#77-手动构图添加源滤镜--遍历-pin--媒体类型)）确认文件实际编码格式；
4. 返回 `E_FilterActive` 时先 `Stop()`；返回 `E_NoAudioHardware` 时手动只连视频链路。

---

## 9. 注意事项与陷阱

1. **必须检查 HRESULT**：`DirectShowLib` 接口全部 `[PreserveSig]` 返回 `int`，不检查会导致后续空引用或静默失败。
2. **`get_`/`put_` 是方法**：写成 `audio.Volume = x` 编译不过；正确为 `audio.put_Volume(x)`。
3. **`AMMediaType` 内存释放**：枚举媒体类型/取得能力时，每项都 `FreeAMMediaType`；`unkPtr` 非空时会被 `ReleaseComObject`。
4. **`PinInfo.filter` / `FilterInfo.pGraph` 必须释放**：`QueryPinInfo` / `QueryFilterInfo` 会 AddRef 对应 COM 接口，不调用 `DsUtils.Free*` 会泄漏。
5. **Pin 引用所有权**：`EnumPins` / `DsFindPin.*` 返回的 `IPin` 归调用方；加入图/连接后图会自己 AddRef，不影响你释放自己的引用。
6. **改图前先 `Stop()`**：运行中 `AddFilter`/`Connect`/`RemoveFilter` 会返回 `VFW_E_FILTER_ACTIVE (0x80040205)`。
7. **`DsLong`/`DsInt`/`DsShort`/`DsGuid`/`DsRect` 都是引用类型（class）**：可传 `null`（如 `SetPositions(..., null, NoPositioning)`）；不是 `struct`。
8. **`SampleGrabber` 回调线程**：只能拷贝/入队；异常不得越过 COM 边界；不要在回调内做 UI 操作或耗时工作；`BufferCB` 返回 0。
9. **RGB 帧方向**：DirectShow 的 `RGB24`/`RGB32` 通常是 bottom-up DIB（`BmiHeader.Height > 0`），WPF 显示需上下翻转（见示例 7.8）；`RGB24` 内存序是 BGR，对应 `PixelFormats.Bgr24`。
10. **事件参数必须释放**：每次 `GetEvent` 后必须 `FreeEventParams`，否则参数中由任务内存/COM 对象分配的内容泄漏。
11. **不要阻塞 UI 线程**：`WaitForCompletion`、带超时的 `GetEvent` 会阻塞；WPF 中优先 `SetNotifyWindow` + `HwndSource.AddHook`。
12. **`IVideoWindow` airspace**：视频渲染器创建的是原生 HWND 子窗口，在 WPF 中永远位于 WPF 元素之上；需 `HwndHost` 托管或改用 SampleGrabber/VMR9 无窗口方案。
13. **`SampleGrabber` 需要下游渲染器**：不接 `NullRenderer`/视频渲染器时图不会拉数据流，`BufferCB` 不会被调用。
14. **`SampleGrabber`/旧编码器可用性**：精简系统或非桌面 SKU 可能未注册（`REGDB_E_CLASSNOTREG`）；64 位进程中需使用 64 位版本滤镜；缺解码器时 `RenderFile` 返回 `E_CannotRender`/`E_NoDecompressor`。
15. **采集参数在 `Run()` 前设置**：`IAMStreamConfig.SetFormat`、`IAMBufferNegotiation.SuggestAllocatorProperties` 等应在图运行前调用。
16. **`IVideoFrameStep` 需要 `Paused` 状态**，且并非所有渲染器/解码器支持步进。
17. **`EventCode.Complete` 只代表自然播完**：主动 `Stop()` 触发的是 `UserAbort` / `StErrStopped` 等事件。
18. **时间单位**：`IMediaSeeking` 默认 100ns（1 tick = 100ns，`TimeSpan.FromTicks(duration)`）；`IMediaPosition` 用秒；`AvgTimePerFrame` 是 100ns；`ISampleGrabberCB.sampleTime` 是秒。
19. **`FilterGraph` 线程模型**：`FilterGraph` 默认带独立工作线程；`FilterGraphNoThread` 无工作线程；`FilterGraphPrivateThread` 私有线程。多数场景用 `FilterGraph` 即可。
20. **WPF 中访问图成员**：跨线程访问 COM 对象时注意 COM 单元；在 UI 线程创建、在 Timer/后台线程只调用线程安全的查询（如读取 SampleGrabber 队列），停止/释放放回同一线程。
21. **`WindowStyle` 命名冲突**：WPF 文件同时 `using System.Windows;` 与 `using DirectShowLib;` 时，`WindowStyle` 在 `System.Windows.WindowStyle` 与 `DirectShowLib.WindowStyle` 之间二义（编译报 CS0104），须写全名 `DirectShowLib.WindowStyle.Child | DirectShowLib.WindowStyle.ClipChildren`。
22. **`ISampleGrabber.GetConnectedMediaType` 参数不是 `out`**：签名是 `GetConnectedMediaType(AMMediaType pmt)`（`[In]` 类引用），用法为 `var mt = new AMMediaType(); grabber.GetConnectedMediaType(mt);`，方法会填充 `mt` 的字段与 `formatPtr`，用毕仍需 `DsUtils.FreeAMMediaType(mt)`。

---

## 10. 本仓库实践

`Z_TestSDX/SpaceCG/Controls/DSMediaElement.cs` 是本仓库现有的 DirectShowLib 使用示例，主要流程：

1. 继承 `MFMediaElement`，在 `OpenMediaSource()` 中创建 `new FilterGraph()` 并转为 `IGraphBuilder`；
2. `_graphBuilder.AddSourceFilter(filePath, "Source", out IBaseFilter sourceFilter)` 添加文件源；
3. 枚举输出 Pin 与 `EnumMediaTypes`，从 `VideoInfoHeader` / `VideoInfoHeader2` 读取 `PixelWidth` / `PixelHeight` / `FrameRate`（`10000000.0 / AvgTimePerFrame`），从 `WaveFormatEx` 读取 `AudioChannels` / `AudioSampleRate` / `AudioBitsPerSample`（含 `0xFFFE` 扩展格式处理）；
4. 视频链路：筛出 Output 中支持 `MediaType.Video` 的 Pin → `SampleGrabber`（`SetMediaType(ARGB32/RGB32)`，`SetCallback(new GrabberCallback2(this), 1)`）→ （按注释接 `NullRenderer`）；
5. 音频链路：对支持 `MediaType.Audio` 的 Pin 调用 `_graphBuilder.Render(audioPin)`，智能连接到默认 DirectSound 设备（提供参考时钟实现音视频同步）；
6. 释放枚举出的 Pin/源滤镜引用后，`(_filterGraph as IMediaControl).Run()` 启动播放；
7. 自定义扩展 `DirectShowExtensions`（同文件内）：`ForEachPin`、`GetPins`、`GetFirstPin`、`HasMediaType` 基于 `QueryPinInfo` / `EnumMediaTypes` 实现，均释放枚举器且 Pin 所有权归调用方；
8. `GrabberCallback2 : ISampleGrabberCB` 回调线程只做安全占位（当前 `BufferCB` 仅 `Trace.WriteLine`），真正抓帧可参考本文 [7.8](#78-samplegrabber-抓帧到-wpf)。

---

## 11. 参考资料

- NuGet 包：`DirectShowLib.Standard` 2.1.0（`packages/DirectShowLib.Standard.2.1.0/lib/net45/DirectShowLib.xml` 为随包 XML 文档）
- 源码仓库：https://github.com/etishor/DirectShowLib
- Microsoft Learn — DirectShow：
  - Filter Graph Manager / `IGraphBuilder` / `IMediaControl` / `IMediaEventEx` / `IMediaSeeking`
  - Capture Graph Builder（`ICaptureGraphBuilder2`）、`IAMStreamConfig`、`IAMVideoProcAmp`、`IAMCameraControl`
  - Sample Grabber Filter（`ISampleGrabber` / `ISampleGrabberCB`）
  - Video Mixing Renderer 9（VMR9 无窗口模式接口族）
- 相关文档：本文档与 `Z_TestSDX/SpaceCG/Controls/DSMediaElement.cs`（仓库内现有实现）

---

## 附录 A：类型索引

> 以下索引由程序集反射生成，列出 `DirectShowLib.dll` 全部公开类型名称（不含成员），便于查找。

### A.1 命名空间分布

| 命名空间 | 类型数 |
|---|---|
| `DirectShowLib` | 464 |
| `DirectShowLib.BDA` | 165 |
| `DirectShowLib.DES` | 55 |
| `DirectShowLib.DMO` | 31 |
| `DirectShowLib.Dvd` | 48 |
| `DirectShowLib.MultimediaStreaming` | 25 |
| `DirectShowLib.SBE` | 33 |

### A.2 根命名空间 `DirectShowLib`（共 464 个类型）

#### 接口（152）

`IAMAnalogVideoDecoder`, `IAMAsyncReaderTimestampScaling`, `IAMAudioInputMixer`, `IAMAudioRendererStats`
`IAMBufferNegotiation`, `IAMCameraControl`, `IAMClockAdjust`, `IAMClockSlave`, `IAMCopyCaptureFileProgress`
`IAMCrossbar`, `IAMDecoderCaps`, `IAMDirectSound`, `IAMDroppedFrames`, `IAMExtDevice`, `IAMExtendedSeeking`
`IAMExtTransport`, `IAMFilterMiscFlags`, `IAMGraphBuilderCallback`, `IAMGraphStreams`, `IAMLine21Decoder`
`IAMMediaContent`, `IAMMediaContent2`, `IAMOpenProgress`, `IAMOverlayFX`, `IAMPluginControl`
`IAMResourceControl`, `IAMStats`, `IAMStreamConfig`, `IAMStreamControl`, `IAMStreamSelect`, `IAMTuner`
`IAMTunerNotification`, `IAMTVAudio`, `IAMTVTuner`, `IAMVfwCompressDialogs`, `IAMVideoCompression`
`IAMVideoControl`, `IAMVideoDecimationProperties`, `IAMVideoProcAmp`, `IAMWstDecoder`, `IAsyncReader`
`IBaseFilter`, `IBasicAudio`, `IBasicVideo`, `IBasicVideo2`, `ICaptureGraphBuilder2`, `IConfigAsfWriter`
`IConfigAsfWriter2`, `IConfigAviMux`, `IConfigInterleaving`, `ICreateDevEnum`, `ICreatePropBagOnRegKey`
`IDeferredCommand`, `IDMOWrapperFilter`, `IDVEnc`, `IDVRGB219`, `IDVSplitter`, `IEnumFilters`
`IEnumMediaTypes`, `IEnumPins`, `IErrorLog`, `IFileSinkFilter`, `IFileSinkFilter2`, `IFileSourceFilter`
`IFilterChain`, `IFilterGraph`, `IFilterGraph2`, `IFilterGraph3`, `IFilterMapper2`, `IFilterMapper3`
`IGetCapabilitiesKey`, `IGraphBuilder`, `IGraphConfig`, `IGraphConfigCallback`, `IGraphVersion`, `IIPDVDec`
`IKsPin`, `IKsPropertySet`, `IKsTopologyInfo`, `IMediaControl`, `IMediaEvent`, `IMediaEventEx`
`IMediaEventSink`, `IMediaFilter`, `IMediaPosition`, `IMediaPropertyBag`, `IMediaSample`, `IMediaSample2`
`IMediaSeeking`, `IMemAllocator`, `IMemAllocatorCallbackTemp`, `IMemAllocatorNotifyCallbackTemp`
`IMFGetService`, `IMixerOCX`, `IMixerOCXNotify`, `IMixerPinConfig`, `IMixerPinConfig2`, `IMpeg2Data`
`IMpeg2Demultiplexer`, `IMpeg2Stream`, `IMPEG2StreamIdMap`, `IMpegAudioDecoder`, `IObjectWithSite`, `IPersist`
`IPersistMediaPropertyBag`, `IPersistStream`, `IPin`, `IPinConnection`, `IPinFlowControl`, `IPropertyBag`
`IQualityControl`, `IQualProp`, `IQueueCommand`, `IReferenceClock`, `IReferenceClockTimerControl`
`IRegisterServiceProvider`, `ISampleGrabber`, `ISampleGrabberCB`, `ISectionList`, `ISeekingPassThru`
`IServiceProvider`, `ISpecifyPropertyPages`, `IVideoFrameStep`, `IVideoWindow`, `IVMRAspectRatioControl`
`IVMRAspectRatioControl9`, `IVMRDeinterlaceControl`, `IVMRDeinterlaceControl9`, `IVMRFilterConfig`
`IVMRFilterConfig9`, `IVMRImageCompositor`, `IVMRImageCompositor9`, `IVMRImagePresenter9`
`IVMRImagePresenterConfig`, `IVMRImagePresenterConfig9`, `IVMRMixerBitmap`, `IVMRMixerBitmap9`
`IVMRMixerControl`, `IVMRMixerControl9`, `IVMRMonitorConfig`, `IVMRMonitorConfig9`, `IVMRSurfaceAllocator9`
`IVMRSurfaceAllocatorEx9`, `IVMRSurfaceAllocatorNotify9`, `IVMRVideoStreamControl`, `IVMRVideoStreamControl9`
`IVMRWindowlessControl`, `IVMRWindowlessControl9`, `IVPBaseNotify`, `IVPManager`, `IVPNotify`, `IVPNotify2`

#### 静态类/工具类（24）

`Audio`, `BDANodeCategory`, `DSAttrib`, `DsError`, `DsFindPin`, `DsResults`, `DsToString`, `DsUtils`
`ENCAPIClsId`, `FilterCategory`, `FindDirection`, `FormatType`, `MediaSubType`, `MediaType`, `PinCategory`
`PropertyPages`, `PropSetID`, `SourceFilters`, `Splitter`, `TAGTables`, `TimeFormat`, `TVEClsId`, `Video`
`VMRClsId`

#### CoClass（COM 实现类，`new` 后强转到接口）（110）

`ACMWrapper`, `AsyncReader`, `ATSCNetworkProvider`, `AtscPsipParser`, `AudioRecord`, `AudioRender`, `AVICo`
`AVIDec`, `AviDest`, `AVIDoc`, `AVIDraw`, `AVIMIDIRender`, `AviReader`, `AviSplitter`, `BroadcastEventService`
`CaptionsFilter`, `CaptureGraphBuilder`, `CaptureGraphBuilder2`, `CCAFilter`, `CDeviceMoniker`
`CMpegAudioCodec`, `CMpegVideoCodec`, `Colour`, `CreateDevEnum`, `DirectShowPluginControl`, `Dither`
`DMOWrapperFilter`, `DSoundRender`, `DTFilter`, `DtvCcFilter`, `DVBCNetworkProvider`, `DvbSiParser`
`DVBSNetworkProvider`, `DVBTNetworkProvider`, `DvdGraphBuilder`, `DVDNavigator`, `DVDState`, `DVMux`
`DVSplitter`, `DVVideoCodec`, `DVVideoEnc`, `EnhancedVideoRenderer`, `ETFilter`, `FGControl`, `FileSource`
`FileWriter`, `FilterGraph`, `FilterGraphNoThread`, `FilterGraphPrivateThread`, `FilterMapper`
`FilterMapper2`, `InfTee`, `InternalScriptCommandRenderer`, `Line21Decoder`, `Line21Decoder2`
`MediaPropertyBag`, `MemoryAllocator`, `MjpegDec`, `MJPGEnc`, `MMSPLITTER`, `ModexRenderer`, `MOVReader`
`MPEG1Doc`, `MPEG1Splitter`, `Mpeg2Data`, `MPEG2Demultiplexer`, `MPEG2Demultiplexer_NoClock`, `Mpeg2Stream`
`Mpeg2VideoStreamAnalyzer`, `MSTVCaptionFilter`, `NetworkProvider`, `NullRenderer`, `OverlayMixer`
`OverlayMixer2`, `ProtoFilterGraph`, `PTFilter`, `QTDec`, `QuickTimeParser`, `SAMIParser`, `SampleGrabber`
`SBE2File`, `SBE2FileScan`, `SBE2MediaTypeProfile`, `SBE2Sink`, `SectionList`, `SeekingPassThru`, `SmartTee`
`StreamBufferComposeRecording`, `StreamBufferConfig`, `StreamBufferPropertyHandler`
`StreamBufferRecordingAttributes`, `StreamBufferSink`, `StreamBufferSource`, `StreamBufferThumbnailHandler`
`SubtitlesFilter`, `SystemClock`, `TextRender`, `URLReader`, `VBISurfaces`, `VfwCapture`
`VideoMixingRenderer`, `VideoMixingRenderer9`, `VideoPortManager`, `VideoRenderer`, `VideoRendererDefault`
`VPObject`, `VPVBIObject`, `WMAsfReader`, `WMAsfWriter`, `WSTDecoder`

#### 普通类（27）

`AllocatorProperties`, `AMMediaType`, `AMSample2Properties`, `AudioStreamConfigCaps`, `BitmapInfoHeader`
`ColorKey`, `DDColorControl`, `DsDevice`, `DsGuid`, `DsInt`, `DsLong`, `DsRect`, `DsROTEntry`, `DsShort`
`DVB_EIT_FILTER_OPTIONS`, `KSMultipleItem`, `MPEG1WaveFormat`, `MPEG2Filter`, `MPEG2Filter2`, `MPEGContext`
`MPEGStreamBuffer`, `RegPinMedium`, `VideoInfoHeader`, `VideoInfoHeader2`, `VideoStreamConfigCaps`
`WaveFormatEx`, `WaveFormatExtensible`

#### 结构体（35）

`AMStreamInfo`, `ATSCFilterOptions`, `BCSDeMux`, `BitmapInfo`, `DDColorKey`, `DDPixelFormat`, `DsCAUUID`
`DSMCCFilterOptions`, `DVInfo`, `FilterInfo`, `KSTopologyConnection`, `MPEGContextUnion`, `MPEGPacketList`
`MPEGWinSock`, `NormalizedRect`, `PinInfo`, `Quality`, `VMR9AllocationInfo`, `VMR9AlphaBitmap`
`VMR9DeinterlaceCaps`, `VMR9Frequency`, `VMR9MonitorInfo`, `VMR9PresentationInfo`, `VMR9ProcAmpControl`
`VMR9ProcAmpControlRange`, `VMR9VideoDesc`, `VMR9VideoStreamInfo`, `VMRAlphaBitmap`, `VMRDeinterlaceCaps`
`VMRFrequency`, `VMRGuid`, `VMRMonitorInfo`, `VMRVideoDesc`, `VMRVideoStreamInfo`, `WSTPage`

#### 枚举（116）

`AcmMpegHeadFlags`, `AcmMpegHeadLayer`, `AcmMpegHeadMode`, `AMAudioRendererStatParam`, `AMControl`
`AMCopyProtect`, `AMExtendedSeekingCapabilities`, `AMFileSinkFlags`, `AMFilterFlags`, `AMFilterMiscFlags`
`AMGBF`, `AMGraphConfigReconnect`, `AMInterlace`, `AMIntfSearchFlags`, `AMLine21CCLevel`, `AMLine21CCService`
`AMLine21CCState`, `AMLine21DrawBGMode`, `AMOverlayFX`, `AMPinFlowControl`, `AMPropertyPin`, `AMQueryDecoder`
`AMRenderExFlags`, `AMResCtlReserveFlags`, `AMSamplePropertyFlags`, `AMSeekingSeekingCapabilities`
`AMSeekingSeekingFlags`, `AMStreamInfoFlags`, `AMStreamSelectEnableFlags`, `AMStreamSelectInfoFlags`
`AMTunerEventType`, `AMTunerModeType`, `AMTunerSignalStrength`, `AMTunerSubChannel`, `AMTVAudioEventType`
`AMVideoFlag`, `AMVP_Mode`, `AnalogVideoStandard`, `ASFWriterConfig`, `AspectRatioMode`, `CameraControlFlags`
`CameraControlProperty`, `CDef`, `CompressionCaps`, `DDColor`, `DecimationUsage`, `DecoderCap`
`DispatchFlags`, `DVDecoderResolution`, `DVEncoderFormat`, `DVEncoderResolution`, `DVEncoderVideoFormat`
`EventCode`, `ExtDeviceBase`, `ExtDeviceCaps`, `ExtDevicePort`, `ExtTransportAudio`, `ExtTransportCaps`
`ExtTransportEdit`, `ExtTransportMediaStates`, `ExtTransportModes`, `ExtTransportParameters`
`ExtTransportStatus`, `FilterState`, `InterleavingMode`, `KSPropertySupport`, `Merit`, `MixerData`
`MixerState`, `MPEG2Program`, `MPEGAudioAccuracy`, `MPEGAudioChannels`, `MPEGAudioDivider`, `MPEGAudioDual`
`MPEGContextType`, `MPEGRequestType`, `NotifyFlags`, `OABool`, `PhysicalConnectorType`, `PinConnectedStatus`
`PinDirection`, `QualityMessageType`, `RemFilterFlags`, `TunerInputType`, `TVAudioMode`, `VfwCaptureDialogs`
`VfwCompressDialogs`, `VideoControlFlags`, `VideoProcAmpFlags`, `VideoProcAmpProperty`, `VMR9AlphaBitmapFlags`
`VMR9AspectRatioMode`, `VMR9DeinterlacePrefs`, `VMR9DeinterlaceTech`, `VMR9MixerPrefs`, `VMR9Mode`
`VMR9PresentationFlags`, `VMR9ProcAmpControlFlags`, `VMR9RenderPrefs`, `VMR9SampleFormat`
`VMR9SurfaceAllocationFlags`, `VMRAspectRatioMode`, `VMRBitmap`, `VMRDeinterlacePrefs`, `VMRDeinterlaceTech`
`VMRMixerPrefs`, `VMRMode`, `VMRRenderPrefs`, `WaveMask`, `WindowState`, `WindowStyle`, `WindowStyleEx`
`WSTDrawBGMode`, `WSTLevel`, `WSTService`, `WSTState`

### A.3 扩展命名空间类型清单

#### `DirectShowLib.BDA`（165）

`AnalogAudioComponentType`, `AnalogLocator`, `AnalogRadioTuningSpace`, `AnalogTVTuningSpace`
`ATSCChannelTuneRequest`, `ATSCComponentType`, `ATSCComponentTypeFlags`, `ATSCLocator`, `ATSCTuningSpace`
`AuxInTuningSpace`, `BdaChangeState`, `BDACompFlags`, `BdaNodeDescriptor`, `BDATemplateConnection`
`BfEnTvRat_GenericAttributes`, `BinaryConvolutionCodeRate`, `CCSubstreamService`, `ChannelIDTuningSpace`
`ChannelTuneRequest`, `Component`, `ComponentCategory`, `Components`, `ComponentStatus`, `ComponentType`
`ComponentTypes`, `CreatePropBagOnRegKey`, `CXDSData`, `DigitalCableLocator`, `DigitalCableTuneRequest`
`DigitalCableTuningSpace`, `DsmccElement`, `DTFilterEncProperties`, `DTFilterTagProperties`, `DVBCLocator`
`DVBSLocator`, `DVBSTuningSpace`, `DVBSystemType`, `DVBTLocator`, `DVBTuneRequest`, `DVBTuningSpace`
`EnTvRat_GenericLevel`, `EnTvRat_System`, `ETFilterEncProperties`, `ETFilterTagProperties`, `EvalRat`
`EventID`, `FECMethod`, `GuardInterval`, `HierarchyAlpha`, `IAnalogAudioComponentType`, `IAnalogLocator`
`IAnalogRadioTuningSpace`, `IAnalogRadioTuningSpace2`, `IAnalogTVTuningSpace`, `IATSCChannelTuneRequest`
`IATSCComponentType`, `IATSCLocator`, `IATSCLocator2`, `IATSCTuningSpace`, `IAuxInTuningSpace`
`IAuxInTuningSpace2`, `IBDA_AutoDemodulate`, `IBDA_DeviceControl`, `IBDA_DigitalDemodulator`
`IBDA_EthernetFilter`, `IBDA_FrequencyFilter`, `IBDA_IPSinkControl`, `IBDA_IPSinkInfo`, `IBDA_IPV4Filter`
`IBDA_IPV6Filter`, `IBDA_LNBInfo`, `IBDA_SignalProperties`, `IBDA_SignalStatistics`, `IBDA_Topology`
`IBDAComparable`, `IBDACreateTuneRequestEx`, `IBroadcastEvent`, `IBroadcastEventEx`, `ICAT`
`ICCSubStreamFiltering`, `IChannelIDTuneRequest`, `IChannelTuneRequest`, `IComponent`, `IComponents`
`IComponentsNew`, `IComponentType`, `IComponentTypes`, `IDigitalCableLocator`, `IDigitalCableTuningSpace`
`IDigitalLocator`, `IDTFilter`, `IDTFilter2`, `IDTFilter3`, `IDTFilterConfig`, `IDVB_BAT`, `IDVB_EIT`
`IDVB_NIT`, `IDVB_SDT`, `IDVB_TOT`, `IDVBCLocator`, `IDvbLogicalChannelDescriptor`
`IDvbSatelliteDeliverySystemDescriptor`, `IDVBSLocator`, `IDVBSTuningSpace`
`IDvbTerrestrialDeliverySystemDescriptor`, `IDVBTLocator`, `IDVBTuneRequest`, `IDVBTuningSpace`
`IDVBTuningSpace2`, `IEnumComponents`, `IEnumComponentTypes`, `IEnumTuningSpaces`, `IETFilterConfig`
`IEvalRat`, `IFrequencyMap`, `IGenericDescriptor`, `ILanguageComponentType`, `ILocator`, `IMPEG2Component`
`IMPEG2ComponentType`, `IMPEG2PIDMap`, `IMPEG2TuneRequest`, `IMPEG2TuneRequestFactory`
`IMPEG2TuneRequestSupport`, `IPAT`, `IPersistTuneXml`, `IPersistTuneXmlUtility`, `IPersistTuneXmlUtility2`
`IPMT`, `ITuner`, `ITunerCap`, `ITuneRequest`, `ITuningSpace`, `ITuningSpaceContainer`, `ITuningSpaces`
`IXDSCodecConfig`, `LanguageComponentType`, `Locator`, `MediaSampleContent`, `ModulationType`, `MpeElement`
`MPEG2Component`, `MPEG2ComponentType`, `MPEG2StreamType`, `MPEG2TuneRequest`, `MPEG2TuneRequestFactory`
`MpegDateAndTime`, `MpegDuration`, `MpegHeaderBits`, `MpegHeaderVersionBits`, `MulticastMode`
`PersistTuneXmlUtility`, `PidBits`, `Polarisation`, `ProtType`, `RunningStatus`, `SpectralInversion`
`SystemTuningSpaces`, `TIFLoad`, `TransmissionMode`, `TuneRequest`, `TuningSpace`, `XDSCodec`
`XDSCodecProperties`, `XDSCodecTagProperties`

#### `DirectShowLib.DES`（55）

`AMTimeline`, `AMTimelineComp`, `AMTimelineEffect`, `AMTimelineGroup`, `AMTimelineObj`, `AMTimelineSrc`
`AMTimelineTrack`, `AMTimelineTrans`, `AudMixer`, `ColorSource`, `ConnectFDynamic`, `DESError`, `DESErrorCode`
`DESResults`, `Dexterf`, `DexterFTrackSearchFlags`, `DexterParam`, `DexterValue`, `DxtAlphaSetter`
`DxtCompositor`, `DxtJpeg`, `DxtKey`, `IAMErrorLog`, `IAMSetErrorLog`, `IAMTimeline`, `IAMTimelineComp`
`IAMTimelineEffect`, `IAMTimelineEffectable`, `IAMTimelineGroup`, `IAMTimelineObj`, `IAMTimelineSplittable`
`IAMTimelineSrc`, `IAMTimelineTrack`, `IAMTimelineTrans`, `IAMTimelineTransable`, `IAMTimelineVirtualTrack`
`IMediaDet`, `IMediaLocator`, `IPropertySetter`, `IRenderEngine`, `IRenderEngine2`, `IResize`
`ISmartRenderEngine`, `IXml2Dex`, `MediaDet`, `MediaLocator`, `PropertySetter`, `RenderEngine`, `ResizeFlags`
`SCompFmt0`, `SFNValidateFlags`, `SmartRenderEngine`, `TimelineInsertMode`, `TimelineMajorType`, `Xml2Dex`

#### `DirectShowLib.DMO`（31）

`DMOCategory`, `DMOEnumerator`, `DMOError`, `DMOInplaceProcess`, `DMOInputDataBuffer`, `DMOInputStatusFlags`
`DMOInputStreamInfo`, `DMOOutputDataBuffer`, `DMOOutputDataBufferFlags`, `DMOOutputStreamInfo`
`DMOPartialMediatype`, `DMOProcessOutput`, `DMORegisterFlags`, `DMOResults`, `DMOSetType`, `DMOUtils`
`DMOVideoOutputStream`, `IDMOVideoOutputOptimizations`, `IEnumDMO`, `IMediaBuffer`, `IMediaObject`
`IMediaObjectInPlace`, `IMediaParamInfo`, `IMediaParams`, `MediaParamTimeFormat`, `MPCaps`, `MPData`
`MPEnvelopeSegment`, `MPFlags`, `MPType`, `ParamInfo`

#### `DirectShowLib.Dvd`（48）

`AMDvdGraphFlags`, `AMDvdRenderStatus`, `AMDvdStreamFlags`, `AMOverlayNotifyFlags`, `DvdAudioAppMode`
`DvdAudioAttributes`, `DvdAudioCaps`, `DvdAudioFormat`, `DvdAudioLangExt`, `DvdCmdFlags`, `DvdDecoderCaps`
`DvdDiscSide`, `DvdDomain`, `DvdFrameRate`, `DvdHMSFTimeCode`, `DvdKaraokeAssignment`, `DvdKaraokeAttributes`
`DvdKaraokeContents`, `DvdKaraokeDownMix`, `DvdMenuAttributes`, `DvdMenuId`, `DvdMUACoeff`, `DvdMUAMixingInfo`
`DvdMultichannelAudioAttributes`, `DvdOptionFlag`, `DvdParentalLevel`, `DvdPlaybackLocation2`
`DvdPreferredDisplayMode`, `DvdRelativeButton`, `DvdSubpictureAttributes`, `DvdSubPictureCoding`
`DvdSubPictureLangExt`, `DvdSubPictureType`, `DvdTextCharSet`, `DvdTextStringType`, `DvdTimeCodeFlags`
`DvdTitleAppMode`, `DvdTitleAttributes`, `DvdVideoAttributes`, `DvdVideoCompression`, `GPRMArray`, `IDvdCmd`
`IDvdControl2`, `IDvdGraphBuilder`, `IDvdInfo2`, `IDvdState`, `SPRMArray`, `ValidUOPFlag`

#### `DirectShowLib.MultimediaStreaming`（25）

`AMAudioData`, `AMAudioStream`, `AMDirectDrawStream`, `AMMediaTypeStream`, `AMMMultiStream`, `AMMStream`
`AMMultiMediaStream`, `AMOpenModes`, `CompletionStatusFlags`, `IAMMediaStream`, `IAMMediaTypeSample`
`IAMMediaTypeStream`, `IAMMultiMediaStream`, `IAudioMediaStream`, `IMediaStream`, `IMediaStreamFilter`
`IMultiMediaStream`, `IStreamSample`, `MMSSF`, `MsError`, `MSPID`, `MsResults`, `SSUpdate`, `StreamState`
`StreamType`

#### `DirectShowLib.SBE`（33）

`CrossbarDefaultFlags`, `DVRStreamDesc`, `IEnumStreamBufferRecordingAttrib`, `ISBE2Crossbar`
`ISBE2EnumStream`, `ISBE2FileScan`, `ISBE2GlobalEvent`, `ISBE2GlobalEvent2`, `ISBE2MediaTypeProfile`
`ISBE2SpanningEvent`, `ISBE2StreamMap`, `IStreamBufferConfigure`, `IStreamBufferConfigure2`
`IStreamBufferConfigure3`, `IStreamBufferDataCounters`, `IStreamBufferInitialize`, `IStreamBufferMediaSeeking`
`IStreamBufferMediaSeeking2`, `IStreamBufferRecComp`, `IStreamBufferRecordControl`
`IStreamBufferRecordingAttribute`, `IStreamBufferSink`, `IStreamBufferSink2`, `IStreamBufferSink3`
`IStreamBufferSource`, `RecordingType`, `SBE2_StreamDesc`, `SBEEvent`, `SBEPinData`
`StreamBufferAttrDataType`, `StreamBufferAttribute`, `StreamBufferEventCode`, `StreamBufferRecording`

---

---

## 附录 B：Renderless 渲染示例（无 Airspace、无需 HWND）

> 目的：在 WPF 中把 DirectShow 视频画进普通 `Image` 控件，不使用 `HwndHost` / `WindowsFormsHost` / `IVideoWindow`，因此**没有 airspace 问题**，控件可与任意 WPF 元素混合叠加。
>
> 两条路线：
> 1. **VMR9 Renderless**：`VMR9Mode.Renderless` + 自定义 `IVMRSurfaceAllocatorEx9` / `IVMRImagePresenter9`，DirectShowLib 2.1.0 已提供全部接口。
> 2. **EVR 自定义 Presenter**：EVR 没有 Renderless 枚举，其等价做法是通过 `IMFVideoRenderer::InitializeRenderer` 注入自己的 `IMFVideoPresenter`；DirectShowLib 2.1.0 未定义相关接口，需要自行声明 COM 互操作。
>
> 两者都走同一条显示路径：**D3D9Ex 设备上的 RenderTarget 纹理（A8R8G8B8）→ 绑定为 `D3DImage` 后台缓冲 → 渲染线程 GPU `StretchRectangle` 拷贝 → UI 线程 `AddDirtyRect` 刷新**。
> 示例为 C# 7.3 / .NET Framework 4.8 语法；复用 `DSMediaElement.cs` 中的内部扩展 `GetPins` / `GetFirstPin` / `HasMediaType`（放在同一命名空间 `SpaceCG.Controls` 可直接编译），引用 `DirectShowLib 2.1.0`、`SharpDX 4.2`（`SharpDX` / `SharpDX.Direct3D9` / `SharpDX.MediaFoundation`）与 WPF（`PresentationCore` / `WindowsBase`）。

### B.0 公共基础设施：D3D9ImageTarget

一个极小的“D3D9Ex 设备 + RenderTarget + D3DImage”封装，两个示例共用。要点：

- 设备用 `DeviceEx`（D3D9Ex）创建，并带 `CreateFlags.Multithreaded | FpuPreserve`，所以渲染线程（VMR9/EVR 工作线程）可以直接 `StretchRectangle`；
- `DeviceWindowHandle` 传桌面窗口只是 D3D9 `CreateDevice` 的内部焦点窗口参数，**不是视频宿主窗口**，应用不需要提供或显示任何 HWND；
- `BindRenderTarget` 必须在 UI 线程执行（内部已做 `Dispatcher` 切换）；`PresentSurface` 任意线程可调用，脏矩形提交用 `BeginInvoke` 回到 UI 线程；
- `Device9` 是同一设备 QI 得到的 `IDirect3DDevice9` 视图：`VMR9 SetD3DDevice` 和 `DXVA2 ResetDevice` 都需要这个接口指针，直接传 `DeviceEx.NativePointer`（`IDirect3DDevice9Ex*`）是不对的。

```csharp
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SharpDX;
using D3D9 = SharpDX.Direct3D9;

namespace SpaceCG.Controls
{
    /// <summary>D3D9Ex 设备 + RenderTarget 纹理 + WPF D3DImage 绑定，供 VMR9/EVR Renderless 示例共用。</summary>
    /// <remarks>
    /// 线程安全：设备为多线程模式（<see cref="D3D9.CreateFlags.Multithreaded"/>），<see cref="PresentSurface"/> 可在任意线程调用；
    /// <see cref="BindRenderTarget"/> 与 <see cref="Dispose"/> 会切换到 UI 线程执行。构造必须在 UI 线程调用。
    /// </remarks>
    public sealed class D3D9ImageTarget : IDisposable
    {
        private static readonly D3D9.Direct3DEx Direct3D = new D3D9.Direct3DEx();

        [DllImport("user32.dll")]
        private static extern IntPtr GetDesktopWindow();

        private readonly Dispatcher _dispatcher;
        private D3D9.Texture _rtTexture;
        private bool _disposed;

        /// <summary>D3D9Ex 设备（渲染与拷贝都用它）。</summary>
        public D3D9.DeviceEx DeviceEx { get; private set; }
        /// <summary>同一设备的 IDirect3DDevice9 接口视图（VMR9 SetD3DDevice / DXVA2 ResetDevice 需要）。</summary>
        public D3D9.Device Device9 { get; private set; }
        /// <summary>可直接赋给 WPF <c>Image.Source</c> 的 D3DImage。</summary>
        public D3DImage Image { get; private set; }
        /// <summary>当前绑定到 D3DImage 的 RenderTarget Surface。</summary>
        public D3D9.Surface RenderTarget { get; private set; }
        /// <summary>当前 RenderTarget 宽度（像素）。</summary>
        public int Width { get; private set; }
        /// <summary>当前 RenderTarget 高度（像素）。</summary>
        public int Height { get; private set; }

        public D3D9ImageTarget(int adapterOrdinal = 0)
        {
            DeviceEx = CreateDevice(adapterOrdinal);
            Device9 = DeviceEx.QueryInterface<D3D9.Device>();
            Image = new D3DImage();
            _dispatcher = Image.Dispatcher;
        }

        /// <summary>获取指定适配器对应的 HMONITOR（VMR9 SetD3DDevice 用）。</summary>
        public static IntPtr GetAdapterMonitor(int adapterOrdinal)
        {
            return Direct3D.GetAdapterMonitor(adapterOrdinal);
        }

        private static D3D9.DeviceEx CreateDevice(int adapterOrdinal)
        {
            var flags = D3D9.CreateFlags.Multithreaded | D3D9.CreateFlags.FpuPreserve;
            var mode = Direct3D.GetAdapterDisplayMode(adapterOrdinal);
            var parameters = new D3D9.PresentParameters
            {
                Windowed = true,
                DeviceWindowHandle = GetDesktopWindow(),
                SwapEffect = D3D9.SwapEffect.Discard,
                PresentFlags = D3D9.PresentFlags.Video,
                PresentationInterval = D3D9.PresentInterval.Immediate,
                EnableAutoDepthStencil = false,
                BackBufferCount = 1,
                BackBufferWidth = mode.Width,
                BackBufferHeight = mode.Height,
                BackBufferFormat = mode.Format,
            };
            try
            {
                return new D3D9.DeviceEx(Direct3D, adapterOrdinal, D3D9.DeviceType.Hardware, IntPtr.Zero,
                    flags | D3D9.CreateFlags.HardwareVertexProcessing, parameters);
            }
            catch (SharpDXException)
            {
                return new D3D9.DeviceEx(Direct3D, adapterOrdinal, D3D9.DeviceType.Hardware, IntPtr.Zero,
                    flags | D3D9.CreateFlags.SoftwareVertexProcessing, parameters);
            }
        }

        /// <summary>创建（或复用）RenderTarget 纹理并绑定为 D3DImage 后台缓冲；内部会切到 UI 线程。</summary>
        public void BindRenderTarget(int width, int height)
        {
            if (width < 1 || height < 1) return;
            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.Invoke(new Action(() => BindRenderTarget(width, height)));
                return;
            }
            if (_disposed) return;
            if (RenderTarget != null && Width == width && Height == height) return;

            var texture = new D3D9.Texture(DeviceEx, width, height, 1, D3D9.Usage.RenderTarget,
                D3D9.Format.A8R8G8B8, D3D9.Pool.Default);
            var surface = texture.GetSurfaceLevel(0);

            // D3DImage 要求后台缓冲在 Lock/Unlock 之间设置
            Image.Lock();
            try { Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface.NativePointer); }
            finally { Image.Unlock(); }

            RenderTarget?.Dispose();
            _rtTexture?.Dispose();
            _rtTexture = texture;
            RenderTarget = surface;
            Width = width;
            Height = height;
        }

        /// <summary>把 sourceSurface 整幅 GPU 拷到 RenderTarget，并异步通知 UI 线程刷新 D3DImage。任意线程可调用。</summary>
        public void PresentSurface(IntPtr sourceSurface)
        {
            var rt = RenderTarget;
            if (rt == null || sourceSurface == IntPtr.Zero) return;

            // sourceSurface 为借用指针（VMR9 分配的表面或本类 Sample 表面）：
            // 先 AddRef 一次再把所有权交给 SharpDX 包装，using 结束时由包装 Release 这次引用。
            Marshal.AddRef(sourceSurface);
            using (var src = new D3D9.Surface(sourceSurface))
            {
                DeviceEx.StretchRectangle(src, rt, D3D9.TextureFilter.Linear);
            }

            int w = Width, h = Height;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!Image.IsFrontBufferAvailable) return;
                Image.Lock();
                try { Image.AddDirtyRect(new Int32Rect(0, 0, w, h)); }
                finally { Image.Unlock(); }
            }));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.Invoke(new Action(Dispose));
                return;
            }
            Image.Lock();
            try { Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero); }
            finally { Image.Unlock(); }

            RenderTarget?.Dispose();
            RenderTarget = null;
            _rtTexture?.Dispose();
            _rtTexture = null;
            Device9?.Dispose();
            Device9 = null;
            DeviceEx?.Dispose();
            DeviceEx = null;
        }
    }
}
```

### B.1 VMR9 Renderless 模式示例

原理：VMR9 设为 `VMR9Mode.Renderless` 后不创建任何窗口。VMR9 通过 `IVMRSurfaceAllocator9` 申请输出表面，拿到帧后在 `IVMRImagePresenter9.PresentImage` 把表面交给我们。我们的分配器通过 `IVMRSurfaceAllocatorNotify9.AllocateSurfaceHelper` 在**我们提供的 D3D9Ex 设备**上分配表面，所以 `lpPresInfo.lpSurf` 与 `D3D9ImageTarget.RenderTarget` 属于同一设备，`StretchRectangle` 是纯 GPU 拷贝，不需要 D3D9 跨设备共享句柄。

#### (1) 表面分配器 + 帧呈现器

```csharp
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DirectShowLib;
using D3D9 = SharpDX.Direct3D9;

namespace SpaceCG.Controls
{
    /// <summary>VMR9 Renderless 模式的表面分配器（IVMRSurfaceAllocatorEx9）与帧呈现器（IVMRImagePresenter9）。</summary>
    /// <remarks>
    /// <para>必须标记 [ComVisible(true)]：Z_TestSDX 程序集是 [assembly: ComVisible(false)]，
    /// 不加该特性 CLR 不会为此托管对象生成 CCW，VMR9 回调会失败。</para>
    /// <para>COM 回调在 VMR9 的流线程上触发，禁止直接触碰 WPF 对象；刷新统一由 <see cref="D3D9ImageTarget"/> 切回 UI 线程。</para>
    /// </remarks>
    [ComVisible(true)]
    public sealed class Vmr9RenderlessAllocator : IVMRSurfaceAllocatorEx9, IVMRImagePresenter9
    {
        private const int BufferCount = 3;

        private readonly D3D9ImageTarget _target;
        private IVMRSurfaceAllocatorNotify9 _notify;
        private IntPtr[] _surfaces;
        private int _width;
        private int _height;

        public Vmr9RenderlessAllocator(D3D9ImageTarget target)
        {
            _target = target;
        }

        // ---- IVMRSurfaceAllocator9 ----

        public int AdviseNotify(IVMRSurfaceAllocatorNotify9 lpIVMRSurfAllocNotify)
        {
            _notify = lpIVMRSurfAllocNotify; // 借用指针，不 Release；图销毁后置 null
            return 0;
        }

        public int InitializeDevice(IntPtr dwUserID, ref VMR9AllocationInfo lpAllocInfo, ref int lpNumBuffers)
        {
            // VMR9 已填入 dwWidth/dwHeight/dwFlags 等，这里补充分配策略
            lpAllocInfo.dwFlags = VMR9SurfaceAllocationFlags.None;
            lpAllocInfo.Format = (int)D3D9.Format.A8R8G8B8;
            lpAllocInfo.Pool = (int)D3D9.Pool.Default;
            lpAllocInfo.MinBuffers = BufferCount;
            lpNumBuffers = BufferCount;

            var surfaces = new IntPtr[lpNumBuffers];
            int hr = _notify.AllocateSurfaceHelper(ref lpAllocInfo, ref lpNumBuffers, surfaces);
            if (hr < 0) return hr;

            _surfaces = new IntPtr[lpNumBuffers];
            Array.Copy(surfaces, _surfaces, lpNumBuffers);
            _width = lpAllocInfo.dwWidth;
            _height = lpAllocInfo.dwHeight;

            // 表面尺寸确定后创建与 D3DImage 绑定的 RenderTarget
            _target.BindRenderTarget(_width, _height);
            return 0;
        }

        public int TerminateDevice(IntPtr dwID)
        {
            ReleaseSurfaces();
            _notify = null;
            return 0;
        }

        public int GetSurface(IntPtr dwUserID, int SurfaceIndex, int SurfaceFlags, out IntPtr lplpSurface)
        {
            if (_surfaces == null || SurfaceIndex < 0 || SurfaceIndex >= _surfaces.Length)
            {
                lplpSurface = IntPtr.Zero;
                return unchecked((int)0x80070057); // E_INVALIDARG
            }
            // 返回前 AddRef 一次；VMR9 用完后会 Release
            Marshal.AddRef(_surfaces[SurfaceIndex]);
            lplpSurface = _surfaces[SurfaceIndex];
            return 0;
        }

        public int GetSurfaceEx(IntPtr dwUserID, int SurfaceIndex, int SurfaceFlags,
            out IntPtr lplpSurface, ref DsRect lprcDst)
        {
            lprcDst.left = 0;
            lprcDst.top = 0;
            lprcDst.right = _width;
            lprcDst.bottom = _height;
            return GetSurface(dwUserID, SurfaceIndex, SurfaceFlags, out lplpSurface);
        }

        // ---- IVMRImagePresenter9 ----

        public int StartPresenting(IntPtr dwUserID) { return 0; }
        public int StopPresenting(IntPtr dwUserID) { return 0; }

        public int PresentImage(IntPtr dwUserID, ref VMR9PresentationInfo lpPresInfo)
        {
            if (lpPresInfo.lpSurf == IntPtr.Zero) return 0;
            _target.PresentSurface(lpPresInfo.lpSurf); // GPU 拷贝到 RenderTarget + 异步刷新 D3DImage
            return 0;
        }

        // ---- 本地释放（非 COM 方法） ----

        private void ReleaseSurfaces()
        {
            var surfaces = _surfaces;
            _surfaces = null;
            if (surfaces == null) return;
            for (int i = 0; i < surfaces.Length; i++)
            {
                if (surfaces[i] != IntPtr.Zero) Marshal.Release(surfaces[i]);
            }
        }

        /// <summary>释放分配器持有的表面；宿主 Dispose 时调用。幂等。</summary>
        public void Dispose()
        {
            ReleaseSurfaces();
            _notify = null;
        }
    }
}
```

#### (2) 图构建与宿主

```csharp
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using DirectShowLib;

namespace SpaceCG.Controls
{
    /// <summary>VMR9 Renderless 播放宿主：构建 FilterGraph，把 VMR9 输出接到 <see cref="Vmr9RenderlessHost.ImageSource"/>。</summary>
    /// <remarks>构造与 Dispose 应在 UI 线程调用；Open 里的 Pin 连接会在 UI 线程同步触发 InitializeDevice。</remarks>
    public sealed class Vmr9RenderlessHost : IDisposable
    {
        private readonly D3D9ImageTarget _target = new D3D9ImageTarget();
        private FilterGraph _graphObj;
        private IBaseFilter _source;
        private IBaseFilter _vmr;
        private IVMRSurfaceAllocatorNotify9 _notify;
        private Vmr9RenderlessAllocator _allocator;
        private IMediaControl _control;

        /// <summary>赋给 WPF <c>Image.Source</c> 的 D3DImage（与 VMR9 输出同分辨率）。</summary>
        public ImageSource ImageSource => _target.Image;

        public void Open(string filePath)
        {
            if (!File.Exists(filePath)) throw new FileNotFoundException("媒体文件不存在", filePath);

            _graphObj = new FilterGraph();
            var graph = (IGraphBuilder)_graphObj;

            DsError.ThrowExceptionForHR(graph.AddSourceFilter(filePath, "Source", out _source));

            _allocator = new Vmr9RenderlessAllocator(_target);
            _vmr = (IBaseFilter)new VideoMixingRenderer9();
            DsError.ThrowExceptionForHR(graph.AddFilter(_vmr, "VMR9"));

            // 1) 打开 Renderless 模式；2) 交出自己的分配器与 D3D9 设备
            var config = (IVMRFilterConfig9)_vmr;
            DsError.ThrowExceptionForHR(config.SetRenderingMode(VMR9Mode.Renderless));
            DsError.ThrowExceptionForHR(config.SetNumberOfStreams(1));

            _notify = (IVMRSurfaceAllocatorNotify9)_vmr;
            DsError.ThrowExceptionForHR(_notify.AdviseSurfaceAllocator(IntPtr.Zero, _allocator));
            DsError.ThrowExceptionForHR(_notify.SetD3DDevice(
                _target.Device9.NativePointer, D3D9ImageTarget.GetAdapterMonitor(0)));

            ConnectSource(graph);

            _control = (IMediaControl)_graphObj;
            DsError.ThrowExceptionForHR(_control.Run());
        }

        private void ConnectSource(IGraphBuilder graph)
        {
            IPin inputPin = _vmr.GetFirstPin(PinDirection.Input);
            try
            {
                foreach (IPin pin in _source.GetPins(PinDirection.Output))
                {
                    try
                    {
                        if (pin.HasMediaType(MediaType.Video))
                            DsError.ThrowExceptionForHR(graph.Connect(pin, inputPin));
                        else
                            graph.Render(pin); // 音频等非视频流交给默认渲染器（如 DirectSound）
                    }
                    catch (COMException ex)
                    {
                        Trace.WriteLine("连接 Pin 失败：" + ex.Message);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(pin);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(inputPin);
            }
        }

        public void Dispose()
        {
            try { _control?.Stop(); } catch (COMException) { }

            if (_notify != null && _allocator != null)
            {
                try { _notify.AdviseSurfaceAllocator(IntPtr.Zero, null); } catch (COMException) { }
                _notify = null;
            }
            // FilterGraph 的 RCW 与其 QI 出的接口共享，只释放一次（_vmr / _source 是独立 COM 对象）
            if (_vmr != null) { Marshal.ReleaseComObject(_vmr); _vmr = null; }
            if (_source != null) { Marshal.ReleaseComObject(_source); _source = null; }
            if (_graphObj != null) { Marshal.ReleaseComObject(_graphObj); _graphObj = null; }

            _allocator?.Dispose();
            _allocator = null;
            _target.Dispose();
        }
    }
}
```

使用方式：

```csharp
// XAML: <Image x:Name="VideoImage" Stretch="Uniform" />
var host = new Vmr9RenderlessHost();
VideoImage.Source = host.ImageSource;
host.Open(@"D:\Videos\test.mp4");
// 窗口关闭 / Unloaded：
host.Dispose();
```

注意事项：

- `SetD3DDevice` 传入的是 `IDirect3DDevice9*`（`_target.Device9.NativePointer`），不是 `DeviceEx.NativePointer`（`IDirect3DDevice9Ex*` 与 `IDirect3DDevice9` 是不同的接口指针）。
- `GetSurface` 返回前必须 `AddRef`（VMR9 用完会 Release）；`AllocateSurfaceHelper` 分配的表面在 `TerminateDevice` 里逐个 `Marshal.Release`。
- `[ComVisible(true)]` 不可省略（程序集级是 `ComVisible(false)`）；`Vmr9RenderlessAllocator` 实例必须保持存活（放在宿主字段里），否则 CCW 被 GC 后 VMR9 会调到无效对象。
- `IMediaControl.Run()` 在 WPF 中不要配合 `IMediaEvent.WaitForCompletion` 阻塞 UI 线程；事件循环写法见 [7.2 事件循环（窗口消息通知，WPF 版）](#72-事件循环窗口消息通知wpf-版)。
- 若视频分辨率变化（极少数文件），VMR9 会重新调用 `InitializeDevice`，`BindRenderTarget` 会自动重建纹理。

### B.2 EVR 自定义 Presenter（Renderless）示例

> **先纠正一个常见误解**：EVR 没有 `VMR9Mode.Renderless` 这样的枚举。EVR 的“无窗口自绘”等价方式是**自定义 Presenter**：通过 `IMFVideoRenderer::InitializeRenderer(null, 你的IMFVideoPresenter)` 把标准 EVR mixer 的输出帧接管过来，由自己渲染到 D3D9Ex 表面。这就是 WPF 中 EVR 无 HWND 渲染的唯一原生路径。
>
> DirectShowLib 2.1.0 只提供了 `EnhancedVideoRenderer` 协类和 `IMFGetService`，**没有** `IMFVideoPresenter` / `IMFVideoRenderer` / `IMFTopologyServiceLookup*` / `IMFVideoDeviceID` 等接口定义，所以下面先给出最小互操作声明（GUID 与 vtable 顺序取自 Windows SDK `evr.h` / `mfidl.h`）。

流程要点：

1. 创建 EVR 滤波器 → 加入图 → `IMFVideoRenderer.InitializeRenderer` 注入我们的 Presenter；
2. EVR 调 `IMFTopologyServiceLookupClient.InitServicePointers`，我们通过 `LookupService(MR_VIDEO_MIXER_SERVICE, IID_IMFTransform)` 拿到标准 mixer；
3. 标准 mixer 通过 Presenter 的 `IMFGetService(MR_VIDEO_ACCELERATION_SERVICE, IID_IDirect3DDeviceManager9)` 获取 D3D 设备管理器（`DXVA2CreateDirect3DDeviceManager9` 创建 + `ResetDevice` 绑定设备）；
4. EVR 发 `INVALIDATEMEDIATYPE` 时，从 mixer 的可用输出类型里选 RGB32/ARGB32，`SetOutputType` 并建立 3 个自建 RenderTarget 表面 + `MFCreateVideoSampleFromSurface` 样本池；
5. EVR 发 `PROCESSINPUTNOTIFY` 时，`IMFTransform.ProcessOutput` 把帧写到样本表面 → `StretchRectangle` 拷到 `D3DImage` 的 RenderTarget → UI 线程 `AddDirtyRect`。

#### (1) 互操作声明

```csharp
using System;
using System.Runtime.InteropServices;

namespace SpaceCG.Controls
{
    public enum EvrServiceLookupType
    {
        Upstream = 0,
        UpstreamDirect = 1,
        Downstream = 2,
        DownstreamDirect = 3,
        All = 4,
        Global = 5,
    }

    public enum EvrVpMessage
    {
        Flush = 0,
        InvalidateMediaType = 1,
        ProcessInputNotify = 2,
        BeginStreaming = 3,
        EndStreaming = 4,
        EndOfStream = 5,
        Step = 6,
        CancelStep = 7,
    }

    /// <summary>EVR Presenter 接口（继承自 IMFClockStateSink，前 5 个方法为基接口 vtable 槽位，顺序不可调整）。</summary>
    [ComVisible(true), ComImport, Guid("29AFF080-182A-4a5d-AF3B-448F3A6346CB"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFVideoPresenter
    {
        [PreserveSig] int OnClockStart(long hnsSystemTime, long llClockStartOffset);
        [PreserveSig] int OnClockStop(long hnsSystemTime);
        [PreserveSig] int OnClockPause(long hnsSystemTime);
        [PreserveSig] int OnClockRestart(long hnsSystemTime);
        [PreserveSig] int OnClockSetRate(long hnsSystemTime, float flRate);
        [PreserveSig] int ProcessMessage(EvrVpMessage message, IntPtr ulParam);
        [PreserveSig] int GetCurrentMediaType(out IntPtr ppMediaType);
    }

    [ComVisible(true), ComImport, Guid("A38D9567-5A9C-4f3c-B293-8EB415B279BA"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFVideoDeviceID
    {
        [PreserveSig] int GetDeviceID(out Guid deviceID);
    }

    [ComVisible(true), ComImport, Guid("fa993889-4383-415a-a930-dd472a8cf6f7"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFTopologyServiceLookup
    {
        [PreserveSig] int LookupService(
            EvrServiceLookupType lookupType, int dwIndex,
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid service,
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            IntPtr ppvObjects, ref int pnObjects);
    }

    [ComVisible(true), ComImport, Guid("fa99388a-4383-415a-a930-dd472a8cf6f7"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFTopologyServiceLookupClient
    {
        [PreserveSig] int InitServicePointers(IMFTopologyServiceLookup pLookup);
        [PreserveSig] int ReleaseServicePointers();
    }

    /// <summary>与 DirectShowLib.IMFGetService 同 IID，但用 IntPtr 返回接口指针以精确保留 HRESULT。</summary>
    [ComVisible(true), ComImport, Guid("FA993888-4383-415A-A930-DD472A8CF6F7"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFGetServiceEvr
    {
        [PreserveSig] int GetService(
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid service,
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            out IntPtr ppvObject);
    }

    [ComVisible(true), ComImport, Guid("DFDFD197-A9CA-43d8-B341-6AF3503792CD"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFVideoRenderer
    {
        [PreserveSig] int InitializeRenderer(IntPtr pVideoMixer, IMFVideoPresenter pVideoPresenter);
    }

    /// <summary>DXVA2 设备管理器（仅声明示例用到的第一个方法 ResetDevice）。</summary>
    [ComVisible(true), ComImport, Guid("a0cade0f-06d5-4cf4-a1c7-f3cdd725aa75"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDirect3DDeviceManager9
    {
        [PreserveSig] int ResetDevice(IntPtr pDevice, uint resetToken);
    }

    internal static class EvrGuids
    {
        public static readonly Guid IID_IDirect3DDevice9 = new Guid("d0223b96-bf7a-43fd-92bd-a43b0d82b9eb");
        public static readonly Guid IID_IMFTransform = new Guid("bf94c121-5b05-4e6f-8000-ba598961414d");
        public static readonly Guid IID_IMediaEventSink = new Guid("56a868a2-0ad4-11ce-b03a-0020af0ba770");
        public static readonly Guid IID_IMFVideoMediaType = new Guid("b99f381f-a8f9-47a2-a5af-ca3a225a3890");
        public static readonly Guid IID_IDirect3DDeviceManager9 = new Guid("a0cade0f-06d5-4cf4-a1c7-f3cdd725aa75");

        public static readonly Guid MR_VIDEO_MIXER_SERVICE = new Guid("073cd2fc-6cf4-40b7-8859-e89552c841f8");
        public static readonly Guid MR_VIDEO_RENDER_SERVICE = new Guid("1092a86c-ab1a-459a-a336-831fbc4d11ff");
        public static readonly Guid MR_VIDEO_ACCELERATION_SERVICE = new Guid("efef5175-5c7d-4ce2-bbbd-34ff8bca6554");

        public static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_ARGB32 = new Guid("00000015-0000-0010-8000-00AA00389B71");
    }

    internal static class EvrNative
    {
        [DllImport("dxva2.dll", ExactSpelling = true)]
        internal static extern int DXVA2CreateDirect3DDeviceManager9(out uint pResetToken, out IntPtr ppDeviceManager);

        // MFCreateVideoSampleFromSurface 由 evr.dll 导出（不是 mfplat.dll / mf.dll）
        [DllImport("evr.dll", ExactSpelling = true)]
        internal static extern int MFCreateVideoSampleFromSurface(IntPtr pUnkSurface, out IntPtr ppSample);
    }
}
```

#### (2) 自定义 Presenter

```csharp
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DirectShowLib;
using SharpDX;
using MF = SharpDX.MediaFoundation;
using D3D9 = SharpDX.Direct3D9;

namespace SpaceCG.Controls
{
    /// <summary>EVR 自定义 Presenter：接管标准 EVR mixer 的输出帧，GPU 拷贝到 D3DImage 后台缓冲。</summary>
    /// <remarks>
    /// <para>必须 [ComVisible(true)]；实例必须由宿主强引用保活（CCW 生命周期）。</para>
    /// <para>教学精简版：未实现按 PTS 的时钟调度/排队（FrameStep、IMFRateSupport、设备丢失恢复）——
    /// 每次 PROCESSINPUTNOTIFY 抽一帧立即显示。生产环境建议参考 Windows SDK 的 EVRPresenter 样例补齐这些部分。</para>
    /// </remarks>
    [ComVisible(true)]
    public sealed class EvrCustomPresenter :
        IMFVideoDeviceID, IMFTopologyServiceLookupClient, IMFGetServiceEvr, IMFVideoPresenter
    {
        private const int S_OK = 0;
        private const int E_FAIL = unchecked((int)0x80004005);
        private const int E_NOINTERFACE = unchecked((int)0x80004002);
        private const int E_INVALIDARG = unchecked((int)0x80070057);
        private const int SampleCount = 3;

        private readonly D3D9ImageTarget _target;
        private readonly object _sync = new object();
        private readonly Queue<int> _freeIndices = new Queue<int>();
        private readonly List<MF.Sample> _samples = new List<MF.Sample>();
        private readonly List<D3D9.Surface> _surfaces = new List<D3D9.Surface>();
        private readonly List<D3D9.Texture> _textures = new List<D3D9.Texture>();

        private MF.Transform _mixer;
        private MF.MediaType _mediaType;
        private IMediaEventSink _eventSink;
        private IDirect3DDeviceManager9 _deviceManager;
        private IntPtr _deviceManagerPtr;
        private bool _shutdown;

        public EvrCustomPresenter(D3D9ImageTarget target)
        {
            _target = target;
        }

        /// <summary>由宿主注入设备管理器（RCW 与原生指针均归宿主所有，Presenter 不释放）。</summary>
        public void SetDeviceManager(IDirect3DDeviceManager9 deviceManager, IntPtr deviceManagerPtr)
        {
            _deviceManager = deviceManager;
            _deviceManagerPtr = deviceManagerPtr;
        }

        // ---- IMFVideoDeviceID ----

        public int GetDeviceID(out Guid deviceID)
        {
            deviceID = EvrGuids.IID_IDirect3DDevice9; // 与标准 mixer 使用相同的 D3D9 技术
            return S_OK;
        }

        // ---- IMFTopologyServiceLookupClient ----

        public int InitServicePointers(IMFTopologyServiceLookup pLookup)
        {
            if (pLookup == null) return E_INVALIDARG;

            lock (_sync)
            {
                _shutdown = false;

                IntPtr mixerPtr = Lookup(pLookup, EvrGuids.MR_VIDEO_MIXER_SERVICE, EvrGuids.IID_IMFTransform);
                if (mixerPtr == IntPtr.Zero) return E_FAIL;
                _mixer = new MF.Transform(mixerPtr); // SharpDX 包装接管该引用

                // 事件接收器：用于发送 EC_COMPLETE；拿不到不影响出帧
                IntPtr sinkPtr = Lookup(pLookup, EvrGuids.MR_VIDEO_RENDER_SERVICE, EvrGuids.IID_IMediaEventSink);
                if (sinkPtr != IntPtr.Zero)
                {
                    _eventSink = (IMediaEventSink)Marshal.GetObjectForIUnknown(sinkPtr);
                    Marshal.Release(sinkPtr); // GetObjectForIUnknown 已 AddRef
                }
            }
            return S_OK;
        }

        public int ReleaseServicePointers()
        {
            lock (_sync)
            {
                _shutdown = true;
                ReleaseVideoSamples();
                _mediaType?.Dispose();
                _mediaType = null;
                _mixer?.Dispose();
                _mixer = null;
                if (_eventSink != null)
                {
                    Marshal.ReleaseComObject(_eventSink);
                    _eventSink = null;
                }
            }
            return S_OK;
        }

        // ---- IMFGetService：标准 mixer 通过这里拿到 D3D 设备管理器 ----

        public int GetService(Guid service, Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (service == EvrGuids.MR_VIDEO_ACCELERATION_SERVICE &&
                riid == EvrGuids.IID_IDirect3DDeviceManager9 &&
                _deviceManagerPtr != IntPtr.Zero)
            {
                Marshal.AddRef(_deviceManagerPtr);
                ppvObject = _deviceManagerPtr;
                return S_OK;
            }
            return E_NOINTERFACE;
        }

        // ---- IMFClockStateSink 部分（简化：不做状态调度） ----

        public int OnClockStart(long hnsSystemTime, long llClockStartOffset) { return S_OK; }
        public int OnClockStop(long hnsSystemTime) { return S_OK; }
        public int OnClockPause(long hnsSystemTime) { return S_OK; }
        public int OnClockRestart(long hnsSystemTime) { return S_OK; }
        public int OnClockSetRate(long hnsSystemTime, float flRate) { return S_OK; }

        // ---- IMFVideoPresenter ----

        public int ProcessMessage(EvrVpMessage message, IntPtr ulParam)
        {
            lock (_sync)
            {
                if (_shutdown) return E_FAIL;
                switch (message)
                {
                    case EvrVpMessage.InvalidateMediaType:
                        return NegotiateMediaType();

                    case EvrVpMessage.ProcessInputNotify:
                        ProcessOutputAvailable();
                        return S_OK;

                    case EvrVpMessage.Flush:
                        return S_OK; // 本示例每次 ProcessOutput 后立即归还样本，没有待调度帧

                    case EvrVpMessage.EndOfStream:
                        ProcessOutputAvailable(); // 尽量抽干剩余帧
                        if (_eventSink != null)
                            _eventSink.Notify(EventCode.Complete, IntPtr.Zero, IntPtr.Zero);
                        return S_OK;

                    default:
                        return S_OK; // Step / CancelStep / BeginStreaming / EndStreaming 等简化忽略
                }
            }
        }

        public int GetCurrentMediaType(out IntPtr ppMediaType)
        {
            ppMediaType = IntPtr.Zero;
            if (_mediaType == null) return E_FAIL;

            // 优先返回 IMFVideoMediaType；对象不支持时退回 IMFMediaType 指针（同一 CCW）
            Guid iid = EvrGuids.IID_IMFVideoMediaType;
            if (Marshal.QueryInterface(_mediaType.NativePointer, ref iid, out IntPtr videoType) >= 0)
            {
                ppMediaType = videoType;
                return S_OK;
            }
            Marshal.AddRef(_mediaType.NativePointer);
            ppMediaType = _mediaType.NativePointer;
            return S_OK;
        }

        // ---- 内部实现 ----

        private static IntPtr Lookup(IMFTopologyServiceLookup lookup, Guid service, Guid iid)
        {
            IntPtr buffer = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                Marshal.WriteIntPtr(buffer, IntPtr.Zero);
                int count = 1;
                int hr = lookup.LookupService(EvrServiceLookupType.Global, 0, service, iid, buffer, ref count);
                if (hr < 0 || count < 1) return IntPtr.Zero;
                return Marshal.ReadIntPtr(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>与 mixer 协商输出类型：选 RGB32/ARGB32，设置输出类型并重建样本池。</summary>
        private int NegotiateMediaType()
        {
            if (_mixer == null) return E_FAIL;

            int index = 0;
            while (_mixer.TryGetOutputAvailableType(0, index++, out MF.MediaType candidate))
            {
                Guid subtype = candidate.Get(MF.MediaTypeAttributeKeys.Subtype);
                if (subtype == EvrGuids.MFVideoFormat_RGB32 || subtype == EvrGuids.MFVideoFormat_ARGB32)
                {
                    _mixer.SetOutputType(0, candidate, 0);

                    _mediaType?.Dispose();
                    _mediaType = candidate;

                    long frameSize = candidate.Get(MF.MediaTypeAttributeKeys.FrameSize);
                    int width = (int)(frameSize >> 32);       // 高 32 位 = 宽
                    int height = (int)(frameSize & 0xFFFFFFFFL); // 低 32 位 = 高

                    ReleaseVideoSamples();
                    CreateVideoSamples(width, height);
                    _target.BindRenderTarget(width, height);
                    return S_OK;
                }
                candidate.Dispose();
            }
            return E_FAIL;
        }

        private void CreateVideoSamples(int width, int height)
        {
            for (int i = 0; i < SampleCount; i++)
            {
                var texture = new D3D9.Texture(_target.DeviceEx, width, height, 1,
                    D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default);
                var surface = texture.GetSurfaceLevel(0);

                int hr = EvrNative.MFCreateVideoSampleFromSurface(surface.NativePointer, out IntPtr samplePtr);
                if (hr < 0)
                {
                    surface.Dispose();
                    texture.Dispose();
                    throw new COMException("MFCreateVideoSampleFromSurface 失败", hr);
                }

                _textures.Add(texture);
                _surfaces.Add(surface);
                _samples.Add(new MF.Sample(samplePtr));
                _freeIndices.Enqueue(i);
            }
        }

        private void ReleaseVideoSamples()
        {
            // 先释放引用表面的样本，再释放表面与纹理
            for (int i = 0; i < _samples.Count; i++) _samples[i].Dispose();
            for (int i = 0; i < _surfaces.Count; i++) _surfaces[i].Dispose();
            for (int i = 0; i < _textures.Count; i++) _textures[i].Dispose();
            _samples.Clear();
            _surfaces.Clear();
            _textures.Clear();
            _freeIndices.Clear();
        }

        private void ProcessOutputAvailable()
        {
            if (_mixer == null || _mediaType == null) return;

            while (_freeIndices.Count > 0)
            {
                int idx = _freeIndices.Dequeue();
                bool gotFrame = false;
                try
                {
                    var buffers = new[]
                    {
                        new MF.TOutputDataBuffer { DwStreamID = 0, PSample = _samples[idx] }
                    };
                    gotFrame = _mixer.ProcessOutput(MF.TransformProcessOutputFlags.None, buffers,
                        out MF.TransformProcessOutputStatus status);
                }
                catch (SharpDXException)
                {
                    // 常见：MF_E_TRANSFORM_NEED_MORE_INPUT（当前无新帧）等
                }

                if (!gotFrame)
                {
                    _freeIndices.Enqueue(idx);
                    break;
                }

                _target.PresentSurface(_surfaces[idx].NativePointer);
                _freeIndices.Enqueue(idx);
                break; // 简化：每次通知只取一帧；完整实现按 PTS 排队调度
            }
        }

        /// <summary>释放 Presenter 持有的非显示资源；宿主在释放图之后调用（UI 线程）。</summary>
        public void Dispose()
        {
            lock (_sync)
            {
                _shutdown = true;
                ReleaseVideoSamples();
                _mediaType?.Dispose();
                _mediaType = null;
                _mixer?.Dispose();
                _mixer = null;
                if (_eventSink != null)
                {
                    Marshal.ReleaseComObject(_eventSink);
                    _eventSink = null;
                }
            }
        }
    }
}
```

#### (3) EVR 宿主与使用

```csharp
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using DirectShowLib;

namespace SpaceCG.Controls
{
    /// <summary>EVR 自定义 Presenter 播放宿主：无 HWND、无 airspace，输出接到 <see cref="ImageSource"/>。</summary>
    public sealed class EvrRenderlessHost : IDisposable
    {
        private readonly D3D9ImageTarget _target = new D3D9ImageTarget();
        private readonly EvrCustomPresenter _presenter;

        private IDirect3DDeviceManager9 _deviceManager;
        private IntPtr _deviceManagerPtr;
        private FilterGraph _graphObj;
        private IBaseFilter _source;
        private IBaseFilter _evr;
        private IMediaControl _control;

        /// <summary>赋给 WPF <c>Image.Source</c> 的 D3DImage。</summary>
        public ImageSource ImageSource => _target.Image;

        public EvrRenderlessHost()
        {
            _presenter = new EvrCustomPresenter(_target);

            // DXVA2 设备管理器：标准 EVR mixer 必须通过 IMFGetService(MR_VIDEO_ACCELERATION_SERVICE) 拿到它
            int hr = EvrNative.DXVA2CreateDirect3DDeviceManager9(out uint resetToken, out _deviceManagerPtr);
            DsError.ThrowExceptionForHR(hr);
            _deviceManager = (IDirect3DDeviceManager9)Marshal.GetObjectForIUnknown(_deviceManagerPtr);
            DsError.ThrowExceptionForHR(_deviceManager.ResetDevice(_target.Device9.NativePointer, resetToken));

            _presenter.SetDeviceManager(_deviceManager, _deviceManagerPtr);
        }

        public void Open(string filePath)
        {
            if (!File.Exists(filePath)) throw new FileNotFoundException("媒体文件不存在", filePath);

            _graphObj = new FilterGraph();
            var graph = (IGraphBuilder)_graphObj;

            DsError.ThrowExceptionForHR(graph.AddSourceFilter(filePath, "Source", out _source));

            _evr = (IBaseFilter)new EnhancedVideoRenderer();
            DsError.ThrowExceptionForHR(graph.AddFilter(_evr, "EVR"));

            // 必须在连接 Pin 之前注入自定义 Presenter（pVideoMixer 传 null 表示使用标准 EVR mixer）
            DsError.ThrowExceptionForHR(((IMFVideoRenderer)_evr).InitializeRenderer(IntPtr.Zero, _presenter));

            ConnectSource(graph);

            _control = (IMediaControl)_graphObj;
            DsError.ThrowExceptionForHR(_control.Run());
        }

        private void ConnectSource(IGraphBuilder graph)
        {
            IPin inputPin = _evr.GetFirstPin(PinDirection.Input);
            try
            {
                foreach (IPin pin in _source.GetPins(PinDirection.Output))
                {
                    try
                    {
                        if (pin.HasMediaType(MediaType.Video))
                            DsError.ThrowExceptionForHR(graph.Connect(pin, inputPin));
                        else
                            graph.Render(pin);
                    }
                    catch (COMException ex)
                    {
                        Trace.WriteLine("连接 Pin 失败：" + ex.Message);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(pin);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(inputPin);
            }
        }

        public void Dispose()
        {
            try { _control?.Stop(); } catch (COMException) { }

            if (_evr != null) { Marshal.ReleaseComObject(_evr); _evr = null; }
            if (_source != null) { Marshal.ReleaseComObject(_source); _source = null; }
            if (_graphObj != null) { Marshal.ReleaseComObject(_graphObj); _graphObj = null; }

            _presenter.Dispose();

            if (_deviceManager != null)
            {
                Marshal.ReleaseComObject(_deviceManager);
                _deviceManager = null;
            }
            if (_deviceManagerPtr != IntPtr.Zero)
            {
                Marshal.Release(_deviceManagerPtr);
                _deviceManagerPtr = IntPtr.Zero;
            }
            _target.Dispose();
        }
    }
}
```

使用方式与 VMR9 完全一致：

```csharp
// XAML: <Image x:Name="VideoImage" Stretch="Uniform" />
var host = new EvrRenderlessHost();
VideoImage.Source = host.ImageSource;
host.Open(@"D:\Videos\test.mp4");
// 关闭 / Unloaded：
host.Dispose();
```

注意事项：

- **接口声明的 vtable 顺序必须与 SDK 头文件完全一致**：`IMFVideoPresenter` 继承 `IMFClockStateSink`，前 5 个方法（`OnClockStart/Stop/Pause/Restart/SetRate`）不能少、不能乱序；`IMFGetService` 与 DirectShowLib 里的 `IMFGetService` 是同一个 IID（不能同时实现两份，否则 CCW 冲突），这里用自己的声明以便返回 `IntPtr` 精确控制 `E_NOINTERFACE`。
- **设备管理器必须给 mixer**：省略 `IMFGetService → IDirect3DDeviceManager9` 会让标准 mixer 初始化失败（画面黑/图构建失败）；`ResetDevice` 传入的必须是 `IDirect3DDevice9*`（`Device9.NativePointer`）。
- **`MFCreateVideoSampleFromSurface` 在 `evr.dll`**，不是 `mf.dll`/`mfplat.dll`，P/Invoke 的 DLL 名写错会在运行时 `DllNotFoundException`/`EntryPointNotFoundException`。
- **标准 mixer 的 D3D 表面通过样本池提供**：`SetOutputType` 用的是从 `GetOutputAvailableType` 取到的 `MediaType`；如果实际项目需要支持 NV12/DXVA 硬解，可在可用类型中优先选 `MFVideoFormat_NV12` 并创建 `D3D9.Format.NV12` 表面（当前示例统一选 RGB32/ARGB32 + `A8R8G8B8` 表面保证兼容性最好）。
- 本例是**教学精简版**：没有实现 `PresentationClock` 的 PTS 调度队列、`IMFTrackedSample` 回收、`IMFRateSupport` 倍速、`STEP/CANCELSTEP` 帧步进、设备丢失（`DXVA2_E_NEW_VIDEO_DEVICE`）恢复，因此连续帧会“来一帧出一帧”；若要精确音画同步/倍速/逐帧，请参考 Windows SDK 的 **EVRPresenter** 样例补齐（或者直接使用 Media Foundation 的 `IMFMediaEngine` / `MediaPlayer`，微软已把 EVR 标注为 legacy）。
- EVR 与 VMR9 一样，**Renderless 场景下仍然需要 UI 线程创建/销毁 D3DImage 绑定**；`PresentSurface` 中的 `StretchRectangle` 在 EVR 工作线程执行，依赖 `DeviceEx` 的 `CreateFlags.Multithreaded`。

---

*最后更新：2026-12-31*
