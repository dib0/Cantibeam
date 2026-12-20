using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Cantibeam.App.Services;

/// <summary>
/// Turns a PDF or PowerPoint file into one picture per page, cached under the data folder so a
/// presentation is rendered once. PowerPoint files are first saved as PDF by Microsoft PowerPoint
/// (Windows, when installed) or LibreOffice; a slide that changes on a click becomes a page for each step
/// (<see cref="PresentationBuilds"/>).
/// </summary>
public sealed class PresentationRenderer(string cacheDirectory) : IDisposable
{
    public static readonly string[] PdfExtensions = [".pdf"];
    public static readonly string[] SlideShowExtensions = [.. Core.Schedules.ScheduleItemTypes.Of(Core.Schedules.ScheduleItemKind.Presentation).Extensions.Except(PdfExtensions)];

    private const int MaxWidth = 1920;
    private const int MaxHeight = 1080;
    private const long MaxPdfBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan ConversionTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan KeepUnused = TimeSpan.FromDays(60);

    private readonly string _root = Path.Combine(cacheDirectory, "presentations");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _pruned;

    public void Dispose() => _gate.Dispose();

    public static bool IsPresentation(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return PdfExtensions.Contains(ext) || SlideShowExtensions.Contains(ext);
    }

    /// <summary>Returns the page pictures, rendering them if they are not cached yet.</summary>
    /// <exception cref="PresentationException">With a message for the user when the file cannot be shown.</exception>
    public Task<IReadOnlyList<string>> PrepareAsync(string path, CancellationToken cancellationToken = default) => PrepareAsync(path, sheet: false, cancellationToken);

    /// <summary>Returns a PDF or picture with sheet music as slides, cut between the staves (<see cref="SheetMusicCutter"/>).</summary>
    /// <exception cref="PresentationException">With a message for the user when the file cannot be shown.</exception>
    public Task<IReadOnlyList<string>> PrepareSheetAsync(string path, CancellationToken cancellationToken = default) => PrepareAsync(path, sheet: true, cancellationToken);

    private async Task<IReadOnlyList<string>> PrepareAsync(string path, bool sheet, CancellationToken cancellationToken)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new PresentationException(Loc.F("The file {0} was not found.", file.Name));
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Prepare(file, sheet, cancellationToken), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The speaker notes by slide number, after <see cref="PrepareAsync(string, CancellationToken)"/>; empty when there are
    /// none or they cannot be read. Notes are an extra: they never stand in the way of the slides.
    /// </summary>
    public Task<IReadOnlyDictionary<int, string>> NotesAsync(string path, CancellationToken cancellationToken = default) => Task.Run<IReadOnlyDictionary<int, string>>(() =>
    {
        var file = new FileInfo(path);
        if (IsCurrentFormat(file))
        {
            return PresentationNotes.Read(path);
        }

        // An older format: its notes were kept when PowerPoint or LibreOffice turned it into the current one.
        try
        {
            var kept = Path.Combine(_root, CacheKey(file), NotesFile);
            return File.Exists(kept) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(kept)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new Dictionary<int, string>();
        }
    }, cancellationToken);

    private const string NotesFile = "notes.json";

    private static bool IsCurrentFormat(FileInfo file) => file.Extension.ToLowerInvariant() is ".pptx" or ".ppsx";

    private List<string> Prepare(FileInfo file, bool sheet, CancellationToken cancellationToken)
    {
        PruneOnce();
        var folder = Path.Combine(_root, CacheKey(file) + (sheet ? "-sheet" : string.Empty));
        var done = Path.Combine(folder, "pages.txt");
        if (File.Exists(done))
        {
            var cached = File.ReadAllLines(done).Select(name => Path.Combine(folder, name)).ToList();
            if (cached.Count > 0 && cached.All(File.Exists))
            {
                Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
                return cached;
            }
        }

        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(folder);
        try
        {
            if (sheet)
            {
                var slides = CutSheet(file.FullName, folder, cancellationToken);
                File.WriteAllLines(done, slides.Select(Path.GetFileName)!);
                return slides;
            }

            var pdf = file.FullName;
            IReadOnlyList<PresentationBuilds.Page>? steps = null;
            if (!PdfExtensions.Contains(file.Extension.ToLowerInvariant()))
            {
                (pdf, steps) = ConvertToPdf(file, folder, cancellationToken);
            }

            var pages = RenderPdf(pdf, folder, steps, cancellationToken);
            if (!string.Equals(pdf, file.FullName, StringComparison.Ordinal))
            {
                File.Delete(pdf);
            }

            File.WriteAllLines(done, pages.Select(Path.GetFileName)!);
            return pages;
        }
        catch
        {
            TryDelete(folder);
            throw;
        }
    }

