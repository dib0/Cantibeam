using System.Runtime.InteropServices;

namespace Cantibeam.App.Services;

/// <summary>The few PDFium functions needed to render PDF pages. PDFium is not thread-safe: callers hold <see cref="Gate"/>.</summary>
internal static partial class Pdfium
{
    private const string Library = "pdfium";

    public static readonly Lock Gate = new();

    private static bool _initialised;

    public const int RenderAnnotations = 0x01;

    public static void EnsureInitialised()
    {
        if (!_initialised)
        {
            FPDF_InitLibrary();
            _initialised = true;
        }
    }

    [LibraryImport(Library)]
    private static partial void FPDF_InitLibrary();

    [LibraryImport(Library)]
    public static partial IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, IntPtr password);

    [LibraryImport(Library)]
    public static partial uint FPDF_GetLastError();

    [LibraryImport(Library)]
    public static partial int FPDF_GetPageCount(IntPtr document);

    [LibraryImport(Library)]
    public static partial IntPtr FPDF_LoadPage(IntPtr document, int index);

    [LibraryImport(Library)]
    public static partial float FPDF_GetPageWidthF(IntPtr page);

    [LibraryImport(Library)]
    public static partial float FPDF_GetPageHeightF(IntPtr page);

    [LibraryImport(Library)]
    public static partial IntPtr FPDFBitmap_Create(int width, int height, int alpha);

    [LibraryImport(Library)]
    public static partial int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport(Library)]
    public static partial void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [LibraryImport(Library)]
    public static partial IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

    [LibraryImport(Library)]
    public static partial int FPDFBitmap_GetStride(IntPtr bitmap);

    [LibraryImport(Library)]
    public static partial void FPDFBitmap_Destroy(IntPtr bitmap);

    [LibraryImport(Library)]
    public static partial void FPDF_ClosePage(IntPtr page);

    [LibraryImport(Library)]
    public static partial void FPDF_CloseDocument(IntPtr document);
}
