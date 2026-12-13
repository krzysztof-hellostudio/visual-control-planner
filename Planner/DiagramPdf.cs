using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VisualControlsBinder.Planner;

// Each page is a lossless WPF print rendering. No printer, external fonts
// or PDF software is required, including for custom and translated labels.
internal static class DiagramPdf
{
    internal const int Width = 612, Height = 792; // US Letter, in points
    private const int Scale = 4;

    internal static async Task SaveAsync(string path, int count, Func<int, DrawingVisual> drawPage)
    {
        if (count == 0)
            throw new InvalidOperationException("Add a controller before exporting a diagram.");
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a filename ending in .pdf.");
        string target = Path.GetFullPath(path);
        var original = new FileInfo(target);
        bool replace = original.Exists;
        string stage = Path.Combine(Path.GetDirectoryName(target)!, $".vcp-{Guid.NewGuid():N}.tmp");
        bool staged = false;
        try
        {
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staged = true;
                await WriteAsync(file, count, drawPage);
            }
            var current = new FileInfo(target);
            if (replace && (!current.Exists || current.Length != original.Length ||
                current.LastWriteTimeUtc != original.LastWriteTimeUtc))
                throw new IOException("The destination changed while exporting. Choose a different filename and try again.");
            File.Move(stage, target, overwrite: replace);
            staged = false;
        }
        finally
        {
            if (staged)
                File.Delete(stage);
        }
    }

    private static async Task WriteAsync(Stream file, int count, Func<int, DrawingVisual> drawPage)
    {
        var offsets = new List<long>();
        void Text(string text) => file.Write(Encoding.ASCII.GetBytes(text));
        void StartObject()
        {
            offsets.Add(file.Position);
            Text($"{offsets.Count} 0 obj\n");
        }

        Text("%PDF-1.4\n");
        StartObject();
        Text("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        StartObject();
        var pages = Enumerable.Range(0, count).Select(i => $"{4 + i * 2} 0 R");
        Text($"<< /Type /Pages /Count {count} /Kids [{string.Join(' ', pages)}] >>\nendobj\n");
        StartObject();
        string paint = $"q {Width} 0 0 {Height} 0 0 cm /Diagram Do Q\n";
        Text($"<< /Length {paint.Length} >>\nstream\n{paint}endstream\nendobj\n");
        for (int index = 0; index < count; index++)
        {
            StartObject();
            Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Width} {Height}] /Contents 3 0 R " +
                $"/Resources << /XObject << /Diagram {offsets.Count + 1} 0 R >> >> >>\nendobj\n");
            StartObject();
            var page = new RenderTargetBitmap(Width * Scale, Height * Scale, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
            page.Render(drawPage(index));
            page.Freeze();
            // Only the drawing needs the UI thread. Finish each image before
            // drawing the next so memory use stays bounded on large plans.
            await Task.Run(() =>
            {
                var rgb = new FormatConvertedBitmap(page, PixelFormats.Rgb24, null, 0);
                int stride = rgb.PixelWidth * 3;
                int size = stride * rgb.PixelHeight;
                byte[] pixels = ArrayPool<byte>.Shared.Rent(size);
                try
                {
                    rgb.CopyPixels(pixels, stride, 0);
                    using var compressed = new MemoryStream();
                    using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                        zlib.Write(pixels, 0, size);
                    Text($"<< /Type /XObject /Subtype /Image /Width {rgb.PixelWidth} /Height {rgb.PixelHeight} " +
                        $"/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressed.Length} >>\nstream\n");
                    compressed.WriteTo(file);
                    Text("\nendstream\nendobj\n");
                }
                finally { ArrayPool<byte>.Shared.Return(pixels); }
            });
        }
        long xref = file.Position;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long position in offsets)
            Text($"{position:D10} 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
