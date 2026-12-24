using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Fakeify.Documents;

/// <summary>
/// The parts of PDFium (Google's PDF engine, the one in Chrome) that Fakeify needs, called directly.
/// The library is pdfium.dll / libpdfium.so / libpdfium.dylib next to the program; set FAKEIFY_PDFIUM to use another copy.
/// </summary>
internal static unsafe class Pdfium
{
    private const string Lib = "pdfium";
    private static readonly object Gate = new();
    private static bool _initialised;

    static Pdfium()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(Pdfium).Assembly, Resolve); } catch (InvalidOperationException) { /* already set */ }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib) return IntPtr.Zero;
        var env = Environment.GetEnvironmentVariable("FAKEIFY_PDFIUM");
        if (!string.IsNullOrEmpty(env) && NativeLibrary.TryLoad(env, out var h)) return h;
        foreach (var dir in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(assembly.Location) ?? "", Path.GetDirectoryName(Environment.ProcessPath) ?? "" })
        {
            if (dir.Length == 0) continue;
            foreach (var file in new[] { "pdfium.dll", "libpdfium.so", "libpdfium.dylib" })
            {
                var p = Path.Combine(dir, file);
                if (File.Exists(p) && NativeLibrary.TryLoad(p, out h)) return h;
            }
        }
        return NativeLibrary.TryLoad(Lib, assembly, path, out h) ? h : IntPtr.Zero;
    }

    /// <summary>True when the PDFium library can be loaded on this machine.</summary>
    public static bool IsAvailable(out string? error)
    {
        try { Init(); error = null; return true; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            error = "PDF support is not installed: the PDFium library (pdfium.dll) was not found next to Fakeify. " + e.Message;
            return false;
        }
    }

    public static void Init()
    {
        lock (Gate)
        {
            if (_initialised) return;
            FPDF_InitLibrary();
            _initialised = true;
        }
    }

    /// <summary>PDFium is not thread-safe: every use goes through this lock.</summary>
    public static object Lock => Gate;

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_MATRIX { public float a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileWrite
    {
        public int version;
        public delegate* unmanaged[Cdecl]<FileWrite*, void*, CULong, int> WriteBlock;
        public IntPtr handle;
    }

    public const int FPDF_PAGEOBJ_TEXT = 1, FPDF_PAGEOBJ_PATH = 2, FPDF_PAGEOBJ_IMAGE = 3, FPDF_PAGEOBJ_SHADING = 4, FPDF_PAGEOBJ_FORM = 5;
    public const int FLAT_NORMALDISPLAY = 0, FLAT_PRINT = 1;
    public const int FPDF_ERR_PASSWORD = 4;

    [DllImport(Lib)] private static extern void FPDF_InitLibrary();
    [DllImport(Lib)] public static extern IntPtr FPDF_LoadMemDocument64(void* data, nuint size, [MarshalAs(UnmanagedType.LPStr)] string? password);
    [DllImport(Lib)] public static extern uint FPDF_GetLastError();
    [DllImport(Lib)] public static extern void FPDF_CloseDocument(IntPtr doc);
    [DllImport(Lib)] public static extern IntPtr FPDF_CreateNewDocument();
    [DllImport(Lib)] public static extern int FPDF_GetPageCount(IntPtr doc);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I4)] public static extern int FPDF_ImportPages(IntPtr dest, IntPtr src, [MarshalAs(UnmanagedType.LPStr)] string? range, int index);
    [DllImport(Lib)] private static extern int FPDF_SaveAsCopy(IntPtr doc, FileWrite* writer, uint flags);
    [DllImport(Lib)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
    [DllImport(Lib)] public static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Lib)] public static extern float FPDF_GetPageWidthF(IntPtr page);
    [DllImport(Lib)] public static extern float FPDF_GetPageHeightF(IntPtr page);
    [DllImport(Lib)] public static extern int FPDFPage_GetCropBox(IntPtr page, out float left, out float bottom, out float right, out float top);
    [DllImport(Lib)] public static extern int FPDFPage_GetMediaBox(IntPtr page, out float left, out float bottom, out float right, out float top);
    [DllImport(Lib)] public static extern int FPDFPage_GetRotation(IntPtr page);
    [DllImport(Lib)] public static extern int FPDFPage_Flatten(IntPtr page, int flag);
    [DllImport(Lib)] public static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Lib)] public static extern int FPDFPage_RemoveAnnot(IntPtr page, int index);
    [DllImport(Lib)] public static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport(Lib)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport(Lib)] public static extern void FPDFPage_InsertObject(IntPtr page, IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPage_RemoveObject(IntPtr page, IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPage_GenerateContent(IntPtr page);
    [DllImport(Lib)] public static extern int FPDFFormObj_CountObjects(IntPtr form);
    [DllImport(Lib)] public static extern IntPtr FPDFFormObj_GetObject(IntPtr form, uint index);
    [DllImport(Lib)] public static extern int FPDFFormObj_RemoveObject(IntPtr form, IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetType(IntPtr obj);
    [DllImport(Lib)] public static extern void FPDFPageObj_Destroy(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetMatrix(IntPtr obj, out FS_MATRIX m);
    [DllImport(Lib)] public static extern int FPDFPageObj_SetMatrix(IntPtr obj, in FS_MATRIX m);
    [DllImport(Lib)] public static extern void FPDFPageObj_Transform(IntPtr obj, double a, double b, double c, double d, double e, double f);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetBounds(IntPtr obj, out float left, out float bottom, out float right, out float top);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
    [DllImport(Lib)] public static extern int FPDFPageObj_SetFillColor(IntPtr obj, uint r, uint g, uint b, uint a);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetStrokeColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
    [DllImport(Lib)] public static extern int FPDFPageObj_SetStrokeColor(IntPtr obj, uint r, uint g, uint b, uint a);
    [DllImport(Lib)] public static extern IntPtr FPDFPageObj_NewTextObj(IntPtr doc, [MarshalAs(UnmanagedType.LPStr)] string font, float size);
    [DllImport(Lib)] public static extern IntPtr FPDFPageObj_CreateNewRect(float x, float y, float w, float h);
    [DllImport(Lib)] public static extern int FPDFPath_SetDrawMode(IntPtr path, int fillmode, int stroke);
    [DllImport(Lib)] public static extern int FPDFText_SetText(IntPtr obj, [MarshalAs(UnmanagedType.LPWStr)] string text);
    [DllImport(Lib)] public static extern int FPDFTextObj_GetFontSize(IntPtr obj, out float size);
    [DllImport(Lib)] public static extern IntPtr FPDFTextObj_GetFont(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFTextObj_GetTextRenderMode(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFTextObj_SetTextRenderMode(IntPtr obj, int mode);
    [DllImport(Lib)] private static extern nuint FPDFTextObj_GetText(IntPtr obj, IntPtr textPage, ushort* buffer, nuint length);
    [DllImport(Lib)] private static extern nuint FPDFFont_GetFamilyName(IntPtr font, byte* buffer, nuint length);
    [DllImport(Lib)] private static extern nuint FPDFFont_GetBaseFontName(IntPtr font, byte* buffer, nuint length);
    [DllImport(Lib)] public static extern int FPDFFont_GetIsEmbedded(IntPtr font);
    [DllImport(Lib)] public static extern int FPDFFont_GetWeight(IntPtr font);
    [DllImport(Lib)] public static extern int FPDFFont_GetItalicAngle(IntPtr font, out int angle);
    [DllImport(Lib)] public static extern int FPDFFont_GetFlags(IntPtr font);
    [DllImport(Lib)] public static extern void FPDFPage_InsertObjectAtIndex(IntPtr page, IntPtr obj, nuint index);
    [DllImport(Lib)] public static extern IntPtr FPDFPageObj_CreateTextObj(IntPtr doc, IntPtr font, float size);
    [DllImport(Lib)] public static extern IntPtr FPDFPageObj_CreateNewPath(float x, float y);
    [DllImport(Lib)] public static extern int FPDFPath_CountSegments(IntPtr path);
    [DllImport(Lib)] public static extern IntPtr FPDFPath_GetPathSegment(IntPtr path, int index);
    [DllImport(Lib)] public static extern int FPDFPathSegment_GetPoint(IntPtr seg, out float x, out float y);
    [DllImport(Lib)] public static extern int FPDFPathSegment_GetType(IntPtr seg);
    [DllImport(Lib)] public static extern int FPDFPathSegment_GetClose(IntPtr seg);
    [DllImport(Lib)] public static extern int FPDFPath_MoveTo(IntPtr path, float x, float y);
    [DllImport(Lib)] public static extern int FPDFPath_LineTo(IntPtr path, float x, float y);
    [DllImport(Lib)] public static extern int FPDFPath_BezierTo(IntPtr path, float x1, float y1, float x2, float y2, float x3, float y3);
    [DllImport(Lib)] public static extern int FPDFPath_Close(IntPtr path);
    [DllImport(Lib)] public static extern int FPDFPath_GetDrawMode(IntPtr path, out int fillmode, out int stroke);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetStrokeWidth(IntPtr obj, out float width);
    [DllImport(Lib)] public static extern int FPDFPageObj_SetStrokeWidth(IntPtr obj, float width);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetLineJoin(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPageObj_SetLineJoin(IntPtr obj, int join);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetLineCap(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPageObj_SetLineCap(IntPtr obj, int cap);
    [DllImport(Lib)] public static extern IntPtr FPDFPageObj_NewImageObj(IntPtr doc);
    [DllImport(Lib)] public static extern IntPtr FPDFImageObj_GetBitmap(IntPtr image);
    [DllImport(Lib)] public static extern int FPDFImageObj_SetBitmap(IntPtr* pages, int count, IntPtr image, IntPtr bitmap);
    [DllImport(Lib)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Lib)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Lib)] public static extern void FPDFText_ClosePage(IntPtr textPage);
    [DllImport(Lib)] public static extern int FPDFText_CountChars(IntPtr textPage);
    [DllImport(Lib)] public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
    [DllImport(Lib)] public static extern int FPDFText_IsGenerated(IntPtr textPage, int index);
    [DllImport(Lib)] public static extern IntPtr FPDFText_GetTextObject(IntPtr textPage, int index);

    public static string TextOfObject(IntPtr obj, IntPtr textPage)
    {
        var n = FPDFTextObj_GetText(obj, textPage, null, 0);
        if (n <= 2) return "";
        var buf = new ushort[(int)n / 2];
        fixed (ushort* p = buf) FPDFTextObj_GetText(obj, textPage, p, n);
        return new string(buf.Select(c => (char)c).ToArray()).TrimEnd('\0');
    }

    public static string FontName(IntPtr font)
    {
        if (font == IntPtr.Zero) return "";
        string Read(delegate*<IntPtr, byte*, nuint, nuint> f)
        {
            var n = f(font, null, 0);
            if (n == 0 || n > 1024) return "";
            var buf = new byte[(int)n];
            fixed (byte* p = buf) f(font, p, n);
            return Encoding.UTF8.GetString(buf).TrimEnd('\0');
        }
        try { var b = Read(&FPDFFont_GetBaseFontName); if (b.Length > 0) return b; } catch (EntryPointNotFoundException) { }
        try { return Read(&FPDFFont_GetFamilyName); } catch (EntryPointNotFoundException) { return ""; }
    }

    /// <summary>Open a PDF from memory. The returned holder keeps the bytes alive until it is disposed.</summary>
    public static PdfDoc Open(byte[] data, string? password)
    {
        Init();
        var mem = (byte*)NativeMemory.Alloc((nuint)data.Length);
        data.CopyTo(new Span<byte>(mem, data.Length));
        var doc = FPDF_LoadMemDocument64(mem, (nuint)data.Length, password);
        if (doc == IntPtr.Zero)
        {
            uint err = FPDF_GetLastError();
            NativeMemory.Free(mem);
            throw new InvalidDataException(err switch
            {
                FPDF_ERR_PASSWORD => "The PDF is password protected. Open it, remove the password (print to PDF) and try again.",
                2 => "The file could not be read as a PDF.",
                3 => "The file is not a valid PDF, or it is damaged.",
                5 => "The PDF uses security Fakeify does not support.",
                _ => $"PDFium could not open the PDF (error {err}).",
            });
        }
        return new PdfDoc(doc, mem);
    }

    public static PdfDoc CreateNew()
    {
        Init();
        return new PdfDoc(FPDF_CreateNewDocument(), null);
    }

    public sealed class PdfDoc : IDisposable
    {
        private byte* _mem;
        public IntPtr Handle { get; private set; }
        internal PdfDoc(IntPtr h, byte* mem) { Handle = h; _mem = mem; }
        public void Dispose()
        {
            if (Handle != IntPtr.Zero) FPDF_CloseDocument(Handle);
            Handle = IntPtr.Zero;
            if (_mem != null) NativeMemory.Free(_mem);
            _mem = null;
        }
    }

    // ── saving ──

    private static readonly Dictionary<IntPtr, MemoryStream> Writers = new();

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static int WriteBlock(FileWrite* self, void* data, CULong size)
    {
        try
        {
            var ms = (MemoryStream)GCHandle.FromIntPtr(self->handle).Target!;
            ms.Write(new ReadOnlySpan<byte>(data, checked((int)size.Value)));
            return 1;
        }
        catch { return 0; }
    }

    /// <summary>Save a whole new copy (never an incremental update, so nothing of the original is appended).</summary>
    public static byte[] Save(IntPtr doc)
    {
        var ms = new MemoryStream();
        var handle = GCHandle.Alloc(ms);
        try
        {
            var fw = new FileWrite { version = 1, WriteBlock = &WriteBlock, handle = GCHandle.ToIntPtr(handle) };
            // flags: 0 = full save; FPDF_REMOVE_SECURITY (3) drops any encryption dictionary.
            if (FPDF_SaveAsCopy(doc, &fw, 3) == 0) throw new IOException("PDFium could not write the PDF.");
            return ms.ToArray();
        }
        finally { handle.Free(); }
    }
}
