using System.Windows;

namespace StoreWorkbench;

/// <summary>Keep long-press timing separate from the operating system's drag loop.</summary>
public sealed class SidebarDragGesture(double horizontalThreshold, double verticalThreshold)
{
    private Point origin;
    private long pressedAt;
    public bool Active { get; private set; }
    public void Begin(Point point, long now) { origin = point; pressedAt = now; Active = true; }
    public void Reset() => Active = false;

    public bool ShouldStart(Point point, bool leftPressed, long now)
    {
        if (!Active || !leftPressed)
        { Reset(); return false; }
        var moved = Math.Abs(point.X - origin.X) >= horizontalThreshold || Math.Abs(point.Y - origin.Y) >= verticalThreshold;
        if (!moved)
            return false;
        // A quick click/motion is selection, not sorting. The user must hold before moving.
        if (now - pressedAt < 350)
        { Reset(); return false; }
        return true;
    }
}
