#nullable enable
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Assets_Editor;

internal static class SpriteSheetLoader
{
    private const int MaximumCachedDecodedSprites = 40000;

    private static readonly ConditionalWeakTable<MainWindow.Catalog, object> SheetDecodeLocks = new();
    private static ConcurrentQueue<(int SpriteId, MemoryStream SpriteStream)> decodedSpritesInLoadOrder = new();
    private static int cachedDecodedSpriteCount;

    public static void Reset()
    {
        decodedSpritesInLoadOrder = new ConcurrentQueue<(int SpriteId, MemoryStream SpriteStream)>();
        Interlocked.Exchange(ref cachedDecodedSpriteCount, 0);
    }

    public static MemoryStream? LoadSpriteFromSheet(MainWindow.Catalog sheet, int requestedSpriteId)
    {
        object sheetDecodeLock = SheetDecodeLocks.GetValue(sheet, _ => new object());
        MemoryStream? requestedSpriteStream;

        lock (sheetDecodeLock)
        {
            if (MainWindow.SprLists.TryGetValue(requestedSpriteId, out MemoryStream? alreadyLoadedStream) && alreadyLoadedStream != null)
                return alreadyLoadedStream;

            using Bitmap sheetBitmap = sheet.LoadSpriteSheet();
            MemoryStream?[] slicedSpriteStreams = SliceSheetIntoPngStreams(sheetBitmap, sheet);
            requestedSpriteStream = StoreSlicedSprites(sheet, slicedSpriteStreams, requestedSpriteId);
        }

        EvictOldestDecodedSpritesOverLimit();
        return requestedSpriteStream;
    }

    private static MemoryStream? StoreSlicedSprites(MainWindow.Catalog sheet, MemoryStream?[] slicedSpriteStreams, int requestedSpriteId)
    {
        MemoryStream? requestedSpriteStream = null;
        ConcurrentQueue<(int SpriteId, MemoryStream SpriteStream)> loadOrderQueue = decodedSpritesInLoadOrder;

        for (int tileIndex = 0; tileIndex < slicedSpriteStreams.Length; tileIndex++)
        {
            if (slicedSpriteStreams[tileIndex] is not MemoryStream slicedSpriteStream)
                continue;

            int spriteId = sheet.FirstSpriteid + tileIndex;
            MemoryStream storedSpriteStream = MainWindow.SprLists.AddOrUpdate(
                spriteId,
                slicedSpriteStream,
                (_, existingSpriteStream) => existingSpriteStream ?? slicedSpriteStream);

            if (spriteId == requestedSpriteId)
                requestedSpriteStream = storedSpriteStream;

            if (!ReferenceEquals(storedSpriteStream, slicedSpriteStream))
                continue;

            loadOrderQueue.Enqueue((spriteId, slicedSpriteStream));
            Interlocked.Increment(ref cachedDecodedSpriteCount);
        }

        return requestedSpriteStream;
    }

    private static void EvictOldestDecodedSpritesOverLimit()
    {
        ConcurrentQueue<(int SpriteId, MemoryStream SpriteStream)> loadOrderQueue = decodedSpritesInLoadOrder;

        while (Volatile.Read(ref cachedDecodedSpriteCount) > MaximumCachedDecodedSprites)
        {
            if (!loadOrderQueue.TryDequeue(out (int SpriteId, MemoryStream SpriteStream) oldestDecodedSprite))
                return;

            Interlocked.Decrement(ref cachedDecodedSpriteCount);
            MainWindow.SprLists.TryUpdate(oldestDecodedSprite.SpriteId, null!, oldestDecodedSprite.SpriteStream);
        }
    }

    private static MemoryStream?[] SliceSheetIntoPngStreams(Bitmap sheetBitmap, MainWindow.Catalog sheet)
    {
        if (sheet.SpriteType < 0)
            return [];

        DatEditor.SpriteLayout spriteLayout = DatEditor.GetSpriteLayout(sheet.SpriteType);
        int spritesDeclaredInSheet = sheet.LastSpriteid - sheet.FirstSpriteid + 1;
        int spritesThatFitInSheet = spriteLayout.Cols * spriteLayout.Rows;
        int spritesToSlice = Math.Max(0, Math.Min(spritesDeclaredInSheet, spritesThatFitInSheet));

        if (!SupportsRawPixelCopy(sheetBitmap.PixelFormat))
            return SliceSheetWithGraphics(sheetBitmap, spriteLayout, spritesToSlice);

        return SliceSheetWithRawPixelCopy(sheetBitmap, spriteLayout, spritesToSlice);
    }

    private static bool SupportsRawPixelCopy(PixelFormat pixelFormat)
    {
        return pixelFormat is PixelFormat.Format24bppRgb
            or PixelFormat.Format32bppRgb
            or PixelFormat.Format32bppArgb
            or PixelFormat.Format32bppPArgb;
    }

