namespace AppIsle.Core;

// Positions are in grid units, indexed by the original tile, even during a preview.
public sealed class TileDragLayout
{
    readonly TileSize[] sizes;
    readonly int columns;
    public int Source { get; }
    public int Target { get; private set; }
    public Cell[] Original { get; }
    public Cell[] Positions { get; private set; }

    public TileDragLayout(TileSize[] sizes, int columns, int source)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(source);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(source, sizes.Length);
        this.sizes = sizes;
        this.columns = columns;
        Source = Target = source;
        Positions = Original = TileGrid.Pack(sizes, columns).ToArray();
    }

    // Test the resting grid, never the moving tiles. A small dead band prevents flicker at seams.
    public bool PointAt(double x, double y)
    {
        if (x < 0 || y < 0 || x >= columns) return false;
        const double margin = .07;
        int next = Array.FindIndex(Original, c =>
            x >= c.X + margin && x <= c.X + c.Width - margin &&
            y >= c.Y + margin && y <= c.Y + c.Height - margin);
        var last = Original[^1];
        if (next < 0 && y >= last.Y && (y >= last.Y + last.Height || x > last.X + last.Width) &&
            !Original.Any(c => y < c.Y + c.Height && (c.Y > y || c.X + c.Width > x)))
            next = Original.Length - 1;
        if (next < 0 || next == Target) return false;
        Target = next;
        if (Target == Source) { Positions = Original; return true; }

        var order = Enumerable.Range(0, sizes.Length).ToList();
        order.RemoveAt(Source);
        order.Insert(Target, Source);
        var preview = new Cell[order.Count];
        int i = 0;
        foreach (var cell in TileGrid.Pack(order.Select(index => sizes[index]), columns))
            preview[order[i++]] = cell;
        Positions = preview;
        return true;
    }
}

// Analytic critically damped motion retains velocity when another slot is crossed mid-animation.
public struct TileSpring
{
    public double Value { get; private set; }
    double velocity;

    public void Snap(double value) { Value = value; velocity = 0; }

    public void Advance(double goal, double seconds)
    {
        const double rate = 36;
        double error = Value - goal;
        double slope = velocity + rate * error;
        double decay = Math.Exp(-rate * seconds);
        Value = goal + (error + slope * seconds) * decay;
        velocity = (velocity - rate * slope * seconds) * decay;
    }
}
