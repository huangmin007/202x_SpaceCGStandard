// ============================================================================
// Rgb32Renderer.cs —— RGB32 / ARGB32 原始帧渲染（SpaceCG.Renderer）
//
// 一个实例对应一路播放；RT 与设备由调用方创建并持有，换 RT/换源时 Dispose 旧实例再 new。
// data[0] = 原始像素帧首地址，values[0] = 源 stride（字节，可为负表示自底向上）。
//
// 使用方式（配合 MediaFoundation 的 Sample）：
//   // stride 取自 native media type 的 MF_MT_DEFAULT_STRIDE，为 0 时用 Width*4
//   using (var r = new Rgb32Renderer(rt))
//   {
//       using (MediaBuffer buffer = sample.ConvertToContiguousBuffer())
//       {
//           int maxLength, length;
//           IntPtr frame = buffer.Lock(out maxLength, out length);
//           try { r.Render(new IntPtr[] { frame }, new int[] { stride }); }
//           finally { buffer.Unlock(); }
//       }
//   }
//
// 要点：MF RGB32 内存序为 B,G,R,X，与 A8R8G8B8 一致，无需换序或 Effect；
//   复用 Usage.Dynamic 纹理 + NativeMethods.MFCopyImage 一次顺序写，再 StretchRectangle 到 RT。
// 限制：帧尺寸须与 RT 一致；X 字节原样写入，若后续做 alpha 混合需确保源为 0xFF 或 ARGB32。
// 依赖：D3D9RendererBase.cs、SpaceCG\Extensions\NativeMethods.cs。
// ============================================================================
using System;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Media;
using SharpDX;
using SharpDX.Direct3D9;
using SpaceCG.Extensions;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;

namespace SpaceCG.Renderer
{
    /// <summary>RGB32 / ARGB32 原始帧渲染器：MFCopyImage 直写 Dynamic 纹理后 StretchRectangle 到 RT。</summary>
    public sealed class Rgb32Renderer : D3D9RendererBase
    {
        private Texture _texture;

        /// <summary>以外部 RenderTarget Surface 初始化。</summary>
        /// <param name="d3d9RTSurface">外部持有的 A8R8G8B8 RenderTarget Surface，尺寸须等于帧尺寸</param>
        public Rgb32Renderer(Surface d3d9RTSurface) : base(d3d9RTSurface)
        {
            _texture = new Texture(D3D9Device, Width, Height, 1, Usage.Dynamic, Format.A8R8G8B8, Pool.Default);
        }

        /// <summary>渲染一帧原始 BGRA 像素；values[0] 为源行跨距（字节，可为负）。</summary>
        /// <param name="data"><c>data[0]</c> 为 RGB32 / ARGB32 帧内存首地址</param>
        /// <param name="values"><c>values[0]</c> 为源 stride（字节）</param>
        public override void Render(IntPtr[] data, int[] values)
        {
            if (IsDisposed) return;
            if (data == null || values == null || data.Length < 1 || values.Length < 1) return;

            IntPtr src = data[0];
            int stride = values[0];
            if (src == IntPtr.Zero || stride == 0) return;

            int rowBytes = Width * 4;
            DataRectangle dr = _texture.LockRectangle(0, LockFlags.Discard);
            try
            {
                if (NativeMethods.MFCopyImage(dr.DataPointer, dr.Pitch, src, stride, rowBytes, Height) != 0) return;
            }
            finally
            {
                _texture.UnlockRectangle(0);
            }

            using (var srcSurface = _texture.GetSurfaceLevel(0))
                D3D9Device.StretchRectangle(srcSurface, D3D9RTSurface, TextureFilter.None);
        }

        /// <inheritdoc />
        protected override void DisposeCore()
        {
            if (_texture != null) { _texture.Dispose(); _texture = null; }
        }
    }
}