    /// <summary>The most pages of sheet music one song can have.</summary>
    private const int MaxSheetPages = 40;

    private static List<string> CutSheet(string path, string folder, CancellationToken cancellationToken)
    {
        var slides = SheetMusicCutter.Write(Pages(), folder, cancellationToken);
        return slides.Count > 0 ? slides : throw new PresentationException(Loc.T("The sheet music is empty."));

        IEnumerable<SkiaSharp.SKBitmap> Pages()
        {
            if (!PdfExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            {
                using var picture = SkiaSharp.SKBitmap.Decode(path) ?? throw new PresentationException(Loc.T("The picture could not be read."));
                yield return picture;
                yield break;
            }

            // An A4 page in height: as wide as the screen.
            foreach (var png in RenderPdfToPng(path, MaxSheetPages, 2716, cancellationToken))
            {
                using var page = SkiaSharp.SKBitmap.Decode(png);
                yield return page;
            }
        }
    }

    private static string CacheKey(FileInfo file)
    {
        // PowerPoint files rendered before their slides were split into steps are rendered again, and so are the older
        // formats rendered before their notes were kept. With hidden slides the numbers were not those of the file before.
        var steps = PdfExtensions.Contains(file.Extension.ToLowerInvariant()) ? string.Empty : IsCurrentFormat(file) ? "|steps|numbers" : "|steps|notes";
        var id = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{MaxWidth}x{MaxHeight}{steps}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..20];
    }

    // ---- PDF ----

    /// <param name="steps">What each page is when slides were split into steps or some are hidden; null when a page is a slide.</param>
    private static List<string> RenderPdf(string pdfPath, string folder, IReadOnlyList<PresentationBuilds.Page>? steps, CancellationToken cancellationToken)
    {
        var pages = new List<string>();
        RenderPdfPages(pdfPath, int.MaxValue, MaxWidth, MaxHeight, (index, render) =>
        {
            var target = Path.Combine(folder, $"{index + 1:D3}.page");
            using (var stream = File.Create(target))
            {
                render(stream);
            }

            pages.Add(target);
        }, cancellationToken);

        // LibreOffice leaves hidden slides out, PowerPoint does not.
        var names = steps?.Count == pages.Count ? steps : steps?.Where(s => !s.IsHidden).ToList();
        for (var i = 0; i < pages.Count; i++)
        {
            var name = names?.Count == pages.Count ? names[i].Name : $"{i + 1:D3}";
            File.Move(pages[i], pages[i] = Path.Combine(folder, name + ".png"));
        }

        return pages;
    }

    /// <summary>The first pages of a PDF as PNG pictures, at most <paramref name="maxSize"/> pixels wide or high.</summary>
    /// <exception cref="PresentationException">With a message for the user when the PDF cannot be read.</exception>
    public static List<byte[]> RenderPdfToPng(string pdfPath, int maxPages, int maxSize, CancellationToken cancellationToken)
    {
        var pages = new List<byte[]>();
        RenderPdfPages(pdfPath, maxPages, maxSize, maxSize, (_, render) =>
        {
            using var stream = new MemoryStream();
            render(stream);
            pages.Add(stream.ToArray());
        }, cancellationToken);
        return pages;
    }

    // Calls page(index, render) for each page; render(stream) writes that page as PNG.
    private static void RenderPdfPages(string pdfPath, int maxPages, int maxWidth, int maxHeight, Action<int, Action<Stream>> page, CancellationToken cancellationToken)
    {
        var bytes = new FileInfo(pdfPath).Length;
        if (bytes > MaxPdfBytes)
        {
            throw new PresentationException(Loc.T("The presentation is too large (more than 512 MB)."));
        }

        var data = File.ReadAllBytes(pdfPath);
        var rendered = 0;
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            lock (Pdfium.Gate)
            {
                try
                {
                    Pdfium.EnsureInitialised();
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    throw new PresentationException(Loc.T("PDF support is missing from this installation (pdfium could not be loaded)."));
                }

                var document = Pdfium.FPDF_LoadMemDocument64(handle.AddrOfPinnedObject(), (nuint)data.Length, IntPtr.Zero);
                if (document == IntPtr.Zero)
                {
                    throw new PresentationException(Pdfium.FPDF_GetLastError() == 4
                        ? Loc.T("The PDF is protected with a password.")
                        : Loc.T("The file is not a PDF that can be read."));
                }

                try
                {
                    var count = Math.Min(Pdfium.FPDF_GetPageCount(document), maxPages);
                    for (var i = 0; i < count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var index = i;
                        page(index, stream => RenderPage(document, index, maxWidth, maxHeight, stream));
                        rendered++;
                    }
                }
                finally
                {
                    Pdfium.FPDF_CloseDocument(document);
                }
            }
        }
        finally
        {
            handle.Free();
        }

