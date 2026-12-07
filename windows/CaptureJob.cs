using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Capture8K;

internal sealed class CaptureJob : IDisposable
{
    private static readonly string[] Kinds = ["reference", "baseline", "render"];
    private readonly Dictionary<string, FileStream> inputs = new(StringComparer.Ordinal);
    private readonly string workspace;
    private readonly string filename;
    private readonly int width;
    private readonly int height;
    private readonly CaptureDestination destination;
    internal string Id { get; }

    internal CaptureJob(JsonElement request, CaptureDestination destination)
    {
        this.destination = destination;
        Id = request.Text("jobId") ?? "";
        filename = request.Text("filename") ?? "";
        width = request.GetProperty("expectedWidth").GetInt32();
        height = request.GetProperty("expectedHeight").GetInt32();
        if (!Guid.TryParseExact(Id, "D", out _) ||
            !Regex.IsMatch(filename, @"\A[A-Za-z0-9._-][A-Za-z0-9 ._-]{0,139}\.png\z") ||
            width <= 0 || height <= 0 || Math.Max(width, height) is not (3840 or 7680))
            throw new InvalidDataException("Paramètres de capture invalides.");

        JsonElement certificate = request.GetProperty("certificate");
        if (!certificate.Flag("native") || !certificate.Flag("fullVisibleViewport") ||
            !certificate.TryGetProperty("upscale", out var upscale) || upscale.ValueKind != JsonValueKind.False ||
            certificate.GetProperty("targetLongEdge").GetInt32() != Math.Max(width, height))
            throw new InvalidDataException("Le navigateur n’a pas confirmé le rendu natif du cadre visible.");

        workspace = Directory.CreateTempSubdirectory("Capture8K-").FullName;
        try
        {
            foreach (string kind in Kinds)
                inputs.Add(kind, new FileStream(InputPath(kind), FileMode.CreateNew, FileAccess.Write, FileShare.None));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private string InputPath(string kind) => Path.Combine(workspace, kind + ".png");

    internal void Append(string? kind, string? data)
    {
        if (kind is null || !inputs.TryGetValue(kind, out var output) ||
            string.IsNullOrEmpty(data) || data.Length > 640 * 1024)
            throw new InvalidDataException("Morceau de capture invalide.");
        byte[] bytes = Convert.FromBase64String(data);
        if (output.Length + bytes.Length > 160L * 1024 * 1024)
            throw new InvalidDataException("Ce PNG dépasse la taille maximale prise en charge.");
        output.Write(bytes);
    }

    internal object Finish()
    {
        CloseInputs();
        var (referenceWidth, referenceHeight) = ReadPngDimensions(InputPath("reference"));
        var (baselineWidth, baselineHeight) = ReadPngDimensions(InputPath("baseline"));
        var (renderWidth, renderHeight) = ReadPngDimensions(InputPath("render"));
        if (renderWidth != width || renderHeight != height)
            throw new InvalidDataException($"Le navigateur a produit {renderWidth} × {renderHeight} au lieu de {width} × {height}.");
        if (!SameProportions(referenceWidth, referenceHeight, baselineWidth, baselineHeight) ||
            !SameProportions(referenceWidth, referenceHeight, renderWidth, renderHeight))
            throw new InvalidDataException("Certification refusée : les proportions du rendu diffèrent de la zone visible.");

        byte[] reference = Raster(InputPath("reference"));
        var baseline = Compare(reference, Raster(InputPath("baseline")));
        var render = Compare(reference, Raster(InputPath("render")));
        if (!baseline.Valid(0.010))
            throw new InvalidDataException("Certification refusée : le témoin interne diffère de la page visible.");
        if (!render.Valid(0.015))
            throw new InvalidDataException("Certification refusée : le rendu haute définition ne correspond plus à la page visible.");

        string path = SavePng();
        string? warning = null;
        if (destination.Project is not null)
        {
            try { destination.Project.QueueImport(path, Id); }
            catch (Exception error) { warning = error.Message; }
        }
        return new
        {
            type = "save-complete", jobId = Id, ok = true, path, width, height,
            premiereImportQueued = destination.Project is not null && warning is null,
            premiereImportWarning = warning,
            mirrorMeanDifference = baseline.Mean, mirrorChangedPixelRatio = baseline.Changed, mirrorEdgeMismatch = baseline.EdgeMismatch,
            renderMeanDifference = render.Mean, renderChangedPixelRatio = render.Changed, renderEdgeMismatch = render.EdgeMismatch
        };
    }

    private static bool SameProportions(int firstWidth, int firstHeight, int width, int height)
    {
        // Chrome and Gecko can independently round the short side by one pixel.
        double projected = Math.Min(width, height) * (double)Math.Max(firstWidth, firstHeight) / Math.Max(width, height);
        return (firstWidth >= firstHeight) == (width >= height)
            && Math.Abs(projected - Math.Min(firstWidth, firstHeight)) <= 2;
    }

    private static (int Width, int Height) ReadPngDimensions(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        file.ReadExactly(header);
        if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !header[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Le navigateur n’a pas transmis un PNG.");
        int width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
        int height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 || (long)width * height > 72_000_000)
            throw new InvalidDataException("Dimensions PNG invalides.");
        file.Seek(-12, SeekOrigin.End);
        file.ReadExactly(header[..12]);
        if (!header[..12].SequenceEqual(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 }))
            throw new InvalidDataException("PNG incomplet.");
        return (width, height);
    }

    private const int SampleWidth = 384;
    private const int SampleHeight = 216;

    private static byte[] Raster(string path)
    {
        using var image = Image.FromFile(path, useEmbeddedColorManagement: true);
        using var bitmap = new Bitmap(SampleWidth, SampleHeight, PixelFormat.Format32bppArgb);
        var area = new Rectangle(0, 0, SampleWidth, SampleHeight);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(image, area, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
        }
        var data = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var result = new byte[SampleWidth * SampleHeight * 4];
        try
        {
            for (int row = 0; row < SampleHeight; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, result, row * SampleWidth * 4, SampleWidth * 4);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return result;
    }

    private sealed record Comparison(double Mean, double Changed, double EdgeMismatch, int EdgeCount)
    {
        internal bool Valid(double meanLimit) =>
            Mean <= meanLimit && Changed <= 0.1 && (EdgeCount < 200 || EdgeMismatch <= 0.25);
    }

    private static Comparison Compare(byte[] first, byte[] second)
    {
        int total = 0, changed = 0;
        for (int offset = 0; offset < first.Length; offset += 4)
        {
            int blue = Math.Abs(first[offset] - second[offset]);
            int green = Math.Abs(first[offset + 1] - second[offset + 1]);
            int red = Math.Abs(first[offset + 2] - second[offset + 2]);
            total += red + green + blue;
            if (Math.Max(red, Math.Max(green, blue)) > 18) changed++;
        }
        var firstEdges = Edges(first);
        var secondEdges = Edges(second);
        var (firstCount, firstMismatch) = CountEdges(firstEdges, secondEdges);
        var (secondCount, secondMismatch) = CountEdges(secondEdges, firstEdges);
        int edgeCount = firstCount + secondCount;
        const int pixels = SampleWidth * SampleHeight;
        return new Comparison(total / (pixels * 3.0 * 255), changed / (double)pixels,
            edgeCount == 0 ? 0 : (firstMismatch + secondMismatch) / (double)edgeCount, edgeCount);
    }

    private static bool[] Edges(byte[] pixels)
    {
        var edges = new bool[SampleWidth * SampleHeight];
        int Luma(int i) => (29 * pixels[i * 4] + 150 * pixels[i * 4 + 1] + 77 * pixels[i * 4 + 2]) >> 8;
        for (int y = 0; y + 1 < SampleHeight; y++)
        for (int x = 0; x + 1 < SampleWidth; x++)
        {
            int i = y * SampleWidth + x;
            int center = Luma(i);
            edges[i] = Math.Max(Math.Abs(center - Luma(i + 1)), Math.Abs(center - Luma(i + SampleWidth))) > 22;
        }
        return edges;
    }

    private static (int Count, int Unmatched) CountEdges(bool[] first, bool[] second)
    {
        int count = 0, unmatched = 0;
        for (int y = 0; y < SampleHeight; y++)
        for (int x = 0; x < SampleWidth; x++)
        {
            if (!first[y * SampleWidth + x]) continue;
            count++;
            bool matched = false;
            for (int ny = Math.Max(0, y - 1); ny <= Math.Min(y + 1, SampleHeight - 1) && !matched; ny++)
            for (int nx = Math.Max(0, x - 1); nx <= Math.Min(x + 1, SampleWidth - 1) && !matched; nx++)
                matched = second[ny * SampleWidth + nx];
            if (!matched) unmatched++;
        }
        return (count, unmatched);
    }

    private string SavePng()
    {
        Directory.CreateDirectory(destination.Directory);
        string target = Path.Combine(destination.Directory, filename);
        string temporary = Path.Combine(destination.Directory, ".Capture8K-" + Id + ".tmp");
        try
        {
            File.Copy(InputPath("render"), temporary);
            if (File.Exists(target))
                target = Path.Combine(destination.Directory, $"{Path.GetFileNameWithoutExtension(filename)}-{Id[..8]}.png");
            File.Move(temporary, target);
            return target;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private void CloseInputs()
    {
        foreach (var stream in inputs.Values) stream.Dispose();
        inputs.Clear();
    }

    public void Dispose()
    {
        CloseInputs();
        try { Directory.Delete(workspace, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
