// 构造 64x64 的 Hap5 测试帧（NONE / SNAPPY / COMPLEX 三种 section 形态），
// 仅用于验证 HapRenderer.cs，不进交付。
using System;
using System.Collections.Generic;

namespace SpaceCG.Renderer
{
    /// <summary>构造 HapRenderer 用的测试帧（NONE / SNAPPY / COMPLEX 三种 section 形态）。</summary>
    public static class HapFrameBuilder
    {
        private static byte[] Cat(params byte[][] parts)
        {
            int n = 0;
            for (int i = 0; i < parts.Length; i++) n += parts[i].Length;
            byte[] r = new byte[n];
            int p = 0;
            for (int i = 0; i < parts.Length; i++)
            { parts[i].CopyTo(r, p); p += parts[i].Length; }
            return r;
        }

        private static byte[] Header(int size, int type)
        {
            return new byte[] { (byte)size, (byte)(size >> 8), (byte)(size >> 16), (byte)type };
        }

        private static byte[] Section(int type, byte[] body)
        {
            return Cat(Header(body.Length, type), body);
        }

        private static byte[] Varint(int n)
        {
            var r = new List<byte>();
            while (n >= 0x80) { r.Add((byte)((n & 0x7f) | 0x80)); n >>= 7; }
            r.Add((byte)n);
            return r.ToArray();
        }

        private static byte[] Ints(int[] a)
        {
            var r = new List<byte>();
            for (int i = 0; i < a.Length; i++)
                for (int k = 0; k < 4; k++) r.Add((byte)(a[i] >> (8 * k)));
            return r.ToArray();
        }

        /// <summary>Snappy raw block：varint(解压长度) + 一个 literal tag + 数据。</summary>
        private static byte[] SnappyLiteral(byte[] data)
        {
            var r = new List<byte>(Varint(data.Length));
            int L = data.Length - 1;
            if (L < 60) r.Add((byte)(L << 2));
            else
            {
                int n = L < 256 ? 1 : (L < 65536 ? 2 : 4);
                r.Add((byte)((59 + n) << 2));
                for (int i = 0; i < n; i++) r.Add((byte)(L >> (8 * i)));
            }
            r.AddRange(data);
            return r.ToArray();
        }

        /// <summary>64x64 DXT5 全不透明纯红：16*16 块 * 16B = 4096B。</summary>
        public static byte[] RedDxt5()
        {
            byte[] red = new byte[16 * 16 * 16];
            byte[] block = { 0xff, 0xff, 0, 0, 0, 0, 0, 0,
                             0x00, 0xf8, 0x00, 0xf8, 0, 0, 0, 0 };
            for (int i = 0; i < red.Length; i++) red[i] = block[i % 16];
            return red;
        }

        /// <summary>0xAE：NONE 压缩，section 体就是 DXT5 块数据。</summary>
        public static byte[] None() { return Section(0xA0 | 0x0E, RedDxt5()); }

        /// <summary>0xBE：整段 SNAPPY 压缩。</summary>
        public static byte[] Snappy() { return Section(0xB0 | 0x0E, SnappyLiteral(RedDxt5())); }

        /// <summary>0xCE：COMPLEX（decode instructions + 一个 SNAPPY chunk）。</summary>
        public static byte[] Complex()
        {
            byte[] snappy = SnappyLiteral(RedDxt5());
            // 0x02 compressor 表（0x0b << 4 == 0xB0，即 SNAPPY）；0x03 size 表
            byte[] di = Cat(Section(0x02, new byte[] { 0x0b }),
                            Section(0x03, Ints(new int[] { snappy.Length })));
            byte[] body = Cat(Section(0x01, di), snappy);
            return Section(0xC0 | 0x0E, body);
        }
    }
}
