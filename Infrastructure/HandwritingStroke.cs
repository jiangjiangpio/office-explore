using System.Windows.Ink;
using System.Windows.Input;

namespace OfficeTouchBar.Infrastructure;

// One physical contact owns one ISF stroke. Append whole packets, including
// pressure; another finger, a promoted mouse event or a pause cannot split it.
internal sealed class HandwritingStroke
{
    // The complete stroke stays off the visual tree until release. On long
    // curves, mutating a displayed Stroke would invalidate its entire geometry
    // on every packet. Only the most recent preview segment needs to change.
    private const int PreviewPoints = 96;
    private Stroke? _stroke;
    private Stroke? _tail;
    private StrokeCollection? _preview;
    private StrokeCollection? _page;
    internal int? Owner { get; private set; }

    internal bool Begin(int id, StylusPointCollection points, DrawingAttributes attributes,
        StrokeCollection page, StrokeCollection preview)
    {
        if (Owner.HasValue || points.Count == 0) return false;
        _stroke = new Stroke(points.Clone(), attributes.Clone());
        Owner = id;
        _page = page;
        _preview = preview;
        AppendPreview(points);
        return true;
    }

    internal void Append(int id, StylusPointCollection points)
    {
        if (Owner != id || _stroke is null || points.Count == 0) return;
        _stroke.StylusPoints.Add(points);
        AppendPreview(points);
    }

    internal Stroke? Snapshot() => _stroke?.Clone();

    private void AppendPreview(StylusPointCollection points)
    {
        int offset = 0;
        while (offset < points.Count)
        {
            if (_tail is null || _tail.StylusPoints.Count >= PreviewPoints)
            {
                var first = _tail is null ? points[offset++] : _tail.StylusPoints[^1];
                _tail = new Stroke(new StylusPointCollection(points.Description) { first }, _stroke!.DrawingAttributes);
                _preview!.Add(_tail);
            }
            int count = Math.Min(PreviewPoints - _tail.StylusPoints.Count, points.Count - offset);
            if (count == 0) continue;
            var block = new StylusPointCollection(points.Description, count);
            for (int i = 0; i < count; ++i) block.Add(points[offset++]);
            _tail.StylusPoints.Add(block);
        }
    }

    internal bool End(int id)
    {
        if (Owner != id) return false;
        _page!.Add(_stroke!);
        _preview!.Clear();
        _preview = null;
        _page = null;
        _tail = null;
        Owner = null;
        _stroke = null;
        return true;
    }
}
