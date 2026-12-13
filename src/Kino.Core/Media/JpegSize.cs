namespace Kino.Core.Media;

/// <summary>
/// A JPEG's pixel size from its header (the chapter pictures, 0.6.1): the first start-of-frame marker's height and width.
/// Reads only the header; null for anything that isn't a readable JPEG.
/// </summary>
public static class JpegSize
{
    public static (int Width, int Height)? Read(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[Math.Min(64 * 1024, (int)Math.Min(f.Length, int.MaxValue))];
            int n = f.Read(head, 0, head.Length);
            return Read(head.AsSpan(0, n));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static (int Width, int Height)? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return null; // SOI
        int i = 2;
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF) return null;
            byte marker = data[i + 1];
            if (marker == 0xFF) { i++; continue; } // fill byte
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; } // no length
            int length = (data[i + 2] << 8) | data[i + 3];
            if (length < 2) return null;
            // SOF0..SOF15, except DHT (C4), JPG (C8) and DAC (CC): precision, height, width.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (i + 9 > data.Length) return null;
                int height = (data[i + 5] << 8) | data[i + 6], width = (data[i + 7] << 8) | data[i + 8];
                return width > 0 && height > 0 ? (width, height) : null;
            }
            i += 2 + length;
        }
        return null;
    }
}
