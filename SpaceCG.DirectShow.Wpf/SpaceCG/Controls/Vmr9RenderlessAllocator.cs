using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using DirectShowLib;
using SharpDX.Direct3D9;

namespace SpaceCG.Controls
{
    public class Vmr9AllocatorPresenter : IVMRSurfaceAllocator9, IVMRImagePresenter9, IDisposable
    {
        private DeviceEx _d3d9DeviceEx;
        public Vmr9AllocatorPresenter(DSMediaElement mediaElement)
        {
            //_d3d9DeviceEx = d3d9DeviceEx;
            var device = mediaElement._D3D9Device;
        }

        #region IVMRSurfaceAllocator9
        /// <summary>
        /// [VMR9 工作线程回调] VMR9 要求创建输出表面时过来。
        /// 输入：lpAllocInfo（宽高、像素格式等）+ lpNumBuffers（需要几张）；输出：实际创建的张数。
        /// </summary>
        public int InitializeDevice(IntPtr dwUserID, ref VMR9AllocationInfo lpAllocInfo, ref int lpNumBuffers)
        {
            Trace.WriteLine($"[VMR9 回调] {nameof(InitializeDevice)} {lpAllocInfo.dwWidth}x{lpAllocInfo.dwHeight} fmt={lpAllocInfo.Format}(0x{lpAllocInfo.Format:X2}) flags={lpAllocInfo.dwFlags} buffers={lpNumBuffers}");

            try
            {
                int w = lpAllocInfo.dwWidth, h = lpAllocInfo.dwHeight;
                // 实测 VMR9 传 Format=0 (D3DFMT_UNKNOWN)，表示由 Allocator 自选格式。
                // D3DImage 要求 A8R8G8B8 / X8R8G8B8 且必须是 RenderTarget。
                Format fmt = (Format)lpAllocInfo.Format;
                if (fmt == Format.Unknown) fmt = Format.X8R8G8B8;
                int n = Math.Max(1, lpNumBuffers);

                //lock (_deviceLock)
                {
                   
                    for (int i = 0; i < n; i++)
                    {
                        //Surface s = Surface.CreateRenderTarget(_device, w, h, fmt, MultisampleType.None, 0, false);
                        //_surfaces.Add(s);
                        //_byPtr[s.NativePointer] = s;
                    }
                    ////_backBuffer = Surface.CreateRenderTarget(_device, w, h, Format.A8R8G8B8, MultisampleType.None, 0, false);
                }
                lpNumBuffers = n;

                // D3DImage.SetBackBuffer 只能在 UI 线程调用
                ///if (_dispatcher.CheckAccess()) AttachBackBufferToImage();
                //else _dispatcher.BeginInvoke(new Action(AttachBackBufferToImage));

                Trace.WriteLine("  [VMR9 回调] InitializeDevice 完成: 建了 " + n + " 张输出表面 " + w + "x" + h);
                return 0;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("  [VMR9 回调] InitializeDevice 失败: " + ex.GetType().Name + " " + ex.Message);
                return unchecked((int)0x80004005);
            }
        }

        /// <summary>[VMR9 工作线程回调] 停止/释放表面（Stop 或切换片源时会先 TerminateDevice，需要时再 InitializeDevice）。</summary>
        public int TerminateDevice(IntPtr dwID)
        {
            throw new NotImplementedException();
        }

        /// <summary>[VMR9 工作线程回调] VMR9 按下标取一张表面来画，返回前要 AddRef（调用方会 Release）。</summary>
        public int GetSurface(IntPtr dwUserID, int SurfaceIndex, int SurfaceFlags, out IntPtr lplpSurface)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// [建图时由 Vmr9Player 同步调用] 保存 VMR9 的 notify 接口，并把 D3D9Ex 设备交给它。
        /// 只需要 hMonitor（主显示器），不需要任何窗口/HWND。
        /// </summary>
        public int AdviseNotify(IVMRSurfaceAllocatorNotify9 lpIVMRSurfAllocNotify)
        {
            throw new NotImplementedException();
        }
        #endregion

        #region IVMRImagePresenter9
        public int StartPresenting(IntPtr dwUserID)
        {
            throw new NotImplementedException();
        }

        public int StopPresenting(IntPtr dwUserID)
        {
            throw new NotImplementedException();
        }

        public int PresentImage(IntPtr dwUserID, ref VMR9PresentationInfo lpPresInfo)
        {
            throw new NotImplementedException();
        }

        #endregion


        public void Dispose()
        {
            _d3d9DeviceEx = null;
        }
    }
}
