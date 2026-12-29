using System.Collections.Generic;
using SheetMerge.Core;
using Xunit;

namespace SheetMerge.Core.Tests
{
    public class ArrangementTests
    {
        private static List<TileSize> Tiles(params double[] widthsHeights)
        {
            List<TileSize> list = new List<TileSize>();
            for (int i = 0; i < widthsHeights.Length; i += 2)
            {
                list.Add(new TileSize(widthsHeights[i], widthsHeights[i + 1]));
            }
            return list;
        }

        [Fact]
        public void Row_StartsAtOriginAndNeverOverlaps()
        {
            List<TilePlacement> placed = ArrangementEngine.Arrange(
                Tiles(100, 50, 80, 40, 120, 60), ArrangementMode.Row, 10, false, 4);

            Assert.Equal(3, placed.Count);
            Assert.Equal(0, placed[0].X);
            Assert.Equal(0, placed[0].Y);
            Assert.Equal(110, placed[1].X);
            Assert.Equal(200, placed[2].X);
            Assert.False(ArrangementEngine.AnyOverlap(placed));
        }

        [Fact]
        public void Column_StacksUpwardsWithoutOverlap()
        {
            List<TilePlacement> placed = ArrangementEngine.Arrange(
                Tiles(100, 50, 80, 40), ArrangementMode.Column, 5, false, 4);

            Assert.Equal(0, placed[0].Y);
            Assert.Equal(55, placed[1].Y);
            Assert.Equal(0, placed[1].X);
            Assert.False(ArrangementEngine.AnyOverlap(placed));
        }

        [Fact]
        public void Grid_RespectsItemsPerRowAndRowHeights()
        {
            // Row 1 height = 70 (tallest), so row 2 starts at 70 + gap(10) = 80.
            List<TilePlacement> placed = ArrangementEngine.Arrange(
                Tiles(100, 50, 100, 70, 100, 40, 100, 40), ArrangementMode.Grid, 10, false, 2);

            Assert.Equal(0, placed[0].Y);
            Assert.Equal(0, placed[1].Y);
            Assert.Equal(80, placed[2].Y);
            Assert.Equal(80, placed[3].Y);
            Assert.Equal(0, placed[2].X);
            Assert.Equal(110, placed[3].X);
            Assert.False(ArrangementEngine.AnyOverlap(placed));
        }

        [Fact]
        public void AutoGap_IsTenPercentOfWidestTile()
        {
            double gap = ArrangementEngine.ResolveGap(Tiles(200, 10, 50, 10), 999, true);
            Assert.Equal(20, gap);
        }

        [Fact]
        public void EmptyInput_ProducesNoPlacements()
        {
            List<TilePlacement> placed = ArrangementEngine.Arrange(new List<TileSize>(), ArrangementMode.Row, 10, false, 4);
            Assert.Empty(placed);
        }
    }
}
