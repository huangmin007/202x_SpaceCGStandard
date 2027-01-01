using System;
using SharpDX.MediaFoundation;
using SpaceCG.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows;
using System.IO;
using SharpDX.Direct3D9;
using SharpDX.DXGI;
using SharpDX;
using System.Diagnostics;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.Win32;
using System.Text;
using System.Runtime.InteropServices;
using SpaceCG.Renderer;

namespace SpaceCG.Extensions
{
    /// <summary>
    /// MediaFoundation Extensions
    /// </summary>
    public static partial class MFExtensions
    {
        /// <summary>从打开后的 MediaEngineEx 获取流属性的值。</summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="engine"></param>
        /// <param name="streamIndex"></param>
        /// <param name="attribute"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        public static bool TryGetStreamAttributeValue<T>(this MediaEngineEx engine, int streamIndex, Guid attribute, out T value)
        {
            value = default;
            if (engine == null || engine.IsDisposed) return false;

            try
            {
                engine.GetStreamAttribute(streamIndex, attribute, out Variant variant);

                try
                {
                    if (variant.Value == null) return false;
                    if (variant.Value is T v)
                    {
                        value = v;
                        return true;
                    }
                    return false;
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref variant);   // 释放 COM 分配的 LPCLSID
                }
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"{nameof(TryGetStreamAttributeValue)} StreamIndex:({streamIndex}) Atttibute:({attribute}) Exception: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 读取 <see cref="VariantElementType.Clsid"/> 类标识符（class ID），型流属性（如 MajorType / Subtype）。
        /// </summary>
        public static bool TryGetStreamAttributeClsid<T>(this MediaEngineEx engine, int streamIndex, Guid attribute, out T clsid)
        {
            clsid = default;
            if (engine == null || engine.IsDisposed) return false;

            try
            {
                engine.GetStreamAttribute(streamIndex, attribute, out Variant variant);
                try
                {
                    var handle = GCHandle.Alloc(variant, GCHandleType.Pinned);   // Variant 是 blittable 结构
                    try
                    {
                        IntPtr ptr = handle.AddrOfPinnedObject();
                        if (Marshal.ReadInt16(ptr) != (int)VariantElementType.Clsid) return false;   /*VT_CLSID*/

                        IntPtr lpClsid = Marshal.ReadIntPtr(ptr, 8);     // PROPVARIANT union 起始，x86/x64 同偏移
                        if (lpClsid == IntPtr.Zero) return false;

                        clsid = (T)Marshal.PtrToStructure(lpClsid, typeof(T));
                        return true;
                    }
                    finally
                    {
                        handle.Free();
                    }
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref variant);   // 释放 COM 分配的 LPCLSID
                }
            }
            catch (SharpDXException)
            {
                return false; // MF_E_ATTRIBUTENOTFOUND 等
            }
        }
    }


    public static class D3D9RendererExtensions
    {
        public static void Render(this D3D9Renderer d3d9Renderer, Sample sample)
        {
            using (var mediaBuffer = sample.ConvertToContiguousBuffer())
            {
                var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                try
                {
                    d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { currentLength });
                }
                finally
                {
                    mediaBuffer.Unlock();
                }
            }
        }

        public static void Render(this D3D9Renderer d3d9Renderer, Sample sample, int stride)
        {
            using (var mediaBuffer = sample.ConvertToContiguousBuffer())
            {
                var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                try
                {
                    d3d9Renderer.Render(new IntPtr[] { bufferPtr }, new int[] { stride });
                }
                finally
                {
                    mediaBuffer.Unlock();
                }
            }
        }
    }



    public static class MediaFactoryExtensions
    {

        [DllImport("mf.dll", CallingConvention = CallingConvention.StdCall, EntryPoint = "MFCreateSampleGrabberSinkActivate")]
        private unsafe static extern int MFCreateSampleGrabberSinkActivate_(void* param0, void* param1, void* param2);

        public unsafe static void CreateSampleGrabberSinkActivate(MediaType iMFMediaTypeRef, SampleGrabberSinkCallback iMFSampleGrabberSinkCallbackRef, out Activate iActivateOut)
        {
            //_ = IntPtr.Zero;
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

}
