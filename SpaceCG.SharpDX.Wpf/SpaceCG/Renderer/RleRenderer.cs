// ============================================================================
// QtrleRenderer.cs —— QuickTime Animation('rle ') 16/24/32bpp 帧渲染（SpaceCG.Renderer）
//
// 一个实例对应一路播放；RT 与设备由调用方创建并持有，换 RT/换源时 Dispose 旧实例再 new。
// data[0] = 整帧 RLE 压缩块首地址，values[0] = 该帧有效字节长度（不是 stride）。
//
// 使用方式（配合 MediaFoundation 的 Sample，与 HapRenderer 一致）：
//   using (var r = new QtrleRenderer(rt))
//   {
//       using (MediaBuffer buffer = sample.ConvertToContiguousBuffer())
//       {
//           int maxLength, length;
//           IntPtr frame = buffer.Lock(out maxLength, out length);
//           try { r.Render(new IntPtr[] { frame }, new int[] { length }); }
//           finally { buffer.Unlock(); }
//       }
//   }
//   // 位深来自 stsd 的 depth 字段：16/24bpp 传 new QtrleRenderer(rt, 16) 或 (rt, 24)，32bpp 可省略。
//
// 要点：RLE 是 delta 编码，BGRA 帧缓冲必须跨帧保留；解码写普通内存，
//   最后用 NativeMethods.MFCopyImage 一次顺序写进 Usage.Dynamic 纹理；
//   解码按段批量转换（段级边界检查 + DWORD 写），避免逐字节函数调用；
//   16/24bpp 无 alpha，统一补 0xFF 后按 BGRA 输出。
// 限制：只处理 16/24/32bpp 直接色（8bpp 及以下调色板未实现）；坏帧跳过，不打断播放。
// 依赖：D3D9RendererBase.cs、SpaceCG\Extensions\NativeMethods.cs；C# 7.3 + AllowUnsafeBlocks。
// ============================================================================
using System;
using System.IO;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D9;
using SpaceCG.Extensions;

namespace SpaceCG.Renderer
{
    /// <summary>QuickTime Animation('rle ') 直接色帧解码：把一帧压缩块增量解到 BGRA 帧缓冲。</summary>
    /// <para>16/24/32bpp 的 skip / run 单位都是单像素；像素值统一转成 B,G,R,A 后写入。</para>
    internal static unsafe class RleDecoder
    {
        private static int ReadByte(byte* s, int len, ref int p)
        { if (p >= len) throw new InvalidDataException("RLE 输入越界"); return s[p++]; }

        private static int ReadBE16(byte* s, int len, ref int p)
        {
            int a = ReadByte(s, len, ref p), b = ReadByte(s, len, ref p);
            return (a << 8) | b;
        }

        /// <summary>解码一帧；frame 为整块 RLE 数据，pixels 为 Width*Height*4 的 BGRA 持久缓冲。</summary>
        /// <param name="depth">位深：16(RGB555) / 24(RGB) / 32(ARGB)，由调用方从 stsd 给定</param>
        internal static void Decode(byte* frame, int length, byte* pixels, int width, int height, int depth)
        {
            if (length < 8) return;      // NOP：整帧不变
            int p = 4;                   // 跳过 4 字节 chunk size（高位可能带标志，不用它）
            int header = ReadBE16(frame, length, ref p);
            int startLine = 0, lines = height;
            if ((header & 0x0008) != 0)
            {
                startLine = ReadBE16(frame, length, ref p);
                p += 2;
                lines = ReadBE16(frame, length, ref p);
                p += 2;
            }
            if (startLine >= height) return;
            if (startLine + lines > height) lines = height - startLine;

            int rowBytes = width * 4;
            int pixelBytes = depth == 16 ? 2 : (depth == 24 ? 3 : 4);
            for (int y = startLine; y < startLine + lines; y++)
            {
                int skip = ReadByte(frame, length, ref p);
                if (skip == 0) return;   // 帧结束
                int x = skip - 1;
                byte* row = pixels + y * rowBytes;
                while (true)
                {
                    int code = (sbyte)ReadByte(frame, length, ref p);
                    if (code == -1) break;   // 行结束
                    if (code == 0) { x += ReadByte(frame, length, ref p) - 1; continue; }

                    // 段级一次性边界检查，取代逐字节检查；坏帧直接抛给 Render 跳过
                    int count = code > 0 ? code : -code;
                    int need = code > 0 ? count * pixelBytes : pixelBytes;
                    if (need > length - p) throw new InvalidDataException("RLE 输入越界");

                    byte* src = frame + p;
                    int n = count, x0 = x;
                    if (x0 < 0)   // 坏帧跳过行左侧越界部分
                    {
                        int cut = -x0;
                        if (cut >= n) { x += count; p += need; continue; }
                        src += cut * pixelBytes; n -= cut; x0 = 0;
                    }
                    if (x0 + n > width) n = width - x0;   // 行右侧越界部分丢弃

                    if (n > 0)
                    {
                        uint* q = (uint*)(row + x0 * 4);
                        if (code > 0)
                            WriteLiteral(q, src, n, depth);            // 字面段：按位深批量转换
                        else
                        {
                            uint bgra = ReadPixelBGRA(src, depth);
                            for (int i = 0; i < n; i++) q[i] = bgra;   // 重复段：DWORD 填充
                        }
                    }
                    x += count;
                    p += need;
                }
            }
        }

