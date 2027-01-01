using System;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows;
using System.IO;

namespace SpaceCG.Extensions
{
    /// <summary>
    /// MediaElement Extensions
    /// </summary>
    public static partial class MediaElementExtensions
    {
        #region String Extensions
        /// <summary>
        /// 判断文件名或路径的扩展名是否属于常见视频格式。
        /// </summary>
        /// <param name="fileName">文件名或文件路径。</param>
        /// <returns>属于支持的视频扩展名时返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>扩展名比较忽略大小写。</para>
        /// <para>支持：mp4、mkv、m4v、mov、avi、webm、ts、mts、m2ts、flv、wmv。</para>
        /// <para>本方法只判断扩展名，不验证文件是否存在，也不保证系统解码器一定支持该格式。</para>
        /// </remarks>
        public static bool IsVideoExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".mp4":
                case ".mkv":
                case ".m4v":
                case ".mov":
                case ".avi":
                case ".webm":
                case ".ts":
                case ".mts":
                case ".m2ts":
                case ".flv":
                case ".wmv":
                    return true;
            }

            return false;
        }
        /// <summary>
        /// 判断文件名或路径的扩展名是否属于常见图片格式。
        /// </summary>
        /// <param name="fileName">文件名或文件路径。</param>
        /// <returns>属于支持的图片扩展名时返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>扩展名比较忽略大小写。</para>
        /// <para>支持：jpg、jpeg、png、bmp、webp、gif、tif、tiff、ico、heic、heif。</para>
        /// <para>gif 可能是动画格式，但当前控件路径通常只使用 <c>Frames[0]</c>，即首帧。</para>
        /// </remarks>
        public static bool IsImageExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".jpg":
                case ".jpeg":
                case ".png":
                case ".bmp":
                case ".webp":
                case ".gif":   // 虽然支持动画，但大量还是单帧
                case ".tif":
                case ".tiff":
                case ".ico":
                case ".heic":
                case ".heif":
                    return true;
            }

            return false;
        }        
        /// <summary>
        /// 判断文件名或路径的扩展名是否属于常见音频格式。
        /// </summary>
        /// <param name="fileName">文件名或文件路径。</param>
        /// <returns>属于支持的音频扩展名时返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>扩展名比较忽略大小写。</para>
        /// <para>支持：ape、mp3、wav、aac、ogg、flac、alac。</para>
        /// </remarks>
        public static bool IsAudioExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".ape":
                case ".mp3":
                case ".wav":
                case ".aac":
                case ".ogg":
                case ".flac":
                case ".alac":
                    return true;
            }

            return false;
        }
        #endregion

        #region BitmapSource Extensions
        /// <summary>
        /// 将 <see cref="BitmapSource"/> 保存为本地图片文件。
        /// </summary>
        /// <param name="bitmapSource">要保存的位图源。</param>
        /// <param name="filePath">目标文件路径。</param>
        /// <remarks>
        /// <para>文件扩展名决定使用的编码器：</para>
        /// <para>.jpg / .jpeg 使用 JPEG 编码器，质量为 90；.bmp 使用 BMP 编码器；其它扩展名默认使用 PNG 编码器。</para>
        /// <para>如果目标文件已存在，将被覆盖；调用方需要保证目标目录存在。</para>
        /// </remarks>
        public static void Save(this BitmapSource bitmapSource, string filePath)
        {
            BitmapEncoder encoder;
            switch (Path.GetExtension(filePath).ToLowerInvariant())
            {
                case ".jpg":
                case ".jpeg":
                    encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                    break;

                case ".bmp":
                    encoder = new BmpBitmapEncoder();
                    break;

                default:
                    encoder = new PngBitmapEncoder();
                    break;
            }

            encoder.Frames.Add(BitmapFrame.Create(bitmapSource));
            using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write))
            {
                encoder.Save(fileStream);
            }
        }

        /// <see cref="CreateDesignPlaceholder(int, int, string, string)"/>
        public static ImageSource CreateDesignPlaceholder(string text, string description = null) => CreateDesignPlaceholder(640, 360, text, description);

        /// <summary>
        /// 创建设计器使用的占位图(矢量)。
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="text">占位图底部显示的文本，通常传入控件名称或简短说明。</param>
        /// <param name="description">其它说明或描述信息。</param>
        /// <returns>返回矢量占位图。</returns>
        /// <remarks>
        /// <para>占位图包含深色背景、边框、播放三角形和说明文本。</para>
        /// <para>返回的是矢量 <see cref="DrawingImage"/>，适合设计器中轻量显示和缩放。</para>
        /// <para>文本过长时不会自动换行；如果需要显示较长错误信息，请使用 <see cref="CreateTextBitmap"/>。</para>
        /// </remarks>
        public static ImageSource CreateDesignPlaceholder(int width, int height, string text, string description = null)
        {
            if (string.IsNullOrEmpty(text)) throw new ArgumentNullException(nameof(text));

            if (width <= 0 || height <= 0)
            {
                width = 640;
                height = 360;
            }

            const int triangleWidth = 90;
            const int triangleHeight = 100;

            var centerX = width / 2.0;
            var centerY = height / 2.0;
            var group = new DrawingGroup();

            using (DrawingContext dc = group.Open())
            {
                var pen = new Pen(Brushes.GreenYellow, 2.0);
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xA0, 0x20, 0x20, 0x20)), pen, new Rect(0, 0, width, height));

                // 以画布中心推导三角形包围盒，保证任意尺寸下自动居中
                var left = centerX - triangleWidth / 2.0;
                var top = centerY - triangleHeight / 2.0;
                var triangle = new StreamGeometry();
                using (var g = triangle.Open())
                {
                    g.BeginFigure(new System.Windows.Point(left, top), true, true);
                    g.LineTo(new System.Windows.Point(left, top + triangleHeight), true, true);
                    g.LineTo(new System.Windows.Point(left + triangleWidth, centerY), true, true);
                }
                triangle.Freeze();
                dc.DrawGeometry(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xC0, 0xD3, 0xD3, 0xD3)), pen, triangle);

                var typeface = new Typeface("Segoe UI");
                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 24, Brushes.GreenYellow, 1.0);
                dc.DrawText(formattedText, new System.Windows.Point(8, height - 36));

                if (!string.IsNullOrWhiteSpace(description))
                {
                    var desText = new FormattedText(description, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, Brushes.GreenYellow, 1.0);
                    dc.DrawText(desText, new System.Windows.Point(8, 8));
                }
            }

            group.Freeze();
            return new DrawingImage(group);
        }

        /// <summary>
        /// 创建用于渲染到 D3D9 纹理中的错误提示位图。
        /// </summary>
        /// <param name="width">位图宽度，通常与 D3D9 渲染目标纹理宽度一致。</param>
        /// <param name="height">位图高度，通常与 D3D9 渲染目标纹理高度一致。</param>
        /// <param name="text">要显示的文本，可以包含换行。</param>
        /// <returns>已冻结的 <see cref="PixelFormats.Pbgra32"/> 格式 <see cref="BitmapSource"/>。</returns>
        /// <remarks>
        /// <para>返回的位图可直接传给 <c>RenderBitmapSource</c> 写入 D3D9 RenderTarget 纹理。</para>
        /// <para>文本使用 <see cref="FormattedText"/> 绘制，并设置最大宽高、居中和字符省略，避免长文本被裁剪。</para>
        /// <para>当文本超过可用区域时，尾部会显示省略号。</para>
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="width"/> 或 <paramref name="height"/> 小于等于 0 时抛出。
        /// </exception>
        public static BitmapSource CreateTextBitmap(int width, int height, string text)
        {
            if (width < 1 || height < 1) throw new ArgumentOutOfRangeException("size");
            if (string.IsNullOrEmpty(text)) throw new ArgumentNullException(nameof(text));

            // 1. 用 WPF 画文字到 Pbgra32 位图
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xA0, 0x20, 0x20, 0x20)), new Pen(Brushes.Red, 3.0), new Rect(0, 0, width, height));
                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24.0, Brushes.Red, 1.0);
                formattedText.MaxTextWidth = width - 24;
                formattedText.MaxTextHeight = height - 24;
                formattedText.Trimming = TextTrimming.CharacterEllipsis;
                formattedText.TextAlignment = TextAlignment.Center;

                dc.DrawText(formattedText, new System.Windows.Point(0, 24));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();

            return bitmap;
        }
        #endregion
    }

    /// <summary>
    /// BitmapSource Extensions
    /// </summary>
    public static class BitmapSourceExtensions
    {
        
    }

}
