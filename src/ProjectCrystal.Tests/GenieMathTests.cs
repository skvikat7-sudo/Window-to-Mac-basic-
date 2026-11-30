using ProjectCrystal.Core.Animations;
using Xunit;

namespace ProjectCrystal.Tests;

public class GenieMathTests
{
    [Fact]
    public void NormalizeTime_ClampsStrictlyToUnitRange()
    {
        Assert.Equal(0f, GenieMath.NormalizeTime(-0.5f, 0.45f));
        Assert.Equal(0.5f, GenieMath.NormalizeTime(0.225f, 0.45f), 4);
        Assert.Equal(1f, GenieMath.NormalizeTime(2.0f, 0.45f));
        Assert.Equal(1f, GenieMath.NormalizeTime(0.1f, 0f));
    }

    [Fact]
    public void EvaluateCanonicalSlices_PreservesExactEndpoints()
    {
        var win = new GenieRect(180f, 90f, 1120f, 740f);
        var icon = new GenieRect(935f, 1009f, 50f, 50f);
        Span<GenieSlice> slices = stackalloc GenieSlice[GenieMath.DefaultSliceCount];

        // Start (progress = 0): exact window bounds
        GenieMath.EvaluateCanonicalSlices(win, icon, 0f, slices);
        Assert.Equal(win.X, slices[0].Left, 2);
        Assert.Equal(win.Right, slices[0].Right, 2);
        Assert.Equal(win.Y, slices[0].AxisPos, 2);
        Assert.Equal(win.Bottom, slices[^1].AxisPos, 2);

        // End (progress = 1): converges strictly into dock icon bounds
        GenieMath.EvaluateCanonicalSlices(win, icon, 1f, slices);
        for (int i = 0; i < slices.Length; i++)
        {
            Assert.InRange(slices[i].Left, icon.X - 0.5f, icon.X + 0.5f);
            Assert.InRange(slices[i].Right, icon.Right - 0.5f, icon.Right + 0.5f);
            Assert.InRange(slices[i].AxisPos, icon.Y, icon.Bottom);
        }
    }

    [Fact]
    public void EvaluateCanonicalSlices_RowsAreStrictlyMonotonicWithoutFolding()
    {
        var win = new GenieRect(0f, 0f, 1920f, 1080f); // Fullscreen overlapping near dock
        var icon = new GenieRect(860f, 1009f, 50f, 50f);
        Span<GenieSlice> slices = stackalloc GenieSlice[GenieMath.DefaultSliceCount];

        for (int step = 0; step <= 40; step++)
        {
            float p = step / 40f;
            GenieMath.EvaluateCanonicalSlices(win, icon, p, slices);

            for (int i = 0; i < slices.Length - 1; i++)
            {
                Assert.True(slices[i + 1].AxisPos > slices[i].AxisPos,
                    $"Row folded at step={step} p={p:F2}: row[{i}]={slices[i].AxisPos} row[{i + 1}]={slices[i + 1].AxisPos}");
                Assert.True(slices[i].Right > slices[i].Left,
                    $"Row inverted width at step={step} row={i}");
                Assert.True(slices[i + 1].UvV > slices[i].UvV);
            }
        }
    }

    [Theory]
    [InlineData(GenieDockEdge.Bottom)]
    [InlineData(GenieDockEdge.Left)]
    [InlineData(GenieDockEdge.Right)]
    [InlineData(GenieDockEdge.Top)]
    public void TransformToCanonical_SupportsAllFourDockEdgesMonotonically(GenieDockEdge edge)
    {
        const float ow = 1920f, oh = 1080f;
        var win = new GenieRect(320f, 140f, 960f, 680f);
        var icon = edge switch
        {
            GenieDockEdge.Left => new GenieRect(21f, 515f, 50f, 50f),
            GenieDockEdge.Right => new GenieRect(1849f, 515f, 50f, 50f),
            GenieDockEdge.Top => new GenieRect(935f, 21f, 50f, 50f),
            _ => new GenieRect(935f, 1009f, 50f, 50f)
        };

        GenieMath.TransformToCanonical(win, icon, ow, oh, edge, out var cWin, out var cIcon);
        Span<GenieSlice> slices = stackalloc GenieSlice[GenieMath.DefaultSliceCount];
        GenieMath.EvaluateCanonicalSlices(cWin, cIcon, 0.55f, slices);

        Assert.True(slices[^1].AxisPos > slices[0].AxisPos);
        // Dock-facing slice must narrow toward cIcon width while far slice remains wider
        float farW = slices[0].Right - slices[0].Left;
        float nearW = slices[^1].Right - slices[^1].Left;
        Assert.True(nearW < farW, $"Expected near edge ({nearW}) narrower than far edge ({farW}) for edge={edge}");
    }
}