    private static MemoryStream?[] SliceSheetWithRawPixelCopy(Bitmap sheetBitmap, DatEditor.SpriteLayout spriteLayout, int spritesToSlice)
    {
        PixelFormat sheetPixelFormat = sheetBitmap.PixelFormat;
        int bytesPerPixel = Image.GetPixelFormatSize(sheetPixelFormat) / 8;
        byte[] sheetPixels = CopySheetPixels(sheetBitmap, out int sheetStride);
        MemoryStream?[] slicedSpriteStreams = new MemoryStream?[spritesToSlice];

        Parallel.For(0, spritesToSlice, tileIndex =>
        {
            int tileRow = tileIndex / spriteLayout.Cols;
            int tileColumn = tileIndex % spriteLayout.Cols;
            int sourceRowOffset = tileRow * spriteLayout.SpriteSizeY;
            int sourceColumnByteOffset = tileColumn * spriteLayout.SpriteSizeX * bytesPerPixel;
            int tileRowByteLength = spriteLayout.SpriteSizeX * bytesPerPixel;

            using Bitmap tileBitmap = new(spriteLayout.SpriteSizeX, spriteLayout.SpriteSizeY, sheetPixelFormat);
            BitmapData tilePixelData = tileBitmap.LockBits(
                new Rectangle(0, 0, spriteLayout.SpriteSizeX, spriteLayout.SpriteSizeY),
                ImageLockMode.WriteOnly,
                sheetPixelFormat);

            try
            {
                for (int tilePixelRow = 0; tilePixelRow < spriteLayout.SpriteSizeY; tilePixelRow++)
                {
                    int sourceByteOffset = ((sourceRowOffset + tilePixelRow) * sheetStride) + sourceColumnByteOffset;
                    IntPtr destinationRowAddress = IntPtr.Add(tilePixelData.Scan0, tilePixelRow * tilePixelData.Stride);
                    Marshal.Copy(sheetPixels, sourceByteOffset, destinationRowAddress, tileRowByteLength);
                }
            }
            finally
            {
                tileBitmap.UnlockBits(tilePixelData);
            }

            slicedSpriteStreams[tileIndex] = EncodeAsPng(tileBitmap);
        });

        return slicedSpriteStreams;
    }

    private static byte[] CopySheetPixels(Bitmap sheetBitmap, out int sheetStride)
    {
        BitmapData sheetPixelData = sheetBitmap.LockBits(
            new Rectangle(0, 0, sheetBitmap.Width, sheetBitmap.Height),
            ImageLockMode.ReadOnly,
            sheetBitmap.PixelFormat);

        try
        {
            sheetStride = Math.Abs(sheetPixelData.Stride);
            byte[] sheetPixels = new byte[sheetStride * sheetBitmap.Height];
            Marshal.Copy(sheetPixelData.Scan0, sheetPixels, 0, sheetPixels.Length);
            return sheetPixels;
        }
        finally
        {
            sheetBitmap.UnlockBits(sheetPixelData);
        }
    }

    private static MemoryStream?[] SliceSheetWithGraphics(Bitmap sheetBitmap, DatEditor.SpriteLayout spriteLayout, int spritesToSlice)
    {
        MemoryStream?[] slicedSpriteStreams = new MemoryStream?[spritesToSlice];

        for (int tileIndex = 0; tileIndex < spritesToSlice; tileIndex++)
        {
            int tileRow = tileIndex / spriteLayout.Cols;
            int tileColumn = tileIndex % spriteLayout.Cols;
            Rectangle sourceRectangle = new(
                tileColumn * spriteLayout.SpriteSizeX,
                tileRow * spriteLayout.SpriteSizeY,
                spriteLayout.SpriteSizeX,
                spriteLayout.SpriteSizeY);

            using Bitmap tileBitmap = new(spriteLayout.SpriteSizeX, spriteLayout.SpriteSizeY, sheetBitmap.PixelFormat);
            using (Graphics tileGraphics = Graphics.FromImage(tileBitmap))
            {
                tileGraphics.DrawImage(
                    sheetBitmap,
                    new Rectangle(0, 0, spriteLayout.SpriteSizeX, spriteLayout.SpriteSizeY),
                    sourceRectangle,
                    GraphicsUnit.Pixel);
            }

            slicedSpriteStreams[tileIndex] = EncodeAsPng(tileBitmap);
        }

        return slicedSpriteStreams;
    }

    private static MemoryStream EncodeAsPng(Bitmap tileBitmap)
    {
        MemoryStream pngStream = new();
        tileBitmap.Save(pngStream, ImageFormat.Png);
        return pngStream;
    }
}
