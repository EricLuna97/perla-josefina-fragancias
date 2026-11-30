using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class ProductPhotoProcessor
{
    private const int OutputSize = 1024;

    public static void ProcessPhoto(
        string inputPath,
        string outputPath,
        string mode,        // "crop_square" or "fit_extend"
        double cropTopFrac, // for fit_extend: top trim (0..1); for crop_square: centerY (0..1)
        double cropBotFrac, // for fit_extend: bottom trim (0..1); for crop_square: unused
        double brightnessBoost, // e.g. 1.0 (neutral) to 1.08 (gentle lift for dim cloth)
        long jpegQuality)
    {
        using (var raw = new Bitmap(inputPath))
        {
            ApplyExifOrientation(raw);
            Bitmap result;

            if (mode == "crop_square")
            {
                result = RenderSquareCrop(raw, cropTopFrac, brightnessBoost);
            }
            else
            {
                result = RenderSeamlessExtend(raw, cropTopFrac, cropBotFrac, brightnessBoost);
            }

            using (result)
            {
                string dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                SaveJpeg(result, outputPath, jpegQuality);
            }
        }
    }

    private static Bitmap RenderSquareCrop(Bitmap src, double centerYFrac, double brightness)
    {
        int w = src.Width;
        int h = src.Height;
        int side = Math.Min(w, h);

        int srcX = (w - side) / 2;
        int srcY = (int)Math.Round(h * centerYFrac - side / 2.0);
        if (srcY < 0) srcY = 0;
        if (srcY + side > h) srcY = h - side;

        var dest = new Bitmap(OutputSize, OutputSize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dest))
        {
            ConfigureHighQuality(g);
            if (Math.Abs(brightness - 1.0) > 0.005)
            {
                using (var ia = CreateBrightnessAttributes((float)brightness))
                {
                    g.DrawImage(
                        src,
                        new Rectangle(0, 0, OutputSize, OutputSize),
                        srcX, srcY, side, side,
                        GraphicsUnit.Pixel,
                        ia);
                }
            }
            else
            {
                g.DrawImage(
                    src,
                    new Rectangle(0, 0, OutputSize, OutputSize),
                    new Rectangle(srcX, srcY, side, side),
                    GraphicsUnit.Pixel);
            }
        }
        return dest;
    }

    private static Bitmap RenderSeamlessExtend(Bitmap src, double topFrac, double botFrac, double brightness)
    {
        int w = src.Width;
        int h = src.Height;
        int y0 = Math.Max(0, (int)Math.Round(h * topFrac));
        int y1 = Math.Min(h, (int)Math.Round(h * botFrac));
        int cropH = Math.Max(w, y1 - y0);
        if (y0 + cropH > h) y0 = Math.Max(0, h - cropH);

        // Extract trimmed vertical slice & scale to height = OutputSize
        int fgW = (int)Math.Round((double)OutputSize * w / cropH);
        if (fgW > OutputSize) fgW = OutputSize;
        int fgX = (OutputSize - fgW) / 2;

        using (var fg = new Bitmap(fgW, OutputSize, PixelFormat.Format32bppArgb))
        {
            using (var gFg = Graphics.FromImage(fg))
            {
                ConfigureHighQuality(gFg);
                if (Math.Abs(brightness - 1.0) > 0.005)
                {
                    using (var ia = CreateBrightnessAttributes((float)brightness))
                    {
                        gFg.DrawImage(
                            src,
                            new Rectangle(0, 0, fgW, OutputSize),
                            0, y0, w, cropH,
                            GraphicsUnit.Pixel,
                            ia);
                    }
                }
                else
                {
                    gFg.DrawImage(
                        src,
                        new Rectangle(0, 0, fgW, OutputSize),
                        new Rectangle(0, y0, w, cropH),
                        GraphicsUnit.Pixel);
                }
            }

            // Build background by extending left & right outer 10% strips horizontally
            var canvas = new Bitmap(OutputSize, OutputSize, PixelFormat.Format32bppArgb);
            int stripW = Math.Max(12, fgW / 10);

            using (var gBg = Graphics.FromImage(canvas))
            {
                ConfigureHighQuality(gBg);
                // Center fill (will be covered, helps blur continuity)
                gBg.DrawImage(fg, new Rectangle(fgX, 0, fgW, OutputSize));

                // Left side extension (mirrored strip from left edge of fg)
                if (fgX > 0)
                {
                    using (var leftStrip = new Bitmap(stripW, OutputSize, PixelFormat.Format32bppArgb))
                    {
                        using (var gl = Graphics.FromImage(leftStrip))
                        {
                            gl.DrawImage(fg, new Rectangle(0, 0, stripW, OutputSize), new Rectangle(0, 0, stripW, OutputSize), GraphicsUnit.Pixel);
                        }
                        leftStrip.RotateFlip(RotateFlipType.RotateNoneFlipX);
                        gBg.DrawImage(leftStrip, new Rectangle(0, 0, fgX + 4, OutputSize));
                    }
                }

                // Right side extension (mirrored strip from right edge of fg)
                int rightStart = fgX + fgW;
                int rightRem = OutputSize - rightStart;
                if (rightRem > 0)
                {
                    using (var rightStrip = new Bitmap(stripW, OutputSize, PixelFormat.Format32bppArgb))
                    {
                        using (var gr = Graphics.FromImage(rightStrip))
                        {
                            gr.DrawImage(fg, new Rectangle(0, 0, stripW, OutputSize), new Rectangle(fgW - stripW, 0, stripW, OutputSize), GraphicsUnit.Pixel);
                        }
                        rightStrip.RotateFlip(RotateFlipType.RotateNoneFlipX);
                        gBg.DrawImage(rightStrip, new Rectangle(rightStart - 4, 0, rightRem + 4, OutputSize));
                    }
                }
            }

            // Smooth horizontal + subtle vertical blur on the background for organic studio extension
            FastBlur(canvas, 36, 3);

            // Feather left & right edges of foreground alpha for invisible seam
            int feather = Math.Min(44, fgW / 6);
            ApplyHorizontalAlphaFeather(fg, feather);

            // Composite feathered sharp foreground over seamlessly extended blurred background
            using (var gFinal = Graphics.FromImage(canvas))
            {
                ConfigureHighQuality(gFinal);
                gFinal.DrawImage(fg, fgX, 0);
            }

            // Convert to 24bppRgb for clean JPEG save
            var finalBmp = new Bitmap(OutputSize, OutputSize, PixelFormat.Format24bppRgb);
            using (var gOut = Graphics.FromImage(finalBmp))
            {
                gOut.DrawImage(canvas, 0, 0);
            }
            canvas.Dispose();
            return finalBmp;
        }
    }

    private static void ApplyHorizontalAlphaFeather(Bitmap bmp, int featherPx)
    {
        if (featherPx <= 1) return;
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int stride = data.Stride;
        int w = bmp.Width;
        int h = bmp.Height;
        byte[] buf = new byte[stride * h];
        Marshal.Copy(data.Scan0, buf, 0, buf.Length);

        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            for (int x = 0; x < featherPx; x++)
            {
                // Smoothstep curve for natural transition
                double t = (double)x / featherPx;
                double alpha = t * t * (3.0 - 2.0 * t);
                byte a = (byte)Math.Round(255.0 * alpha);
                buf[row + x * 4 + 3] = a;
                int rx = w - 1 - x;
                buf[row + rx * 4 + 3] = a;
            }
        }

        Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        bmp.UnlockBits(data);
    }

    private static void FastBlur(Bitmap bmp, int radius, int passes)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int stride = data.Stride;
        byte[] src = new byte[stride * h];
        byte[] tmp = new byte[stride * h];
        Marshal.Copy(data.Scan0, src, 0, src.Length);

        int div = radius * 2 + 1;
        for (int p = 0; p < passes; p++)
        {
            // Horizontal pass
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                int rSum = 0, gSum = 0, bSum = 0;
                for (int i = -radius; i <= radius; i++)
                {
                    int xi = Math.Max(0, Math.Min(w - 1, i));
                    int idx = row + xi * 4;
                    bSum += src[idx];
                    gSum += src[idx + 1];
                    rSum += src[idx + 2];
                }
                for (int x = 0; x < w; x++)
                {
                    int outIdx = row + x * 4;
                    tmp[outIdx] = (byte)(bSum / div);
                    tmp[outIdx + 1] = (byte)(gSum / div);
                    tmp[outIdx + 2] = (byte)(rSum / div);
                    tmp[outIdx + 3] = 255;

                    int xAdd = Math.Min(w - 1, x + radius + 1);
                    int xRem = Math.Max(0, x - radius);
                    int addIdx = row + xAdd * 4;
                    int remIdx = row + xRem * 4;
                    bSum += src[addIdx] - src[remIdx];
                    gSum += src[addIdx + 1] - src[remIdx + 1];
                    rSum += src[addIdx + 2] - src[remIdx + 2];
                }
            }
            // Vertical pass (smaller vertical radius = radius/3 to keep horizontal shelf lines crisp!)
            int vRad = Math.Max(4, radius / 3);
            int vDiv = vRad * 2 + 1;
            for (int x = 0; x < w; x++)
            {
                int rSum = 0, gSum = 0, bSum = 0;
                for (int i = -vRad; i <= vRad; i++)
                {
                    int yi = Math.Max(0, Math.Min(h - 1, i));
                    int idx = yi * stride + x * 4;
                    bSum += tmp[idx];
                    gSum += tmp[idx + 1];
                    rSum += tmp[idx + 2];
                }
                for (int y = 0; y < h; y++)
                {
                    int outIdx = y * stride + x * 4;
                    src[outIdx] = (byte)(bSum / vDiv);
                    src[outIdx + 1] = (byte)(gSum / vDiv);
                    src[outIdx + 2] = (byte)(rSum / vDiv);
                    src[outIdx + 3] = 255;

                    int yAdd = Math.Min(h - 1, y + vRad + 1);
                    int yRem = Math.Max(0, y - vRad);
                    int addIdx = yAdd * stride + x * 4;
                    int remIdx = yRem * stride + x * 4;
                    bSum += tmp[addIdx] - tmp[remIdx];
                    gSum += tmp[addIdx + 1] - tmp[remIdx + 1];
                    rSum += tmp[addIdx + 2] - tmp[remIdx + 2];
                }
            }
        }

        Marshal.Copy(src, 0, data.Scan0, src.Length);
        bmp.UnlockBits(data);
    }

    private static ImageAttributes CreateBrightnessAttributes(float scale)
    {
        float offset = (scale - 1.0f) * 0.25f;
        var cm = new ColorMatrix(new float[][]
        {
            new float[] { scale, 0, 0, 0, 0 },
            new float[] { 0, scale, 0, 0, 0 },
            new float[] { 0, 0, scale, 0, 0 },
            new float[] { 0, 0, 0, 1, 0 },
            new float[] { offset, offset, offset, 0, 1 }
        });
        var ia = new ImageAttributes();
        ia.SetColorMatrix(cm);
        return ia;
    }

    private static void ConfigureHighQuality(Graphics g)
    {
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
    }

    private static void ApplyExifOrientation(Bitmap bmp)
    {
        const int OrientationId = 0x0112;
        if (Array.IndexOf(bmp.PropertyIdList, OrientationId) < 0) return;
        var prop = bmp.GetPropertyItem(OrientationId);
        if (prop == null || prop.Value.Length < 2) return;
        int val = BitConverter.ToUInt16(prop.Value, 0);
        switch (val)
        {
            case 3: bmp.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
            case 6: bmp.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
            case 8: bmp.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
        }
        bmp.RemovePropertyItem(OrientationId);
    }

    private static void SaveJpeg(Bitmap bmp, string path, long quality)
    {
        ImageCodecInfo jpgEncoder = null;
        foreach (var codec in ImageCodecInfo.GetImageEncoders())
        {
            if (codec.FormatID == ImageFormat.Jpeg.Guid)
            {
                jpgEncoder = codec;
                break;
            }
        }
        if (jpgEncoder == null)
        {
            bmp.Save(path, ImageFormat.Jpeg);
            return;
        }
        using (var ep = new EncoderParameters(1))
        {
            ep.Param[0] = new EncoderParameter(Encoder.Quality, quality);
            bmp.Save(path, jpgEncoder, ep);
        }
    }
}
