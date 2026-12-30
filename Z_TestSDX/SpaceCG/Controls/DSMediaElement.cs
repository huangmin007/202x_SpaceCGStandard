using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using DirectShowLib;
using SharpDX;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 DirectShow 
    /// </summary>
    public sealed class DSMediaElement : MFMediaElement
    {
        private FilterGraph _filterGraph;
        private SampleGrabber _sampleGrabber;

        private IGraphBuilder _graphBuilder;

        protected override void OnLoaded(RoutedEventArgs e)
        {
            if (DesignerProperties.GetIsInDesignMode(this)) return;

            base.OnLoaded(e);
            OpenMediaSource();
        }
        protected override void OnUnloaded(RoutedEventArgs e)
        {

            if (_filterGraph != null) { Marshal.ReleaseComObject(_filterGraph); _filterGraph = null; }
            if (_sampleGrabber != null) { Marshal.ReleaseComObject(_sampleGrabber); _sampleGrabber = null; }

            base.OnUnloaded(e);
        }

        protected override void OpenMediaSource()
        {
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString)) return;
            if (!MFSource.IsFile) return;

            var filePath = Path.GetFullPath(MFSource.LocalPath);
            if (!File.Exists(filePath))
            {
                return;
            }

            _filterGraph = new FilterGraph();
            _graphBuilder = _filterGraph as IGraphBuilder;
            if (_graphBuilder is IMediaControl control)
            {
                Trace.WriteLine($"Control:{control}");
            }

            var hr = _graphBuilder.AddSourceFilter(filePath, "Source", out IBaseFilter baseFilter);
            DsError.ThrowExceptionForHR(hr);

            var videoPins = new List<IPin>();
            var audioPins = new List<IPin>();
            var outputPins = baseFilter.GetPins(PinDirection.Output);
            foreach (var pin in outputPins)
            {
                var hasVideo = pin.HasMediaType(MediaType.Video);
                var hasAudio = pin.HasMediaType(MediaType.Audio);

                if (hasVideo) videoPins.Add(pin);
                else if (hasAudio) audioPins.Add(pin);
                else pin.Dispose();
            }

            HasVideo = videoPins.Count > 0;
            HasAudio = audioPins.Count > 0;
            if (!HasVideo)
            {
                throw new Exception("未找到视频流");
            }

            // 视频链路：VideoPin -> SampleGrabber(ARGB32/RGB32) -> NullRenderer
            _sampleGrabber = new SampleGrabber();
            //var grabberF = _sampleGrabber as IBaseFilter;
            if(_sampleGrabber is IBaseFilter grabberF)
            {
                hr = _graphBuilder.AddFilter(grabberF, "SampleGrabber");
                DsError.ThrowExceptionForHR(hr);
            }
            

            //var _grabber = _sampleGrabber as ISampleGrabber;
            //var grabberIn = grabberF.GetFirstPin(PinDirection.Input);

        }

        protected override void UpdateDesignModePreview()
        {
            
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

        public static void Dispose(this IPin pin)
        {
            if (pin == null) return;
            Marshal.ReleaseComObject(pin);
        }
        public static void Dispose(this IUnknown unknown)
        {
            if (unknown == null) return;
            Marshal.ReleaseComObject(unknown);
        }
    }
}
