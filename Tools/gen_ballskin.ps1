# Generate ball skin textures (seamless, no straight lines -> no "graticule" on sphere UV)
#   BallSkin.png       near-white base + soft blobs + soft dark spots (spots make rolling visible)
#   BallSkinNormal.png gentle normal map from the same noise height field
# C# source below is ASCII-only on purpose: powershell 5.1 reads non-BOM scripts as ANSI and
# mangles CJK in here-strings (seen: compiler lost a declaration line).
$ErrorActionPreference = 'Stop'

$cs = @'
using System;
using System.IO;
using System.IO.Compression;

public static class BallTexGen
{
    const double Tau = Math.PI * 2.0;

    static uint[] _crc;
    static uint[] CrcTable()
    {
        if (_crc != null) return _crc;
        _crc = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = ((c & 1) != 0) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            _crc[n] = c;
        }
        return _crc;
    }

    static uint Crc(byte[] buf, int len)
    {
        uint[] t = CrcTable();
        uint c = 0xFFFFFFFFu;
        for (int i = 0; i < len; i++) c = t[(c ^ buf[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    static void Chunk(MemoryStream ms, string type, byte[] data)
    {
        byte[] len = BitConverter.GetBytes(data.Length);
        if (BitConverter.IsLittleEndian) Array.Reverse(len);
        ms.Write(len, 0, 4);
        byte[] tb = System.Text.Encoding.ASCII.GetBytes(type);
        ms.Write(tb, 0, 4);
        if (data.Length > 0) ms.Write(data, 0, data.Length);
        byte[] crcBuf = new byte[4 + data.Length];
        Array.Copy(tb, 0, crcBuf, 0, 4);
        if (data.Length > 0) Array.Copy(data, 0, crcBuf, 4, data.Length);
        byte[] crc = BitConverter.GetBytes(Crc(crcBuf, crcBuf.Length));
        if (BitConverter.IsLittleEndian) Array.Reverse(crc);
        ms.Write(crc, 0, 4);
    }

    static byte[] Deflate(byte[] raw)
    {
        using (MemoryStream ds = new MemoryStream())
        {
            using (DeflateStream cmp = new DeflateStream(ds, CompressionMode.Compress, true))
                cmp.Write(raw, 0, raw.Length);
            return ds.ToArray();
        }
    }

    static void WritePng(string path, int w, int h, byte[] rgba)
    {
        using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
        using (MemoryStream ms = new MemoryStream())
        {
            ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);

            byte[] ihdr = new byte[13];
            byte[] bw = BitConverter.GetBytes(w);
            if (BitConverter.IsLittleEndian) Array.Reverse(bw);
            Array.Copy(bw, 0, ihdr, 0, 4);
            byte[] bh = BitConverter.GetBytes(h);
            if (BitConverter.IsLittleEndian) Array.Reverse(bh);
            Array.Copy(bh, 0, ihdr, 4, 4);
            ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
            Chunk(ms, "IHDR", ihdr);

            int stride = w * 4 + 1;
            byte[] raw = new byte[stride * h];
            for (int y = 0; y < h; y++)
            {
                raw[y * stride] = 0;
                Array.Copy(rgba, y * w * 4, raw, y * stride + 1, w * 4);
            }

            byte[] defl = Deflate(raw);
            uint a = 1, b = 0;
            for (int i = 0; i < raw.Length; i++) { a = (a + raw[i]) % 65521; b = (b + a) % 65521; }
            byte[] z = new byte[defl.Length + 6];
            z[0] = 0x78; z[1] = 0x9C;
            Array.Copy(defl, 0, z, 2, defl.Length);
            uint adler = (b << 16) | a;
            z[z.Length - 4] = (byte)(adler >> 24);
            z[z.Length - 3] = (byte)(adler >> 16);
            z[z.Length - 2] = (byte)(adler >> 8);
            z[z.Length - 1] = (byte)adler;
            Chunk(ms, "IDAT", z);
            Chunk(ms, "IEND", new byte[0]);

            byte[] all = ms.ToArray();
            fs.Write(all, 0, all.Length);
        }
    }

    // Integer-frequency sine sum -> period 1 in both u and v -> perfectly tileable / seamless in u
    static double Noise(double u, double v)
    {
        double s = 0;
        s += 0.40 * Math.Sin(Tau * (1 * u + 1 * v) + 0.6);
        s += 0.30 * Math.Sin(Tau * (2 * u - 1 * v) + 2.1);
        s += 0.22 * Math.Sin(Tau * (3 * u + 2 * v) + 4.0);
        s += 0.16 * Math.Sin(Tau * (5 * u - 3 * v) + 1.2);
        s += 0.11 * Math.Sin(Tau * (7 * u + 5 * v) + 5.3);
        s += 0.08 * Math.Sin(Tau * (11 * u - 7 * v) + 3.4);
        s += 0.05 * Math.Sin(Tau * (17 * u + 13 * v) + 0.9);
        return s;
    }

    static readonly double[] Spots =
    {
        0.062, 0.24, 0.055, 0.30,
        0.150, 0.70, 0.048, 0.26,
        0.245, 0.35, 0.062, 0.22,
        0.330, 0.84, 0.040, 0.28,
        0.412, 0.18, 0.070, 0.20,
        0.505, 0.58, 0.052, 0.26,
        0.588, 0.90, 0.045, 0.22,
        0.662, 0.30, 0.065, 0.24,
        0.741, 0.66, 0.050, 0.28,
        0.820, 0.12, 0.058, 0.22,
        0.895, 0.47, 0.046, 0.26,
        0.960, 0.80, 0.060, 0.20
    };

    static double SpotMask(double u, double v)
    {
        double m = 0;
        for (int i = 0; i < Spots.Length; i += 4)
        {
            double du = u - Spots[i];
            if (du > 0.5) du -= 1.0; else if (du < -0.5) du += 1.0;
            double dv = v - Spots[i + 1];
            if (dv > 0.5) dv -= 1.0; else if (dv < -0.5) dv += 1.0;
            double r = Spots[i + 2];
            double d2 = (du * du + dv * dv * 0.36) / (r * r);
            if (d2 >= 1.0) continue;
            double f = 1.0 - d2;
            m += f * f * Spots[i + 3];
        }
        return m > 1.0 ? 1.0 : m;
    }

    public static void MakeAlbedo(string path, int w, int h)
    {
        byte[] px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            double v = (y + 0.5) / h;
            for (int x = 0; x < w; x++)
            {
                double u = (x + 0.5) / w;
                double shade = 0.90 + 0.045 * Noise(u, v);
                double val = shade - SpotMask(u, v) * 0.46;
                if (val < 0) val = 0;
                if (val > 1) val = 1;
                int i = (y * w + x) * 4;
                byte bb = (byte)(val * 255.0 + 0.5);
                px[i] = bb; px[i + 1] = bb; px[i + 2] = bb; px[i + 3] = 255;
            }
        }
        WritePng(path, w, h, px);
    }

    public static void MakeNormal(string path, int w, int h, double strength)
    {
        byte[] px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            double v = (y + 0.5) / h;
            for (int x = 0; x < w; x++)
            {
                double u = (x + 0.5) / w;
                double e = 1.0 / w;
                double hu = (Noise(u + e, v) - Noise(u - e, v)) / (2 * e) / w;
                double hv = (Noise(u, v + e) - Noise(u, v - e)) / (2 * e) / h;

                double nx = -hu * strength;
                double ny = -hv * strength;
                double nz = 1.0;
                double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                nx /= len; ny /= len; nz /= len;

                int i = (y * w + x) * 4;
                px[i] = (byte)((nx * 0.5 + 0.5) * 255.0 + 0.5);
                px[i + 1] = (byte)((ny * 0.5 + 0.5) * 255.0 + 0.5);
                px[i + 2] = (byte)((nz * 0.5 + 0.5) * 255.0 + 0.5);
                px[i + 3] = 255;
            }
        }
        WritePng(path, w, h, px);
    }
}
'@

Add-Type -TypeDefinition $cs -Language CSharp

$out = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Assets\Resources\Art')
[BallTexGen]::MakeAlbedo((Join-Path $out 'BallSkin.png'), 512, 256)
[BallTexGen]::MakeNormal((Join-Path $out 'BallSkinNormal.png'), 512, 256, 12.0)

Get-ChildItem $out -Filter 'BallSkin*' | Select-Object Name, Length | Format-Table -AutoSize
