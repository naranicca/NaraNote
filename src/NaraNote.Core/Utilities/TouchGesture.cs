namespace NaraNote.Core.Utilities;

public enum TouchAction { None, Tap, Drag, ContextMenu }

// A second finger changes the whole gesture, even if it is the first one lifted.
public sealed class TouchGesture(uint firstId, double x, double y, long startedAt)
{
    private const double DragThreshold = 6;
    private const int TwoFingerTapMilliseconds = 500;
    private readonly Dictionary<uint, (double X, double Y)> _contacts = new() { [firstId] = (x, y) };
    private bool _multiple, _moved, _canceled;

    public bool IsComplete => _contacts.Count == 0;
    public bool Contains(uint id) => _contacts.ContainsKey(id);

    public void Add(uint id, double x, double y)
    {
        if (IsComplete || !_contacts.TryAdd(id, (x, y))) return;
        if (_multiple || _moved) _canceled = true;
        _multiple = true;
    }

    public TouchAction Update(uint id, double x, double y, bool released, long now)
    {
        if (!_contacts.TryGetValue(id, out var start)) return TouchAction.None;
        _moved |= Math.Abs(x - start.X) >= DragThreshold || Math.Abs(y - start.Y) >= DragThreshold;
        if (released) _contacts.Remove(id);

        if (_canceled) return TouchAction.None;
        if (_multiple)
            return IsComplete && !_moved && now - startedAt <= TwoFingerTapMilliseconds
                ? TouchAction.ContextMenu : TouchAction.None;
        if (_moved) return TouchAction.Drag;
        return released ? TouchAction.Tap : TouchAction.None;
    }
}
