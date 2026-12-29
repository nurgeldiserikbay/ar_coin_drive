using System;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;

internal sealed class Canvas
{
    public readonly int Width, Height;
    public readonly byte[] Pixels;
    private readonly float[] _depth;

    public Canvas(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 4];
        _depth = new float[width * height];
        for (var i = 0; i < _depth.Length; i++)
        {
            _depth[i] = float.MaxValue;
            Pixels[i * 4] = 46; Pixels[i * 4 + 1] = 50; Pixels[i * 4 + 2] = 58; Pixels[i * 4 + 3] = 255;
        }
    }

    public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 ca, Vector3 cb, Vector3 cc, int clipX, int clipY, int clipW, int clipH)
    {
        var x0 = Math.Max(clipX, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
        var x1 = Math.Min(clipX + clipW - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        var y0 = Math.Max(clipY, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
        var y1 = Math.Min(clipY + clipH - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (Math.Abs(area) < 1e-6f) return;
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var px = x + 0.5f;
                var py = y + 0.5f;
                var w0 = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area;
                var w1 = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                var w2 = 1f - w0 - w1;
                if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
                var depth = w0 * a.Z + w1 * b.Z + w2 * c.Z;
                var index = y * Width + x;
                if (depth >= _depth[index]) continue;
                _depth[index] = depth;
                var color = ca * w0 + cb * w1 + cc * w2;
                Pixels[index * 4] = (byte)Math.Clamp((int)(color.X * 255f), 0, 255);
                Pixels[index * 4 + 1] = (byte)Math.Clamp((int)(color.Y * 255f), 0, 255);
                Pixels[index * 4 + 2] = (byte)Math.Clamp((int)(color.Z * 255f), 0, 255);
            }
    }
}

// ---------------------------------------------------------------------- PNG

internal static class Png
{
    public sealed class Image
    {
        public int Width, Height;
        public byte[] Rgba;
        public Vector3 Rgb(int x, int y) => new Vector3(Rgba[(y * Width + x) * 4], Rgba[(y * Width + x) * 4 + 1], Rgba[(y * Width + x) * 4 + 2]) / 255f;
    }

    private static int Be32(byte[] d, int at) => (d[at] << 24) | (d[at + 1] << 16) | (d[at + 2] << 8) | d[at + 3];

    public static Image Load(string path)
    {
        var d = File.ReadAllBytes(path);
        int width = 0, height = 0, colorType = 0, bitDepth = 0;
        var idat = new MemoryStream();
        for (var at = 8; at < d.Length;)
        {
            var length = Be32(d, at);
            var type = Encoding.ASCII.GetString(d, at + 4, 4);
            if (type == "IHDR")
            {
                width = Be32(d, at + 8);
                height = Be32(d, at + 12);
                bitDepth = d[at + 16];
                colorType = d[at + 17];
                if (d[at + 20] != 0) throw new InvalidDataException("interlaced PNG");
            }
            else if (type == "IDAT") idat.Write(d, at + 8, length);
            else if (type == "IEND") break;
            at += 12 + length;
        }

        if (bitDepth != 8 || (colorType != 6 && colorType != 2)) throw new InvalidDataException("only 8-bit RGB/RGBA PNGs");
        var bpp = colorType == 6 ? 4 : 3;
        idat.Position = 0;
        var raw = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionMode.Decompress)) z.CopyTo(raw);
        var r = raw.ToArray();
        var stride = width * bpp;
        var pixels = new byte[height * stride];
        for (var y = 0; y < height; y++)
        {
            var filter = r[y * (stride + 1)];
            for (var x = 0; x < stride; x++)
            {
                var value = r[y * (stride + 1) + 1 + x];
                int left = x >= bpp ? pixels[y * stride + x - bpp] : 0;
                int up = y > 0 ? pixels[(y - 1) * stride + x] : 0;
                int corner = x >= bpp && y > 0 ? pixels[(y - 1) * stride + x - bpp] : 0;
                int predictor;
                switch (filter)
                {
                    case 0: predictor = 0; break;
                    case 1: predictor = left; break;
                    case 2: predictor = up; break;
                    case 3: predictor = (left + up) / 2; break;
                    case 4:
                        var p = left + up - corner;
                        var pa = Math.Abs(p - left);
                        var pb = Math.Abs(p - up);
                        var pc = Math.Abs(p - corner);
                        predictor = pa <= pb && pa <= pc ? left : pb <= pc ? up : corner;
                        break;
                    default: throw new InvalidDataException("bad PNG filter");
                }

                pixels[y * stride + x] = (byte)(value + predictor);
            }
        }

        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = pixels[i * bpp];
            rgba[i * 4 + 1] = pixels[i * bpp + 1];
            rgba[i * 4 + 2] = pixels[i * bpp + 2];
            rgba[i * 4 + 3] = bpp == 4 ? pixels[i * bpp + 3] : (byte)255;
        }

        return new Image { Width = width, Height = height, Rgba = rgba };
    }

    public static void Save(string path, int width, int height, byte[] rgba)
    {
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            raw.Write(rgba, y * width * 4, width * 4);
        }

        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, true)) raw.WriteTo(z);
        using var file = File.Create(path);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBe(header, 0, width);
        WriteBe(header, 4, height);
        header[8] = 8;
        header[9] = 6;
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", compressed.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    private static void WriteBe(byte[] d, int at, int v)
    {
        d[at] = (byte)(v >> 24);
        d[at + 1] = (byte)(v >> 16);
        d[at + 2] = (byte)(v >> 8);
        d[at + 3] = (byte)v;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var head = new byte[8];
        WriteBe(head, 0, data.Length);
        Encoding.ASCII.GetBytes(type, 0, 4, head, 4);
        s.Write(head, 0, 8);
        s.Write(data, 0, data.Length);
        var crc = Crc(head, 4, 4, 0xFFFFFFFFu);
        crc = Crc(data, 0, data.Length, crc) ^ 0xFFFFFFFFu;
        var tail = new byte[4];
        WriteBe(tail, 0, (int)crc);
        s.Write(tail, 0, 4);
    }

    private static uint[] _table;

    private static uint Crc(byte[] data, int offset, int count, uint crc)
    {
        if (_table == null)
        {
            _table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                _table[n] = c;
            }
        }

        for (var i = offset; i < offset + count; i++) crc = _table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
