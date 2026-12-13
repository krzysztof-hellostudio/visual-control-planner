using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisualControlsBinder.Hardware;
using VisualControlsBinder.Hardware.Custom;

namespace VisualControlsBinder.Planner;

internal static class DiagramPrintPage
{
    private const double Margin = 26;
    private const double Width = DiagramPdf.Width - Margin * 2;
    private const double Gap = 12;
    private static readonly Typeface Regular = new("Segoe UI");
    private static readonly Typeface Bold = new("Segoe UI Semibold");
    private static readonly Brush Ink = ColorBrush(29, 35, 43);
    private static readonly Brush Muted = ColorBrush(77, 88, 102);
    private static readonly Brush Accent = ColorBrush(135, 80, 10);
    private static readonly Brush Marker = ColorBrush(255, 201, 99);
    private static readonly Brush Surface = ColorBrush(246, 247, 249);
    private static readonly Pen Rule = new(ColorBrush(210, 215, 222), .65);

    static DiagramPrintPage() => Rule.Freeze();

    private sealed record Entry(int? Number, string Heading, string[] Lines);
    private sealed record Card(int? Number, FormattedText Title, FormattedText Body)
    {
        internal double Height => Math.Max(14, Title.Height) + Body.Height + 11;
    }

    internal static DrawingVisual Draw(DiagramDevice? device, IReadOnlyList<DiagramBinding> bindings,
        Func<string, BitmapSource?> photo, string game, string shift, int page, int count)
    {
        var surface = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(surface, BitmapScalingMode.HighQuality);
        using var dc = surface.RenderOpen();
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, DiagramPdf.Width, DiagramPdf.Height));
        var heading = Text($"VCP   /   BINDING DIAGRAM     ·     {game}", 9, Accent, Width - 60, true);
        dc.DrawText(heading, new Point(Margin, Margin));
        var index = Text($"{page}  /  {count}", 9, Muted, 60, true);
        dc.DrawText(index, new Point(Margin + Width - index.Width, Margin));
        var title = Text(device?.Hardware.Name ?? "OTHER GAME INPUTS", 16, Ink, Width, true);
        double top = Margin + heading.Height + 3;
        dc.DrawText(title, new Point(Margin, top));
        top += title.Height + 5;
        if (!string.IsNullOrWhiteSpace(shift))
        {
            var legend = Text(shift, 8.5, Muted, Width);
            dc.DrawText(legend, new Point(Margin, top));
            top += legend.Height + 4;
        }

        var markers = new Dictionary<string, int>();
        var entries = Entries(device?.Hardware, bindings, markers);
        double room = DiagramPdf.Height - Margin - top;
        int views = device?.Hardware.Views.Count ?? 0;
        double minPhotos = views == 0 ? 0 : Math.Min(room * .46, views > 4 ? 245 : 185);
        if (room <= 50)
            throw new InvalidOperationException("Shorten the controller name to fit the diagram page.");

        // Measure wrapped labels at print size. Reduce the scale only if a dense
        // panel would overflow. Each control and all of its layers stay together.
        int columns = entries.Count <= 1 ? 1 : entries.Count < 16 ? 2 : 3;
        double scale = 1;
        while (true)
        {
            double width = (Width / scale + Gap) / columns - Gap;
            var cards = entries.Select(entry => new Card(entry.Number,
                Text(entry.Heading, 9.5, Ink, width - 19, true),
                Text(string.Join('\n', entry.Lines), 9, Muted, width - 19))).ToArray();
            double height = ColumnHeight(cards, columns);
            if (height * scale > room - minPhotos)
            {
                scale *= Math.Clamp((room - minPhotos) / (height * scale), .70, .96);
                if (scale < .1)
                    throw new InvalidOperationException("Too much text to fit this controller on one PDF page.");
                continue;
            }
            if (views != 0)
            {
                double photos = Math.Min(room * .56, room - height * scale);
                DrawViews(dc, device!, photo, markers, top, photos);
                top += photos;
            }
            dc.PushTransform(new TranslateTransform(Margin, top));
            dc.PushTransform(new ScaleTransform(scale, scale));
            double x = 0, y = 0;
            foreach (var card in cards)
            {
                if (y + card.Height > height)
                {
                    y = 0;
                    x += width + Gap;
                }
                dc.DrawLine(Rule, new Point(x, y), new Point(x + width, y));
                if (card.Number is { } number)
                    Badge(dc, new Point(x + 7, y + 11), number);
                double start = x + (card.Number.HasValue ? 19 : 0);
                dc.DrawText(card.Title, new Point(start, y + 4));
                dc.DrawText(card.Body, new Point(start, y + 5 + Math.Max(14, card.Title.Height)));
                y += card.Height;
            }
            dc.Pop();
            dc.Pop();
            break;
        }
        return surface;
    }

    private static double ColumnHeight(Card[] cards, int columns)
    {
        double high = cards.Sum(card => card.Height);
        double low = high / columns;
        while (high - low > .25)
        {
            double trial = (low + high) / 2;
            int needed = 1;
            double filled = 0;
            foreach (var card in cards)
            {
                if (card.Height > trial)
                {
                    needed = columns + 1;
                    break;
                }
                if (filled + card.Height > trial)
                {
                    needed++;
                    filled = 0;
                }
                filled += card.Height;
            }
            if (needed > columns)
                low = trial;
            else
                high = trial;
        }
        return high;
    }

    private static List<Entry> Entries(HardwareDefinition? hardware, IReadOnlyList<DiagramBinding> bindings,
        Dictionary<string, int> markers)
    {
        var entries = new List<Entry>();
        var controls = hardware?.Controls.ToDictionary(c => c.Id) ?? [];
        var gestures = controls.Values.ToLookup(c => c.Location ?? c.Id);
        var rows = bindings.ToLookup(row => row.Address?.Control);
        var placed = new HashSet<string>();
        // Reuse a location's number wherever the same control appears in a
        // second photo. Show its complete list of bindings just once.
        foreach (var view in hardware?.Views ?? [])
        {
            foreach (var spot in view.Hotspots)
            {
                var anchor = controls[spot.ControlId];
                string location = anchor.Location ?? anchor.Id;
                if (!placed.Add(location))
                    continue;
                var group = gestures[location].ToArray();
                string name = DiagramControlCard.DefaultHeading(group, DiagramControlCard.IsDirectionalHat(group));
                var lines = group.SelectMany(gesture =>
                {
                    string shortName = DiagramControlCard.ShortGesture(gesture);
                    if (shortName.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))
                        shortName = shortName[(name.Length + 1)..];
                    return rows[gesture.Id].Select(row => Label(row, group.Length > 1 ? shortName : null));
                }).ToArray();
                if (lines.Length == 0)
                    continue;
                int number = entries.Count + 1;
                foreach (var gesture in group)
                    markers[gesture.Id] = number;
                entries.Add(new Entry(number, name, lines));
            }
        }
        foreach (var group in bindings.Where(row => row.Address == null || !markers.ContainsKey(row.Address.Control))
            .GroupBy(row => row.InputDetail ?? row.Address?.Control ?? "Unplaced input"))
            entries.Add(new Entry(null, group.Key, group.Select(row => Label(row, null)).ToArray()));
        if (entries.Count == 0)
            entries.Add(new Entry(null, "No assignments", ["This controller has no bindings in the current plan."]));
        return entries;
    }

    private static string Label(DiagramBinding row, string? gesture)
    {
        string? layer = row.Address?.Layer;
        if (layer == "Normal")
            layer = null;
        else if (layer is not null)
            layer = DiagramControlCard.DisplayLayer(layer);
        return string.Join("  ·  ", new[] { gesture, layer, row.Label, row.Inherited ? "inherited" : null }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static void DrawViews(DrawingContext dc, DiagramDevice device, Func<string, BitmapSource?> photo,
        Dictionary<string, int> markers, double top, double height)
    {
        var hardware = device.Hardware;
        int count = hardware.Views.Count;
        int rows = (count + 3) / 4;
        int columns = (count + rows - 1) / rows;
        double slotHeight = (height - 7) / rows;
        for (int i = 0; i < count; i++)
        {
            int row = i / columns;
            double width = Width / Math.Min(columns, count - row * columns);
            double x = Margin + (i % columns) * width;
            double y = top + row * slotHeight;
            var view = hardware.Views[i];
            var label = Text(view.Name, 8.5, Muted, width - 12, true);
            label.TextAlignment = TextAlignment.Center;
            dc.DrawRoundedRectangle(Surface, null, new Rect(x + 2, y + 2, width - 4, slotHeight - 4), 4, 4);
            dc.DrawText(label, new Point(x + 6, y + 5));

            bool mirror = hardware.IsViewMirrored(view);
            var image = string.IsNullOrEmpty(view.Image) ? null : photo(view.Image);
            var crop = new Rect(0, 0, 1, 1);
            if (image != null)
            {
                // Catalog coordinates include transparent margins. Keep any
                // off-silhouette anchors inside the crop and normalize below.
                var visible = DeviceThumbnailCache.VisibleBounds(image);
                if (!visible.IsEmpty)
                {
                    double px = image.PixelWidth, py = image.PixelHeight;
                    var pixels = new Rect(visible.X, visible.Y, visible.Width, visible.Height);
                    foreach (var spot in view.Hotspots)
                        pixels.Union(new Point(spot.X * px, spot.Y * py));
                    int left = (int)pixels.Left, upper = (int)pixels.Top;
                    int across = (int)Math.Ceiling(pixels.Right) - left, down = (int)Math.Ceiling(pixels.Bottom) - upper;
                    crop = new Rect(left / px, upper / py, across / px, down / py);
                    image = new CroppedBitmap(image, new Int32Rect(left, upper, across, down));
                }
            }
            else if (device.Custom != null)
            {
                var panel = CustomPanelDrawing.CreatePanel(device.Custom, Muted, Ink);
                panel.Measure(new Size(panel.Width, panel.Height));
                panel.Arrange(new Rect(0, 0, panel.Width, panel.Height));
                var drawing = new DrawingVisual();
                using (var context = drawing.RenderOpen())
                    context.DrawRectangle(new VisualBrush(panel), null, new Rect(0, 0, panel.Width, panel.Height));
                var bitmap = new RenderTargetBitmap((int)panel.Width, (int)panel.Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(drawing);
                image = bitmap;
            }
            double available = slotHeight - label.Height - 23;
            if (available <= 0)
                throw new InvalidOperationException("A controller view label is too long to fit on the diagram.");
            double aspect = image == null ? 1 : image.PixelWidth / (double)image.PixelHeight;
            double w = Math.Min(width - 22, available * aspect);
            double h = w / aspect;
            var rect = new Rect(x + (width - w) / 2, y + label.Height + 13 + (available - h) / 2, w, h);
            if (image != null)
            {
                if (mirror)
                    dc.PushTransform(new ScaleTransform(-1, 1, x + width / 2, 0));
                dc.DrawImage(image, rect);
                if (mirror)
                    dc.Pop();
            }
            var badges = new List<(Point Position, int Number)>();
            var bounds = new Rect(x + 10, y + label.Height + 12, width - 20, available + 2);
            foreach (var spot in view.Hotspots)
            {
                if (!markers.TryGetValue(spot.ControlId, out int number))
                    continue;
                double u = (spot.X - crop.Left) / crop.Width;
                double v = (spot.Y - crop.Top) / crop.Height;
                var point = new Point(rect.X + (mirror ? 1 - u : u) * w, rect.Y + v * h);
                var position = FreePosition(point, bounds, badges);
                if (position != point)
                {
                    dc.DrawLine(new Pen(Brushes.White, 2.2), point, position);
                    dc.DrawLine(new Pen(Ink, .9), point, position);
                    dc.DrawEllipse(Marker, new Pen(Ink, .55), point, 1.6, 1.6);
                }
                badges.Add((position, number));
            }
            foreach (var (position, number) in badges)
                Badge(dc, position, number);
        }
    }

    private static Point FreePosition(Point anchor, Rect bounds, List<(Point Position, int Number)> badges)
    {
        // Crowded hats and button banks often have centers closer than the
        // size of a readable number. Find a nearby free spot for a leader.
        for (int ring = 0; ring <= 22; ring++)
            for (int step = 0; step < 16; step++)
            {
                double angle = step * Math.PI / 8;
                var point = anchor + new Vector(Math.Cos(angle), Math.Sin(angle)) * (4 * ring);
                if (bounds.Contains(point) && badges.All(badge => (badge.Position - point).LengthSquared >= 196))
                    return point;
                if (ring == 0)
                    break;
            }
        return anchor;
    }

    private static void Badge(DrawingContext dc, Point center, int number)
    {
        dc.DrawEllipse(Marker, new Pen(Brushes.White, 1.75), center, 6.3, 6.3);
        dc.DrawEllipse(null, new Pen(Ink, .6), center, 6.3, 6.3);
        var text = Text(number.ToString(CultureInfo.InvariantCulture), number < 100 ? 7.5 : 6, Ink, 20, true);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2 - .25));
    }

    private static FormattedText Text(string text, double size, Brush color, double width, bool bold = false) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Regular, size, color, 4)
        { MaxTextWidth = width, Trimming = TextTrimming.None };

    private static Brush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