        /// <summary>字面段批量转换：段级只分派一次位深，循环内只有位运算 + DWORD 写。</summary>
        private static void WriteLiteral(uint* dst, byte* src, int n, int depth)
        {
            switch (depth)
            {
                case 16:
                    {
                        // xrrrrrgg gggbbbbb（大端 RGB555），5 位分量复制到 8 位
                        for (int i = 0; i < n; i++, src += 2)
                        {
                            int v = (src[0] << 8) | src[1];
                            int c = (v >> 10) & 0x1F; int r = (c << 3) | (c >> 2);
                            c = (v >> 5) & 0x1F;      int g = (c << 3) | (c >> 2);
                            c = v & 0x1F;             int b = (c << 3) | (c >> 2);
                            dst[i] = 0xFF000000u | (uint)(r << 16) | (uint)(g << 8) | (uint)b;
                        }
                        break;
                    }
                case 24:
                    for (int i = 0; i < n; i++, src += 3)
                        dst[i] = 0xFF000000u | ((uint)src[0] << 16) | ((uint)src[1] << 8) | src[2];
                    break;
                default:   // 32bpp ARGB -> BGRA
                    for (int i = 0; i < n; i++, src += 4)
                        dst[i] = ((uint)src[0] << 24) | ((uint)src[1] << 16) | ((uint)src[2] << 8) | src[3];
                    break;
            }
        }

        /// <summary>按位深读一个像素并打包成 BGRA DWORD；16/24bpp 没有 alpha，补 0xFF。</summary>
        private static uint ReadPixelBGRA(byte* s, int depth)
        {
            switch (depth)
            {
                case 16:
                    {
                        int v = (s[0] << 8) | s[1];
                        int c = (v >> 10) & 0x1F; int r = (c << 3) | (c >> 2);
                        c = (v >> 5) & 0x1F;      int g = (c << 3) | (c >> 2);
                        c = v & 0x1F;             int b = (c << 3) | (c >> 2);
                        return 0xFF000000u | (uint)(r << 16) | (uint)(g << 8) | (uint)b;
                    }
                case 24:
                    return 0xFF000000u | ((uint)s[0] << 16) | ((uint)s[1] << 8) | s[2];
                default:
                    return ((uint)s[0] << 24) | ((uint)s[1] << 16) | ((uint)s[2] << 8) | s[3];
            }
        }

        /// <summary>干跑一帧：按指定每像素字节数校验 RLE 结构能否完整走通，不写像素（首帧探测位深用）。</summary>
        internal static bool Probe(byte* frame, int length, int width, int height, int pixelBytes)
        {
            if (length < 8) return false;
            int p = 4;
            try
            {
                int header = ReadBE16(frame, length, ref p);
                int startLine = 0, lines = height;
                if ((header & 0x0008) != 0)
                {
                    startLine = ReadBE16(frame, length, ref p); p += 2;
                    lines = ReadBE16(frame, length, ref p); p += 2;
                }
                if (startLine >= height) return false;
                if (startLine + lines > height) lines = height - startLine;

                int rows = 0, pixels = 0;
                for (int y = startLine; y < startLine + lines; y++)
                {
                    int skip = ReadByte(frame, length, ref p);
                    if (skip == 0) break;
                    int x = skip - 1;
                    rows++;
                    while (true)
                    {
                        int code = (sbyte)ReadByte(frame, length, ref p);
                        if (code == -1) break;
                        if (code == 0) { x += ReadByte(frame, length, ref p) - 1; continue; }
                        int count = code > 0 ? code : -code;
                        int need = code > 0 ? count * pixelBytes : pixelBytes;
                        if (need > length - p) return false;
                        pixels += count; x += count; p += need;
                    }
                }
                if (rows != lines) return false;
                if (startLine == 0 && lines == height && pixels != width * height) return false;
                return length - p <= 1;
            }
            catch (InvalidDataException) { return false; }
        }
    }

