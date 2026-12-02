#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace Assets_Editor;

internal static class SpriteSheetIndex
{
    private sealed record IndexSnapshot(
        List<MainWindow.Catalog> SourceCatalog,
        int SourceCatalogCount,
        MainWindow.Catalog[] SheetsOrderedByFirstSpriteId,
        bool HasOverlappingRanges);

    private static readonly object RebuildLock = new();
    private static volatile IndexSnapshot? currentSnapshot;

    public static void Invalidate()
    {
        currentSnapshot = null;
    }

    public static MainWindow.Catalog? FindSheetContaining(long spriteId)
    {
        List<MainWindow.Catalog>? sourceCatalog = MainWindow.catalog;
        if (sourceCatalog == null)
            return null;

        IndexSnapshot snapshot = GetCurrentSnapshot(sourceCatalog);
        if (snapshot.HasOverlappingRanges)
            return FindSheetByLinearScan(sourceCatalog, spriteId);

        return FindSheetByBinarySearch(snapshot.SheetsOrderedByFirstSpriteId, spriteId);
    }

    private static IndexSnapshot GetCurrentSnapshot(List<MainWindow.Catalog> sourceCatalog)
    {
        IndexSnapshot? snapshot = currentSnapshot;
        if (IsSnapshotCurrent(snapshot, sourceCatalog))
            return snapshot!;

        lock (RebuildLock)
        {
            snapshot = currentSnapshot;
            if (IsSnapshotCurrent(snapshot, sourceCatalog))
                return snapshot!;

            IndexSnapshot rebuiltSnapshot = BuildSnapshot(sourceCatalog);
            currentSnapshot = rebuiltSnapshot;
            return rebuiltSnapshot;
        }
    }

    private static bool IsSnapshotCurrent(IndexSnapshot? snapshot, List<MainWindow.Catalog> sourceCatalog)
    {
        if (snapshot == null)
            return false;

        return ReferenceEquals(snapshot.SourceCatalog, sourceCatalog)
            && snapshot.SourceCatalogCount == sourceCatalog.Count;
    }

    private static IndexSnapshot BuildSnapshot(List<MainWindow.Catalog> sourceCatalog)
    {
        MainWindow.Catalog[] sheetsOrderedByFirstSpriteId = sourceCatalog
            .Where(HasValidSpriteRange)
            .OrderBy(sheet => sheet.FirstSpriteid)
            .ToArray();

        return new IndexSnapshot(
            sourceCatalog,
            sourceCatalog.Count,
            sheetsOrderedByFirstSpriteId,
            ContainsOverlappingRanges(sheetsOrderedByFirstSpriteId));
    }

    private static bool HasValidSpriteRange(MainWindow.Catalog sheet)
    {
        if (sheet.FirstSpriteid == int.MinValue)
            return false;

        return sheet.FirstSpriteid <= sheet.LastSpriteid;
    }

    private static bool ContainsOverlappingRanges(MainWindow.Catalog[] sheetsOrderedByFirstSpriteId)
    {
        for (int sheetIndex = 1; sheetIndex < sheetsOrderedByFirstSpriteId.Length; sheetIndex++)
        {
            MainWindow.Catalog previousSheet = sheetsOrderedByFirstSpriteId[sheetIndex - 1];
            MainWindow.Catalog currentSheet = sheetsOrderedByFirstSpriteId[sheetIndex];
            if (currentSheet.FirstSpriteid <= previousSheet.LastSpriteid)
                return true;
        }

        return false;
    }

    private static MainWindow.Catalog? FindSheetByBinarySearch(MainWindow.Catalog[] sheetsOrderedByFirstSpriteId, long spriteId)
    {
        int lowerBound = 0;
        int upperBound = sheetsOrderedByFirstSpriteId.Length - 1;
        MainWindow.Catalog? lastSheetStartingAtOrBeforeSprite = null;

        while (lowerBound <= upperBound)
        {
            int middleIndex = lowerBound + ((upperBound - lowerBound) / 2);
            MainWindow.Catalog middleSheet = sheetsOrderedByFirstSpriteId[middleIndex];

            if (middleSheet.FirstSpriteid > spriteId)
            {
                upperBound = middleIndex - 1;
                continue;
            }

            lastSheetStartingAtOrBeforeSprite = middleSheet;
            lowerBound = middleIndex + 1;
        }

        if (lastSheetStartingAtOrBeforeSprite == null)
            return null;

        if (spriteId > lastSheetStartingAtOrBeforeSprite.LastSpriteid)
            return null;

        return lastSheetStartingAtOrBeforeSprite;
    }

    private static MainWindow.Catalog? FindSheetByLinearScan(List<MainWindow.Catalog> sourceCatalog, long spriteId)
    {
        foreach (MainWindow.Catalog sheet in sourceCatalog)
        {
            if (spriteId >= sheet.FirstSpriteid && spriteId <= sheet.LastSpriteid)
                return sheet;
        }

        return null;
    }
}