        if (rendered == 0)
        {
            throw new PresentationException(Loc.T("The presentation has no pages."));
        }
    }

    private static void RenderPage(IntPtr document, int index, int maxWidth, int maxHeight, Stream target)
    {
        var page = Pdfium.FPDF_LoadPage(document, index);
        if (page == IntPtr.Zero)
        {
            throw new PresentationException(Loc.F("Page {0} could not be read.", index + 1));
        }

        try
        {
            var width = Math.Max(1, Pdfium.FPDF_GetPageWidthF(page));
            var height = Math.Max(1, Pdfium.FPDF_GetPageHeightF(page));
            var scale = Math.Min(maxWidth / width, maxHeight / height);
            var w = Math.Max(1, (int)Math.Round(width * scale));
            var h = Math.Max(1, (int)Math.Round(height * scale));

            var bitmap = Pdfium.FPDFBitmap_Create(w, h, 0);
            if (bitmap == IntPtr.Zero)
            {
                throw new PresentationException(Loc.T("Not enough memory to render the presentation."));
            }

            try
            {
                _ = Pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, w, h, 0xFFFFFFFF);
                Pdfium.FPDF_RenderPageBitmap(bitmap, page, 0, 0, w, h, 0, Pdfium.RenderAnnotations);
                using var image = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, Pdfium.FPDFBitmap_GetBuffer(bitmap),
                    new PixelSize(w, h), new Vector(96, 96), Pdfium.FPDFBitmap_GetStride(bitmap));
                image.Save(target, PngBitmapEncoderOptions.Default);
            }
            finally
            {
                Pdfium.FPDFBitmap_Destroy(bitmap);
            }
        }
        finally
        {
            Pdfium.FPDF_ClosePage(page);
        }
    }

    // ---- PowerPoint ----

    // As PDF, with a page for each step of the slides that have them.
    // Not covered: drives Microsoft PowerPoint or LibreOffice, which tests must not start.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private (string Pdf, IReadOnlyList<PresentationBuilds.Page>? Steps) ConvertToPdf(FileInfo file, string folder, CancellationToken cancellationToken)
    {
        var pdf = Path.Combine(folder, "presentation.pdf");
        var split = Path.Combine(folder, "steps.pptx");
        var current = Path.Combine(folder, "current.pptx");
        IReadOnlyList<PresentationBuilds.Page>? whole = null;
        try
        {
            // The older formats keep their steps in another way: PowerPoint or LibreOffice turns them into the current one.
            var isCurrent = IsCurrentFormat(file);
            if (!isCurrent)
            {
                SaveAs(file.FullName, current, folder, cancellationToken);
                File.WriteAllText(Path.Combine(folder, NotesFile), System.Text.Json.JsonSerializer.Serialize(PresentationNotes.Read(current)));
            }

            if (PresentationBuilds.Split(isCurrent ? file.FullName : current, split) is { } steps)
            {
                SaveAs(split, pdf, folder, cancellationToken);
                return (pdf, steps);
            }

            // Without steps the slides still have their own numbers when some are hidden and left out.
            whole = PresentationBuilds.Slides(isCurrent ? file.FullName : current);
        }
        catch (PresentationException)
        {
            // Not this way; the file itself may still work, or give the message for the user.
        }
        finally
        {
            File.Delete(split);
            File.Delete(current);
        }

        SaveAs(file.FullName, pdf, folder, cancellationToken);
        return (pdf, whole);
    }

    /// <summary>Saves a presentation as <paramref name="target"/>, a .pdf or .pptx file.</summary>
    // Not covered: drives Microsoft PowerPoint or LibreOffice, which tests must not start.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private void SaveAs(string source, string target, string folder, CancellationToken cancellationToken)
    {
        string? powerPointProblem = null;
        if (OperatingSystem.IsWindows() && TryPowerPoint(source, target, out powerPointProblem))
        {
            return;
        }

        if (FindLibreOffice() is { } soffice)
        {
            ConvertWithLibreOffice(soffice, source, folder, target, cancellationToken);
            return;
        }

        // PowerPoint is there but failed (a damaged or password-protected file, for example): say so,
        // instead of asking the user to install a program they already have.
        if (powerPointProblem is not null)
        {
            throw new PresentationException(Loc.F("Microsoft PowerPoint could not convert the presentation: {0}", powerPointProblem));
        }

        throw new PresentationException(OperatingSystem.IsWindows()
            ? Loc.T("To show PowerPoint files, install Microsoft PowerPoint or the free LibreOffice, or save the presentation as PDF.")
            : Loc.T("To show PowerPoint files, install the free LibreOffice (for example: sudo apt install libreoffice-impress), or save the presentation as PDF."));
    }

    /// <summary>Asks an installed Microsoft PowerPoint to save the presentation as PDF or .pptx.</summary>
    /// <param name="problem">Why PowerPoint failed; null when it is not installed or it worked.</param>
    // Not covered: drives Microsoft PowerPoint or LibreOffice, which tests must not start.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private static bool TryPowerPoint(string source, string target, out string? problem)
    {
        problem = null;
        if (!OperatingSystem.IsWindows() || Type.GetTypeFromProgID("PowerPoint.Application") is not { } type)
        {
            return false;
        }

        // PowerPoint refuses paths with forward slashes ("Cannot save ^0 to ^1"), which can come from
        // CANTIBEAM_HOME, a schedule file or an AI assistant: give it ordinary Windows paths.
        source = Path.GetFullPath(source);
        target = Path.GetFullPath(target);
        var format = Path.GetExtension(target) == ".pptx" ? 24 : 32; // ppSaveAsOpenXMLPresentation or ppSaveAsPDF
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            dynamic? app = null;
            try
            {
                app = Activator.CreateInstance(type)!;
                const int msoTrue = -1, msoFalse = 0;
                dynamic presentation = app.Presentations.Open(source, msoTrue, msoFalse, msoFalse);
                try
                {
                    presentation.SaveAs(target, format);
                }
                finally
                {
                    presentation.Close();
                }

                // Leave PowerPoint running if someone is using it.
                if ((int)app.Presentations.Count == 0)
                {
                    app.Quit();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (app is not null)
                {
                    Marshal.FinalReleaseComObject(app);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(ConversionTimeout))
        {
            problem = Loc.T("PowerPoint took too long to convert the presentation.");
            return false;
        }

        if (failure is null && File.Exists(target))
        {
            return true;
        }

        problem = failure?.Message is { Length: > 0 } message ? message.Trim() : Loc.T("PowerPoint did not save a PDF.");
        return false;
    }

    // Not covered: drives Microsoft PowerPoint or LibreOffice, which tests must not start.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private static string? FindLibreOffice()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            {
                if (!string.IsNullOrEmpty(root))
                {
                    candidates.Add(Path.Combine(root, "LibreOffice", "program", "soffice.exe"));
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/LibreOffice.app/Contents/MacOS/soffice");
        }

        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in OperatingSystem.IsWindows() ? ["soffice.exe"] : new[] { "soffice", "libreoffice" })
        {
            candidates.AddRange(pathDirs.Select(dir => Path.Combine(dir, name)));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    // Not covered: drives Microsoft PowerPoint or LibreOffice, which tests must not start.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private void ConvertWithLibreOffice(string soffice, string source, string folder, string target, CancellationToken cancellationToken)
    {
        // A copy with a plain name, so the output name is known; and a private profile, so a running LibreOffice does not interfere.
        var work = Path.Combine(folder, "convert");
        Directory.CreateDirectory(work);
        var input = Path.Combine(work, "input" + Path.GetExtension(source).ToLowerInvariant());
        File.Copy(source, input, overwrite: true);
        var profile = new Uri(Path.Combine(_root, "libreoffice-profile")).AbsoluteUri;

        var start = new ProcessStartInfo(soffice)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "--headless", "--norestore", "--nologo", $"-env:UserInstallation={profile}", "--convert-to", Path.GetExtension(target)[1..], "--outdir", work, input })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new PresentationException(Loc.T("LibreOffice could not be started."));
        process.StandardOutput.ReadToEndAsync(cancellationToken);
        process.StandardError.ReadToEndAsync(cancellationToken);
        if (!process.WaitForExit(ConversionTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new PresentationException(Loc.T("LibreOffice took too long to convert the presentation."));
        }

        var output = Path.Combine(work, "input" + Path.GetExtension(target));
        if (!File.Exists(output))
        {
            throw new PresentationException(Loc.T("LibreOffice could not convert the presentation."));
        }

        File.Move(output, target, overwrite: true);
        TryDelete(work);
    }

    // ---- Cache housekeeping ----

    private void PruneOnce()
    {
        if (_pruned)
        {
            return;
        }

        _pruned = true;
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(_root))
        {
            if (!Path.GetFileName(dir).StartsWith("libreoffice", StringComparison.Ordinal) && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > KeepUnused)
            {
                TryDelete(dir);
            }
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>A presentation that cannot be shown, with a message for the user.</summary>
public sealed class PresentationException(string message) : Exception(message);