    /// <summary>QuickTime Animation 16/24/32bpp 渲染器：统一解码到 BGRA 纹理后 StretchRectangle 到 RT。</summary>
    public sealed class RleRenderer : D3D9RendererBase
    {
        /// <summary>复用的 A8R8G8B8 动态纹理，避免每帧建纹理（PngRenderer 是每帧建）。</summary>
        private Texture _texture;

        /// <summary>跨帧保留的 BGRA 帧缓冲，delta 帧依赖它。</summary>
        private IntPtr _pixels;

        /// <summary>流的位深（16/24/32），来自 stsd，整路播放不变。</summary>
        //private readonly int _depth;

        /// <summary>流的位深（16/24/32），首帧自动探测后固定；0 = 尚未确定。</summary>
        private int _depth;

        public static bool IsQtrle(Guid subtype)
        {
            byte[] b = subtype.ToByteArray();
            return b[0] == 'r' && b[1] == 'l' && b[2] == 'e' && b[3] == ' ';   // 'rle ' = 0x20656C72
        }

        /// <summary>以外部 RT 初始化。</summary>
        /// <param name="d3d9RTSurface">外部持有的 A8R8G8B8 / Usage.RenderTarget Surface</param>
        /// <param name="depth">位深：16 / 24 / 32，默认 32（ARGB 带 alpha）</param>
        public unsafe RleRenderer(Surface d3d9RTSurface) : base(d3d9RTSurface)
        {
            int total = Width * Height * 4;
            _pixels = Marshal.AllocHGlobal(total);
            byte* p = (byte*)_pixels.ToPointer();
            for (int i = 0; i < total; i++) p[i] = 0;   // 首帧若是 delta，透明起始比随机值安全

            _texture = new Texture(D3D9Device, Width, Height, 1, Usage.Dynamic, Format.A8R8G8B8, Pool.Default);
        }

        /// <summary>渲染一帧；values[0] 为该帧有效字节长度（不是行跨距）。</summary>
        /// <param name="data"><c>data[0]</c> 为整帧 RLE 压缩块内存首地址</param>
        /// <param name="values"><c>values[0]</c> 为该帧有效字节长度</param>
        public override unsafe void Render(IntPtr[] data, int[] values)
        {
            if (IsDisposed) return;

            if (data == null || values == null || data.Length < 1 || values.Length < 1) return;
            IntPtr src = data[0];
            int length = values[0];
            if (src == IntPtr.Zero || length <= 0) return;

            byte* frame = (byte*)src.ToPointer();
            if (_depth == 0)
            {
                int hit = 0, hits = 0;
                for (int pb = 2; pb <= 4; pb++)
                    if (RleDecoder.Probe(frame, length, Width, Height, pb)) { hit = pb; hits++; }
                if (hits != 1) return;      // 无法唯一确定：跳过本帧，下一帧再试
                _depth = hit * 8;           // 2/3/4 字节 -> 16/24/32
            }

            try
            {
                RleDecoder.Decode((byte*)src.ToPointer(), length, (byte*)_pixels.ToPointer(), Width, Height, _depth);

                int rowBytes = Width * 4;
                DataRectangle dr = _texture.LockRectangle(0, LockFlags.Discard);
                try
                {
                    if (NativeMethods.MFCopyImage(dr.DataPointer, dr.Pitch, _pixels, rowBytes, rowBytes, Height) != 0) return;
                }
                finally { _texture.UnlockRectangle(0); }

                using (var srcSurface = _texture.GetSurfaceLevel(0))
                    D3D9Device.StretchRectangle(srcSurface, D3D9RTSurface, TextureFilter.None);
            }
            catch (InvalidDataException)
            {
                // 坏帧（输入越界）：跳过本帧，不打断播放循环
            }
        }

        /// <inheritdoc />
        protected override void DisposeCore()
        {
            if (_texture != null) { _texture.Dispose(); _texture = null; }
            if (_pixels != IntPtr.Zero) { Marshal.FreeHGlobal(_pixels); _pixels = IntPtr.Zero; }
        }
    }
}
