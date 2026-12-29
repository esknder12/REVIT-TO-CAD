using System;
using System.Collections.Generic;

namespace SheetMerge.Core
{
    /// <summary>Size of one sheet tile in output (DWG) millimetres.</summary>
    public struct TileSize
    {
        public double Width;
        public double Height;

        public TileSize(double width, double height)
        {
            Width = width > 0 ? width : 0;
            Height = height > 0 ? height : 0;
        }
    }

    /// <summary>Where one tile lands. Origin is the tile's lower-left corner; (0,0) is the first tile.</summary>
    public struct TilePlacement
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
        public int Row;
        public int Column;
    }

    /// <summary>
    /// Pure arrangement maths shared by the preview (Revit side) and the merger (AutoCAD side),
    /// so what the user previews is exactly what gets built. Tiles never overlap.
    /// </summary>
    public static class ArrangementEngine
    {
        public const double AutoGapFractionOfWidestTile = 0.10;

        public static double ResolveGap(IList<TileSize> tiles, double gapMm, bool gapIsAuto)
        {
            if (gapIsAuto)
            {
                double widest = 0;
                if (tiles != null)
                {
                    for (int i = 0; i < tiles.Count; i++)
                    {
                        if (tiles[i].Width > widest) widest = tiles[i].Width;
                    }
                }
                return widest * AutoGapFractionOfWidestTile;
            }
            return gapMm > 0 && !double.IsNaN(gapMm) ? gapMm : 0;
        }

        public static int ResolveColumns(int tileCount, ArrangementMode mode, int itemsPerRow)
        {
            if (tileCount <= 0) return 1;
            if (mode == ArrangementMode.Row) return tileCount;
            if (mode == ArrangementMode.Column) return 1;
            int cols = itemsPerRow;
            if (cols < 1) cols = (int)Math.Ceiling(Math.Sqrt(tileCount));
            if (cols > tileCount) cols = tileCount;
            return cols;
        }

        /// <summary>
        /// Row: every tile in one line from the origin. Column: every tile stacked upwards.
        /// Grid: itemsPerRow tiles per row, each row as tall as its tallest tile.
        /// </summary>
        public static List<TilePlacement> Arrange(IList<TileSize> tiles, ArrangementMode mode, double gapMm, bool gapIsAuto, int itemsPerRow)
        {
            List<TilePlacement> result = new List<TilePlacement>();
            if (tiles == null || tiles.Count == 0) return result;

            double gap = ResolveGap(tiles, gapMm, gapIsAuto);
            int columns = ResolveColumns(tiles.Count, mode, itemsPerRow);

            if (mode == ArrangementMode.Column)
            {
                double y = 0;
                for (int i = 0; i < tiles.Count; i++)
                {
                    TilePlacement p = new TilePlacement();
                    p.X = 0;
                    p.Y = y;
                    p.Width = tiles[i].Width;
                    p.Height = tiles[i].Height;
                    p.Row = i;
                    p.Column = 0;
                    result.Add(p);
                    y += tiles[i].Height + gap;
                }
                return result;
            }

            // Row and Grid share the same walk; Row simply has one row.
            double cursorX = 0;
            double cursorY = 0;
            double rowHeight = 0;
            for (int i = 0; i < tiles.Count; i++)
            {
                int column = i % columns;
                int row = i / columns;
                if (column == 0 && i > 0)
                {
                    cursorY += rowHeight + gap;
                    cursorX = 0;
                    rowHeight = 0;
                }
                TilePlacement p = new TilePlacement();
                p.X = cursorX;
                p.Y = cursorY;
                p.Width = tiles[i].Width;
                p.Height = tiles[i].Height;
                p.Row = row;
                p.Column = column;
                result.Add(p);
                cursorX += tiles[i].Width + gap;
                if (tiles[i].Height > rowHeight) rowHeight = tiles[i].Height;
            }
            return result;
        }

        /// <summary>True when any two placed tiles overlap (used by tests and the verify step).</summary>
        public static bool AnyOverlap(IList<TilePlacement> placements)
        {
            if (placements == null) return false;
            for (int i = 0; i < placements.Count; i++)
            {
                for (int j = i + 1; j < placements.Count; j++)
                {
                    TilePlacement a = placements[i];
                    TilePlacement b = placements[j];
                    bool overlapX = a.X < b.X + b.Width && b.X < a.X + a.Width;
                    bool overlapY = a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
                    if (overlapX && overlapY) return true;
                }
            }
            return false;
        }

        public static string Describe(ArrangementMode mode, int itemsPerRow, int tileCount)
        {
            switch (mode)
            {
                case ArrangementMode.Column: return "Column";
                case ArrangementMode.Grid:
                    int cols = ResolveColumns(tileCount, ArrangementMode.Grid, itemsPerRow);
                    return "Grid · " + cols + (cols == 1 ? " per row" : " per row");
                default: return "Single row";
            }
        }
    }
}
