using System.Security.Cryptography;
using ChatRoom.Api.Storage;
using SkiaSharp;

namespace ChatRoom.Api.Files;

public sealed record ThumbnailResult(string StorageKey, int Width, int Height, byte[] Bytes);

// Server-side thumbnail generation (Phase 3). Never trusts the client. SkiaSharp (MIT).
public interface IThumbnailService
{
    // Returns null when the file is not a static raster image we can thumbnail
    // (svg/gif/heic/etc.) or when it exceeds the decompression-bomb limit.
    Task<ThumbnailResult?> GenerateAsync(string storageKey, string mime, CancellationToken ct);

    // Phase 1 item 4: decode + re-encode at full size so EXIF/metadata is stripped
    // (avatars). Returns null when the image cannot be decoded as a static raster.
    Task<ThumbnailResult?> StripAsync(string storageKey, string mime, CancellationToken ct);
}

public class ThumbnailService : IThumbnailService
{
    private const int MaxSide = 320;
    private const long MaxPixels = 50_000_000; // reject > 50 MP (decompression bomb)

    private readonly IFileStorage _storage;
    public ThumbnailService(IFileStorage storage) => _storage = storage;

    public async Task<ThumbnailResult?> GenerateAsync(string storageKey, string mime, CancellationToken ct)
    {
        // Only static raster images; skip gif (animated), svg, heic, etc.
        if (mime is not ("image/jpeg" or "image/png" or "image/webp")) return null;

        byte[] bytes;
        using (var obj = await _storage.OpenReadAsync(storageKey, ct))
        using (var ms = new MemoryStream())
        {
            await obj.Stream.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        using var codec = SKCodec.Create(new SKMemoryStream(bytes));
        if (codec is null) return null;

        // Animated images (multi-frame) are skipped.
        if (codec.FrameCount > 1) return null;

        var w = codec.Info.Width;
        var h = codec.Info.Height;
        if ((long)w * h > MaxPixels) return null;

        var scale = Math.Min(1.0, (double)MaxSide / Math.Max(w, h));
        var tw = Math.Max(1, (int)Math.Round(w * scale));
        var th = Math.Max(1, (int)Math.Round(h * scale));

        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return null;

        using var resized = bitmap.Resize(new SKImageInfo(tw, th), SKFilterQuality.High);
        if (resized is null) return null;

        using var image = SKImage.FromBitmap(resized);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 80);
        var thumbBytes = data.ToArray();

        var key = "thumb_" + Guid.NewGuid().ToString("N");
        await _storage.PutObjectAsync(key, thumbBytes, "image/webp", ct);

        return new ThumbnailResult(key, tw, th, thumbBytes);
    }

    public async Task<ThumbnailResult?> StripAsync(string storageKey, string mime, CancellationToken ct)
    {
        if (mime is not ("image/jpeg" or "image/png" or "image/webp")) return null;

        byte[] bytes;
        using (var obj = await _storage.OpenReadAsync(storageKey, ct))
        using (var ms = new MemoryStream())
        {
            await obj.Stream.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        using var codec = SKCodec.Create(new SKMemoryStream(bytes));
        if (codec is null) return null;

        var w = codec.Info.Width;
        var h = codec.Info.Height;
        if ((long)w * h > MaxPixels) return null;

        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return null;

        // Re-encode from raw pixels: container metadata (EXIF, comments, XMP) is dropped.
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 90);
        var strippedBytes = data.ToArray();

        var key = "stripped_" + Guid.NewGuid().ToString("N");
        await _storage.PutObjectAsync(key, strippedBytes, "image/webp", ct);

        return new ThumbnailResult(key, w, h, strippedBytes);
    }
}